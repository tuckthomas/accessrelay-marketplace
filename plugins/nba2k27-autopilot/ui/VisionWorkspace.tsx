import {
  React, Badge, Button, Card, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, Toggle,
  useEffect, useState, type VisionWorkspaceProps,
} from './host.js';
import { ShotCreation, creationDefaults } from './ShotCreation.js';
import { pluginStyles } from './pluginStyles.js';

const id = 'nba2k27-autopilot';

type AutopilotSettings = {
  creation: typeof creationDefaults;
  shotSelection: 'midRangeOnly' | 'threePointOnly' | 'sequential';
  midRangeDone: number;
  threePointDone: number;
  midRangeTarget: number;
  threePointTarget: number;
  defenseMode: 'sagZone' | 'ballHandler';
  autoRematch: boolean;
  dontPass: boolean;
  callForPassIntervalSeconds: number;
  rebound: boolean;
  attemptSteals: boolean;
};

const defaults: AutopilotSettings = {
  creation: creationDefaults,
  shotSelection: 'midRangeOnly',
  midRangeDone: 0,
  threePointDone: 0,
  midRangeTarget: 600,
  threePointTarget: 600,
  defenseMode: 'sagZone',
  autoRematch: true,
  dontPass: true,
  callForPassIntervalSeconds: 2,
  rebound: true,
  attemptSteals: false,
};

function parseState(raw: any): AutopilotSettings | null {
  if (!raw || typeof raw !== 'object') return null;
  return {
    creation: { ...creationDefaults, ...raw.creation },
    shotSelection: raw.shotSelection === 'threePointOnly' || raw.shotSelection === 'midRangeOnly' ? raw.shotSelection : 'sequential',
    midRangeDone: Math.max(0, Number(raw.midRangeDone) || 0),
    threePointDone: Math.max(0, Number(raw.threePointDone) || 0),
    midRangeTarget: Math.max(1, Number(raw.midRangeTarget) || 600),
    threePointTarget: Math.max(1, Number(raw.threePointTarget) || 600),
    defenseMode: raw.defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone',
    autoRematch: raw.autoRematch !== false,
    dontPass: raw.dontPass !== false,
    callForPassIntervalSeconds: Number(raw.callForPassIntervalSeconds) || defaults.callForPassIntervalSeconds,
    rebound: raw.rebound !== false,
    attemptSteals: raw.attemptSteals === true,
  };
}

export function Nba2k27AutopilotWorkspace({ status, command, controller }: VisionWorkspaceProps) {
  const [settings, setSettings] = useState<AutopilotSettings>(defaults);
  const [busy, setBusy] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');

  const live = status?.autopilot;
  const active = live?.id === id && !!live?.active;
  const details = active ? live?.details : null;
  const running = !!status?.session?.running;
  const connected = !!status?.controllerConnection?.connected;
  const locked = active || busy || loading;

  const midDone = details ? Math.max(0, Number(details.midRangeDone) || 0) : settings.midRangeDone;
  const threeDone = details ? Math.max(0, Number(details.threePointDone) || 0) : settings.threePointDone;
  const midTarget = details ? Math.max(1, Number(details.midRangeTarget) || settings.midRangeTarget) : settings.midRangeTarget;
  const threeTarget = details ? Math.max(1, Number(details.threePointTarget) || settings.threePointTarget) : settings.threePointTarget;

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    command('autopilotState', { id })
      .then(result => {
        const parsed = parseState(result?.state);
        if (!cancelled && parsed) setSettings(parsed);
      })
      .catch(reason => { if (!cancelled) setError(reason instanceof Error ? reason.message : String(reason)); })
      .finally(() => { if (!cancelled) setLoading(false); });
    return () => { cancelled = true; };
  }, [command, controller?.state?.activeProfile?.id]);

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
    const previous = settings;
    setSettings({ ...previous, ...patch });
    setBusy(true);
    setError('');
    try {
      const result = await command('autopilotConfigure', { id, settings: patch });
      const parsed = parseState(result?.state);
      if (parsed) setSettings(parsed);
    } catch (reason) {
      setSettings(previous);
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy(false);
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
      description="Starting Autopilot enables Auto-Green and Lockdown Defender for offline Street Kings. Use the controller or press F9 to stop."
    >
      <div className="stack">
        <div className="row">
          <Button
            variant={active ? 'danger' : 'primary'}
            active={active}
            disabled={!active && (busy || loading || !connected)}
            onClick={() => void run('autopilotSet', { id, enabled: !active })}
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
        {details?.actionNotice && <Notice tone="info">{String(details.actionNotice)}</Notice>}
        {error && <Notice tone="danger">{error}</Notice>}
      </div>
    </Card>

    <ShotCreation key={controller?.state?.activeProfile?.id} value={settings.creation} locked={locked}
      save={creation => void save({ creation })} />

    <Card title="Gameplay" description={active ? 'Stop Autopilot to change these settings.' : 'Changes are saved for the next run.'}>
      <div className="stack">
        <Toggle label="Don't pass" checked={settings.dontPass} disabled={locked}
          description="Keep calling for the ball until you receive it, even while waiting at your shot spot. Inbound passes still run."
          onChange={dontPass => void save({ dontPass })} />
        <Field label="Seconds between calls for the ball"
          info="The first call is queued with the inbound sprint. Forward and RT stay held as A releases and presses again. This interval controls repeat calls while a teammate has the ball.">
          <Select value={String(settings.callForPassIntervalSeconds)} disabled={locked}
            onValueChange={value => void save({ callForPassIntervalSeconds: Number(value) })}>
            {Array.from({ length: 20 }, (_, i) => (i + 1) / 2).map(seconds =>
              <SelectOption key={seconds} value={String(seconds)}>{seconds.toFixed(1)} s</SelectOption>)}
          </Select>
        </Field>
        <Toggle label="Rebound" checked={settings.rebound} disabled={locked}
          description="Move toward the basket on an opponent’s shot and jump when close enough."
          onChange={rebound => void save({ rebound })} />
        <Toggle label="Attempt steals" checked={settings.attemptSteals} disabled={locked}
          description="Reach for the ball when the handler is within reach. This can cause fouls."
          onChange={attemptSteals => void save({ attemptSteals })} />
      </div>
    </Card>

    <Card
      title="Autopilot shooting goals"
      description="Progress carries across games. Post shots and shots inside the key do not count toward the mid-range goal."
    >
      <div className="stack">
        <Field label="Shot selection" hint="Single goals stop at the target. Sequential goals finish mid-range first, then threes.">
          <Select value={settings.shotSelection} disabled={locked}
            onValueChange={shotSelection => void save({ shotSelection: shotSelection as AutopilotSettings['shotSelection'] })}>
            <SelectOption value="midRangeOnly">Mid-range only</SelectOption>
            <SelectOption value="threePointOnly">Three-point only</SelectOption>
            <SelectOption value="sequential">Sequential goals</SelectOption>
          </Select>
        </Field>
        <MetricGrid columns={2}>
          <MetricTile label="Mid-range" value={midDone} unit={'/ ' + midTarget} detail="Outside the key and inside the arc.">
            <Meter value={midDone} max={midTarget} label="Mid-range progress" />
          </MetricTile>
          <MetricTile label="Three-point" value={threeDone} unit={'/ ' + threeTarget} detail="Beyond the arc or the corner line.">
            <Meter value={threeDone} max={threeTarget} label="Three-point progress" />
          </MetricTile>
        </MetricGrid>
        <div className="row">
          <Button disabled={locked} onClick={() => void run('autopilotResetProgress', { id, scope: 'midRange' })}>Reset mid-range</Button>
          <Button disabled={locked} onClick={() => void run('autopilotResetProgress', { id, scope: 'threePoint' })}>Reset 3-point</Button>
          <Button disabled={locked} onClick={() => void run('autopilotResetProgress', { id, scope: 'all' })}>Reset both</Button>
        </div>
        <Field label="Mid-range target makes">
          <Input
            type="number"
            min={1}
            max={10000}
            disabled={loading || active}
            value={settings.midRangeTarget}
            onChange={event => void save({ midRangeTarget: Math.max(1, Number(event.target.value) || 600) })}
          />
        </Field>
        <Field label="Three-point target makes">
          <Input
            type="number"
            min={1}
            max={10000}
            disabled={loading || active}
            value={settings.threePointTarget}
            onChange={event => void save({ threePointTarget: Math.max(1, Number(event.target.value) || 600) })}
          />
        </Field>
        <Field
          label="Defense when the assignment is lost"
          hint="Follow the blue matchup arrows and stay between the assigned opponent and the hoop. Use this fallback when tracking is lost."
        >
          <Select
            value={settings.defenseMode}
            disabled={locked}
            onValueChange={defenseMode => void save({ defenseMode: defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone' })}
          >
            <SelectOption value="sagZone">Protect the paint</SelectOption>
            <SelectOption value="ballHandler">Shade opponent ball-handler</SelectOption>
          </Select>
        </Field>
        <Toggle label="Advance post-game rematch prompts automatically" checked={settings.autoRematch}
          disabled={locked} onChange={autoRematch => void save({ autoRematch })} />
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
