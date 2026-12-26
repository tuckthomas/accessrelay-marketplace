import {
  React, Badge, Button, Card, Checkbox, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText,
  useEffect, useState, type VisionWorkspaceProps,
} from './host.js';
import { pluginStyles } from './pluginStyles.js';

const id = 'nba2k27-autopilot';

type AutopilotSettings = {
  midRangeDone: number;
  threePointDone: number;
  midRangeTarget: number;
  threePointTarget: number;
  defenseMode: 'sagZone' | 'ballHandler';
  autoRematch: boolean;
};

const defaults: AutopilotSettings = {
  midRangeDone: 0,
  threePointDone: 0,
  midRangeTarget: 600,
  threePointTarget: 600,
  defenseMode: 'sagZone',
  autoRematch: true,
};

function parseState(raw: any): AutopilotSettings | null {
  if (!raw || typeof raw !== 'object') return null;
  return {
    midRangeDone: Math.max(0, Number(raw.midRangeDone) || 0),
    threePointDone: Math.max(0, Number(raw.threePointDone) || 0),
    midRangeTarget: Math.max(1, Number(raw.midRangeTarget) || 600),
    threePointTarget: Math.max(1, Number(raw.threePointTarget) || 600),
    defenseMode: raw.defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone',
    autoRematch: raw.autoRematch !== false,
  };
}

export function Nba2k27AutopilotWorkspace({ status, command }: VisionWorkspaceProps) {
  const [settings, setSettings] = useState<AutopilotSettings>(defaults);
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
        if (!cancelled && parsed) setSettings(parsed);
      })
      .catch(() => { /* Older Studio hosts do not expose autopilotState yet. */ });
    return () => { cancelled = true; };
  }, [command]);

  useEffect(() => {
    if (!details) return;
    setSettings(prev => {
      const nextMid = Math.max(0, Number(details.midRangeDone) || 0);
      const nextThree = Math.max(0, Number(details.threePointDone) || 0);
      if (prev.midRangeDone === nextMid && prev.threePointDone === nextThree) return prev;
      return { ...prev, midRangeDone: nextMid, threePointDone: nextThree };
    });
  }, [details?.midRangeDone, details?.threePointDone]);

  async function save(patch: Partial<AutopilotSettings>) {
    const next = { ...settings, ...patch };
    setSettings(next);
    setError('');
    try {
      const result = await command('autopilotConfigure', { id, settings: next });
      const parsed = parseState(result?.state);
      if (parsed) setSettings(parsed);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    }
  }

  async function run(action: string, args?: Record<string, unknown>) {
    setBusy(true); setError('');
    try {
      const result = await command(action, args);
      const parsed = parseState(result?.state);
      if (parsed) setSettings(parsed);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy(false);
    }
  }

  return <div className="page-stack">
    <style>{pluginStyles}</style>
    <Card
      title="Live Autopilot (offline only)"
      description="Hands-free movement, pass calls, and Auto-Green shot trigger for offline Street Kings. Any manual controller input or F9 stops immediately."
    >
      <div className="stack">
        <label className="check-row">
          <Checkbox
            checked={offlineConfirmed}
            disabled={active}
            onChange={event => setOfflineConfirmed(event.target.checked)}
          />
          I am playing an offline mode (e.g., Street Kings). Stop immediately if an online venue is detected.
        </label>
        <div className="row">
          <Button
            variant={active ? 'danger' : 'primary'}
            active={active}
            disabled={!active && (busy || !running || !connected || !offlineConfirmed)}
            onClick={() => void run('autopilotSet', active
              ? { id, enabled: false }
              : { id, enabled: true, offlineConfirmed, settings })}
          >
            {active ? 'Stop Autopilot' : 'Start Autopilot'}
          </Button>
          {!running && <Button disabled={busy} onClick={() => void run('start', { loadModel: false })}>Start capture</Button>}
          {!connected && <Button disabled={busy} onClick={() => void run('connectOutput')}>Connect controller output</Button>}
        </div>
        <p role="status">{active ? (live?.message ?? 'Autopilot active.') : (live?.message ?? 'Off. You have manual control.')}</p>
        {details && (
          <div className="row">
            <Badge tone="neutral">{String(details.phase ?? 'Unknown')}</Badge>
            <Badge tone="neutral">{String(details.action ?? 'Wait')}</Badge>
            {(details.phase === 'TheirBall' || details.phase === 'OurBall') && details.clock !== 24 && (
              <Badge tone={details.across == null ? 'neutral' : 'success'}>
                {details.across == null ? 'Locating player' : 'Player tracked'}
              </Badge>
            )}
            {details.points != null && <Badge tone="neutral">{'PTS ' + details.points}</Badge>}
            {details.zone && <Badge tone="neutral">{({
              Post: 'Post (key)', MidRange: 'Mid-range', ThreePoint: '3-point', OutsideCourt: 'Outside court', Backcourt: 'Backcourt',
            } as Record<string, string>)[details.zone]}</Badge>}
            {details.clock != null && <Badge tone="neutral">{'SC ' + details.clock}</Badge>}
          </div>
        )}
        {!armed && (
          <Notice tone="info">
            Auto-Green is not armed. Autopilot can still move and call for passes; arm Auto-Green in its workspace to enable automatic shot releases.
          </Notice>
        )}
        {error && <Notice tone="danger">{error}</Notice>}
      </div>
    </Card>

    <Card
      title="Autopilot shooting goals"
      description="Progress carries across games. Post shots and shots inside the key do not count toward the mid-range goal."
    >
      <div className="stack">
        <MetricGrid columns={2}>
          <MetricTile label="Goal 1 · Mid-Range" value={midDone} unit={'/ ' + midTarget} detail="Outside the key and inside the arc. Target 12–20 ft.">
            <Meter value={midDone} max={midTarget} label="Mid-range progress" />
          </MetricTile>
          <MetricTile label="Goal 2 · 3-Point" value={threeDone} unit={'/ ' + threeTarget} detail="Safe band: 24.5–27.5 ft">
            <Meter value={threeDone} max={threeTarget} label="Three-point progress" />
          </MetricTile>
        </MetricGrid>
        <div className="row">
          <Button disabled={busy || active} onClick={() => void run('autopilotResetProgress', { id, scope: 'midRange' })}>Reset mid-range</Button>
          <Button disabled={busy || active} onClick={() => void run('autopilotResetProgress', { id, scope: 'threePoint' })}>Reset 3-point</Button>
          <Button disabled={busy || active} onClick={() => void run('autopilotResetProgress', { id, scope: 'all' })}>Reset both</Button>
        </div>
        <Field label="Mid-range target makes">
          <Input
            type="number"
            min={1}
            max={10000}
            disabled={active}
            value={settings.midRangeTarget}
            onChange={event => void save({ midRangeTarget: Math.max(1, Number(event.target.value) || 600) })}
          />
        </Field>
        <Field label="Three-point target makes">
          <Input
            type="number"
            min={1}
            max={10000}
            disabled={active}
            value={settings.threePointTarget}
            onChange={event => void save({ threePointTarget: Math.max(1, Number(event.target.value) || 600) })}
          />
        </Field>
        <Field
          label="Street Kings defense strategy"
          hint="Both options avoid jersey color detection and the defensive matchup arrow."
        >
          <Select
            value={settings.defenseMode}
            disabled={active}
            onValueChange={defenseMode => void save({ defenseMode: defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone' })}
          >
            <SelectOption value="sagZone">Sag / paint zone (fastest possessions)</SelectOption>
            <SelectOption value="ballHandler">Shade opponent ball-handler</SelectOption>
          </Select>
        </Field>
        <label className="check-row">
          <Checkbox
            checked={settings.autoRematch}
            disabled={active}
            onChange={event => void save({ autoRematch: event.target.checked })}
          />
          Advance post-game rematch prompts automatically
        </label>
        <StatusText>
          Required add-ons installed automatically via Marketplace prerequisites:
        </StatusText>
        <div className="autopilot-prerequisites">
          <Badge tone="neutral">Auto-Green</Badge>
          <Badge tone="neutral">Lockdown Defender</Badge>
          <Badge tone="neutral">Quick Stop</Badge>
        </div>
      </div>
    </Card>
  </div>;
}
