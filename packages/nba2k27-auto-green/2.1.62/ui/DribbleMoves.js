import { React, useEffect, useRef, useState, Button, Card, DirtyFormFooter, Field, Icon, Input, Notice, Select, SelectOption, SelectableCard, Slider, StatusText, useUnsavedChanges, } from './host.js';
import { comboSource, moves, settings } from './dribbleScripts.js';
import { useMoveDrag } from './useMoveDrag.js';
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
    { title: 'Paddles', controls: ['smallLeft', 'smallRight', 'largeLeft', 'largeRight'] },
    { title: 'Buttons & bumpers', controls: ['a', 'b', 'x', 'y', 'leftBumper', 'rightBumper', 'leftTrigger', 'rightTrigger'] },
    { title: 'Sticks & navigation', controls: ['leftStick', 'rightStick', 'dPadUp', 'dPadDown', 'dPadLeft', 'dPadRight', 'menu', 'view'] },
];
const moveLabel = (file) => moves.find(move => move.file === file)?.label ?? file;
const text = (e) => e instanceof Error ? e.message : String(e);
/** Keeps what is being typed, and passes on only waits that a combo can use. */
function WaitField({ label, value, disabled, onChange }) {
    const [typed, setTyped] = useState(null);
    return React.createElement(Field, { label: label },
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
    const [picked, setPicked] = useState(null);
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
    // The first version had one combo with four fixed places. It stays only where it is already in use.
    const shown = moves.filter(move => move.file !== 'combo' || saved(move.id));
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
    const edit = combo(openId);
    const steps = edit?.steps;
    // Shows the opened combo with the moves right below it.
    const builder = useRef(null);
    useEffect(() => { if (openId)
        builder.current?.scrollIntoView({ block: 'start' }); }, [openId]);
    const assistance = visionSettings?.pluginAssistance;
    const shot = !assistance?.enabled ? '' : (assistance.inputMode ?? 'rhythm') !== 'rhythm' ? visionSettings.shootButton ?? 'x' : assistance.trigger ?? 'largeRight';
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
    const setSteps = (next) => { if (edit)
        change(openId, { ...edit, steps: next }); };
    function put(item, control) {
        setPicked(null);
        if (other(control)) {
            say(`${controlLabel(control)} already runs ${other(control)}. Free it in Controller first.`);
            return;
        }
        if (item.from === control) {
            say('');
            return;
        }
        setAssign(old => ({ ...old, [control]: item.id, ...(item.from ? { [item.from]: on(control) } : {}) }));
        say(`${labelOf(item.id)} is on ${controlLabel(control)}. Save moves to keep it.`);
    }
    function insert(id, at = steps?.length ?? 0) {
        const move = moves.find(item => item.id === id);
        if (!steps)
            return;
        if (!move?.combo)
            say(`${labelOf(id)} can’t be part of a combo.`);
        else if (steps.length >= maximumSteps)
            say(`A combo has up to ${maximumSteps} moves.`);
        else {
            setSteps([...steps.slice(0, at), { move: move.file, wait: normalWait }, ...steps.slice(at)]);
            say('');
        }
    }
    function shift(from, to) {
        if (!steps)
            return;
        const next = [...steps], [step] = next.splice(from, 1);
        next.splice(to, 0, step);
        setSteps(next);
    }
    const { grab, over, dragging, ghost } = useMoveDrag((item, target) => {
        if (locked)
            return;
        const [kind, value] = target.split(':');
        if (kind === 'button') {
            if ('id' in item)
                put(item, value);
            return;
        }
        const at = kind === 'step' ? Number(value) : steps?.length ?? 0;
        if ('id' in item)
            insert(item.id, at);
        else
            shift(item.step, at > item.step ? at - 1 : at);
    });
    function chooseButton(control) {
        if (picked)
            put(picked, control);
        else if (on(control)) {
            setPicked({ id: on(control), from: control });
            say(`${labelOf(on(control))} is picked up. Now choose another button for it.`);
        }
        else
            say('Choose a move first.');
    }
    function create() {
        const id = comboIds.find(item => !combo(item) && !(item in drafts));
        if (!id)
            return;
        const names = combos.map(labelOf);
        let number = 1;
        while (names.includes('Combo ' + number))
            number++;
        change(id, { name: 'Combo ' + number, steps: [] });
        setOpenId(id);
        setPicked(null);
        say('');
    }
    function remove(id) {
        change(id, null);
        setPicked(null);
        setOpenId('');
        setAssign(old => ({ ...old, ...Object.fromEntries(controls.filter(control => on(control.id) === id).map(control => [control.id, ''])) }));
    }
    async function save() {
        setBusy(true);
        setError('');
        setMessage('');
        setNote('');
        setPicked(null);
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
    const card = (id, label, hint) => React.createElement(SelectableCard, { key: id, className: "binding-item dribble-card", disabled: locked, selected: picked?.id === id && !picked.from, "aria-pressed": picked?.id === id && !picked.from, "aria-label": label + ' ' + hint, onPointerDown: grab({ id }, label), onClick: () => {
            if (combo(id))
                setOpenId(id);
            if (picked?.id === id && !picked.from) {
                setPicked(null);
                say('');
            }
            else {
                setPicked({ id });
                say(label + ' is picked up. Now choose a button for it.');
            }
        } },
        React.createElement("span", { className: "binding-copy" },
            React.createElement("strong", null, label),
            React.createElement("small", null, hint)));
    const scriptsOn = !!status?.outputActive && !!status?.scriptsEnabled;
    return React.createElement("div", { className: 'page-stack dribble-page' + (dragging ? ' dragging' : '') },
        React.createElement(Notice, { tone: "warning", announce: false }, "2K bans accounts for scripts that change your input, and names no exception for any mode. These moves are made for offline play. Their timings have not been tried in the game yet, so adjust them in Practice."),
        edit && React.createElement("div", { ref: builder },
            React.createElement(Card, { title: "Combo builder", description: "Drag moves from below into the order you want. Drag a step to change its place.", actions: React.createElement(Button, { onClick: () => setOpenId('') }, "Close builder") },
                React.createElement("div", { className: "stack" },
                    React.createElement("div", { className: "meter-profile-row" },
                        React.createElement(Field, { label: "Combo name" },
                            React.createElement(Input, { value: edit.name, maxLength: 40, disabled: locked, onChange: event => change(openId, { ...edit, name: event.target.value }) })),
                        React.createElement(Button, { variant: "danger", disabled: locked, onClick: () => remove(openId) },
                            React.createElement(Icon, { name: "trash", size: 16 }),
                            "Delete combo")),
                    !steps ? React.createElement(Notice, null, "Its Lua was changed in Controller, so edit it there under Scripts. You can still put it on a button.") : React.createElement(React.Fragment, null,
                        React.createElement("div", { role: "group", "aria-label": "Combo steps", "data-drop": "combo", className: 'dribble-track' + (over === 'combo' ? ' over' : '') },
                            steps.length === 0 && React.createElement("p", { className: "subtle" }, "Drop the first move here."),
                            steps.map((step, index) => React.createElement("div", { key: index, "data-drop": 'step:' + index, className: 'dribble-step' + (over === 'step:' + index ? ' over' : '') },
                                React.createElement(SelectableCard, { className: "binding-item dribble-card", disabled: locked, "aria-label": `Step ${index + 1}: ${moveLabel(step.move)}`, onPointerDown: grab({ step: index }, moveLabel(step.move)) },
                                    React.createElement("span", { className: "binding-copy" },
                                        React.createElement("strong", null,
                                            index + 1,
                                            ". ",
                                            moveLabel(step.move)))),
                                React.createElement("div", { className: "row" },
                                    React.createElement(Button, { variant: "ghost", className: "icon-button", disabled: locked || index === 0, "aria-label": `Move step ${index + 1} earlier`, title: "Earlier", onClick: () => shift(index, index - 1) },
                                        React.createElement(Icon, { name: "arrowLeft", size: 16 })),
                                    React.createElement(Button, { variant: "ghost", className: "icon-button", disabled: locked || index === steps.length - 1, "aria-label": `Move step ${index + 1} later`, title: "Later", onClick: () => shift(index, index + 1) },
                                        React.createElement(Icon, { name: "arrowRight", size: 16 })),
                                    React.createElement(Button, { variant: "ghost", className: "icon-button", disabled: locked, "aria-label": `Remove step ${index + 1}`, title: "Remove", onClick: () => setSteps(steps.filter((_, at) => at !== index)) },
                                        React.createElement(Icon, { name: "x", size: 16 }))),
                                index < steps.length - 1 && React.createElement(WaitField, { label: `Wait after step ${index + 1} (ms)`, value: step.wait, disabled: locked, onChange: wait => setSteps(steps.map((item, at) => at === index ? { ...item, wait } : item)) })))),
                        picked && moves.some(move => move.id === picked.id && move.combo) && React.createElement("div", null,
                            React.createElement(Button, { disabled: locked, onClick: () => { insert(picked.id); setPicked(null); } },
                                React.createElement(Icon, { name: "plus", size: 16 }),
                                "Add ",
                                labelOf(picked.id))))))),
        React.createElement(Card, { title: "Put moves on buttons", description: `Drag a move onto a button. Or click the move, then click the button. This changes controller profile “${profile.name}”.`, actions: React.createElement(Button, { disabled: locked || combos.length >= comboIds.length, onClick: create },
                React.createElement(Icon, { name: "plus", size: 16 }),
                "New combo") },
            React.createElement("div", { className: "stack" },
                React.createElement("div", { className: "dribble-board" },
                    React.createElement("div", { role: "group", "aria-label": "Moves and combos", className: "binding-groups" },
                        React.createElement("div", null,
                            React.createElement("p", { className: "binding-group-label" }, "Moves"),
                            React.createElement("div", { className: "binding-grid" }, shown.map((move) => card(move.id, move.label, move.hint)))),
                        React.createElement("div", null,
                            React.createElement("p", { className: "binding-group-label" }, "Your combos"),
                            combos.length === 0 && React.createElement("p", { className: "subtle" }, "Choose New combo to play several moves with one button."),
                            React.createElement("div", { className: "binding-grid" }, combos.map(id => card(id, labelOf(id), combo(id)?.steps ? combo(id).steps.length + ' moves' : 'Custom Lua'))))),
                    React.createElement("div", { role: "group", "aria-label": "Controller buttons", className: "binding-groups" }, groups.map(group => ({ ...group, items: group.controls.filter(id => controls.some(control => control.id === id)) })).filter(group => group.items.length).map(group => React.createElement("div", { key: group.title },
                        React.createElement("p", { className: "binding-group-label" }, group.title),
                        React.createElement("div", { className: "binding-grid" }, group.items.map(control => {
                            const id = on(control), label = controlLabel(control), content = other(control) || (id ? labelOf(id) : 'Normal input');
                            return React.createElement("div", { key: control, "data-drop": 'button:' + control, className: 'dribble-button' + (over === 'button:' + control ? ' over' : '') },
                                React.createElement(SelectableCard, { className: "binding-item dribble-card", disabled: locked || !!other(control), selected: !!id || picked?.from === control, "aria-pressed": picked?.from === control, "aria-label": label + ': ' + content, onPointerDown: id ? grab({ id, from: control }, labelOf(id)) : undefined, onClick: () => chooseButton(control) },
                                    React.createElement("span", { className: "binding-copy" },
                                        React.createElement("strong", null, label),
                                        React.createElement("small", null, content))),
                                id && React.createElement(Button, { variant: "ghost", className: "icon-button", disabled: locked, "aria-label": `Remove ${labelOf(id)} from ${label}`, title: "Remove", onClick: () => { setAssign({ ...assign, [control]: '' }); setPicked(null); say(''); } },
                                    React.createElement(Icon, { name: "x", size: 16 })));
                        })))))),
                note && React.createElement(StatusText, { live: true }, note),
                shot && on(shot) && React.createElement(Notice, { tone: "warning" },
                    controlLabel(shot),
                    " is also your Auto-assistance shot button, so one press would do both. Put ",
                    labelOf(on(shot)),
                    " on another button."),
                scriptsOn ? React.createElement(StatusText, null, "Scripts are on. Press a button to play its move.") : React.createElement("div", { className: "row" },
                    React.createElement(StatusText, null, status?.connected ? 'Moves play only while the controller is started and scripts run.' : 'Connect your controller to play the moves.'),
                    React.createElement(Button, { disabled: locked || !status?.connected, onClick: () => { setError(''); command('scriptsSet', { enabled: true }).catch(e => setError(text(e))); } },
                        React.createElement(Icon, { name: "power", size: 16 }),
                        "Start controller and run scripts")))),
        React.createElement(Card, { title: "Move settings", description: "Every move and combo in this profile shares these settings." },
            React.createElement("div", { className: "stack" },
                !inUse && React.createElement(StatusText, null, "Put a move on a button first."),
                React.createElement("div", { className: "form-grid" }, shownSettings.map(item => React.createElement(Field, { key: item.id, label: item.label, valueText: item.choices ? undefined : String(values[item.id]) }, item.choices
                    ? React.createElement(Select, { value: values[item.id], disabled: locked || !inUse, onValueChange: value => { setMessage(''); setChanges({ ...changes, [item.id]: Number(value) }); } }, item.choices.map(choice => React.createElement(SelectOption, { key: choice.value, value: choice.value }, choice.label)))
                    : React.createElement(Slider, { min: item.minimum, max: item.maximum, step: item.step, value: values[item.id], disabled: locked || !inUse, onChange: event => { setMessage(''); setChanges({ ...changes, [item.id]: Number(event.target.value) }); } })))),
                empty && React.createElement(StatusText, { tone: "warning" },
                    "Add a move to \u201C",
                    labelOf(empty),
                    "\u201D, or delete it."),
                dirty && vision?.output?.armed && React.createElement(StatusText, { tone: "warning" }, "Saving turns Auto-assistance off. Turn it back on in Shot meter."),
                React.createElement(DirtyFormFooter, { dirty: dirty, busy: busy, disabled: locked || !!empty, saveLabel: "Save moves", error: error, message: message, extraActions: loading && !!error && React.createElement(Button, { onClick: () => { setError(''); setAttempt(attempt + 1); } }, "Try again"), onDiscard: () => { setAssign({}); setDrafts({}); setChanges({}); setPicked(null); say(''); }, onSave: () => void save() }))),
        ghost);
}
