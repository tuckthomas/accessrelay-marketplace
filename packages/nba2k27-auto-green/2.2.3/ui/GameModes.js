import { React, useState, Badge, Button, Card, DataTable, EmptyState, KeyValueList, MetricGrid, MetricTile, StatusText } from './host.js';
import { GAME_MODES } from './ShotProfile.js';
const present = (value) => typeof value === 'number' && Number.isFinite(value);
const ms = (value) => present(value) ? Number(value.toFixed(4)) + ' ms' : '—';
const label = (id) => id === 'theater' ? 'The Theater' : id === 'rec' ? 'The REC' : GAME_MODES.find(m => m.id === id)?.label;
const calibrated = (t, report) => present(t?.correction) || (!report?.variedStroke && present(t?.measured));
const status = (t, report) => !t ? 'Unavailable' : calibrated(t, report) ? 'Calibrated' : 'Uncalibrated';
export function GameModes({ state }) {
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
                            ms(t?.correction ?? (current?.variedStroke ? undefined : t?.measured)), ms(shared.modeTimingOffsets?.[item.id]),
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
                                { label: 'Clean release timing', value: ms(t?.measured) },
                                { label: 'Starting correction', value: ms(t?.start) },
                                { label: 'Tempo correction', value: ms(t?.tempo) },
                                { label: 'Moving shot', value: ms(t?.moving) },
                                { label: 'Minimal green', value: ms(t?.minimalGreen) },
                                ...Object.entries(t?.variants ?? {}).map(([key, value]) => ({ label: key, value: ms(value) })),
                            ] })));
            }))));
}
