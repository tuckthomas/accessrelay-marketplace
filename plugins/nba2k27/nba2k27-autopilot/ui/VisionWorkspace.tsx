import {
  React, Badge, Button, Card, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, Toggle,
  useEffect, useState, type VisionWorkspaceProps,
} from './host.js';
import { ShotCreation, creationDefaults } from './ShotCreation.js';
import { CourtOverlay, type CourtOptions } from './CourtOverlay.js';
import { GameModeTabs, gameModes, modePanelId, modeTabId, type GameModeId } from './GameModeTabs.js';
import { pluginStyles } from './pluginStyles.js';
import { ProgressHistory } from './ProgressHistory.js';
import { readNativeStatus } from './nativeStatus.js';

const id = 'nba2k27-autopilot';

type AutopilotSettings = CourtOptions & {
  gameMode: GameModeId;
  creation: typeof creationDefaults;
  shotSelection: 'midRangeOnly' | 'threePointOnly' | 'sequential';
  midRangeDone: number;
  threePointDone: number;
  midRangeTarget: number;
  threePointTarget: number;
  autoRematch: boolean;
  autoStartKingOfCourt: boolean;
  autoStartOpenRun: boolean;
  ignoreControllerInput: boolean;
  dontPass: boolean;
  callForPassIntervalSeconds: number;
};

const defaults: AutopilotSettings = {
  showPaint: false,
  showThreePoint: false,
  showMidRange: false,
  gameMode: 'street-kings',
  creation: creationDefaults,
  shotSelection: 'midRangeOnly',
  midRangeDone: 0,
  threePointDone: 0,
  midRangeTarget: 600,
  threePointTarget: 600,
  autoRematch: true,
  autoStartKingOfCourt: false,
  autoStartOpenRun: false,
  ignoreControllerInput: false,
  dontPass: true,
  callForPassIntervalSeconds: 2,
};

function parseState(raw: any): AutopilotSettings | null {
  if (!raw || typeof raw !== 'object') return null;
  return {
    showPaint: raw.showPaint === true,
    showThreePoint: raw.showThreePoint === true,
    showMidRange: raw.showMidRange === true,
    gameMode: gameModes.find(mode => mode.id === raw.gameMode)?.id ?? defaults.gameMode,
    creation: { ...creationDefaults, ...raw.creation },
    shotSelection: raw.shotSelection === 'threePointOnly' || raw.shotSelection === 'midRangeOnly' ? raw.shotSelection : 'sequential',
    midRangeDone: Math.max(0, Number(raw.midRangeDone) || 0),
    threePointDone: Math.max(0, Number(raw.threePointDone) || 0),
    midRangeTarget: Math.max(1, Number(raw.midRangeTarget) || 600),
    threePointTarget: Math.max(1, Number(raw.threePointTarget) || 600),
    autoRematch: raw.autoRematch !== false,
    autoStartKingOfCourt: raw.autoStartKingOfCourt === true,
    autoStartOpenRun: raw.autoStartOpenRun === true,
    ignoreControllerInput: raw.ignoreControllerInput === true,
    dontPass: raw.dontPass !== false,
    callForPassIntervalSeconds: Number(raw.callForPassIntervalSeconds) || defaults.callForPassIntervalSeconds,
  };
}

export function Nba2k27AutopilotWorkspace({ status, command, controller }: VisionWorkspaceProps) {
  const [settings, setSettings] = useState<AutopilotSettings>(defaults);
  const [busy, setBusy] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');

  const live = status?.autopilot;
  const active = live?.id === id && !!live?.active;
  const observed = active ? live?.details : null;
  const encoded = observed?.pluginStatus;
  const native = React.useMemo(() => readNativeStatus(encoded), [encoded]);
  const details = native ? { ...native, ...observed } : observed;
  const terminal = !live?.active && live?.terminal?.id === id ? live.terminal.details : null;
  const terminalTicks = Number(terminal?.captureTicks) || 0;
  const report = details ?? (terminalTicks > 0 ? terminal : null);
  const running = !!status?.session?.running;
  const connected = !!status?.controllerConnection?.connected;
  const locked = active || busy || loading;
  const mode = gameModes.find(item => item.id === settings.gameMode)!;

  const progress = Array.isArray(report?.progress) && report.progress.length === 4 ? report.progress : undefined;
  const midDone = Math.max(0, Number(report?.midRangeDone ?? progress?.[0] ?? settings.midRangeDone) || 0);
  const threeDone = Math.max(0, Number(report?.threePointDone ?? progress?.[1] ?? settings.threePointDone) || 0);
  const midTarget = Math.max(1, Number(report?.midRangeTarget ?? progress?.[2]) || settings.midRangeTarget);
  const threeTarget = Math.max(1, Number(report?.threePointTarget ?? progress?.[3]) || settings.threePointTarget);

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
    if (loading || (!active && terminalTicks <= 0)) return;
    setSettings(prev => {
      if (prev.midRangeDone === midDone && prev.threePointDone === threeDone) return prev;
      return { ...prev, midRangeDone: midDone, threePointDone: threeDone };
    });
  }, [active, loading, midDone, threeDone, terminalTicks]);

  // Native player switches share the same preferences, even during manual play.
  const controls = status?.guideControls;
  const readGuide = (key: keyof CourtOptions) => controls?.find((c: { id: string }) => c.id === key)?.boolValue;
  const paint = readGuide('showPaint'), three = readGuide('showThreePoint'), mid = readGuide('showMidRange');
  useEffect(() => {
    if (typeof paint !== 'boolean' || typeof three !== 'boolean' || typeof mid !== 'boolean') return;
    setSettings(prev => ({ ...prev, showPaint: paint, showThreePoint: three, showMidRange: mid }));
  }, [paint, three, mid]);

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
    <Card title="Auto-restart" description={active ? 'Stop Autopilot to change these settings.' : 'Keep playing after a game ends, until your shooting goals are done.'}>
      <div className="stack">
        <Toggle label="Advance post-game rematch prompts automatically" info="Press A when a post-game rematch prompt appears and the selected goals are unfinished." checked={settings.autoRematch}
          disabled={locked} onChange={autoRematch => void save({ autoRematch })} />
        <Toggle label="Street Kings – King of Court" description="Auto-start a new game after a loss. Choose Buckets, your player, and Walls in that order."
          info="While goals remain, Autopilot checks the loss recap, opens the single-player court menu and presses Start once the lineup is ready."
          checked={settings.autoStartKingOfCourt} disabled={locked}
          onChange={autoStartKingOfCourt => void save({ autoStartKingOfCourt })} />
        <Toggle label="Open Court Athletics – Play again" description="Auto-start the next Open Run after a game ends."
          info="While goals remain, Autopilot presses A on both recap pages, A again at the blackboard and then Start."
          checked={settings.autoStartOpenRun} disabled={locked}
          onChange={autoStartOpenRun => void save({ autoStartOpenRun })} />
      </div>
    </Card>

    <GameModeTabs value={mode.id} locked={active || loading} onChange={gameMode => void save({ gameMode })} />

    <div className="page-stack" role="tabpanel" id={modePanelId} aria-labelledby={modeTabId(mode.id)}>
      <Card
        title="Live Autopilot (offline only)"
        description={`Plays ${mode.label} with the settings in this tab. Starting also enables Auto-Green and Lockdown Defender. ${settings.ignoreControllerInput ? 'Use the player overlay to toggle Autopilot or press F9 to stop.' : 'Use the controller or press F9 to stop.'}`}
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
          <Toggle
            label="Ignore controller input during Autopilot"
            description="Keep stick drift from shutting off Autopilot. Controller input still navigates media player overlays so you can toggle Autopilot manually."
            info="Blocks physical sticks, triggers, buttons, and paddles from reaching the game or stopping Autopilot while it is running. Open the player overlay with Guide or View+Menu to toggle Autopilot, or press F9 to stop."
            checked={settings.ignoreControllerInput}
            disabled={locked}
            onChange={ignoreControllerInput => void save({ ignoreControllerInput })}
          />
          <p role="status">{active ? (live?.message ?? 'Autopilot active.') : (live?.message ?? 'Off. You have manual control.')}</p>
          {details && (details.phase || details.action || details.points != null || details.zone || details.clock != null) && (
            <div className="row">
              {details.phase && <Badge tone="neutral">{String(details.phase)}</Badge>}
              {details.action && <Badge tone="neutral">{String(details.action)}</Badge>}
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

      <Card title="Gameplay" description={active ? 'Stop Autopilot to change these settings.' : `Saved for ${mode.label}. Changes apply to the next run.`}>
        <div className="stack">
          <Field label="Shot selection" info="Single goals stop at the target. Sequential goals finish mid-range first, then threes.">
            <Select value={settings.shotSelection} disabled={locked}
              onValueChange={shotSelection => void save({ shotSelection: shotSelection as AutopilotSettings['shotSelection'] })}>
              <SelectOption value="midRangeOnly">Mid-range only</SelectOption>
              <SelectOption value="threePointOnly">Three-point only</SelectOption>
              <SelectOption value="sequential">Sequential goals</SelectOption>
            </Select>
          </Field>
          <Toggle label="Don't pass" checked={settings.dontPass} disabled={locked}
            info="Repeat A while a teammate’s ball-handler indicator is visible. Pause immediately when it disappears or the ball reaches your hands. A confirmed catch stops calls for this possession."
            onChange={dontPass => void save({ dontPass })} />
          <Field label="Seconds between calls for the ball"
            info="The first call is queued with the inbound sprint. Forward and RT stay held as A releases and presses again. This interval controls repeat calls while a teammate has the ball.">
            <Select value={String(settings.callForPassIntervalSeconds)} disabled={locked}
              onValueChange={value => void save({ callForPassIntervalSeconds: Number(value) })}>
              {Array.from({ length: 20 }, (_, i) => (i + 1) / 2).map(seconds =>
                <SelectOption key={seconds} value={String(seconds)}>{seconds.toFixed(1)} s</SelectOption>)}
            </Select>
          </Field>
        </div>
      </Card>

      <ShotCreation key={controller?.state?.activeProfile?.id + mode.id} mode={mode.label} value={settings.creation} locked={locked}
        save={creation => void save({ creation })} />
    </div>

    <Card
      title="Shooting goals"
      description="Both game modes count toward the same goals, and progress carries across games. Post shots and shots inside the key do not count toward the mid-range goal."
    >
      <div className="stack">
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
        <Field label="Mid-range target makes" info="Number of made two-point shots outside the key to record before completing this goal. Post shots are excluded.">
          <Input
            type="number"
            min={1}
            max={10000}
            disabled={loading || active}
            value={settings.midRangeTarget}
            onChange={event => void save({ midRangeTarget: Math.max(1, Number(event.target.value) || 600) })}
          />
        </Field>
        <Field label="Three-point target makes" info="Number of made shots beyond the arc or corner line to record before completing this goal.">
          <Input
            type="number"
            min={1}
            max={10000}
            disabled={loading || active}
            value={settings.threePointTarget}
            onChange={event => void save({ threePointTarget: Math.max(1, Number(event.target.value) || 600) })}
          />
        </Field>
        <StatusText>
          Marketplace installs these required add-ons automatically.
        </StatusText>
        <div className="autopilot-prerequisites">
          <Badge tone="neutral">Auto-Green</Badge>
          <Badge tone="neutral">Lockdown Defender</Badge>
          <Badge tone="neutral">Dribble Moves</Badge>
        </div>
      </div>
    </Card>

    <ProgressHistory key={mode.id + '/' + controller?.state?.activeProfile?.id} command={command}
      mode={mode.id} profile={controller?.state?.activeProfile?.id} running={active}
      mid={midTarget-midDone} three={threeTarget-threeDone}
      enabled={!loading && status?.history?.state==='ready'}/>
    <CourtOverlay value={settings} disabled={loading || busy} save={patch => void save(patch)}
      running={running} guides={status?.guides} preview={status?.preview?.url} />
  </div>;
}
