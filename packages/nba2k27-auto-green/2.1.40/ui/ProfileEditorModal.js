import { React, useState, Button, DiscardDialog, Disclosure, Field, Icon, Input, Modal, Notice, Select, SelectOption, Slider, Toggle, useUnsavedChanges, } from './host.js';
import { NumberField } from './VisionShared.js';
import { suggestedCopyName } from './ShotProfile.js';
export function ProfileEditorModal({ profile, isSaved, fingerprint, run, busy, error, close }) {
    const defaultCopyName = suggestedCopyName(profile.name);
    const [p, setP] = useState(profile);
    const [operation, setOperation] = useState('edit');
    const [copyName, setCopyName] = useState(defaultCopyName);
    const [feet, setFeet] = useState(String(Math.floor(profile.heightInches / 12)));
    const [inches, setInches] = useState(String(profile.heightInches % 12));
    const [pending, setPending] = useState(null);
    const changed = JSON.stringify(p) !== JSON.stringify(profile)
        || feet !== String(Math.floor(profile.heightInches / 12))
        || inches !== String(profile.heightInches % 12)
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
        setP(profile);
        setFeet(String(Math.floor(profile.heightInches / 12)));
        setInches(String(profile.heightInches % 12));
        setCopyName(defaultCopyName);
    };
    const edit = (key, value) => setP((old) => ({ ...old, [key]: value }));
    return React.createElement(React.Fragment, null,
        React.createElement(Modal, { open: true, title: operation === 'delete' ? 'Delete this shot profile?' : operation === 'copy' ? 'Duplicate shot profile' : isSaved ? 'Edit shot profile' : 'Create a shot profile', onClose: () => leave(close), wide: operation === 'edit', description: operation === 'delete' ? 'The saved shot profile will be removed. Recorded clips remain on disk.' : 'Match the player and custom jump shot you use in NBA 2K27.', footer: React.createElement(React.Fragment, null,
                React.createElement(Button, { disabled: busy, onClick: () => leave(close) }, operation === 'delete' ? 'Keep profile' : 'Cancel'),
                React.createElement(Button, { variant: operation === 'delete' ? 'danger' : 'primary', disabled: busy, onClick: () => {
                        if (operation === 'delete')
                            void run('profileDelete', { id: p.id }, close);
                        else if (operation === 'copy')
                            void run('profileDuplicate', { id: p.id, name: copyName }, close);
                        else
                            void run('profileSave', { profile: { ...p, heightInches: feet === '' || inches === '' ? null : +feet * 12 + +inches }, expectedFingerprint: fingerprint }, close);
                    } }, operation === 'delete' ? 'Delete profile' : operation === 'copy' ? 'Create copy' : 'Save shot profile')) },
            React.createElement("div", { className: "stack" },
                error && React.createElement(Notice, { tone: "danger" }, error),
                operation === 'delete' ? (React.createElement("p", null,
                    "Delete ",
                    React.createElement("strong", null, profile.name),
                    " from AccessRelay Studio?")) : operation === 'copy' ? (React.createElement(Field, { label: "Copy name" },
                    React.createElement(Input, { maxLength: 80, value: copyName, onChange: e => setCopyName(e.target.value) }))) : (React.createElement(React.Fragment, null,
                    React.createElement(Field, { label: "Shot profile name" },
                        React.createElement(Input, { value: p.name, maxLength: 80, autoFocus: true, placeholder: "For example, Stretch Big", onChange: e => edit('name', e.target.value) })),
                    React.createElement("div", { className: "form-grid" },
                        React.createElement(Field, { label: "Camera" },
                            React.createElement(Select, { value: p.cameraView, onValueChange: v => edit('cameraView', v) }, ['2K', '2K Low', '2K Legacy'].map(camera => React.createElement(SelectOption, { key: camera, value: camera }, camera))))),
                    React.createElement(Toggle, { label: "Visibility for Shots (shot meter on)", description: "Live meter assistance requires the shot meter enabled in NBA 2K27. Meter-off evaluation has a separate capture purpose.", checked: p.usesShotMeter, onChange: value => { edit('usesShotMeter', value); if (!value)
                            edit('meterReleaseType', ''); } }),
                    React.createElement(Disclosure, { title: "Jump shot & training details (optional)" },
                        React.createElement("div", { className: "stack" },
                            React.createElement(Field, { label: "Gamertag", hint: "Only needed for automatic pose/capture setup. Match the displayed text and capitalization." },
                                React.createElement(Input, { value: p.gamertag ?? '', maxLength: 32, onChange: e => edit('gamertag', e.target.value) })),
                            React.createElement("div", { className: "form-grid" },
                                React.createElement("div", { className: "vision-height-fields" },
                                    React.createElement(Field, { label: "Height feet" },
                                        React.createElement(Input, { type: "number", min: 3, max: 9, step: 1, value: feet, onChange: e => setFeet(e.target.value) })),
                                    React.createElement(Field, { label: "Height inches" },
                                        React.createElement(Input, { type: "number", min: 0, max: 11, step: 1, value: inches, onChange: e => setInches(e.target.value) }))),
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
