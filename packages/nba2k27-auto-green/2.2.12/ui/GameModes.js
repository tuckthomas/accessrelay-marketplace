import { React, useState, Badge, Button, Card, DataTable, EmptyState, Field, KeyValueList, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, Toggle, hasUnsavedChanges } from './host.js';
import { GAME_MODES } from './ShotProfile.js';
const present = (value) => typeof value === 'number' && Number.isFinite(value);
const ms = (value) => present(value) ? Number(value.toFixed(4)) + ' ms' : '—';
const label = (id) => id === 'rec' ? 'The REC' : GAME_MODES.find(m => m.id === id)?.label;
const saved = (t, report) => t?.correction ?? t?.baseline ?? (report?.variedStroke ? undefined : t?.measured);
const calibrated = (t, report) => present(saved(t, report));
const status = (t, report) => !t ? 'Unavailable' : t.copied && !present(t.correction) ? 'Copied' :
    calibrated(t, report) ? 'Calibrated' : 'Uncalibrated';
export function CopyCalibration({ state, status, command, preferred }) {
    const profile = state.selectedProfile;
    const shared = state.assistance?.gameSettings;
    const report = shared?.modeProfiles?.find((r) => r.id === profile?.id);
    const available = report?.modes.filter(t => calibrated(t, report)) ?? [];
    const [choice, choose] = useState('');
    const [to, target] = useState('');
    const [timing, setTiming] = useState(true);
    const [tempo, setTempo] = useState(true);
    const [review, setReview] = useState(false);
    const [busy, setBusy] = useState(false);
    const [message, setMessage] = useState('');
    const [error, setError] = useState('');
    const source = available.find(t => t.id === choice) ?? available.find(t => t.id === (preferred || shared?.gameMode)) ?? available[0];
    const dest = report?.modes.find(t => t.id === to);
    const s = status ?? state.status ?? {};
    const blocked = busy || s.busy || s.stopping || s.diagnosticRecording?.isRecording || s.training?.isRecording;
    if (!source)
        return React.createElement(StatusText, null, "Save a calibration for this shot profile before copying it.");
    const from = source.id;
    const ready = !!dest && from !== to && (timing || tempo);
    function reset() { setReview(false); setMessage(''); setError(''); }
    async function copy() {
        if (!ready || blocked)
            return;
        if (hasUnsavedChanges()) {
            setError('Save or discard your edits before copying.');
            return;
        }
        setBusy(true);
        setError('');
        try {
            await command('signalConfigure', {
                controlsOnly: true, profileId: profile.id, restart: true, shootButton: state.settings?.shootButton ?? 'x',
                configuration: { copyCalibration: { from, to, timing, tempo } },
            });
            setMessage(`Copied ${label(from)} to ${label(to)} for ${profile.name}.`);
            target('');
            setReview(false);
        }
        catch (e) {
            setError(e instanceof Error ? e.message : String(e));
        }
        finally {
            setBusy(false);
        }
    }
    return React.createElement("div", { className: "stack" },
        React.createElement("div", { className: "form-grid" },
            React.createElement(Field, { label: "Copy from mode" },
                React.createElement(Select, { value: from, disabled: busy, onValueChange: value => { reset(); choose(value); if (value === to)
                        target(''); } }, available.map(t => React.createElement(SelectOption, { key: t.id, value: t.id }, label(t.id))))),
            React.createElement(Field, { label: "Copy to mode" },
                React.createElement(Select, { value: to || '*', disabled: busy, onValueChange: value => { reset(); choose(from); target(value === '*' ? '' : value); } },
                    React.createElement(SelectOption, { value: "*" }, "Choose destination"),
                    GAME_MODES.filter(m => m.id !== from).map(m => React.createElement(SelectOption, { key: m.id, value: m.id }, m.label))))),
        React.createElement("div", { className: "form-grid" },
            React.createElement(Toggle, { label: "Copy release timing", checked: timing, disabled: busy, onChange: v => { reset(); setTiming(v); } }),
            React.createElement(Toggle, { label: "Copy tempo offset", checked: tempo, disabled: busy, onChange: v => { reset(); setTempo(v); } })),
        dest && ready && React.createElement(KeyValueList, { items: [
                { label: 'Release timing', value: ms(dest.start) + ' → ' + ms(timing ? saved(source, report) : dest.start) },
                { label: 'Tempo offset', value: ms(dest.tempo) + ' → ' + ms(tempo ? source.tempo : dest.tempo) },
            ] }),
        review && React.createElement(Notice, null,
            "Replace the selected values for ",
            profile.name,
            " in ",
            label(to),
            "? ",
            label(from),
            " will stay unchanged.",
            s.session?.running && ' Detection will restart.'),
        React.createElement("div", { className: "button-group" }, review ? React.createElement(React.Fragment, null,
            React.createElement(Button, { variant: "primary", busy: busy, disabled: blocked || !ready, onClick: () => void copy() }, "Confirm copy"),
            React.createElement(Button, { disabled: busy, onClick: reset }, "Cancel")) : React.createElement(Button, { variant: "primary", disabled: !ready || blocked, onClick: () => setReview(true) }, "Copy calibration")),
        message && React.createElement(StatusText, { live: true }, message),
        error && React.createElement(Notice, { tone: "danger" }, error));
}
export function GameModes(props) {
    const { state } = props;
    const shared = state.assistance?.gameSettings ?? {};
    const active = shared.gameMode ?? state.settings?.pluginAssistance?.gameMode;
    const [inspect, setInspect] = useState('');
    const selected = state.selectedProfile;
    if (!selected)
        return React.createElement(EmptyState, { title: "Choose a shot profile", description: "Open Shot profile to select a jumper and compare its game modes." });
    const mode = GAME_MODES.find(m => m.id === (inspect || active)) ?? GAME_MODES[0];
    const reports = shared.modeProfiles ?? [];
    const current = reports.find(r => r.id === selected.id);
    const profiles = [selected, ...(state.profiles ?? []).filter((p) => p.id !== selected.id)];
    const count = current?.modes.filter(t => calibrated(t, current)).length;
    return React.createElement("div", { className: "page-stack" },
        React.createElement(Card, { title: "Copy calibration", description: selected.name + ' · Each mode keeps its own timing after copying.' },
            React.createElement(CopyCalibration, { key: selected.id, ...props, preferred: mode.id })),
        React.createElement(Card, { title: "Game modes", description: selected.name },
            React.createElement(MetricGrid, null,
                React.createElement(MetricTile, { label: "Active mode", value: label(active) ?? 'Not set' }),
                React.createElement(MetricTile, { label: "Calibrated", value: count == null ? '—' : count + ' of ' + GAME_MODES.length }),
                React.createElement(MetricTile, { label: "Camera view", value: selected.cameraView })),
            React.createElement(StatusText, null, "Calibration is shown for the selected shot profile. Starting estimates from other modes do not count. Inspecting a mode leaves gameplay unchanged."),
            React.createElement(DataTable, { caption: "Timing by game mode", headers: ['Mode', 'Connection', 'Calibration', 'Saved timing', 'Mode offset', 'Profiles calibrated'], rows: GAME_MODES.map(item => {
                    const t = current?.modes.find(m => m.id === item.id);
                    const matches = reports.filter(r => calibrated(r.modes.find(m => m.id === item.id), r)).length;
                    return { key: item.id, selected: mode.id === item.id, cells: [
                            React.createElement(Button, { variant: "ghost", "aria-pressed": item.id === mode.id, onClick: () => setInspect(item.id) }, label(item.id)),
                            item.isOnline ? 'Online' : 'Offline',
                            React.createElement(Badge, { tone: calibrated(t, current) ? 'success' : 'neutral' }, status(t, current)),
                            ms(saved(t, current)), ms(shared.modeTimingOffsets?.[item.id]),
                            reports.length ? matches + ' / ' + profiles.length : '—',
                        ] };
                }) })),
        React.createElement(Card, { title: label(mode.id) + ' shot profiles', description: "Saved timing takes priority over the mode offset. Estimates are used only until a timing is saved." },
            React.createElement("div", { className: "stack" }, profiles.map((profile) => {
                const report = reports.find(r => r.id === profile.id);
                const t = report?.modes.find(m => m.id === mode.id);
                const mix = profile.release1Percent ?? 50;
                return React.createElement(Card, { key: profile.id, title: profile.name, actions: React.createElement(Badge, { tone: calibrated(t, report) ? 'success' : 'neutral' }, status(t, report)) },
                    React.createElement("div", { className: "form-grid" },
                        React.createElement(KeyValueList, { items: [
                                { label: 'Base', value: profile.base || '—' },
                                { label: 'Release 1', value: profile.upperRelease1 ? profile.upperRelease1 + ' · ' + mix + '%' : '—' },
                                { label: 'Release 2', value: profile.upperRelease2 ? profile.upperRelease2 + ' · ' + (100 - mix) + '%' : '—' },
                                { label: 'Shot speed', value: profile.shotSpeed ?? '—' },
                                { label: 'Camera', value: profile.cameraView },
                                { label: 'Shot meter', value: profile.usesShotMeter ? profile.meterReleaseType || 'On' : 'Off' },
                                { label: 'Input', value: report?.variedStroke ? 'Rhythm · humanized' : report?.inputMode ?? '—' },
                            ] }),
                        React.createElement(KeyValueList, { items: [
                                { label: 'Saved correction', value: ms(t?.correction) },
                                { label: 'Calibration baseline', value: ms(t?.baseline) },
                                { label: 'Clean release timing', value: ms(t?.measured) },
                                { label: 'Starting correction', value: ms(t?.start) },
                                { label: 'Tempo correction', value: ms(t?.tempo) },
                                { label: 'Moving shot', value: ms(t?.moving) },
                                { label: 'Minimal green', value: ms(t?.minimalGreen) },
                                ...Object.entries(t?.variants ?? {}).map(([key, value]) => ({ label: key, value: ms(value) })),
                            ] })));
            }))));
}
