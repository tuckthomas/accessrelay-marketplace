import {
  React, useEffect, useRef, useState, Button, Card, Disclosure, Field, GameplayPreview, Icon,
  Input, MetricGrid, MetricTile, Notice, ProfilePicker, Select, SelectOption, StatusText,
  Toggle, useUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { StickTrajectoryGraph } from './StickTrajectory.js';
import { TimingFeedback } from './TimingFeedback.js';
import { suggestedCopyName } from './ShotProfile.js';

function cancellationMessage(reason?: string | null) {
  const detail = reason?.trim();
  if (!detail) return 'Attempt cancelled.';
  return `Attempt cancelled: ${detail}${/[.!?]$/.test(detail) ? '' : '.'}`;
}

export const meterDefaults = {
  version: 1, enabled: true, inputMode: 'rhythm', trigger: 'largeRight', activation: 'hold',
  shotMeterGraphic: 'Curve', shotMeterSize: 'Large', shotMeterPlacement: 'To The Side',
  viewport: { left: 0, top: 0, width: 1, height: 1 },
  targetRed: 80, targetGreen: 210, targetBlue: 95, colorToleranceDegrees: 30, holdMs: 70, acquisitionWindowMs: 800,
  strokeDurationMs: 56, anchorFraction: 0.85, upHoldMs: 48, targetProgress: 0.75, smoothStroke: false,
  autoOcrTiming: true, gameBuild: '',
};

export function meterArguments(configuration: any, settings: any) {
  return {
    configuration,
    videoDelayMs: settings.estimatedVideoDelayMs ?? 0,
    inputDelayMs: settings.estimatedInputDelayMs ?? 0,
    correctionMs: settings.correctionMs ?? 0,
    tempoCorrectionMs: settings.tempoCorrectionMs ?? 0,
    minimumConfidence: settings.minimumConfidence ?? 0.65,
    maximumUncertaintyMs: settings.maximumUncertaintyMs ?? 12,
    shootButton: settings.shootButton ?? 'x',
    streamTelemetry: settings.streamTelemetry ?? { enabled: true, region: { left: 0.45, top: 0, width: 0.55, height: 0.22 } },
  };
}

const fmt = (v: unknown, digits = 1) => typeof v === 'number' && Number.isFinite(v) ? v.toFixed(digits) : '—';
const paddleTriggers = ['largeRight', 'largeLeft', 'smallRight', 'smallLeft'];
const triggerLabels: Record<string, string> = {
  a: 'A', b: 'B', x: 'X', y: 'Y', leftBumper: 'LB', rightBumper: 'RB', leftTrigger: 'LT', rightTrigger: 'RT',
  dPadUp: 'D-pad up', dPadDown: 'D-pad down', dPadLeft: 'D-pad left', dPadRight: 'D-pad right',
  leftStick: 'Left stick click', rightStick: 'Right stick click', menu: 'Menu', view: 'View',
  leftUp: 'Left stick up', leftDown: 'Left stick down', leftLeft: 'Left stick left', leftRight: 'Left stick right',
  rightUp: 'Right stick up', rightDown: 'Right stick down', rightLeft: 'Right stick left', rightRight: 'Right stick right',
  largeRight: 'P4 · Large right paddle', largeLeft: 'P3 · Large left paddle',
  smallRight: 'P2 · Small right paddle', smallLeft: 'P1 · Small left paddle', physicalStick: 'Physical right-stick down',
};
const initialConfig = (s: any) => {
  const p = s.pluginAssistance ?? {};
  const { style: legacyStyle, ...rest } = p;
  const shotMeterGraphic = p.shotMeterGraphic ?? (legacyStyle === 'Arrow 2' ? 'Arrow 2' : meterDefaults.shotMeterGraphic);
  const legacyStick = p.confirmed && !p.trigger ? { trigger: 'physicalStick' } : {};
  return {
    ...meterDefaults, ...rest, ...legacyStick,
    shotMeterGraphic,
    shotMeterSize: p.shotMeterSize ?? meterDefaults.shotMeterSize,
    shotMeterPlacement: p.shotMeterPlacement ?? meterDefaults.shotMeterPlacement,
    enabled: true, gameBuild: p.gameBuild || s.trainingCapture?.gameBuild || '',
  };
};

const initialTiming = (s: any) => ({
  ...s,
  minimumConfidence: s.pluginAssistance?.enabled ? s.minimumConfidence : 0.65,
  maximumUncertaintyMs: s.pluginAssistance?.enabled ? s.maximumUncertaintyMs : 12,
  ...(!s.pluginAssistance && !s.estimatedVideoDelayMs && !s.estimatedInputDelayMs && !s.correctionMs
    ? { estimatedVideoDelayMs: 60, estimatedInputDelayMs: 15 } : {}),
});

type AssistanceStart = { epoch: number; cancelled: boolean; armAttempted: boolean };
const emptySettings = {};

export function MeterAssistance({ state = {}, status, command, captureWindow, editProfile }: VisionWorkspaceProps & { editProfile: (profile?: any) => void }) {
  const saved = state.settings ?? emptySettings;
  const s = status ?? state.status ?? {};
  const session = s.session ?? {};
  const direct = (s.xbox ?? state.xbox)?.direct === true;
  const signal = s.signal ?? {};
  const profile = state.selectedProfile;
  const [config, setConfig] = useState<any>(() => initialConfig(saved));
  const [timing, setTiming] = useState<any>(() => initialTiming(saved));
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState('');
  const [error, setError] = useState('');
  const [copying, setCopying] = useState(false);
  const [copyName, setCopyName] = useState('');
  const profileEpoch = useRef(0);
  const rearmProfile = useRef('');
  const previousProfileId = useRef(profile?.id ?? '');
  const [connectionConfirmed, setConnectionConfirmed] = useState(false);
  const commandRef = useRef(command);
  const lifecycle = useRef({ mounted: false, epoch: 0 });
  const starting = useRef<AssistanceStart | null>(null);
  commandRef.current = command;

  useEffect(() => {
    lifecycle.current.mounted = true;
    lifecycle.current.epoch++;
    return () => {
      lifecycle.current.mounted = false;
      lifecycle.current.epoch++;
      const pending = starting.current;
      if (pending) { pending.cancelled = true; if (pending.armAttempted) void pauseOutput(); }
    };
  }, []);
  useUnsavedChanges(dirty);

  useEffect(() => {
    const profileChanged = previousProfileId.current !== (profile?.id ?? '');
    if (profileChanged) previousProfileId.current = profile?.id ?? '';
    if (dirty && !profileChanged) return;
    if (profileChanged) setDirty(false);
    setConfig(initialConfig(saved));
    setTiming(initialTiming(saved));
  }, [saved, dirty, profile?.id]);

  const locked = !!session.running || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized);
  const working = !!busy || !!s.busy;
  const output = s.output ?? {};
  const calibration = state.assistance ?? {};
  const tracking = Number(output.shotToken) > 0;
  const lastAttempt = tracking ? undefined : s.lastAttempt;
  const receipt = tracking ? undefined : lastAttempt ?? s.lastAction;
  const savedCorrection = saved.feedbackTimingCorrections?.[calibration.key] ?? saved.correctionMs ?? 0;
  const strokeCorrection = session.running && session.modelReady && Number.isFinite(s.ocrEffectiveTimingMs) ? s.ocrEffectiveTimingMs : savedCorrection;
  const diagnostic = s.diagnosticRecording;
  const recordingDiagnostics = !!diagnostic?.isRecording;
  const savingDiagnostics = !!diagnostic && !diagnostic.isRecording && !diagnostic.isFinalized;
  const switchingBlocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording || working || dirty;
  const nativeStats = s.streamTelemetry?.direct;
  const streamStats = nativeStats ?? s.streamTelemetry?.latest;
  const connected = s.controllerConnection?.connected ?? connectionConfirmed;
  const inputMissing = s.controllerConnection?.inputConnected === false;
  const source = s.selectedSourceId ?? state.selectedSourceId;
  const ocr = tracking || (receipt && s.ocrFeedback?.receiptId != null &&
    (s.ocrFeedback.receiptId !== receipt.id || s.ocrFeedback.runId !== receipt.runId)) ? undefined : s.ocrFeedback;
  const backupValidated = receipt && ocr?.receiptId === receipt.id && ocr?.runId === receipt.runId
    ? ocr?.backupOutputValidated : undefined;

  useEffect(() => () => { profileEpoch.current++; cancelStart(); }, [profile?.id, source]);

  async function run(action: string, args?: any) {
    if (lifecycle.current.mounted) { setBusy(action); setError(''); }
    try { return await commandRef.current(action, args); }
    catch (e) { if (lifecycle.current.mounted) setError(e instanceof Error ? e.message : String(e)); throw e; }
    finally { if (lifecycle.current.mounted) setBusy(''); }
  }
  const invoke = (action: string, args?: any) => { void run(action, args).catch(() => {}); };

  async function pauseOutput() {
    try { await run('armedSet', { armed: false }); return true; }
    catch (e) {
      let message = e instanceof Error ? e.message : String(e);
      try { await run('stop'); message += ' Detection stopped to disable assistance.'; }
      catch (stopError) { message += ' Could not stop detection. ' + String(stopError); }
      if (lifecycle.current.mounted) setError(message);
      return false;
    }
  }

  function startOperation() {
    const operation = { epoch: lifecycle.current.epoch, cancelled: false, armAttempted: false };
    starting.current = operation;
    return operation;
  }
  const currentStart = (operation: AssistanceStart) => lifecycle.current.mounted && !operation.cancelled
    && operation.epoch === lifecycle.current.epoch && starting.current === operation;
  function cancelStart() { if (starting.current) starting.current.cancelled = true; }
  function cancelPending() { profileEpoch.current++; cancelStart(); rearmProfile.current = ''; }
  async function pauseAssistance() {
    cancelPending();
    await pauseOutput();
  }
  async function stopPreview() {
    cancelPending();
    try { await run('stop'); } catch { /* shown beside actions */ }
  }
  const edit = (key: string, value: any) => { setConfig((old: any) => ({ ...old, [key]: value })); setDirty(true); };
  const editTiming = (key: string, value: number) => { setTiming((old: any) => ({ ...old, [key]: value })); setDirty(true); };
  function changeActivation(value: string) {
    if (dirty || !profile) edit('activation', value);
    else void save({ ...config, activation: value }, !!session.running).catch(() => {});
  }
  async function save(next = config, restart = false) {
    await run('signalConfigure', { ...meterArguments(next, timing), restart });
    if (lifecycle.current.mounted) { setConfig(next); setDirty(false); }
  }
  async function preview() {
    const operation = startOperation();
    try {
      await save();
      if (currentStart(operation)) await run('start', { loadModel: true });
    } catch { /* shown beside actions */ }
    finally { if (starting.current === operation) starting.current = null; }
  }
  async function connect() {
    try { const result = await run('connectOutput'); if (result?.connected === true) setConnectionConfirmed(true); }
    catch { /* shown beside actions */ }
  }
  async function begin() {
    if (starting.current) return;
    const operation = startOperation();
    try {
      if (!session.running || session.modelReady === false) {
        if (session.running) await run('stop');
        if (!currentStart(operation)) return;
        if (!saved.pluginAssistance?.enabled) await save();
        if (!currentStart(operation)) return;
        operation.armAttempted = true;
        await run('start', { loadModel: true, armed: true });
      } else {
        operation.armAttempted = true;
        await run('armedSet', { armed: true });
      }
      if (!currentStart(operation)) await pauseOutput();
    } catch (e) {
      if (operation.armAttempted && await pauseOutput() && lifecycle.current.mounted)
        setError(e instanceof Error ? e.message : String(e));
    } finally { if (starting.current === operation) starting.current = null; }
  }

  useEffect(() => {
    if (!rearmProfile.current || profile?.id !== rearmProfile.current || !session.running || !session.canArm || output.armed) return;
    rearmProfile.current = '';
    void begin();
  }, [profile?.id, session.running, session.canArm, output.armed]);

  async function switchProfile(id: string) {
    if (!id || id === profile?.id) return;
    const wasArmed = !!output.armed;
    cancelPending();
    const epoch = profileEpoch.current;
    try {
      if (wasArmed && !await pauseOutput()) return;
      if (!lifecycle.current.mounted || profileEpoch.current !== epoch) return;
      rearmProfile.current = wasArmed ? id : '';
      await run('profileSelect', { id, restart: !!session.running });
    } catch { rearmProfile.current = ''; }
  }

  async function duplicateProfile() {
    const trimmed = copyName.trim();
    if (!profile || !trimmed) return;
    const wasArmed = !!output.armed;
    cancelPending();
    const epoch = profileEpoch.current;
    try {
      if (wasArmed && !await pauseOutput()) return;
      if (!lifecycle.current.mounted || profileEpoch.current !== epoch) return;
      const created = await run('profileDuplicate', { id: profile.id, name: trimmed, restart: !!session.running });
      rearmProfile.current = wasArmed && created?.id ? created.id : '';
      setCopying(false);
    } catch { rearmProfile.current = ''; }
  }

  const ready = !!profile?.usesShotMeter && !!source && connected && !inputMissing && !dirty && !s.stopping
    && !(session.running && session.sourceStale) && (!session.running || session.canArm || session.modelReady === false);
  const nextStep = !profile ? 'Choose your shot profile.'
    : !profile.usesShotMeter ? 'Enable the shot meter in this profile and in NBA 2K27.'
    : !source ? (direct ? 'Connect your Xbox above.' : 'Choose a capture source above.')
    : session.sourceStale ? 'Resume the Remote Play stream.'
    : inputMissing ? 'Connect your physical controller.'
    : dirty ? 'Apply or discard your changes to start assistance.'
    : !connected ? 'Connect controller output.'
    : !ready ? session.message || 'Waiting for live capture.' : '';

  function number(label: string, key: string, min: number, max: number, step = 1, info?: string) {
    return <Field key={key} label={label} info={info}>
      <Input type="number" min={min} max={max} step={step} value={config[key]}
        disabled={working || !!output.armed} onChange={e => edit(key, e.target.value === '' ? NaN : +e.target.value)} />
    </Field>;
  }

  const directional = config.inputMode === 'rhythm' && (config.trigger === 'physicalStick' || /^(left|right)(Up|Down|Left|Right)$/.test(config.trigger));
  const activationHelp = config.activation === 'tap'
    ? directional ? 'Push the stick in the assigned direction once. You can center it immediately.' : 'Tap the assigned control once. You can release it immediately.'
    : 'Hold the assigned control through the shot.';

  const captureControl = locked
    ? <Button active={!!session.running} aria-pressed={undefined} disabled={!!s.stopping} onClick={() => void stopPreview()}>{direct ? 'Stop detection' : 'Stop preview'}</Button>
    : <Button active={false} aria-pressed={undefined} disabled={working || !profile?.usesShotMeter || !source} busy={busy === 'start'} onClick={() => void preview()}>{direct ? 'Start detection' : 'Start preview'}</Button>;

  return <div className="page-stack meter-workflow">
    <Card title="Profile presets" description="Switch presets for different modes or jump shots.">
      <div className="meter-profile-row">
        <ProfilePicker
          label="Shot profile"
          value={profile?.id ?? ''}
          disabled={switchingBlocked}
          options={[{ id: '', name: 'Choose a shot profile', disabled: true }, ...(state.profiles ?? [])]}
          onSelect={id => { void switchProfile(id); }}
          onCreate={() => editProfile()}
        />
        <Button disabled={!profile || locked || working || dirty} onClick={() => editProfile(profile)}><Icon name="pencil" size={16} />Edit profile</Button>
        <Button disabled={!profile || switchingBlocked} onClick={() => { setCopyName(suggestedCopyName(profile.name)); setCopying(true); }}><Icon name="copy" size={16} />Duplicate</Button>
        <Field label="Shooting input">
          <Select value={config.inputMode} disabled={locked || working} onValueChange={v => edit('inputMode', v)}>
            <SelectOption value="rhythm">Rhythm · right stick</SelectOption>
            <SelectOption value="button">Shoot button</SelectOption>
          </Select>
        </Field>
        {config.inputMode === 'rhythm' && (
          <Field label="Shot trigger">
            <Select value={config.trigger ?? 'largeRight'} disabled={locked || working} onValueChange={v => edit('trigger', v)}>
              {Object.entries(triggerLabels).map(([value, label]) => <SelectOption key={value} value={value}>{label}</SelectOption>)}
            </Select>
          </Field>
        )}
        <Field label="Shot activation">
          <Select value={config.activation} disabled={working || !!output.armed || !!s.stopping || (!!diagnostic && !diagnostic.isFinalized)} onValueChange={changeActivation}>
            <SelectOption value="tap">{directional ? 'Push once' : 'Tap once'}</SelectOption>
            <SelectOption value="hold">Hold through shot</SelectOption>
          </Select>
        </Field>
        <Field label="Shot Meter Graphic">
          <Select value={config.shotMeterGraphic} disabled={locked || working} onValueChange={v => edit('shotMeterGraphic', v)}>
            <SelectOption value="Curve">Curve</SelectOption>
            <SelectOption value="Arrow 2">Arrow 2</SelectOption>
          </Select>
        </Field>
        <Field label="Shot Meter Size">
          <Select value={config.shotMeterSize} disabled={locked || working} onValueChange={v => edit('shotMeterSize', v)}>
            <SelectOption value="Large">Large</SelectOption>
          </Select>
        </Field>
        <Field label="Shot Meter Placement">
          <Select value={config.shotMeterPlacement} disabled={locked || working} onValueChange={v => edit('shotMeterPlacement', v)}>
            <SelectOption value="To The Side">To The Side</SelectOption>
          </Select>
        </Field>
      </div>
      {config.shotMeterGraphic === 'Arrow 2' && (
        <Notice>Arrow 2 detection uses preview geometry and still needs a real rhythm-shot recording to verify and tune its rising fill and tempo tick.</Notice>
      )}
      {copying && profile && (
        <div className="meter-profile-row meter-copy-row">
          <Field label="New profile name"><Input value={copyName} maxLength={80} autoFocus placeholder="For example, MyCourt, Rec, or Park" onChange={e => setCopyName(e.target.value)} /></Field>
          <Button variant="primary" disabled={switchingBlocked || !copyName.trim()} busy={busy === 'profileDuplicate'} onClick={() => { void duplicateProfile(); }}>Save copy</Button>
          <Button disabled={working} onClick={() => setCopying(false)}>Cancel</Button>
        </div>
      )}
      {profile && (
        <p className="subtle meter-profile-summary">{profile.cameraView} camera · {config.shotMeterGraphic} · {config.shotMeterSize} · {config.shotMeterPlacement} · {profile.usesShotMeter ? 'Meter on' : 'Meter off'}</p>
      )}
      <p className="subtle meter-profile-summary">
        {config.inputMode === 'rhythm' && paddleTriggers.includes(config.trigger) && 'Map the selected paddle to its PC Profile Numpad key in Xbox Accessories. '}
        {activationHelp}
      </p>
    </Card>

    <Card
      title="Xbox stream statistics"
      description={s.xbox?.direct ? 'Studio reads network and decoder statistics from the active Xbox stream.' : 'Enable the statistics overlay in the Xbox app so Studio can read it during window capture.'}
    >
      <div className="stack">
        <StatusText>{s.streamTelemetry?.message || 'Statistics will appear when gameplay capture starts.'}</StatusText>
        {s.streamTelemetryReader && <StatusText>{s.streamTelemetryReader}</StatusText>}
        <MetricGrid columns={4}>
          {([
            [nativeStats?.rttSource === 'ICMP to selected LAN peer' ? 'LAN ping' : nativeStats ? 'ICE RTT' : 'Ping', nativeStats ? nativeStats.rttMs : streamStats?.pingMs, 'ms'],
            ['Jitter', streamStats?.jitterMs, 'ms'],
            ['Decode', streamStats?.decodeMs, 'ms'],
            ['Stream FPS', streamStats?.fps, 'FPS'],
          ] as const).map(([label, value, unit]) => (
            <MetricTile key={label} label={label} value={typeof value !== 'number' ? '—' : `${fmt(value)} ${unit}`} />
          ))}
        </MetricGrid>
        {receipt?.eligibleForFeedback === false && lastAttempt?.outcome !== 'cancelled' && (
          <Notice>{receipt.usedCaptureGapTiming ? 'Video paused during this shot. Timing unchanged.'
            : receipt.usedTimingBackup && backupValidated === true ? 'Backup timing was used. Live timing unchanged.'
            : receipt.usedTimingBackup && backupValidated == null ? 'Backup timing was used.'
            : 'Local output timing was not validated. This shot won’t change your timing.'}</Notice>
        )}
        {lastAttempt?.outcome === 'cancelled' && (
          <Notice>{cancellationMessage(lastAttempt.cancellationReason)} {output.holdingCancelledTriggerShot ? 'Release the shot control to return the stick to neutral.' : 'No successful release was recorded.'}</Notice>
        )}
      </div>
    </Card>

    <div className={direct ? 'meter-layout meter-direct' : 'meter-layout'}>
      {!direct && <GameplayPreview status={s} window={captureWindow} onError={setError} actions={captureControl} />}
      <div className="meter-controls">
        <Card title="Meter assistance" actions={direct ? captureControl : undefined}>
          <div className="stack">
            <div className="meter-readiness" aria-label="Connection readiness">
              <div><span>{direct ? 'Shot detection' : 'Gameplay'}</span><strong>{session.sourceStale ? 'Stream paused' : direct ? (session.running ? 'Running' : 'Off') : session.running ? 'Capture running' : 'Preview stopped'}</strong></div>
              <div>
                <span>Controller output</span>
                {connected ? (
                  <strong className="meter-connected"><Icon name="check" size={17} />Connected</strong>
                ) : (
                  <Button active={false} aria-pressed={undefined} disabled={working || inputMissing} busy={busy === 'connectOutput'} onClick={() => void connect()}>
                    {busy === 'connectOutput' ? 'Connecting…' : 'Connect controller'}
                  </Button>
                )}
              </div>
            </div>
            {direct && session.captureFailed && <Notice tone="danger">{session.message || 'Xbox capture stopped.'}</Notice>}
            {error && <Notice tone="danger">{error}</Notice>}
            {!output.armed && nextStep && <StatusText live>{nextStep}</StatusText>}
            {output.armed ? (
              <div className="stack-sm">
                <StatusText live>Meter assistance is on.</StatusText>
                {output.message && <StatusText>{output.message}</StatusText>}
                <Button active={true} aria-pressed={undefined} onClick={() => void pauseAssistance()}>Pause assistance</Button>
              </div>
            ) : (
              <Button active={false} aria-pressed={undefined} className="meter-primary" disabled={working || !ready}
                busy={busy === 'start' || busy === 'armedSet' || busy === 'signalConfigure'} onClick={() => void begin()}>
                <Icon name="play" size={18} />Start assistance
              </Button>
            )}
            {session.running && profile?.usesShotMeter && config.autoOcrTiming !== false &&
              config.inputMode === 'rhythm' && config.shotMeterGraphic === 'Curve' &&
              Number.isFinite(calibration.minimalGreenSeedMs) && (
              <TimingFeedback latest={s.ocrFeedback} history={s.ocrHistory} profileId={profile.id}
                configurationKey={calibration.key} generation={output.sessionGeneration}
                normalMs={strokeCorrection} seedMs={calibration.minimalGreenSeedMs} />
            )}
            {(ocr?.message || s.ocrHistory?.length > 0) && <div className="meter-ocr-box">
              {ocr?.message && (
                <StatusText>{ocr.message}{ocr.distance || ocr.coverage ? ` [${[ocr.distance, ocr.coverage].filter(Boolean).join(' · ')}]` : ''}</StatusText>
              )}
              {Array.isArray(s.ocrHistory) && s.ocrHistory.length > 0 && (
                <Disclosure title={`Shot feedback log (${s.ocrHistory.length})`}>
                  <div className="meter-ocr-summary">
                    {Object.entries(s.ocrHistory.reduce((acc: any, r: any) => {
                      const key = r.distance || 'Distance unknown';
                      const g = acc[key] ?? { total: 0, excellent: 0, early: 0, late: 0, fast: 0, slow: 0 };
                      g.total++;
                      if (r.timing === 'excellent') g.excellent++;
                      else if (r.timing === 'early' || r.timing === 'slightlyEarly') g.early++;
                      else if (r.timing === 'late' || r.timing === 'slightlyLate') g.late++;
                      if (r.tempo === 'fast' || r.tempo === 'slightlyFast') g.fast++;
                      else if (r.tempo === 'slow' || r.tempo === 'slightlySlow') g.slow++;
                      acc[key] = g;
                      return acc;
                    }, {})).map(([dist, g]: [string, any]) => (
                      <StatusText key={dist}>{dist}: {g.total} shots · {g.excellent} excellent · {g.early} early · {g.late} late · {g.fast} fast · {g.slow} slow</StatusText>
                    ))}
                  </div>
                  {ocr?.rawText && <StatusText>{ocr.rawText}</StatusText>}
                  {s.ocrHistoryPath && <StatusText>Saved to {s.ocrHistoryPath}</StatusText>}
                </Disclosure>
              )}
            </div>}
          </div>
        </Card>
      </div>
    </div>

    <Disclosure title="Detection details" defaultOpen>
      <StatusText>{signal.message || 'Detection runs when you hold the shooting input.'}</StatusText>
      <MetricGrid columns={4} className="meter-results">
        <MetricTile label="Fill" value={`${fmt(signal.progress * 100)}%`} />
        <MetricTile label="Predicted target" value={`${fmt(signal.timeToTargetMs)} ms`} />
        <MetricTile label="Fill velocity" value={signal.continueCommittedAction ? '—' : `${fmt(signal.velocityPerMs * 1000 * 100)}% / s`} />
        <MetricTile label="Samples" value={signal.samples ?? 0} />
        <MetricTile label="Action phase" value={signal.continueCommittedAction
          ? (output.armed ? 'Finishing anchored stroke' : 'Observation only — assistance off')
          : signal.invalidateAttempt ? 'Attempt cancelled'
          : signal.timeToTargetMs != null ? (output.armed ? 'Live forecast' : 'Observation only — assistance off') : 'Observing'} />
        <MetricTile label="Uncertainty" value={signal.continueCommittedAction ? '—' : `${fmt(signal.uncertaintyMs)} ms`} />
        <MetricTile label="Processing" value={`${fmt(signal.processingMs, 2)} ms`} />
        <MetricTile label="Geometry score" value={fmt(signal.confidence, 2)} />
      </MetricGrid>
    </Disclosure>

    <Disclosure title="Diagnostic recording">
      <p className="subtle">
        Each press of the assigned shooting control saves a video starting up to 0.3 seconds before the press. It ends 0.5 seconds after feedback or 4 seconds after the press if feedback is missing.
        {' '}{output.armed ? 'Automatic reversal is on.' : 'Automatic reversal is off. Recording captures observations only.'}
      </p>
      <div className="button-group">
        <Button active={recordingDiagnostics} aria-pressed={undefined}
          disabled={savingDiagnostics || (!recordingDiagnostics && (working || !session.running || !!s.stopping || !!s.training?.isRecording))}
          busy={busy === 'diagnosticStart'} onClick={() => invoke(recordingDiagnostics ? 'diagnosticStop' : 'diagnosticStart')}>
          {recordingDiagnostics ? 'Stop diagnostic recording' : 'Record diagnostics'}
        </Button>
        {diagnostic?.isFinalized && (
          <Button disabled={working} onClick={() => invoke('openDiagnosticFolder')}>Open diagnostic folder</Button>
        )}
      </div>
      {diagnostic && (
        <div className="stack-sm">
          <StatusText live>{diagnostic.message}</StatusText>
          <StatusText>{diagnostic.savedClips ?? 0} clips saved · {diagnostic.storedFrames ?? 0} unique frames saved · {diagnostic.droppedFrames ?? 0} frames skipped</StatusText>
        </div>
      )}
      {diagnostic?.failed && <Notice tone="danger">The diagnostic recording could not finish. Open its folder to inspect any saved evidence.</Notice>}
    </Disclosure>

    {profile?.usesShotMeter && config.inputMode === 'rhythm' && calibration.stickTrajectory && (
      <StickTrajectoryGraph stroke={calibration.stickTrajectory} correctionMs={strokeCorrection} />
    )}

    <Disclosure title="Advanced settings" className="meter-advanced">
      <Toggle
        label="Adjust timing from game feedback"
        checked={config.autoOcrTiming !== false}
        disabled={working || !!output.armed}
        onChange={checked => { const next = { ...config, autoOcrTiming: checked }; setConfig(next); if (profile) void save(next, true).catch(() => {}); }}
      />
      {s.ocrReaderStatus && (
        <StatusText>{s.ocrReaderStatus}{typeof s.ocrEffectiveTimingMs === 'number' ? ` Normal timing correction ${fmt(s.ocrEffectiveTimingMs)} ms.` : ''}</StatusText>
      )}
      <Toggle
        label="Monitor Xbox stream statistics"
        checked={timing.streamTelemetry?.enabled !== false}
        disabled={working || !!output.armed}
        onChange={checked => {
          setTiming((old: any) => ({ ...old, streamTelemetry: { ...meterArguments(config, old).streamTelemetry, enabled: checked } }));
          setDirty(true);
        }}
      />
      {!s.xbox?.direct && (
        <div className="form-grid">
          {(['left', 'top', 'width', 'height'] as const).map(key => (
            <Field key={key} label={`Statistics region ${key} · %`}>
              <Input type="number" min={0} max={100} step={1}
                value={Math.round(meterArguments(config, timing).streamTelemetry.region[key] * 100)}
                disabled={working || !!output.armed}
                onChange={e => {
                  const stats = meterArguments(config, timing).streamTelemetry;
                  setTiming((old: any) => ({ ...old, streamTelemetry: { ...stats, region: { ...stats.region, [key]: +e.target.value / 100 } } }));
                  setDirty(true);
                }} />
            </Field>
          ))}
        </div>
      )}
      <div className="form-grid">
        <Field label="Game build" info="Optional. Use a patch number to keep timing corrections separate after a game update.">
          <Input value={config.gameBuild} maxLength={80} disabled={working || !!output.armed} onChange={e => edit('gameBuild', e.target.value)} />
        </Field>
        {number('Stroke duration · ms', 'strokeDurationMs', 8, 500, 1, 'How fast the virtual right stick flips from down to up for a rhythm shot. Lower = faster tempo; higher = slower tempo.')}
        {number('Timing anchor · axis fraction', 'anchorFraction', 0, 1, 0.05, 'Point along the stick flip that counts as your release timing point (0.5 = center crossing; 0.85 = near full-up).')}
        {number('Full-up hold · ms', 'upHoldMs', 0, 500, 1, 'How long the virtual stick stays held at full-up after flipping so NBA 2K27 reliably registers the finish.')}
        {config.activation === 'hold' && number('Hold qualification · ms', 'holdMs', 0, 250, 1, 'How long you must hold the assigned shot control before meter tracking starts.')}
        {number('Target fill', 'targetProgress', 0.7, 1.1, 0.01, 'How full the shot meter reaches (for example, 0.75 = 75%) before triggering the reversal so it finishes inside the green window after stream delay.')}
        <Field label="Stroke curve" info="How the stick moves during the flip. Linear moves at constant speed; Smooth eases in and out like a thumbstick motion.">
          <Select value={config.smoothStroke ? 'smooth' : 'linear'} disabled={working || !!output.armed} onValueChange={v => edit('smoothStroke', v === 'smooth')}>
            <SelectOption value="linear">Linear</SelectOption>
            <SelectOption value="smooth">Smooth</SelectOption>
          </Select>
        </Field>
        {([
          ['estimatedVideoDelayMs', 'Video delay estimate · ms', 'Estimated time between NBA 2K27 rendering a frame on Xbox and it appearing on your PC screen (typically 50–80 ms on Remote Play).'],
          ['estimatedInputDelayMs', 'Input delay estimate · ms', 'Estimated time for a controller command from Studio to reach NBA 2K27 on this Remote Play setup.'],
          ['correctionMs', 'Timing correction · ms', 'Fine-tune release offset in milliseconds. Negative values (for example, -5) release earlier to fix Late; positive values release later to fix Early.'],
          ['tempoCorrectionMs', 'Tempo correction · ms', 'Fine-tune live stick-flip duration offset in milliseconds. Positive values slow a Fast flip; negative values speed up a Slow flip.'],
          ['maximumUncertaintyMs', 'Maximum uncertainty · ms', 'Largest prediction error in milliseconds allowed before releasing. Lower is stricter; higher tolerates noisier streams.'],
          ['minimumConfidence', 'Minimum geometry score', 'Minimum visual match score (0–1) needed to trust that the detected bar on screen is actually the NBA 2K27 shot meter.'],
        ] as const).map(([key, label, info]) => (
          <Field key={key} label={label} info={info}>
            <Input type="number"
              min={key === 'correctionMs' ? -1000 : key === 'tempoCorrectionMs' ? -200 : 0}
              max={key === 'minimumConfidence' ? 1 : key === 'tempoCorrectionMs' ? 200 : 1000}
              step={key === 'minimumConfidence' ? 0.05 : 1}
              value={timing[key] ?? 0} disabled={working || !!output.armed}
              onChange={e => editTiming(key, e.target.value === '' ? NaN : +e.target.value)} />
          </Field>
        ))}
        {config.inputMode === 'button' && (
          <Field label="Shoot button" info="Xbox controller button Studio holds and releases when Shooting input is set to Shoot button.">
            <Select value={timing.shootButton ?? 'x'} disabled={working || !!output.armed}
              onValueChange={v => { setTiming((old: any) => ({ ...old, shootButton: v })); setDirty(true); }}>
              {[['x', 'X'], ['y', 'Y'], ['a', 'A'], ['b', 'B'], ['leftBumper', 'LB'], ['rightBumper', 'RB']].map(([value, label]) => (
                <SelectOption key={value} value={value}>{label}</SelectOption>
              ))}
            </Select>
          </Field>
        )}
      </div>
      <div className="vision-divider" />
      <h3>Meter appearance &amp; gameplay viewport</h3>
      <div className="form-grid">
        {number('Acquisition window · ms', 'acquisitionWindowMs', 100, 3000, 1, 'Maximum time after pressing shot input that Studio keeps scanning for the shot meter to appear.')}
        {number('Target red', 'targetRed', 0, 255, 1, 'Expected red channel (0–255) of the shot meter bar color used for visual matching.')}
        {number('Target green', 'targetGreen', 0, 255, 1, 'Expected green channel (0–255) of the shot meter bar color used for visual matching.')}
        {number('Target blue', 'targetBlue', 0, 255, 1, 'Expected blue channel (0–255) of the shot meter bar color used for visual matching.')}
        {number('Hue tolerance · degrees', 'colorToleranceDegrees', 5, 60, 1, 'How far (in hue degrees) pixels may differ from the target meter color and still count. Higher handles dimmer courts; lower rejects background noise.')}
        {([
          ['left', 'Left edge of the gameplay area inside the captured window (0–1 fraction) so black bars or browser tabs are ignored.'],
          ['top', 'Top edge of the gameplay area inside the captured window (0–1 fraction) so title bars or browser chrome are ignored.'],
          ['width', 'Width of the gameplay area inside the captured window (0–1 fraction).'],
          ['height', 'Height of the gameplay area inside the captured window (0–1 fraction).'],
        ] as const).map(([key, info]) => (
          <Field key={key} label={`Gameplay ${key} · fraction`} info={info}>
            <Input type="number" min={0} max={1} step={0.01} value={config.viewport[key]}
              disabled={working || !!output.armed} onChange={e => edit('viewport', { ...config.viewport, [key]: +e.target.value })} />
          </Field>
        ))}
      </div>
      <div className="button-group">
        <Button variant="primary" disabled={working || !!output.armed || !profile || !dirty} busy={busy === 'signalConfigure'}
          onClick={() => { void save(config, true).catch(() => {}); }}>Apply settings</Button>
        {dirty && (
          <Button disabled={working} onClick={() => setDirty(false)}>Discard changes</Button>
        )}
      </div>
    </Disclosure>
  </div>;
}
