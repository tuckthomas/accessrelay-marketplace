import { React, useEffect, useState, Badge, Button, Card, DirtyFormFooter, Field, Notice, Select, SelectOption, Slider, StatusText, useUnsavedChanges, } from './host.js';
import { moves, settings } from './quickStopScripts.js';
const defaults = Object.fromEntries(settings.map(item => [item.id, item.default]));
const text = (e) => e instanceof Error ? e.message : String(e);
function describeSequence(move, values) {
    const flickMs = values['flick-ms'];
    const l2TapMs = values['l2-tap-ms'];
    const settleMs = values['settle-ms'];
    const settlePart = settleMs > 0 ? ` → Settle ${settleMs} ms` : '';
    if (move.mode === 'auto') {
        return {
            summary: `Kill RT & LS → RS flick ${flickMs} ms${settlePart}`,
            totalMs: flickMs + settleMs,
        };
    }
    return {
        summary: `Kill RT & LS → L2 tap ${l2TapMs} ms${settlePart}`,
        totalMs: l2TapMs + settleMs,
    };
}
export function QuickStop({ controller, ...page }) {
    const profile = controller?.state?.activeProfile;
    if (!controller || !profile) {
        return React.createElement(Card, { title: "Quick Stop" },
            React.createElement("p", { className: "subtle" }, "Choose a controller profile in Studio first."));
    }
    return React.createElement(QuickStopEditor, { key: profile.id, controller: controller, profile: profile, ...page });
}
/** Quick-stop scripts are assigned on Studio's Controller -> Button mapping page. This page tunes their timings. */
function QuickStopEditor({ controller, profile, status: vision }) {
    const { state, status, command } = controller;
    const bindings = profile.bindings || [];
    const scripts = profile.luaScripts || [];
    const managed = (id) => moves.some(move => move.id === id);
    const [loaded, setLoaded] = useState(null);
    const [changes, setChanges] = useState({});
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [message, setMessage] = useState('');
    const usesMove = (script, move) => script?.id === move.id ||
        script?.addOnSteps?.some((step) => step.pluginId === 'nba2k27-quick-stop' && step.actionId === move.file);
    const present = [...scripts.filter(script => managed(script.id)),
        ...scripts.filter(script => !managed(script.id) && moves.some(move => usesMove(script, move)))].map(script => script.id);
    const [attempt, setAttempt] = useState(0);
    useEffect(() => {
        let current = true;
        const first = present[0];
        if (!first) {
            setLoaded({ tuning: {} });
            return () => { current = false; };
        }
        command('luaGet', { id: first }).then(found => {
            if (!current)
                return;
            setLoaded({ tuning: found?.tuning ?? {} });
        }, e => { if (current)
            setError(text(e)); });
        return () => { current = false; };
    }, [present.join(), attempt]);
    const controls = state.controls || [];
    const controlLabel = (id) => controls.find(control => control.id === id)?.label ?? id;
    const buttonsFor = (id) => bindings
        .filter(item => item.enabled !== false && item.script === 'lua' && moves.some(move => move.id === id && usesMove(scripts.find(script => script.id === item.luaScriptId), move)))
        .map(item => controlLabel(item.control));
    const values = { ...defaults, ...loaded?.tuning, ...changes };
    const dirty = settings.some(item => values[item.id] !== (loaded?.tuning[item.id] ?? item.default));
    useUnsavedChanges(dirty);
    const recording = status?.recording || {};
    const loading = !loaded;
    const locked = busy || loading && present.length > 0 || !!status?.training || !!recording.isRecording || !!recording.pending;
    const inUse = present.length > 0;
    async function save() {
        setBusy(true);
        setError('');
        setMessage('');
        try {
            for (const id of present) {
                const script = await command('luaGet', { id });
                await command('luaSave', { script: { ...script, tuning: { ...script.tuning, ...values } } });
            }
            setLoaded({ tuning: values });
            setChanges({});
            setMessage('Quick stop timings saved to “' + profile.name + '”.');
        }
        catch (e) {
            setError(text(e));
        }
        finally {
            setBusy(false);
        }
    }
    return React.createElement("div", { className: "page-stack quick-stop-page" },
        React.createElement(Notice, { tone: "warning", announce: false }, "2K bans accounts for scripts that change your input, and names no exception for any mode. Quick Stop is made for offline play. Tune the micro-timings in Practice before relying on them."),
        React.createElement(Notice, { tone: "info", announce: false }, "Assign Auto Quick Stop or L2 / LT Quick Stop to any button or paddle on Studio\u2019s Controller \u2192 Button mapping page."),
        React.createElement(Card, { title: "Quick stops", description: `Current Controller assignments in profile “${profile.name}”.` },
            React.createElement("div", { className: "quick-stop-mode-grid" }, moves.map(move => {
                const assigned = buttonsFor(move.id);
                const { summary, totalMs } = describeSequence(move, values);
                return React.createElement("div", { key: move.id, className: "quick-stop-mode-card" },
                    React.createElement("div", { className: "quick-stop-mode-head" },
                        React.createElement("strong", null, move.label),
                        React.createElement("div", { className: "quick-stop-mode-badges" }, assigned.length > 0
                            ? assigned.map(name => React.createElement(Badge, { key: name, tone: "success" }, name))
                            : React.createElement(Badge, { tone: "neutral" }, "Assign on Controller page"))),
                    React.createElement("p", { className: "quick-stop-mode-desc" }, move.hint),
                    React.createElement("p", { className: "quick-stop-sequence" }, summary),
                    React.createElement("p", { className: "quick-stop-duration" }, `~${totalMs} ms total`));
            }))),
        React.createElement(Card, { title: "Timing settings", description: "Shared micro-timings for the quick-stop scripts in this controller profile." },
            React.createElement("div", { className: "stack" },
                !inUse && React.createElement(StatusText, null, "Assign a Quick Stop action in Controller or save a macro with it in Script Builder to tune timings."),
                React.createElement("div", { className: "form-grid" }, settings.map(item => React.createElement(Field, { key: item.id, label: item.label, valueText: item.choices ? undefined : `${values[item.id]} ms` }, item.choices
                    ? React.createElement(Select, { value: values[item.id], disabled: locked || !inUse, onValueChange: value => { setMessage(''); setChanges({ ...changes, [item.id]: Number(value) }); } }, item.choices.map(choice => React.createElement(SelectOption, { key: choice.value, value: choice.value }, choice.label)))
                    : React.createElement(Slider, { min: item.minimum, max: item.maximum, step: item.step, value: values[item.id], disabled: locked || !inUse, onChange: event => { setMessage(''); setChanges({ ...changes, [item.id]: Number(event.target.value) }); } })))),
                dirty && vision?.output?.armed && React.createElement(StatusText, { tone: "warning" }, "Saving turns Auto-assistance off. Turn it back on in Shot meter."),
                React.createElement(DirtyFormFooter, { dirty: dirty, busy: busy, disabled: locked || !inUse, saveLabel: "Save timings", error: error, message: message, extraActions: loading && !!error && React.createElement(Button, { onClick: () => { setError(''); setAttempt(attempt + 1); } }, "Try again"), onDiscard: () => { setChanges({}); setMessage(''); setError(''); }, onSave: () => void save() }))));
}
