import { React, useState, Button, DiscardDialog, Disclosure, Field, Icon, Input, Modal, Notice, Select, SelectOption, Slider, Toggle, useUnsavedChanges, } from './host.js';
import { NumberField } from './VisionShared.js';
import { MAX_HEIGHT_INCHES, MAX_WINGSPAN_OFFSET_INCHES, MIN_HEIGHT_INCHES, formatFeetInches, initialConfig, initialTiming, isDirectionalTrigger, meterArguments, parseFeetInches, shootButtons, splitFeetInches, suggestedCopyName, triggerLabels, } from './ShotProfile.js';
export function ProfileEditorModal({ profile, isSaved, fingerprint, settings, supportsProfileControls = false, saveControlsOnCreate = false, locked = false, run, busy, error, close }) {
    const fallbackHeight = typeof profile.heightInches === 'number' && Number.isFinite(profile.heightInches)
        ? profile.heightInches
        : 78;
    const defaultCopyName = suggestedCopyName(profile.name);
    const initialHeight = splitFeetInches(fallbackHeight);
    const initialWingspanValue = typeof profile.wingspanInches === 'number' && Number.isFinite(profile.wingspanInches)
        ? profile.wingspanInches
        : fallbackHeight;
    const initialWingspan = splitFeetInches(initialWingspanValue);
    // A new player starts with the defaults, never the selected player's calibration.
    const source = isSaved ? settings : undefined;
    const baseConfig = initialConfig(source);
    const baseTiming = initialTiming(source);
    const initialControls = {
        inputMode: baseConfig.inputMode ?? 'rhythm',
        trigger: baseConfig.trigger ?? 'largeRight',
        activation: baseConfig.activation ?? 'hold',
        shootButton: baseTiming.shootButton ?? 'x',
    };
    const [p, setP] = useState({ ...profile, isOnline: !!profile.isOnline });
    const [operation, setOperation] = useState('edit');
    const [copyName, setCopyName] = useState(defaultCopyName);
    const [feet, setFeet] = useState(initialHeight.feet);
    const [inches, setInches] = useState(initialHeight.inches);
    const [wingspanFeet, setWingspanFeet] = useState(initialWingspan.feet);
    const [wingspanInches, setWingspanInches] = useState(initialWingspan.inches);
    const [controls, setControls] = useState(initialControls);
    const [pending, setPending] = useState(null);
    const [savedDraft, setSavedDraft] = useState('');
    const controlsChanged = JSON.stringify(controls) !== JSON.stringify(initialControls);
    const profileChanged = !isSaved
        || JSON.stringify(p) !== JSON.stringify({ ...profile, isOnline: !!profile.isOnline })
        || feet !== initialHeight.feet
        || inches !== initialHeight.inches
        || wingspanFeet !== initialWingspan.feet
        || wingspanInches !== initialWingspan.inches;
    const shouldSaveControls = controlsChanged || (!isSaved && saveControlsOnCreate)
        || (!p.usesShotMeter && !!source?.pluginAssistance?.enabled) || !!savedDraft;
    const changed = profileChanged
        || controlsChanged
        || (operation === 'copy' && copyName !== defaultCopyName);
    useUnsavedChanges(changed);
    const leave = (action) => {
        if (busy)
            return;
        if (changed)
            setPending(() => action);
        else
            action();
    };
    const reset = () => {
        setP({ ...profile, isOnline: !!profile.isOnline });
        setFeet(initialHeight.feet);
        setInches(initialHeight.inches);
        setWingspanFeet(initialWingspan.feet);
        setWingspanInches(initialWingspan.inches);
        setControls(initialControls);
        setCopyName(defaultCopyName);
    };
    const edit = (key, value) => setP((old) => ({ ...old, [key]: value }));
    const editControl = (key, value) => setControls(old => ({ ...old, [key]: value }));
    const parsedHeight = parseFeetInches(feet, inches);
    const validHeight = Number.isFinite(parsedHeight) && parsedHeight >= MIN_HEIGHT_INCHES && parsedHeight <= MAX_HEIGHT_INCHES;
    const activeHeight = validHeight ? parsedHeight : fallbackHeight;
    const minWingspan = activeHeight;
    const maxWingspan = activeHeight + MAX_WINGSPAN_OFFSET_INCHES;
    function syncWingspanToHeight(nextFeet, nextInches) {
        const h = parseFeetInches(nextFeet, nextInches);
        if (!Number.isFinite(h) || h < MIN_HEIGHT_INCHES || h > MAX_HEIGHT_INCHES)
            return;
        const w = parseFeetInches(wingspanFeet, wingspanInches);
        if (!Number.isFinite(w))
            return;
        const clamped = Math.min(h + MAX_WINGSPAN_OFFSET_INCHES, Math.max(h, w));
        if (clamped !== w) {
            const split = splitFeetInches(clamped);
            setWingspanFeet(split.feet);
            setWingspanInches(split.inches);
        }
    }
    const directional = isDirectionalTrigger(controls.inputMode, controls.trigger);
    function saveProfile() {
        if (locked || busy)
            return;
        const nextConfig = {
            ...baseConfig,
            enabled: !!p.usesShotMeter && (saveControlsOnCreate || !!source?.pluginAssistance?.enabled),
            inputMode: controls.inputMode,
            trigger: controls.trigger,
            activation: controls.activation,
        };
        const nextTiming = { ...baseTiming, shootButton: controls.shootButton };
        const binding = {
            ...meterArguments(nextConfig, nextTiming), initialize: nextConfig.enabled && !source?.pluginAssistance,
        };
        const configureControls = () => run('signalConfigure', {
            ...binding, restart: false, controlsOnly: true, profileId: p.id,
        }, close);
        const nextHeight = parseFeetInches(feet, inches);
        const nextWingspan = parseFeetInches(wingspanFeet, wingspanInches);
        const nextProfile = {
            ...p,
            isOnline: !!p.isOnline,
            heightInches: Number.isFinite(nextHeight) ? nextHeight : null,
            wingspanInches: Number.isFinite(nextWingspan) ? nextWingspan : null,
        };
        const draft = JSON.stringify(nextProfile);
        if (shouldSaveControls && (!profileChanged || savedDraft === draft)) {
            void configureControls();
            return;
        }
        const args = { profile: nextProfile, expectedFingerprint: fingerprint };
        if (!shouldSaveControls || supportsProfileControls) {
            void run('profileSave', shouldSaveControls ? { ...args, controls: binding } : args, close);
            return;
        }
        // Older Studio builds save these separately. Keep the dialog busy through
        // both commands and retry just the controls if the second command fails.
        void run('profileSave', args, async () => {
            setSavedDraft(draft);
            await configureControls();
        });
    }
    return React.createElement(React.Fragment, null,
        React.createElement(Modal, { open: true, title: operation === 'delete' ? 'Delete this shot profile?' : operation === 'copy' ? 'Duplicate shot profile' : isSaved ? 'Edit shot profile' : 'Create a shot profile', onClose: () => leave(close), wide: operation === 'edit', description: operation === 'delete' ? 'The saved shot profile will be removed. Recorded clips remain on disk.' : 'Match the player build, shooting controls, and jump shot you use in NBA 2K27.', footer: React.createElement(React.Fragment, null,
                React.createElement(Button, { disabled: busy, onClick: () => leave(close) }, operation === 'delete' ? 'Keep profile' : 'Cancel'),
                React.createElement(Button, { variant: operation === 'delete' ? 'danger' : 'primary', disabled: busy || locked, onClick: () => {
                        if (locked)
                            return;
                        if (operation === 'delete')
                            void run('profileDelete', { id: p.id }, close);
                        else if (operation === 'copy')
                            void run('profileDuplicate', { id: p.id, name: copyName }, close);
                        else
                            saveProfile();
                    } }, operation === 'delete' ? 'Delete profile' : operation === 'copy' ? 'Create copy' : 'Save shot profile')) },
            React.createElement("div", { className: "stack" },
                error && React.createElement(Notice, { tone: "danger" }, error),
                savedDraft && error && React.createElement(Notice, { tone: "warning" }, "The profile was saved. Save again to retry the shooting controls."),
                locked && React.createElement(Notice, { tone: "warning" }, "Stop detection and any active recording before saving shot profile or shooting control changes."),
                operation === 'delete' ? (React.createElement("p", null,
                    "Delete ",
                    React.createElement("strong", null, profile.name),
                    " from AccessRelay Studio?")) : operation === 'copy' ? (React.createElement(Field, { label: "Copy name" },
                    React.createElement(Input, { maxLength: 80, value: copyName, onChange: e => setCopyName(e.target.value) }))) : (React.createElement(React.Fragment, null,
                    React.createElement(Field, { label: "Shot profile name" },
                        React.createElement(Input, { value: p.name, maxLength: 80, autoFocus: true, placeholder: "For example, Stretch Big", onChange: e => edit('name', e.target.value) })),
                    React.createElement(Toggle, { label: "Online gameplay", description: "Turn on for online modes (Park, Theater, Rec, Pro-Am, CrewHQ). Turn off for offline MyCAREER and practice.", checked: !!p.isOnline, onChange: value => edit('isOnline', value) }),
                    React.createElement(Toggle, { label: "Visibility for Shots (shot meter on)", description: "Live meter assistance requires the shot meter enabled in NBA 2K27. Meter-off evaluation has a separate capture purpose.", checked: p.usesShotMeter, onChange: value => { edit('usesShotMeter', value); if (!value)
                            edit('meterReleaseType', ''); } }),
                    React.createElement("div", { className: "form-grid" },
                        React.createElement(Field, { label: "Shooting input" },
                            React.createElement(Select, { value: controls.inputMode, onValueChange: v => editControl('inputMode', v) },
                                React.createElement(SelectOption, { value: "rhythm" }, "Rhythm \u00B7 right stick"),
                                React.createElement(SelectOption, { value: "button" }, "Shoot button"))),
                        controls.inputMode === 'rhythm' ? (React.createElement(Field, { label: "Shot trigger" },
                            React.createElement(Select, { value: controls.trigger, onValueChange: v => editControl('trigger', v) }, Object.entries(triggerLabels).map(([value, label]) => React.createElement(SelectOption, { key: value, value: value }, label))))) : (React.createElement(Field, { label: "Shoot button" },
                            React.createElement(Select, { value: controls.shootButton, onValueChange: v => editControl('shootButton', v) }, shootButtons.map(([value, label]) => React.createElement(SelectOption, { key: value, value: value }, label))))),
                        React.createElement(Field, { label: "Shot activation" },
                            React.createElement(Select, { value: controls.activation, onValueChange: v => editControl('activation', v) },
                                React.createElement(SelectOption, { value: "tap" }, directional ? 'Push once' : 'Tap once'),
                                React.createElement(SelectOption, { value: "hold" }, "Hold through shot"))),
                        React.createElement(Field, { label: "Camera" },
                            React.createElement(Select, { value: p.cameraView, onValueChange: v => edit('cameraView', v) }, ['2K', '2K Low', '2K Legacy'].map(camera => React.createElement(SelectOption, { key: camera, value: camera }, camera))))),
                    React.createElement(Disclosure, { title: "Player & jump shot details (optional)" },
                        React.createElement("div", { className: "stack" },
                            React.createElement(Field, { label: "Gamertag", hint: "Only needed for automatic pose/capture setup. Match the displayed text and capitalization." },
                                React.createElement(Input, { value: p.gamertag ?? '', maxLength: 32, onChange: e => edit('gamertag', e.target.value) })),
                            React.createElement("div", { className: "form-grid" },
                                React.createElement("div", { className: "vision-height-group" },
                                    React.createElement("div", { className: "vision-height-fields" },
                                        React.createElement(Field, { label: "Height feet" },
                                            React.createElement(Input, { type: "number", min: 5, max: 7, step: 1, value: feet, onChange: e => { setFeet(e.target.value); syncWingspanToHeight(e.target.value, inches); } })),
                                        React.createElement(Field, { label: "Height inches" },
                                            React.createElement(Input, { type: "number", min: 0, max: 11, step: 1, value: inches, onChange: e => { setInches(e.target.value); syncWingspanToHeight(feet, e.target.value); } }))),
                                    React.createElement("p", { className: "field-hint" },
                                        "NBA 2K27 MyPLAYER range: ",
                                        formatFeetInches(MIN_HEIGHT_INCHES),
                                        "\u2013",
                                        formatFeetInches(MAX_HEIGHT_INCHES),
                                        ".")),
                                React.createElement("div", { className: "vision-height-group" },
                                    React.createElement("div", { className: "vision-height-fields" },
                                        React.createElement(Field, { label: "Wingspan feet" },
                                            React.createElement(Input, { type: "number", min: Math.floor(minWingspan / 12), max: Math.floor(maxWingspan / 12), step: 1, value: wingspanFeet, onChange: e => setWingspanFeet(e.target.value) })),
                                        React.createElement(Field, { label: "Wingspan inches" },
                                            React.createElement(Input, { type: "number", min: 0, max: 11, step: 1, value: wingspanInches, onChange: e => setWingspanInches(e.target.value) }))),
                                    React.createElement("p", { className: "field-hint" },
                                        "Range for ",
                                        formatFeetInches(activeHeight),
                                        ": ",
                                        formatFeetInches(minWingspan),
                                        "\u2013",
                                        formatFeetInches(maxWingspan),
                                        ".")),
                                React.createElement(NumberField, { label: "Three-point rating", min: 0, max: 100, value: p.threePointRating, onChange: v => edit('threePointRating', v) }),
                                React.createElement(Field, { label: "Release Speed" },
                                    React.createElement(Select, { value: p.shotSpeed, onValueChange: v => edit('shotSpeed', +v) }, [1, 2, 3, 4].map(speed => (React.createElement(SelectOption, { key: speed, value: speed },
                                        speed,
                                        " / 4",
                                        speed === 1 ? ' · slowest' : speed === 4 ? ' · fastest' : ''))))),
                                p.usesShotMeter && (React.createElement(Field, { label: "Shot Timing Visual Cue" },
                                    React.createElement(Input, { value: p.meterReleaseType, maxLength: 120, placeholder: "Optional (e.g., Push, Set Point, Release)", onChange: e => edit('meterReleaseType', e.target.value) }))),
                                [['base', 'Base'], ['upperRelease1', 'Upper Release 1'], ['upperRelease2', 'Upper Release 2']].map(([key, label]) => (React.createElement(Field, { label: label, key: key },
                                    React.createElement(Input, { value: p[key], maxLength: 120, onChange: e => edit(key, e.target.value) })))),
                                React.createElement(Field, { label: "Animation Blending", valueText: `${p.release1Percent}% / ${100 - p.release1Percent}%` },
                                    React.createElement("div", { className: "vision-blend" },
                                        React.createElement("span", null,
                                            p.release1Percent,
                                            "% release 1"),
                                        React.createElement("span", null,
                                            100 - p.release1Percent,
                                            "% release 2")),
                                    React.createElement(Slider, { "aria-label": "Upper release 1 allocation", min: 0, max: 100, value: p.release1Percent, onChange: e => edit('release1Percent', +e.target.value) }))))),
                    isSaved && (React.createElement("div", { className: "vision-profile-tools" },
                        React.createElement(Button, { variant: "ghost", disabled: busy, onClick: () => leave(() => setOperation('copy')) },
                            React.createElement(Icon, { name: "copy", size: 16 }),
                            "Duplicate saved profile"),
                        React.createElement(Button, { variant: "danger", disabled: busy, onClick: () => leave(() => setOperation('delete')) },
                            React.createElement(Icon, { name: "trash", size: 16 }),
                            "Delete saved profile"))))))),
        React.createElement(DiscardDialog, { open: pending !== null, onKeep: () => setPending(null), onDiscard: () => {
                const action = pending;
                setPending(null);
                reset();
                action?.();
            } }));
}
