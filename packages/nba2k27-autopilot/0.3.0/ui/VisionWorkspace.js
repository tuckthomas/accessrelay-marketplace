import { React, Badge, Button, Card, Checkbox, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, useEffect, useState, } from './host.js';
import { pluginStyles } from './pluginStyles.js';
const id = 'nba2k27-autopilot';
const defaults = {
    midRangeDone: 0,
    threePointDone: 0,
    midRangeTarget: 600,
    threePointTarget: 600,
    defenseMode: 'sagZone',
    autoRematch: true,
};
function parseState(raw) {
    if (!raw || typeof raw !== 'object')
        return null;
    return {
        midRangeDone: Math.max(0, Number(raw.midRangeDone) || 0),
        threePointDone: Math.max(0, Number(raw.threePointDone) || 0),
        midRangeTarget: Math.max(1, Number(raw.midRangeTarget) || 600),
        threePointTarget: Math.max(1, Number(raw.threePointTarget) || 600),
        defenseMode: raw.defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone',
        autoRematch: raw.autoRematch !== false,
    };
}
export function Nba2k27AutopilotWorkspace({ status, command }) {
    const [settings, setSettings] = useState(defaults);
    const [offlineConfirmed, setOfflineConfirmed] = useState(false);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const live = status?.autopilot;
    const active = live?.id === id && !!live?.active;
    const details = active ? live?.details : null;
    const running = !!status?.session?.running;
    const connected = !!status?.controllerConnection?.connected;
    const armed = !!status?.output?.armed;
    const midDone = details ? Math.max(0, Number(details.midRangeDone) || 0) : settings.midRangeDone;
    const threeDone = details ? Math.max(0, Number(details.threePointDone) || 0) : settings.threePointDone;
    const midTarget = details ? Math.max(1, Number(details.midRangeTarget) || settings.midRangeTarget) : settings.midRangeTarget;
    const threeTarget = details ? Math.max(1, Number(details.threePointTarget) || settings.threePointTarget) : settings.threePointTarget;
    useEffect(() => {
        let cancelled = false;
        command('autopilotState', { id })
            .then(result => {
            const parsed = parseState(result?.state);
            if (!cancelled && parsed)
                setSettings(parsed);
        })
            .catch(() => { });
        return () => { cancelled = true; };
    }, [command]);
    useEffect(() => {
        if (!details)
            return;
        setSettings(prev => {
            const nextMid = Math.max(0, Number(details.midRangeDone) || 0);
            const nextThree = Math.max(0, Number(details.threePointDone) || 0);
            if (prev.midRangeDone === nextMid && prev.threePointDone === nextThree)
                return prev;
            return { ...prev, midRangeDone: nextMid, threePointDone: nextThree };
        });
    }, [details?.midRangeDone, details?.threePointDone]);
    async function save(patch) {
        const next = { ...settings, ...patch };
        setSettings(next);
        setError('');
        try {
            const result = await command('autopilotConfigure', { id, settings: next });
            const parsed = parseState(result?.state);
            if (parsed)
                setSettings(parsed);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
    }
    async function run(action, args) {
        setBusy(true);
        setError('');
        try {
            const result = await command(action, args);
            const parsed = parseState(result?.state);
            if (parsed)
                setSettings(parsed);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy(false);
        }
    }
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, pluginStyles),
        React.createElement(Card, { title: "Live Autopilot (offline only)", description: "Hands-free movement, pass calls, and Auto-Green shot trigger for offline Street Kings. Any manual controller input or F9 stops immediately." },
            React.createElement("div", { className: "stack" },
                React.createElement("label", { className: "check-row" },
                    React.createElement(Checkbox, { checked: offlineConfirmed, disabled: active, onChange: event => setOfflineConfirmed(event.target.checked) }),
                    "I am playing an offline mode (e.g., Street Kings). Stop immediately if an online venue is detected."),
                React.createElement("div", { className: "row" },
                    React.createElement(Button, { variant: active ? 'danger' : 'primary', active: active, disabled: !active && (busy || !running || !connected || !offlineConfirmed), onClick: () => void run('autopilotSet', active
                            ? { id, enabled: false }
                            : { id, enabled: true, offlineConfirmed, settings }) }, active ? 'Stop Autopilot' : 'Start Autopilot'),
                    !running && React.createElement(Button, { disabled: busy, onClick: () => void run('start', { loadModel: false }) }, "Start capture"),
                    !connected && React.createElement(Button, { disabled: busy, onClick: () => void run('connectOutput') }, "Connect controller output")),
                React.createElement("p", { role: "status" }, active ? (live?.message ?? 'Autopilot active.') : (live?.message ?? 'Off. You have manual control.')),
                details && (React.createElement("div", { className: "row" },
                    React.createElement(Badge, { tone: "neutral" }, String(details.phase ?? 'Unknown')),
                    React.createElement(Badge, { tone: "neutral" }, String(details.action ?? 'Wait')),
                    (details.phase === 'TheirBall' || details.phase === 'OurBall') && details.clock !== 24 && (React.createElement(Badge, { tone: details.across == null ? 'neutral' : 'success' }, details.across == null ? 'Locating player' : 'Player tracked')),
                    details.points != null && React.createElement(Badge, { tone: "neutral" }, 'PTS ' + details.points),
                    details.zone && React.createElement(Badge, { tone: "neutral" }, {
                        Post: 'Post (key)', MidRange: 'Mid-range', ThreePoint: '3-point', OutsideCourt: 'Outside court', Backcourt: 'Backcourt',
                    }[details.zone]),
                    details.clock != null && React.createElement(Badge, { tone: "neutral" }, 'SC ' + details.clock))),
                !armed && (React.createElement(Notice, { tone: "info" }, "Auto-Green is not armed. Autopilot can still move and call for passes; arm Auto-Green in its workspace to enable automatic shot releases.")),
                error && React.createElement(Notice, { tone: "danger" }, error))),
        React.createElement(Card, { title: "Autopilot shooting goals", description: "Progress carries across games. Post shots and shots inside the key do not count toward the mid-range goal." },
            React.createElement("div", { className: "stack" },
                React.createElement(MetricGrid, { columns: 2 },
                    React.createElement(MetricTile, { label: "Goal 1 \u00B7 Mid-Range", value: midDone, unit: '/ ' + midTarget, detail: "Outside the key and inside the arc. Target 12\u201320 ft." },
                        React.createElement(Meter, { value: midDone, max: midTarget, label: "Mid-range progress" })),
                    React.createElement(MetricTile, { label: "Goal 2 \u00B7 3-Point", value: threeDone, unit: '/ ' + threeTarget, detail: "Safe band: 24.5\u201327.5 ft" },
                        React.createElement(Meter, { value: threeDone, max: threeTarget, label: "Three-point progress" }))),
                React.createElement("div", { className: "row" },
                    React.createElement(Button, { disabled: busy || active, onClick: () => void run('autopilotResetProgress', { id, scope: 'midRange' }) }, "Reset mid-range"),
                    React.createElement(Button, { disabled: busy || active, onClick: () => void run('autopilotResetProgress', { id, scope: 'threePoint' }) }, "Reset 3-point"),
                    React.createElement(Button, { disabled: busy || active, onClick: () => void run('autopilotResetProgress', { id, scope: 'all' }) }, "Reset both")),
                React.createElement(Field, { label: "Mid-range target makes" },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, disabled: active, value: settings.midRangeTarget, onChange: event => void save({ midRangeTarget: Math.max(1, Number(event.target.value) || 600) }) })),
                React.createElement(Field, { label: "Three-point target makes" },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, disabled: active, value: settings.threePointTarget, onChange: event => void save({ threePointTarget: Math.max(1, Number(event.target.value) || 600) }) })),
                React.createElement(Field, { label: "Street Kings defense strategy", hint: "Both options avoid jersey color detection and the defensive matchup arrow." },
                    React.createElement(Select, { value: settings.defenseMode, disabled: active, onValueChange: defenseMode => void save({ defenseMode: defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone' }) },
                        React.createElement(SelectOption, { value: "sagZone" }, "Sag / paint zone (fastest possessions)"),
                        React.createElement(SelectOption, { value: "ballHandler" }, "Shade opponent ball-handler"))),
                React.createElement("label", { className: "check-row" },
                    React.createElement(Checkbox, { checked: settings.autoRematch, disabled: active, onChange: event => void save({ autoRematch: event.target.checked }) }),
                    "Advance post-game rematch prompts automatically"),
                React.createElement(StatusText, null, "Required add-ons installed automatically via Marketplace prerequisites:"),
                React.createElement("div", { className: "autopilot-prerequisites" },
                    React.createElement(Badge, { tone: "neutral" }, "Auto-Green"),
                    React.createElement(Badge, { tone: "neutral" }, "Lockdown Defender"),
                    React.createElement(Badge, { tone: "neutral" }, "Quick Stop")))));
}
