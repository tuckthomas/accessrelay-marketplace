import { React, useEffect, useState, Button, Card, Disclosure, Field, Input, Notice, Select, SelectOption, StatusText, Toggle, hasUnsavedChanges } from './host.js';
import { GAME_MODES, initialConfig, initialTiming, meterArguments } from './ShotProfile.js';
import { download, ms, finite } from './Performance.js';
import { pickFiles } from './Review.js';
const historyKey = 'nba2k27-auto-green.versions.1';
const policyDefaults = { locked: false, limits: false, filter: false, rollback: false, stepMs: 4, sessionMs: 12, profileMs: 80 };
function versions() {
    const data = JSON.parse(localStorage.getItem(historyKey) ?? '[]');
    return Array.isArray(data) ? data : [];
}
const keys = ['name', 'heightInches', 'threePointRating', 'base', 'upperRelease1', 'upperRelease2', 'usesShotMeter', 'meterReleaseType', 'shotSpeed', 'release1Percent', 'cameraView', 'isOnline', 'wingspanInches', 'buildType', 'goatBuild', 'position', 'nickname', 'lastName'];
export function snapshot(state) {
    const profile = Object.fromEntries(['id', ...keys].map(k => [k, state.selectedProfile?.[k]]));
    const cfg = initialConfig(state.settings, state.assistance);
    const configuration = Object.fromEntries(Object.keys(cfg).filter(k => !['controlChanges', 'results', 'confirmed', 'timingPresets', 'shotGroupDeltas', 'gamertag', 'calibratedWidth', 'calibratedHeight'].includes(k)).map(k => [k, cfg[k]]));
    configuration.enabled = !!state.selectedProfile?.usesShotMeter && !!state.settings?.pluginAssistance?.enabled;
    const { streamTelemetry, ...controls } = meterArguments(configuration, initialTiming(state.settings));
    return JSON.parse(JSON.stringify({ time: Date.now(), source: 'Initial snapshot', profile, controls, notices: state.assistance?.gameSettings?.shotNotices }));
}
function fields(v, path = '', out = {}) {
    if (v && typeof v === 'object' && !Array.isArray(v))
        for (const [k, val] of Object.entries(v)) {
            if (!path && ['time', 'source'].includes(k))
                continue;
            fields(val, path ? path + '.' + k : k, out);
        }
    else
        out[path] = JSON.stringify(v) ?? '—';
    return out;
}
export function differences(a, b) {
    const before = fields(a), after = fields(b);
    return [...new Set([...Object.keys(before), ...Object.keys(after)])].filter(k => before[k] !== after[k]).map(k => [k, before[k] ?? '—', after[k] ?? '—']);
}
export function useVersions(state) {
    const [error, warn] = useState('');
    const [list, set] = useState([]);
    useEffect(() => {
        if (!state?.selectedProfile?.id || !state.settings || state.settingsProfileId && state.settingsProfileId !== state.selectedProfile.id)
            return;
        try {
            const next = snapshot(state), old = versions(), last = old.find(v => v.profile.id === next.profile.id);
            if (last) {
                const diff = differences(last, next);
                if (!diff.length) {
                    set(current => current[0]?.time === old[0]?.time ? current : old);
                    return;
                }
                const config = next.controls.configuration;
                next.source = diff.some(([k]) => k.endsWith('.gameMode')) && config.modeDetected ? 'Automatic mode detection' :
                    diff.every(([k]) => k.endsWith('tempoCorrectionMs')) ? 'Timing update' : 'Manual settings';
            }
            const seen = new Map();
            const all = [next, ...old].filter(v => {
                const n = (seen.get(v.profile.id) ?? 0) + 1;
                seen.set(v.profile.id, n);
                return n <= 30;
            });
            while (all.length > 1 && JSON.stringify(all).length > 1800000)
                all.pop();
            localStorage.setItem(historyKey, JSON.stringify(all));
            set(all);
            warn('');
        }
        catch {
            warn('Local version storage is unavailable. Export a copy before editing.');
        }
    }, [state?.selectedProfile, state?.settings, state?.assistance?.gameSettings, state?.settingsProfileId]);
    return { list, error };
}
export function validTransfer(v) {
    const controls = v?.controls;
    if (typeof v?.profile?.name !== 'string' || !controls?.configuration || !policyValid(controls.configuration.policy))
        return false;
    return Object.entries({ videoDelayMs: [0, 1000], inputDelayMs: [0, 1000], correctionMs: [-1000, 1000],
        tempoCorrectionMs: [-200, 200], minimumConfidence: [0, 1], maximumUncertaintyMs: [0, 1000] }).every(([key, [lo, hi]]) => finite(controls[key]) && controls[key] >= lo && controls[key] <= hi);
}
export function policyValid(policy) {
    const p = { ...policyDefaults, ...policy };
    return [p.stepMs, p.sessionMs, p.profileMs].every(finite) && p.stepMs >= .1 && p.stepMs <= 100 && p.stepMs <= p.sessionMs && p.sessionMs <= p.profileMs && p.profileMs <= 1000;
}
export function Guardrails({ config, edit, disabled }) {
    const p = { ...policyDefaults, ...config.policy };
    const update = (k, v) => { edit('policy', { ...p, [k]: v }); if (k === 'locked' && v)
        edit('autoOcrTiming', false); };
    return React.createElement(Disclosure, { title: "Auto-Tune safeguards" },
        React.createElement(Toggle, { label: "Lock profile timing", checked: p.locked, disabled: disabled, onChange: v => update('locked', v), description: "Turn off Auto-Tune and prevent automated changes until unlocked." }),
        React.createElement(Toggle, { label: "Clean shots only", checked: p.filter, disabled: disabled, onChange: v => update('filter', v), description: "Exclude contests, capture gaps, unstable delay, shortened strokes and unreliable feedback." }),
        React.createElement(Toggle, { label: "Automatic rollback", checked: p.rollback, disabled: disabled, onChange: v => update('rollback', v), description: "If greens fall from at least 8 of 10 to 4 or fewer of the next 10 clean standing shots, return to an earlier successful correction within your limits." }),
        React.createElement(Toggle, { label: "Limit automatic corrections", checked: p.limits, disabled: disabled, onChange: v => update('limits', v) }),
        p.limits && React.createElement("div", { className: "meter-game-grid" }, [['stepMs', 'Per shot'], ['sessionMs', 'From session start'], ['profileMs', 'Absolute correction']].map(([k, label]) => React.createElement(Field, { key: k, label: label + ' (ms)' },
            React.createElement(Input, { type: "number", min: .1, max: k === 'stepMs' ? 100 : 1000, step: .1, value: p[k] ?? '', disabled: disabled, onChange: e => update(k, e.target.value === '' ? null : +e.target.value) })))),
        !policyValid(p) && React.createElement(Notice, { tone: "danger" }, "Use positive limits in increasing order. Keep the shot limit at or below 100 ms and the profile limit at or below 1,000 ms."));
}
function Comparison({ before, after }) {
    const changes = differences(before, after);
    return changes.length ? React.createElement("div", { className: "ag-scroll" },
        React.createElement("table", null,
            React.createElement("thead", null,
                React.createElement("tr", null,
                    React.createElement("th", null, "Setting"),
                    React.createElement("th", null, "Before"),
                    React.createElement("th", null, "After"))),
            React.createElement("tbody", null, changes.map(([key, a, b]) => React.createElement("tr", { key: key },
                React.createElement("td", null, key.replace('controls.configuration.', '')),
                React.createElement("td", null, a.slice(0, 140)),
                React.createElement("td", null, b.slice(0, 140))))))) : React.createElement(StatusText, null, "No differences.");
}
export function ProfileManager({ state = {}, status, command, list, error, busy, setBusy }) {
    const [opened, expand] = useState(false);
    const [choice, choose] = useState(''), [message, note] = useState(''), [pending, preview] = useState(null);
    const [source, from] = useState(''), [target, to] = useState(''), [timing, copyTime] = useState(true), [tempo, copyTempo] = useState(true);
    const s = status ?? state.status ?? {}, profile = state.selectedProfile, active = s.session?.running || s.stopping || s.diagnosticRecording?.isRecording;
    const now = snapshot(state), cfg = initialConfig(state.settings, state.assistance), baselines = cfg.baselines ?? {};
    const prior = list.filter(v => v.profile.id === profile?.id);
    const saved = list.filter(v => v !== prior[0]);
    const unvisited = (state.profiles ?? []).filter((p) => p.id !== profile?.id && !list.some(v => v.profile.id === p.id));
    const comparisons = [...saved, ...unvisited.map((p, i) => ({ profile: p, time: -1 - i, source: 'Profile only', controls: now.controls }))];
    const other = comparisons.find((v) => String(v.time) === choice);
    const available = GAME_MODES.filter(m => baselines[m.id] || finite(state.assistance?.gameSettings?.modeTimingOffsets?.[m.id]));
    const origin = baselines[source] ?? { timingMs: state.assistance?.gameSettings?.modeTimingOffsets?.[source], tempoMs: 0 };
    const destination = baselines[target] ?? { timingMs: state.assistance?.gameSettings?.modeTimingOffsets?.[target] ?? 0, tempoMs: 0 };
    const copied = { ...destination, ...(timing ? { timingMs: origin.timingMs } : {}), ...(tempo ? { tempoMs: origin.tempoMs } : {}) };
    async function run(task) {
        if (hasUnsavedChanges()) {
            note('Save or discard the shot profile edits first.');
            return;
        }
        setBusy(true);
        note('');
        try {
            await task();
        }
        catch (e) {
            note(String(e));
        }
        finally {
            setBusy(false);
        }
    }
    async function apply(version, create) {
        if (!validTransfer(version))
            throw Error('Invalid timing or delay in this profile.');
        const data = version.controls;
        const configuration = { ...data.configuration, modeDetected: cfg.modeDetected, gamertag: cfg.gamertag, gameMode: cfg.gameMode, shotMeterSize: cfg.shotMeterSize, shotMeterGraphic: cfg.shotMeterGraphic, shotMeterPlacement: cfg.shotMeterPlacement };
        const id = create ? crypto.randomUUID() : profile.id;
        const draft = Object.fromEntries(keys.map(k => [k, version.profile[k]]));
        const controls = { ...meterArguments(configuration, {
                estimatedVideoDelayMs: data.videoDelayMs, estimatedInputDelayMs: data.inputDelayMs, correctionMs: data.correctionMs,
                tempoCorrectionMs: data.tempoCorrectionMs, minimumConfidence: data.minimumConfidence,
                maximumUncertaintyMs: data.maximumUncertaintyMs, shootButton: data.shootButton
            }), initialize: true };
        const result = await command('profileSave', { profile: { ...draft, id }, expectedFingerprint: create ? '' : state.selectedFingerprint, controls });
        if (result?.id !== id)
            throw Error('Profile selection changed. Reopen the profile to check the saved setup.');
        try {
            await command('signalConfigure', { ...controls, streamTelemetry: state.settings?.streamTelemetry, restart: false, profileId: id });
        }
        catch (e) {
            throw Error('Profile and controls saved. Timing settings could not be applied. ' + String(e));
        }
        preview(null);
        note(create ? 'Imported as a new shot profile.' : 'Saved profile version restored.');
    }
    return React.createElement(Disclosure, { title: "Manage profiles and versions", onToggle: expand }, opened && React.createElement(React.Fragment, null,
        React.createElement(StatusText, null, "Snapshots are saved locally when Auto-Green observes changes. Up to 30 per profile, subject to storage space. Shared game settings, footage and learned shot history stay separate."),
        error && React.createElement(Notice, { tone: "danger" }, error),
        active && React.createElement(StatusText, null, "Stop capture before restoring, importing or copying settings."),
        React.createElement("div", { className: "button-group" },
            React.createElement(Button, { disabled: !profile || busy, onClick: () => download('Auto-Green-profile.json', JSON.stringify({ format: 'auto-green/1', version: now }, null, 2)) }, "Export shot profile"),
            React.createElement(Button, { disabled: busy || !!active, onClick: async () => {
                    const [file] = await pickFiles('.json');
                    if (!file)
                        return;
                    try {
                        if (file.size > 2000000)
                            throw Error('Profile exceeds 2 MB.');
                        const data = JSON.parse(await file.text()), v = data?.version;
                        if (data?.format !== 'auto-green/1' || !validTransfer(v))
                            throw Error('Choose a valid Auto-Green profile export.');
                        preview(v);
                        note('');
                    }
                    catch (e) {
                        preview(null);
                        note(String(e));
                    }
                } }, "Import shot profile"),
            React.createElement(Button, { disabled: busy || !!active || !profile, onClick: () => void run(async () => { await command('profileDuplicate', { id: profile.id, name: profile.name + ' copy' }); note('Profile duplicated.'); }) }, "Duplicate current profile")),
        pending && React.createElement(Card, { title: "Import preview", description: pending.profile.name },
            React.createElement(Comparison, { before: now, after: pending }),
            React.createElement(Button, { disabled: busy || !!active, onClick: () => void run(() => apply(pending, true)) }, "Save as new profile"),
            React.createElement(Button, { onClick: () => preview(null) }, "Cancel import")),
        profile && React.createElement(React.Fragment, null,
            comparisons.length > 0 && React.createElement(Field, { label: "Compare with saved setup" },
                React.createElement(Select, { value: choice || '*', onValueChange: choose },
                    React.createElement(SelectOption, { value: "*" }, "Choose a profile or version"),
                    comparisons.map((v) => React.createElement(SelectOption, { key: v.time, value: String(v.time) },
                        v.profile.name,
                        " \u00B7 ",
                        v.time < 0 ? "Profile only" : new Date(v.time).toLocaleString())))),
            other && React.createElement(React.Fragment, null,
                React.createElement(Comparison, { before: now, after: other.time < 0 ? { ...now, profile: other.profile } : other }),
                other.profile.id === profile.id && React.createElement(Button, { disabled: busy || !!active, onClick: () => void run(() => apply(other, false)) }, "Restore this version")),
            React.createElement(Disclosure, { title: "Configuration change log" },
                (cfg.controlChanges ?? []).length > 0 && React.createElement(Disclosure, { title: "Player and tuning controls" }, cfg.controlChanges.map((change, i) => React.createElement(StatusText, { key: i },
                    new Date(change.time).toLocaleString(),
                    " \u00B7 ",
                    change.source,
                    " \u00B7 ",
                    change.setting,
                    " \u00B7 ",
                    change.before || 'Default',
                    " \u2192 ",
                    change.after))),
                prior.map((v, i) => React.createElement(Disclosure, { key: v.time, title: new Date(v.time).toLocaleString() + ' · ' + v.source }, prior[i + 1] ? React.createElement(Comparison, { before: prior[i + 1], after: v }) : React.createElement(StatusText, null, "Oldest retained snapshot."))),
                React.createElement(StatusText, null, "See Analytics for each recorded Auto-Tune and manual review adjustment.")),
            React.createElement(Disclosure, { title: "Copy game mode calibration" }, !available.length ? React.createElement(StatusText, null, "Calibrate a mode or record a learned mode baseline first.") : React.createElement(React.Fragment, null,
                React.createElement("div", { className: "meter-game-grid" },
                    React.createElement(Field, { label: "Copy from mode" },
                        React.createElement(Select, { value: source || '*', onValueChange: from },
                            React.createElement(SelectOption, { value: "*" }, "Choose source"),
                            available.map(m => React.createElement(SelectOption, { key: m.id, value: m.id }, m.label)))),
                    React.createElement(Field, { label: "Copy to mode" },
                        React.createElement(Select, { value: target || '*', onValueChange: to },
                            React.createElement(SelectOption, { value: "*" }, "Choose destination"),
                            GAME_MODES.map(m => React.createElement(SelectOption, { key: m.id, value: m.id }, m.label))))),
                React.createElement(Toggle, { label: "Copy release timing", checked: timing, onChange: copyTime }),
                React.createElement(Toggle, { label: "Copy tempo offset", checked: tempo, onChange: copyTempo }),
                source && target && React.createElement(StatusText, null,
                    "Timing ",
                    ms(destination.timingMs),
                    " \u2192 ",
                    ms(copied.timingMs),
                    " \u00B7 Tempo ",
                    ms(destination.tempoMs),
                    " \u2192 ",
                    ms(copied.tempoMs)),
                React.createElement(Button, { disabled: busy || !!active || !finite(origin.timingMs) || !GAME_MODES.some(m => m.id === target) || source === target || (!timing && !tempo), onClick: () => void run(async () => {
                        await command('signalConfigure', { ...meterArguments({ ...cfg, baselines: { ...baselines, [target]: copied } }, initialTiming(state.settings)), restart: false });
                        note('Mode calibration copied.');
                    }) }, "Copy selected settings")))),
        message && React.createElement(StatusText, { live: true }, message)));
}
