import { React, useEffect, useState, Badge, Button, Card, DirtyFormFooter, Disclosure, EmptyState, Field, Icon, Input, ListRow, Notice, Select, SelectGroup, SelectOption, Slider, StatusText, useUnsavedChanges, } from './host.js';
import { comboSource, moves, settings } from './dribbleScripts.js';
export const maximumSteps = 12;
/** A combo is recognized by its script ID, so it can be renamed. Never change these. */
export const comboIds = Array.from({ length: 8 }, (_, index) => '5d1c0b00-27aa-4c0b-8b1d-00000000000' + (index + 1));
const list = /^local steps = \{\n([\s\S]*?)\n\}$/m;
export function writeCombo(steps) {
    return comboSource.replace(list, () => 'local steps = {\n' + steps.map(step => `    { "${step.move}", ${step.wait} },`).join('\n') + '\n}');
}
/** Returns nothing when the Lua was changed by hand, so the page never overwrites that work. */
export function readCombo(source) {
    const steps = [...(list.exec(source)?.[1] ?? '').matchAll(/^    \{ "([a-z-]+)", (\d+) \},$/gm)].map(match => ({ move: match[1], wait: Number(match[2]) }));
    return steps.length && writeCombo(steps) === source ? steps : null;
}
const defaults = Object.fromEntries(settings.map(item => [item.id, item.default]));
const prefix = 'Dribble Moves · ';
const normalWait = defaults['gap-ms'];
const groups = [
    { title: 'Paddles', controls: ['smallRight', 'largeRight', 'smallLeft', 'largeLeft'] },
    { title: 'Buttons & bumpers', controls: ['a', 'b', 'x', 'y', 'leftBumper', 'rightBumper', 'leftTrigger', 'rightTrigger'] },
    { title: 'Sticks & navigation', controls: ['leftStick', 'rightStick', 'dPadUp', 'dPadDown', 'dPadLeft', 'dPadRight', 'menu', 'view'] },
];
const controlGlyph = (control) => ({
    a: 'A', b: 'B', x: 'X', y: 'Y', leftBumper: 'LB', rightBumper: 'RB',
    leftTrigger: 'LT', rightTrigger: 'RT', leftStick: 'LS', rightStick: 'RS',
    // As printed on the Elite: P1 and P2 are under the right hand.
    smallRight: 'P1', largeRight: 'P2', smallLeft: 'P3', largeLeft: 'P4',
    dPadUp: '↑', dPadDown: '↓', dPadLeft: '←', dPadRight: '→', menu: 'M', view: 'V',
}[control] || control.slice(0, 2).toUpperCase());
const moveLabel = (file) => moves.find(move => move.file === file)?.label ?? file;
const text = (e) => e instanceof Error ? e.message : String(e);
const estimateComboMs = (steps, flickMs) => steps.reduce((sum, step, index) => sum + flickMs + (index < steps.length - 1 ? step.wait : 0), 0);
/** Keeps what is being typed, resets when reordered or replaced, and passes on only valid combo waits. */
function WaitField({ label, value, disabled, onChange }) {
    const [typed, setTyped] = useState(null);
    useEffect(() => { setTyped(null); }, [value]);
    return React.createElement(Field, { label: label, className: "dribble-step-wait" },
        React.createElement(Input, { type: "number", min: 20, max: 1000, step: 5, value: typed ?? String(value), disabled: disabled, onBlur: () => setTyped(null), onChange: event => {
                setTyped(event.target.value);
                const wait = Math.round(event.target.valueAsNumber);
                if (wait >= 20 && wait <= 1000)
                    onChange(wait);
            } }));
}
export function DribbleMoves({ controller, ...page }) {
    const profile = controller?.state?.activeProfile;
    if (!controller || !profile)
        return React.createElement(Card, { title: "Dribble moves" },
            React.createElement("p", { className: "subtle" }, "Choose a controller profile in Studio first."));
    return React.createElement(MoveEditor, { key: profile.id, controller: controller, profile: profile, ...page });
}
/** Each move or combo is an ordinary Lua script in the controller profile, under an ID that never changes. */
function MoveEditor({ controller, profile, status: vision, settings: visionSettings }) {
    const { state, status, command } = controller;
    const bindings = profile.bindings || [];
    const scripts = profile.luaScripts || [];
    const saved = (id) => scripts.some(script => script.id === id);
    const managed = (id) => comboIds.includes(id) || moves.some(move => move.id === id);
    const [loaded, setLoaded] = useState(null);
    const [assign, setAssign] = useState({});
    const [drafts, setDrafts] = useState({});
    const [changes, setChanges] = useState({});
    const [openId, setOpenId] = useState('');
    const [note, setNote] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [message, setMessage] = useState('');
    // All scripts of this page share their settings, so any one of them holds the saved values.
    const present = scripts.map(script => script.id).filter(managed);
    const [attempt, setAttempt] = useState(0);
    useEffect(() => {
        let current = true;
        const read = present.filter((id, index) => index === 0 || comboIds.includes(id));
        Promise.all(read.map(id => command('luaGet', { id }))).then(found => {
            if (!current)
                return;
            setLoaded({ tuning: found[0]?.tuning ?? {}, combos: Object.fromEntries(found.filter(script => comboIds.includes(script.id))
                    .map(script => [script.id, { name: script.name.replace(prefix, ''), steps: readCombo(script.source) }])) });
        }, e => { if (current)
            setError(text(e)); });
        return () => { current = false; };
    }, [present.join(), attempt]);
    const savedOn = (control) => {
        const binding = bindings.find(item => item.control === control);
        return binding?.script === 'lua' && managed(binding.luaScriptId) ? binding.luaScriptId : '';
    };
    const on = (control) => assign[control] ?? savedOn(control);
    const other = (control) => {
        const binding = bindings.find(item => item.control === control);
        return !binding || binding.script === 'passthrough' || managed(binding.luaScriptId) ? ''
            : [...scripts, ...(state.builtInScripts || [])].find(script => script.id === binding.luaScriptId)?.name || 'another script';
    };
    const combo = (id) => id in drafts ? drafts[id] : loaded?.combos[id] ?? null;
    const combos = comboIds.filter(combo);
    const labelOf = (id) => combo(id)?.name.trim() || moves.find(move => move.id === id)?.label
        || scripts.find(script => script.id === id)?.name.replace(prefix, '') || 'Combo';
    const controls = state.controls || [];
    const controlLabel = (id) => controls.find(control => control.id === id)?.label ?? id;
    const used = (id) => controls.some(control => on(control.id) === id);
    const buttonsFor = (id) => controls.filter(control => on(control.id) === id).map(control => controlLabel(control.id));
    // The first version had one combo with four fixed places. It stays only where it is already in use.
    const shown = moves.filter(move => move.file !== 'combo' || saved(move.id));
    const comboMoves = moves.filter(move => move.combo);
    const has = (file) => moves.some(move => move.file === file && used(move.id));
    const shownSettings = settings.filter(item => item.id === 'escape-move' ? has('escape') : item.id.startsWith('combo-') ? has('combo')
        : item.id === 'gap-ms' ? has('size-up') || has('combo') : true);
    const values = { ...defaults, ...loaded?.tuning, ...changes };
    const tuned = settings.some(item => values[item.id] !== (loaded?.tuning[item.id] ?? item.default));
    const moved = controls.filter(control => on(control.id) !== savedOn(control.id)).map(control => control.id);
    const dirty = moved.length > 0 || tuned || Object.keys(drafts).length > 0;
    useUnsavedChanges(dirty);
    const recording = status?.recording || {};
    const loading = !loaded;
    const locked = busy || loading && present.length > 0 || !!status?.training || !!recording.isRecording || !!recording.pending;
    const inUse = controls.some(control => on(control.id)) || combos.length > 0;
    const empty = combos.find(id => combo(id)?.steps?.length === 0);
    const activeId = combos.includes(openId) ? openId : combos[0] ?? '';
    const edit = activeId ? combo(activeId) : null;
    const steps = edit?.steps ?? null;
    const assistance = visionSettings?.pluginAssistance;
    const shot = !assistance?.enabled ? '' : (assistance.inputMode ?? 'rhythm') !== 'rhythm' ? visionSettings.shootButton ?? 'x' : assistance.trigger ?? 'largeRight';
    const scriptsOn = !!status?.outputActive && !!status?.scriptsEnabled;
    const visibleGroups = groups.map(group => ({
        ...group,
        items: group.controls.filter(id => controls.some(control => control.id === id)),
    })).filter(group => group.items.length > 0);
    const hasPaddles = visibleGroups.some(group => group.title === 'Paddles');
    const say = (value) => { setNote(value); setMessage(''); setError(''); };
    const change = (id, next) => {
        setDrafts(old => {
            const result = { ...old, [id]: next };
            if (!next && !saved(id))
                delete result[id];
            return result;
        });
        setMessage('');
    };
    const setSteps = (next) => { if (activeId && edit)
        change(activeId, { ...edit, steps: next }); };
    function nextComboId() {
        return comboIds.find(item => !combo(item) && !(item in drafts));
    }
    function nextComboName(base = 'Combo ') {
        const names = combos.map(labelOf);
        let number = 1;
        while (names.includes(base + number))
            number++;
        return base + number;
    }
    function create() {
        const id = nextComboId();
        if (!id)
            return;
        const name = nextComboName();
        change(id, { name, steps: [] });
        setOpenId(id);
        say(`Created ${name}. Add moves below to build it.`);
    }
    function duplicateCombo(sourceId) {
        const source = combo(sourceId);
        const id = nextComboId();
        if (!source?.steps || !id)
            return;
        const copyBase = (source.name.trim() || 'Combo') + ' copy';
        const names = combos.map(labelOf);
        let copyName = copyBase;
        let suffix = 2;
        while (names.includes(copyName)) {
            copyName = `${copyBase} ${suffix}`;
            suffix++;
        }
        change(id, { name: copyName.slice(0, 40), steps: source.steps.map(step => ({ ...step })) });
        setOpenId(id);
        say(`Duplicated ${labelOf(sourceId)} as ${copyName.slice(0, 40)}.`);
    }
    function remove(id) {
        const removedName = labelOf(id);
        change(id, null);
        setOpenId(combos.find(item => item !== id) ?? '');
        setAssign(old => ({ ...old, ...Object.fromEntries(controls.filter(control => on(control.id) === id).map(control => [control.id, ''])) }));
        say(`Deleted ${removedName}. Save moves to finish removing it.`);
    }
    function appendStep(file) {
        if (!steps)
            return;
        if (steps.length >= maximumSteps) {
            say(`A combo has up to ${maximumSteps} moves.`);
            return;
        }
        setSteps([...steps, { move: file, wait: normalWait }]);
        say(`Added ${moveLabel(file)} as step ${steps.length + 1}.`);
    }
    function replaceStepMove(index, file) {
        if (!steps)
            return;
        setSteps(steps.map((item, at) => at === index ? { ...item, move: file } : item));
        say(`Changed step ${index + 1} to ${moveLabel(file)}.`);
    }
    function updateStepWait(index, wait) {
        if (!steps)
            return;
        setSteps(steps.map((item, at) => at === index ? { ...item, wait } : item));
    }
    function duplicateStep(index) {
        if (!steps)
            return;
        if (steps.length >= maximumSteps) {
            say(`A combo has up to ${maximumSteps} moves.`);
            return;
        }
        const copy = { ...steps[index] };
        setSteps([...steps.slice(0, index + 1), copy, ...steps.slice(index + 1)]);
        say(`Duplicated step ${index + 1} (${moveLabel(copy.move)}).`);
    }
    function removeStep(index) {
        if (!steps)
            return;
        const removedLabel = moveLabel(steps[index].move);
        setSteps(steps.filter((_, at) => at !== index));
        say(`Removed step ${index + 1} (${removedLabel}).`);
    }
    function shift(from, to) {
        if (!steps || from === to || to < 0 || to >= steps.length)
            return;
        const next = [...steps], [step] = next.splice(from, 1);
        next.splice(to, 0, step);
        setSteps(next);
        say(`Moved ${moveLabel(step.move)} to step ${to + 1}.`);
    }
    function assignControl(control, id) {
        if (other(control)) {
            say(`${controlLabel(control)} already runs ${other(control)}. Free it in Controller first.`);
            return;
        }
        setAssign(old => ({ ...old, [control]: id }));
        if (id)
            say(`${labelOf(id)} is assigned to ${controlLabel(control)}. Save moves to keep it.`);
        else
            say(`${controlLabel(control)} returned to normal input. Save moves to keep it.`);
    }
    async function save() {
        setBusy(true);
        setError('');
        setMessage('');
        setNote('');
        try {
            const gone = new Set();
            for (const id of present) {
                const freed = moved.some(control => savedOn(control) === id) && !used(id);
                const unedited = async () => (await command('luaGet', { id }))?.source === moves.find(move => move.id === id)?.source;
                if (comboIds.includes(id) ? id in drafts && !drafts[id] : freed && await unedited()) {
                    await command('luaDelete', { id });
                    gone.add(id);
                }
            }
            for (const id of [...moves.map(move => move.id), ...comboIds]) {
                const exists = present.includes(id), draft = drafts[id], move = moves.find(item => item.id === id);
                if (gone.has(id) || (exists ? !tuned && !draft : move ? !used(id) : !draft))
                    continue;
                const script = exists ? await command('luaGet', { id }) : { id, name: prefix + labelOf(id), source: move?.source, tuning: {} };
                if (draft)
                    script.name = prefix + (draft.name.trim() || 'Combo');
                if (draft?.steps)
                    script.source = writeCombo(draft.steps);
                await command('luaSave', { script: { ...script, tuning: { ...script.tuning, ...values } } });
            }
            // Studio has already freed the buttons of deleted scripts.
            for (const control of moved.filter(item => on(item) || !gone.has(savedOn(item)))) {
                await command('bindingSave', on(control)
                    ? { control, script: 'lua', enabled: true, consume: true, luaScriptId: on(control) }
                    : { control, script: 'passthrough', enabled: true, consume: false, luaScriptId: null });
            }
            setLoaded({ tuning: values, combos: Object.fromEntries(combos.map(id => [id, combo(id)])) });
            setAssign({});
            setDrafts({});
            setChanges({});
            setMessage('Moves saved to “' + profile.name + '”.');
        }
        catch (e) {
            setError(text(e));
        }
        finally {
            setBusy(false);
        }
    }
    function renderBindingRow(control) {
        const id = on(control);
        const label = controlLabel(control);
        const external = other(control);
        return React.createElement("div", { key: control, role: "group", "aria-label": label, className: "dribble-binding-row" },
            React.createElement("div", { className: "dribble-binding-label" },
                React.createElement("span", { className: "control-glyph", "aria-hidden": "true" }, controlGlyph(control)),
                React.createElement("strong", null, label),
                shot === control && React.createElement(Badge, { tone: "warning" }, "Shot button")),
            React.createElement("div", { className: "dribble-binding-control" }, external ? React.createElement(React.Fragment, null,
                React.createElement(Select, { "aria-label": `${label} assignment`, value: "__other__", disabled: true },
                    React.createElement(SelectOption, { value: "__other__" },
                        external,
                        " (managed in Controller)")),
                React.createElement("span", { className: "subtle" }, "Free this button in Controller first.")) : (React.createElement(Select, { "aria-label": `${label} assignment`, value: id, disabled: locked, onValueChange: next => assignControl(control, next) },
                React.createElement(SelectOption, { value: "" }, "Normal input"),
                combos.length > 0 && (React.createElement(SelectGroup, { label: "Your combos" }, combos.map(cid => {
                    const item = combo(cid);
                    const summary = item?.steps ? `${item.steps.length} ${item.steps.length === 1 ? 'step' : 'steps'}` : 'Custom Lua';
                    return React.createElement(SelectOption, { key: cid, value: cid }, `${labelOf(cid)} (${summary})`);
                }))),
                React.createElement(SelectGroup, { label: "Single moves" }, shown.map((move) => React.createElement(SelectOption, { key: move.id, value: move.id }, move.label)))))),
            React.createElement("div", { className: "dribble-binding-actions" },
                id && combo(id) && (React.createElement(Button, { variant: "ghost", disabled: locked, "aria-label": `Edit ${labelOf(id)}`, onClick: () => setOpenId(id) }, "Edit")),
                id && (React.createElement(Button, { variant: "ghost", disabled: locked, "aria-label": `Remove ${labelOf(id)} from ${label}`, onClick: () => assignControl(control, '') },
                    React.createElement(Icon, { name: "x", size: 16 }),
                    "Clear"))));
    }
    const assignedToActive = activeId ? buttonsFor(activeId) : [];
    return React.createElement("div", { className: "page-stack dribble-page" },
        React.createElement(Notice, { tone: "warning", announce: false }, "2K bans accounts for scripts that change your input, and names no exception for any mode. These moves are made for offline play. Their timings have not been tried in the game yet, so adjust them in Practice."),
        React.createElement(Card, { title: "Combo builder", description: "Chain up to 12 dribble moves onto one button. Every action works by click, keyboard, switch scanner, or voice.", actions: React.createElement(Button, { variant: "primary", disabled: locked || combos.length >= comboIds.length, onClick: create },
                React.createElement(Icon, { name: "plus", size: 16 }),
                "New combo") },
            React.createElement("div", { className: "stack" },
                combos.length === 0 ? (React.createElement(EmptyState, { icon: "list", title: "No combos yet", description: "Create a combo to play a sequence of dribble moves with one button press, with custom delays between steps.", action: React.createElement(Button, { variant: "primary", disabled: locked, onClick: create },
                        React.createElement(Icon, { name: "plus", size: 16 }),
                        "New combo") })) : (React.createElement("div", { className: "dribble-builder-layout" },
                    React.createElement("div", { role: "group", "aria-label": "Your combos", className: "dribble-combo-list" },
                        combos.map(id => {
                            const item = combo(id);
                            const itemButtons = buttonsFor(id);
                            const stepCount = item?.steps?.length ?? 0;
                            const timingSummary = item?.steps
                                ? `${stepCount} ${stepCount === 1 ? 'step' : 'steps'} · ~${estimateComboMs(item.steps, values['flick-ms'])} ms`
                                : 'Custom Lua';
                            const subtitle = itemButtons.length ? `${timingSummary} · ${itemButtons.join(', ')}` : timingSummary;
                            return React.createElement(ListRow, { key: id, selected: id === activeId, className: "dribble-combo-item", onClick: () => setOpenId(id) },
                                React.createElement("span", { className: "dribble-combo-meta" },
                                    React.createElement("strong", null, labelOf(id)),
                                    React.createElement("small", null, subtitle)));
                        }),
                        React.createElement("p", { className: "dribble-combo-count" },
                            combos.length,
                            " of ",
                            comboIds.length,
                            " combos used")),
                    edit && (React.createElement("div", { className: "dribble-editor-panel" },
                        React.createElement("div", { className: "dribble-editor-head" },
                            React.createElement(Field, { label: "Combo name" },
                                React.createElement(Input, { value: edit.name, maxLength: 40, disabled: locked, onChange: event => change(activeId, { ...edit, name: event.target.value }) })),
                            React.createElement("div", { className: "dribble-editor-actions" },
                                React.createElement(Button, { disabled: locked || !steps || combos.length >= comboIds.length, onClick: () => duplicateCombo(activeId) },
                                    React.createElement(Icon, { name: "copy", size: 16 }),
                                    "Duplicate"),
                                React.createElement(Button, { variant: "danger", disabled: locked, onClick: () => remove(activeId) },
                                    React.createElement(Icon, { name: "trash", size: 16 }),
                                    "Delete combo"))),
                        React.createElement("div", { className: "row" }, assignedToActive.length > 0
                            ? assignedToActive.map(name => React.createElement(Badge, { key: name, tone: "success" }, `Assigned to ${name}`))
                            : React.createElement(Badge, { tone: "neutral" }, "Not assigned to a button yet")),
                        !steps ? (React.createElement(Notice, null, "Its Lua was changed in Controller, so edit it there under Scripts. You can still assign it to a button below.")) : React.createElement(React.Fragment, null,
                            steps.length > 0 && (React.createElement("div", { className: "dribble-timeline", "aria-label": "Combo sequence preview" },
                                React.createElement("div", { className: "dribble-timeline-track" }, steps.map((step, index) => (React.createElement(React.Fragment, { key: index },
                                    React.createElement("span", { className: "dribble-timeline-item" },
                                        index + 1,
                                        ". ",
                                        moveLabel(step.move)),
                                    index < steps.length - 1 && React.createElement("span", { className: "dribble-timeline-wait", "aria-hidden": "true" },
                                        "\u2192 ",
                                        step.wait,
                                        " ms \u2192"))))),
                                React.createElement("span", { className: "dribble-timeline-meta" }, `${steps.length} / ${maximumSteps} steps · ~${estimateComboMs(steps, values['flick-ms'])} ms`))),
                            React.createElement("div", { className: "dribble-add-panel" },
                                React.createElement("p", { className: "dribble-add-label" }, "Add a move"),
                                React.createElement("div", { role: "group", "aria-label": "Add a move to combo", className: "dribble-quick-add" }, comboMoves.map(move => (React.createElement(Button, { key: move.id, variant: "secondary", "aria-label": `Add ${move.label} to combo`, title: move.hint, disabled: locked || steps.length >= maximumSteps, onClick: () => appendStep(move.file) },
                                    React.createElement(Icon, { name: "plus", size: 15 }),
                                    move.label)))),
                                React.createElement("p", { className: "field-hint" }, steps.length >= maximumSteps
                                    ? 'Maximum 12 steps reached.'
                                    : 'Click or press Enter on any move to append it. Escape, Breakdown, and Size up are standalone moves and can be assigned directly below.')),
                            steps.length === 0 ? (React.createElement("p", { className: "subtle" }, "No steps yet. Choose any move above to add step 1.")) : (React.createElement("ol", { "aria-label": "Combo steps", className: "dribble-step-list" }, steps.map((step, index) => (React.createElement("li", { key: index, className: "dribble-step-row" },
                                React.createElement("span", { className: "dribble-step-num", "aria-hidden": "true" }, index + 1),
                                React.createElement(Field, { label: `Step ${index + 1} move`, className: "dribble-step-move" },
                                    React.createElement(Select, { "aria-label": `Step ${index + 1} move`, value: step.move, disabled: locked, onValueChange: next => replaceStepMove(index, next) }, comboMoves.map(move => React.createElement(SelectOption, { key: move.file, value: move.file }, move.label)))),
                                index < steps.length - 1 ? (React.createElement(WaitField, { label: `Wait after step ${index + 1} (ms)`, value: step.wait, disabled: locked, onChange: wait => updateStepWait(index, wait) })) : (React.createElement("span", { className: "dribble-step-end subtle" }, "Last step")),
                                React.createElement("div", { className: "dribble-step-actions" },
                                    React.createElement(Button, { variant: "secondary", disabled: locked || index === 0, "aria-label": `Move step ${index + 1} up`, onClick: () => shift(index, index - 1) }, "Up"),
                                    React.createElement(Button, { variant: "secondary", disabled: locked || index === steps.length - 1, "aria-label": `Move step ${index + 1} down`, onClick: () => shift(index, index + 1) }, "Down"),
                                    React.createElement(Button, { variant: "secondary", disabled: locked || steps.length >= maximumSteps, "aria-label": `Duplicate step ${index + 1}`, onClick: () => duplicateStep(index) },
                                        React.createElement(Icon, { name: "copy", size: 15 }),
                                        "Duplicate"),
                                    React.createElement(Button, { variant: "ghost", className: "icon-button", disabled: locked, "aria-label": `Remove step ${index + 1}`, title: "Remove step", onClick: () => removeStep(index) },
                                        React.createElement(Icon, { name: "x", size: 16 }))))))))))))),
                note && React.createElement(StatusText, { live: true }, note))),
        React.createElement(Card, { title: "Button assignments", description: `Choose which move or combo plays when you press a button in controller profile “${profile.name}”.`, actions: React.createElement(Badge, { tone: scriptsOn ? 'success' : 'neutral' }, scriptsOn ? 'Scripts running' : 'Scripts off') },
            React.createElement("div", { className: "stack" },
                !scriptsOn && (React.createElement("div", { className: "row" },
                    React.createElement(StatusText, null, status?.connected ? 'Moves play only while the controller is started and scripts run.' : 'Connect your controller to play the moves.'),
                    React.createElement(Button, { disabled: locked || !status?.connected, onClick: () => { setError(''); command('scriptsSet', { enabled: true }).catch(e => setError(text(e))); } },
                        React.createElement(Icon, { name: "power", size: 16 }),
                        "Start controller and run scripts"))),
                visibleGroups.map(group => {
                    const assignedCount = group.items.filter(control => on(control) || other(control)).length;
                    if (group.title === 'Paddles') {
                        return React.createElement("div", { key: group.title },
                            React.createElement("p", { className: "dribble-binding-group-title" }, group.title),
                            React.createElement("div", { className: "dribble-binding-list" }, group.items.map(renderBindingRow)));
                    }
                    return React.createElement(Disclosure, { key: group.title, title: group.title, meta: assignedCount > 0 ? `${assignedCount} assigned` : 'Normal input', defaultOpen: assignedCount > 0 || !hasPaddles },
                        React.createElement("div", { className: "dribble-binding-list" }, group.items.map(renderBindingRow)));
                }),
                shot && on(shot) && (React.createElement(Notice, { tone: "warning" },
                    controlLabel(shot),
                    " is also your Auto-assistance shot button, so one press would do both. Put ",
                    labelOf(on(shot)),
                    " on another button.")),
                React.createElement(Disclosure, { title: "Single move reference", meta: `${shown.length} moves` },
                    React.createElement("div", { className: "dribble-ref-grid" }, shown.map((move) => (React.createElement("div", { key: move.id, className: "dribble-ref-item" },
                        React.createElement("div", { className: "dribble-ref-head" },
                            React.createElement("strong", null, move.label),
                            React.createElement(Badge, { tone: move.combo ? 'mint' : 'neutral' }, move.combo ? 'Combo-ready' : 'Standalone')),
                        React.createElement("p", null, move.hint)))))))),
        React.createElement(Card, { title: "Move settings", description: "Every move and combo in this profile shares these settings." },
            React.createElement("div", { className: "stack" },
                !inUse && React.createElement(StatusText, null, "Put a move or combo on a button first."),
                React.createElement("div", { className: "form-grid" }, shownSettings.map(item => React.createElement(Field, { key: item.id, label: item.label, valueText: item.choices ? undefined : String(values[item.id]) }, item.choices
                    ? React.createElement(Select, { value: values[item.id], disabled: locked || !inUse, onValueChange: value => { setMessage(''); setChanges({ ...changes, [item.id]: Number(value) }); } }, item.choices.map(choice => React.createElement(SelectOption, { key: choice.value, value: choice.value }, choice.label)))
                    : React.createElement(Slider, { min: item.minimum, max: item.maximum, step: item.step, value: values[item.id], disabled: locked || !inUse, onChange: event => { setMessage(''); setChanges({ ...changes, [item.id]: Number(event.target.value) }); } })))),
                empty && React.createElement(StatusText, { tone: "warning" },
                    "Add a move to \u201C",
                    labelOf(empty),
                    "\u201D, or delete it."),
                dirty && vision?.output?.armed && React.createElement(StatusText, { tone: "warning" }, "Saving turns Auto-assistance off. Turn it back on in Shot meter."),
                React.createElement(DirtyFormFooter, { dirty: dirty, busy: busy, disabled: locked || !!empty, saveLabel: "Save moves", error: error, message: message, extraActions: loading && !!error && React.createElement(Button, { onClick: () => { setError(''); setAttempt(attempt + 1); } }, "Try again"), onDiscard: () => { setAssign({}); setDrafts({}); setChanges({}); say(''); }, onSave: () => void save() }))));
}
