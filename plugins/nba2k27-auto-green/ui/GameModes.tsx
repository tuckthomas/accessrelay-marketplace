import { React, useState, Badge, Button, Card, DataTable, EmptyState, KeyValueList, MetricGrid, MetricTile, StatusText } from './host.js';
import { GAME_MODES } from './ShotProfile.js';

type Timing = {
  id: string; correction?: number; tempo?: number; measured?: number; start?: number;
  moving?: number; minimalGreen?: number;
  variants?: Record<string, number>;
};
type Report = { id: string; inputMode: string; variedStroke: boolean; modes: Timing[] };
const present = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value);
const ms = (value?: number) => present(value) ? Number(value.toFixed(4)) + ' ms' : '—';
const label = (id: string) => id === 'theater' ? 'The Theater' : id === 'rec' ? 'The REC' : GAME_MODES.find(m => m.id === id)?.label;
const calibrated = (t?: Timing, report?: Report) => present(t?.correction) || (!report?.variedStroke && present(t?.measured));
const status = (t?: Timing, report?: Report) => !t ? 'Unavailable' : calibrated(t, report) ? 'Calibrated' : 'Uncalibrated';

export function GameModes({ state }: { state: any }) {
  const shared = state.assistance?.gameSettings ?? {};
  const active = shared.gameMode ?? state.settings?.pluginAssistance?.gameMode;
  const [inspect, setInspect] = useState('');
  const selected = state.selectedProfile;
  if (!selected) return <EmptyState title="Choose a shot profile" description="Open Shot profile to select a jumper and compare its game modes." />;
  const mode = GAME_MODES.find(m => m.id === (inspect || active)) ?? GAME_MODES[0];
  const reports: Report[] = shared.modeProfiles ?? [];
  const current = reports.find(r => r.id === selected.id);
  const profiles = [selected, ...(state.profiles ?? []).filter((p: any) => p.id !== selected.id)];
  const count = current?.modes.filter(t => calibrated(t, current)).length;
  return <div className="page-stack">
    <Card title="Game modes" description={selected.name}>
      <MetricGrid>
        <MetricTile label="Active mode" value={label(active) ?? 'Not set'} />
        <MetricTile label="Calibrated" value={count == null ? '—' : count + ' of ' + GAME_MODES.length} />
        <MetricTile label="Camera view" value={selected.cameraView} />
      </MetricGrid>
      <StatusText>Calibration is shown for the selected shot profile. Starting estimates from other modes do not count. Inspecting a mode leaves gameplay unchanged.</StatusText>
      <DataTable caption="Timing by game mode" headers={['Mode', 'Connection', 'Calibration', 'Saved timing', 'Mode offset', 'Profiles calibrated']}
        rows={GAME_MODES.map(item => {
          const t = current?.modes.find(m => m.id === item.id);
          const matches = reports.filter(r => calibrated(r.modes.find(m => m.id === item.id), r)).length;
          return { key: item.id, selected: mode.id === item.id, cells: [
            <Button variant="ghost" aria-pressed={item.id === mode.id} onClick={() => setInspect(item.id)}>{label(item.id)}</Button>,
            item.isOnline ? 'Online' : 'Offline',
            <Badge tone={calibrated(t, current) ? 'success' : 'neutral'}>{status(t, current)}</Badge>,
            ms(t?.correction ?? (current?.variedStroke ? undefined : t?.measured)), ms(shared.modeTimingOffsets?.[item.id]),
            reports.length ? matches + ' / ' + profiles.length : '—',
          ] };
        })} />
    </Card>
    <Card title={label(mode.id) + ' shot profiles'} description="Saved timing takes priority over the mode offset. Estimates are used only until a timing is saved.">
      <div className="stack">
        {profiles.map((profile: any) => {
          const report = reports.find(r => r.id === profile.id);
          const t = report?.modes.find(m => m.id === mode.id);
          const mix = profile.release1Percent ?? 50;
          return <Card key={profile.id} title={profile.name} actions={<Badge tone={calibrated(t, report) ? 'success' : 'neutral'}>{status(t, report)}</Badge>}>
            <div className="form-grid">
              <KeyValueList items={[
                { label: 'Base', value: profile.base || '—' },
                { label: 'Release 1', value: profile.upperRelease1 ? profile.upperRelease1 + ' · ' + mix + '%' : '—' },
                { label: 'Release 2', value: profile.upperRelease2 ? profile.upperRelease2 + ' · ' + (100 - mix) + '%' : '—' },
                { label: 'Shot speed', value: profile.shotSpeed ?? '—' },
                { label: 'Camera', value: profile.cameraView },
                { label: 'Shot meter', value: profile.usesShotMeter ? profile.meterReleaseType || 'On' : 'Off' },
                { label: 'Input', value: report?.variedStroke ? 'Rhythm · humanized' : report?.inputMode ?? '—' },
              ]} />
              <KeyValueList items={[
                { label: 'Saved correction', value: ms(t?.correction) },
                { label: 'Clean release timing', value: ms(t?.measured) },
                { label: 'Starting correction', value: ms(t?.start) },
                { label: 'Tempo correction', value: ms(t?.tempo) },
                { label: 'Moving shot', value: ms(t?.moving) },
                { label: 'Minimal green', value: ms(t?.minimalGreen) },
                ...Object.entries(t?.variants ?? {}).map(([key, value]) => ({ label: key, value: ms(value) })),
              ]} />
            </div>
          </Card>;
        })}
      </div>
    </Card>
  </div>;
}
