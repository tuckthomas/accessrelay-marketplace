import {
  React, useEffect, useRef, useState, Button, Card, Disclosure, Field, GameplayPreview, Icon,
  Input, MetricGrid, MetricTile, Notice, ProfilePicker, Select, SelectOption, StatusText,
  Toggle, useUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { StickTrajectoryGraph } from './StickTrajectory.js';
import { ShotDistribution } from './ShotDistribution.js';
import { milliseconds, TimingFeedback } from './TimingFeedback.js';
import {
  GAME_MODES, findGameMode, initialConfig, initialTiming, isDirectionalTrigger, meterArguments,
  meterDefaults, triggerLabels,
} from './ShotProfile.js';

export { meterArguments, meterDefaults };

function cancellationMessage(reason?: string | null) {
  const detail = reason?.trim();
  if (!detail) return 'Attempt cancelled.';
  return `Attempt cancelled: ${detail}${/[.!?]$/.test(detail) ? '' : '.'}`;
}

const fmt = (v: unknown, digits = 1) => typeof v === 'number' && Number.isFinite(v) ? v.toFixed(digits) : '—';

type AssistanceStart = { epoch: number; cancelled: boolean; armAttempted: boolean };
const emptySettings = {};
// Matches the plugin's defaults, which apply until a choice is saved.
const noticeDefaults = { enabled: true, missAdjusted: true, excellentAdjusted: true, missHeld: false, excellentHeld: false };
type NoticeKey = keyof typeof noticeDefaults;
const noticeEvents: readonly [NoticeKey, string, string][] = [
  ['missAdjusted', 'Missed shot, timing changed', 'An Early or Late result that moved your timing.'],
  ['excellentAdjusted', 'Excellent shot, timing changed', 'An Excellent that finished far enough from the top to move your timing.'],
  ['missHeld', 'Missed shot, timing kept', 'An Early or Late result that did not move your timing yet.'],
  ['excellentHeld', 'Excellent shot, timing kept', 'An Excellent that needed no change.'],
];
const maxMissCount = 2_147_483_647; // The plugin stores this as an Int32.
const preferenceKeys = ['consecutiveMissesRequired', 'poseDetection', 'poseMeterSearch', 'poseShotGrouping'] as const;
const humanizationKeys = [
  'strokeCurve', 'humanizationEnabled', 'jitterDistribution', 'timingJitterMs', 'tempoJitterMs',
  'fatTailProbability', 'axisDriftMinPercent', 'axisDriftMaxPercent', 'microTremorPercent', 'contextualDrift',
] as const;
const curveOptions: readonly [string, string][] = [
  ['linear', 'Linear'],
  ['smoothstep', 'Smoothstep'],
  ['cubicEaseInOut', 'Cubic ease in-out'],
  ['cubicBezier', 'Cubic Bezier'],
  ['smootherstep', 'Smootherstep'],
];
type PluginPreferences = Pick<typeof meterDefaults, Exclude<typeof preferenceKeys[number], 'consecutiveMissesRequired'>> & {
  consecutiveMissesRequired: number | '';
};

export function MeterAssistance({ state = {}, status, command, captureWindow, editProfile, onStarting }: VisionWorkspaceProps & {
  editProfile: (profile?: any) => void; onStarting?: (starting: boolean) => void;
}) {
  const saved = state.settings ?? emptySettings;
  const s = status ?? state.status ?? {};
  const session = s.session ?? {};
  const direct = (s.xbox ?? state.xbox)?.direct === true;
  const signal = s.signal ?? {};
  const profile = state.selectedProfile;
  const [config, setConfig] = useState<any>(() => initialConfig(saved, state.assistance));
  const [timing, setTiming] = useState<any>(() => initialTiming(saved));
  const [dirty, setDirty] = useState(false);
  // Save only changed preferences while a session is running. Game edits stay separate.
  const [draft, setDraft] = useState<Partial<PluginPreferences>>({});
  const hasDraft = Object.keys(draft).length !== 0;
  const [busy, setBusy] = useState('');
  const [error, setError] = useState('');
  const [startingDiagnostics, setStartingDiagnostics] = useState(false);
  const [diagnosticError, setDiagnosticError] = useState('');
  const savedNotices = state.assistance?.gameSettings?.shotNotices;
  const [notices, setNotices] = useState<typeof noticeDefaults>({ ...noticeDefaults, ...savedNotices });
  const [wholeGame, setWholeGame] = useState(true);
  const [copying, setCopying] = useState(false);
  const profileEpoch = useRef(0);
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
  useUnsavedChanges(dirty || hasDraft);

  useEffect(() => {
    const profileChanged = previousProfileId.current !== (profile?.id ?? '');
    if (profileChanged) previousProfileId.current = profile?.id ?? '';
    if (dirty && !profileChanged) return;
    if (profileChanged) { setDirty(false); setDraft({}); }
    setConfig(initialConfig(saved, state.assistance));
    setTiming(initialTiming(saved));
  }, [saved, state.assistance, dirty, profile?.id]);

  useEffect(() => { setNotices({ ...noticeDefaults, ...savedNotices }); }, [savedNotices]);

  const locked = !!session.running || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized);
  const working = !!busy || !!s.busy;
  const output = s.output ?? {};
  const calibration = state.assistance ?? {};
  const tuning = config.autoOcrTiming !== false;
  // The saved choice waits while assistance is off, so nothing tunes unseen.
  const tuningActive = !!profile?.usesShotMeter && !!output.armed && tuning;
  const liveTuning = !!state.supportsFeedbackTuning && !!saved.pluginAssistance?.enabled;
  const livePreferences = !!state.supportsFeedbackPreferences && !!saved.pluginAssistance?.enabled && !!calibration.key;
  const preset = saved.pluginAssistance?.timingPresets?.[calibration.key];
  const tracking = Number(output.shotToken) > 0;
  const lastAttempt = tracking ? undefined : s.lastAttempt;
  const receipt = tracking ? undefined : lastAttempt ?? s.lastAction;
  const savedCorrection = saved.feedbackTimingCorrections?.[calibration.key] ?? saved.correctionMs ?? 0;
  const strokeCorrection = session.running && session.modelReady && Number.isFinite(s.ocrEffectiveTimingMs) ? s.ocrEffectiveTimingMs : savedCorrection;
  const diagnostic = s.diagnosticRecording;
  const recordingDiagnostics = !!diagnostic?.isRecording;
  // Older Studio versions save shot clips only.
  const game = s.gameRecording;
  const recordingGame = !!game?.current && !game.current.isFinished;
  const diagnosticsOn = recordingDiagnostics || (recordingGame && !!game.forDiagnostics && game.current.isRecording);
  const savingDiagnostics = !!diagnostic && !diagnostic.isRecording && !diagnostic.isFinalized;
  const { consecutiveMissesRequired: missCount, poseDetection, poseMeterSearch, poseShotGrouping } = { ...config, ...draft };
  const validCount = Number.isInteger(missCount) && missCount >= 1 && missCount <= maxMissCount;
  const savedPreferences = dirty ? initialConfig(saved, state.assistance) : null;
  const preferencesChanged = !livePreferences && !!savedPreferences && preferenceKeys.some(key => config[key] !== savedPreferences[key]);
  const humanizationChanged = !!savedPreferences && humanizationKeys.some(key => config[key] !== savedPreferences[key]);
  const driftInvalid = !Number.isFinite(config.axisDriftMinPercent) || !Number.isFinite(config.axisDriftMaxPercent)
    || config.axisDriftMinPercent < 0 || config.axisDriftMaxPercent > 20 || config.axisDriftMinPercent > config.axisDriftMaxPercent;
  const jitterInvalid = !Number.isFinite(config.timingJitterMs) || config.timingJitterMs < 0 || config.timingJitterMs > 15
    || !Number.isFinite(config.tempoJitterMs) || config.tempoJitterMs < 0 || config.tempoJitterMs > 15
    || !Number.isFinite(config.fatTailProbability) || config.fatTailProbability < 0 || config.fatTailProbability > 0.25
    || !Number.isFinite(config.microTremorPercent) || config.microTremorPercent < 0 || config.microTremorPercent > 5
    || !Number.isFinite(config.contextualDrift) || config.contextualDrift < 0 || config.contextualDrift > 1;
  const preferencesBlocked = !profile ? 'Choose a shot profile to change these settings.'
    : livePreferences ? ''
    : recordingDiagnostics || savingDiagnostics || s.training?.isRecording ? 'Finish recording to change these settings.'
    : output.armed ? 'Pause auto-assistance to change these settings.' : '';
  const savingLocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording;
  const preferencesDisabled = working || !!s.stopping || !!preferencesBlocked;
  const noticesDisabled = working || !!s.stopping || !profile || !livePreferences;
  const cannotApply = working || savingLocked || !profile || !dirty || (!livePreferences && !validCount)
    || driftInvalid || jitterInvalid || (preferencesChanged && !!preferencesBlocked);
  const switchingBlocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording || working || dirty || hasDraft;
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
  function cancelPending() { profileEpoch.current++; cancelStart(); }
  async function pauseAssistance() {
    cancelPending();
    await pauseOutput();
  }
  async function toggleDiagnostics() {
    if (diagnosticsOn) {
      await run('diagnosticStop').catch(() => {});
      return;
    }
    // Recording only observes. It never waits for other actions or changes a running session,
    // and it uses the saved settings, so unsaved edits stay as they are.
    setStartingDiagnostics(true); setDiagnosticError('');
    try {
      if (!session.running && !working) {
        const analyze = !!profile?.usesShotMeter;
        if (analyze && !saved.pluginAssistance?.enabled) await save();
        await run('start', { loadModel: analyze, armed: false });
      }
      await commandRef.current('diagnosticStart', game && wholeGame
        ? { wholeGame: true, context: { gameMode: saved.pluginAssistance?.gameMode ?? null } } : undefined);
    } catch (e) {
      if (lifecycle.current.mounted) { setError(''); setDiagnosticError(e instanceof Error ? e.message : String(e)); }
    } finally { if (lifecycle.current.mounted) setStartingDiagnostics(false); }
  }
  const edit = (key: string, value: any) => { setConfig((old: any) => ({ ...old, [key]: value })); setDirty(true); };
  const editTiming = (key: string, value: number) => { setTiming((old: any) => ({ ...old, [key]: value })); setDirty(true); };
  async function save(next = config, restart = false) {
    await run('signalConfigure', { ...meterArguments(next, timing), restart, stopDetection: !restart });
    if (lifecycle.current.mounted) { setConfig(next); setDirty(false); }
  }
  function editPreference<K extends keyof PluginPreferences>(key: K, value: PluginPreferences[K]) {
    if (!livePreferences) return edit(key, value);
    setDraft(old => {
      const next = { ...old, [key]: value };
      if (value === config[key]) delete next[key];
      return next;
    });
  }
  async function applyPreferences() {
    if (!livePreferences || !profile || !validCount || !hasDraft) return;
    try {
      await run('feedbackTuningSet', { profileId: profile.id, configurationKey: calibration.key, preferences: draft });
      if (lifecycle.current.mounted && previousProfileId.current === profile.id) {
        setConfig((old: any) => ({ ...old, ...draft }));
        setDraft({});
      }
    } catch { /* Keep the draft for retry or discard. */ }
  }
  async function changeTuning(enabled: boolean) {
    const epoch = profileEpoch.current;
    try {
      await run('feedbackTuningSet', { profileId: profile.id, configurationKey: calibration.key, enabled });
      if (lifecycle.current.mounted && epoch === profileEpoch.current)
        setConfig((old: any) => ({ ...old, autoOcrTiming: enabled }));
    } catch { /* Keep the last saved setting and show the host error. */ }
  }
  async function changeNotice(key: NoticeKey, on: boolean) {
    try {
      await run('feedbackTuningSet', { profileId: profile.id, configurationKey: calibration.key, preferences: { shotNotices: { [key]: on } } });
      if (lifecycle.current.mounted) setNotices((old: typeof noticeDefaults) => ({ ...old, [key]: on }));
    } catch { /* Keep the last saved choice and show the host error. */ }
  }
  async function connect() {
    try { const result = await run('connectOutput'); if (result?.connected === true) setConnectionConfirmed(true); }
    catch { /* shown beside actions */ }
  }
  async function begin() {
    if (starting.current) return;
    const operation = startOperation();
    onStarting?.(true);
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
    } finally { if (starting.current === operation) starting.current = null; onStarting?.(false); }
  }

  async function switchProfile(id: string) {
    if (!id || id === profile?.id) return;
    cancelPending();
    // Studio turns assistance back on afterwards if it was on. Pausing it here would hide that.
    await run('profileSelect', { id, restart: !!session.running }).catch(() => {});
  }

  async function duplicateProfile() {
    if (!profile) return;
    cancelPending();
    try {
      await run('profileDuplicate', { id: profile.id, name: profile.name, restart: !!session.running });
      if (lifecycle.current.mounted) setCopying(false);
    } catch { /* Keep the copy open for retry. */ }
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
        disabled={working || savingLocked} onChange={e => edit(key, e.target.value === '' ? NaN : +e.target.value)} />
    </Field>;
  }

  const directional = isDirectionalTrigger(config.inputMode, config.trigger ?? 'largeRight');
  const activationLabel = config.activation === 'tap'
    ? (directional ? 'Push once' : 'Tap once')
    : 'Hold through shot';
  const inputLabel = config.inputMode === 'rhythm'
    ? `Rhythm (${triggerLabels[config.trigger ?? 'largeRight'] ?? config.trigger})`
    : `Button (${String(timing.shootButton ?? 'x').toUpperCase()})`;

  const activeGameMode = findGameMode(config.gameMode) ?? GAME_MODES[0];
  const modeOffsets = state.assistance?.gameSettings?.modeTimingOffsets ?? {};
  const activeModeBaseline = modeOffsets[activeGameMode.id];

  const settingsActions = dirty && profile && (
    <div className="button-group meter-game-actions">
      <Button variant="primary" disabled={cannotApply} busy={busy === 'signalConfigure'}
        onClick={() => { void save(config, false).catch(() => {}); }}>Apply settings</Button>
      <Button disabled={working} onClick={() => setDirty(false)}>Discard changes</Button>
    </div>
  );

  return <div className="page-stack meter-workflow">
    <Card title="Meter assistance" description={profile ? `Shot profile · ${profile.name}` : undefined}>
      <div className="stack">
        <div className="meter-shot-controls" role="group" aria-label="Shot controls">
          <Toggle label="Auto-assistance" checked={!!output.armed}
            description={output.armed ? 'On. Releases your shot using the current timing.'
              : busy === 'start' || busy === 'armedSet' ? 'Updating assistance…'
              : 'Off. Turn on to time your release when you press the shot control.'}
            disabled={!output.armed && (working || !ready)}
            onChange={enabled => { if (enabled) void begin(); else void pauseAssistance(); }} />
          <Toggle label="Auto-tune shot timing" checked={tuningActive}
            description={!profile?.usesShotMeter ? 'Requires a profile with the shot meter on.'
              : !output.armed ? 'Off until auto-assistance is on. Your timings stay as they are.'
              : !liveTuning ? 'Update Studio to change this setting during play.'
              : tuning ? 'On. Automatically saves each timing adjustment for this profile and shot type.'
              : `Off. Keeps your saved timings. Normal timing is ${milliseconds(strokeCorrection)} ms.`}
            disabled={!profile?.usesShotMeter || !output.armed || working || !!s.stopping || !liveTuning}
            onChange={enabled => void changeTuning(enabled)} />
        </div>
        {error && <Notice tone="danger">{error}</Notice>}
        {!output.armed && nextStep && <StatusText live>{nextStep}</StatusText>}
        {output.armed && output.message && <StatusText>{output.message}</StatusText>}
      </div>
    </Card>

    <Card title="Plugin settings" description={preferencesBlocked || 'Changes apply to this profile starting with the next shot.'}>
      <div className="stack">
        <Field label="Consecutive misses required" className="meter-miss-count"
          info="Auto-tuning counts consecutive Early or Late results separately for each timing group in this profile."
          hint={missCount > maxMissCount ? 'Enter a value no higher than 2,147,483,647.'
            : !validCount ? 'Enter a whole number of at least 1.'
            : 'Set to 1 to adjust on the first eligible miss. Once the count is reached, each matching miss can adjust timing until the fill stops at the top or the direction changes.'}>
          <Input type="number" required min={1} max={maxMissCount} step={1} aria-invalid={!validCount}
            value={missCount} disabled={preferencesDisabled}
            onChange={e => editPreference('consecutiveMissesRequired', e.target.value === '' ? '' : e.target.valueAsNumber)} />
        </Field>
        <div className="meter-shot-controls" role="group" aria-label="Pose settings">
          <Toggle label="Pose detection" checked={poseDetection} disabled={preferencesDisabled}
            description={!poseDetection ? 'Off. Your pose settings are saved for when you turn detection back on.'
              : !poseMeterSearch && !poseShotGrouping ? 'Diagnostics only. Pose data has no effect on shot timing or meter search.'
              : 'Tracks the shooter’s movement at the start of each rhythm shot.'}
            onChange={value => editPreference('poseDetection', value)} />
          <Toggle label="Use pose to find the meter" checked={poseDetection && poseMeterSearch}
            disabled={preferencesDisabled || !poseDetection}
            description="Search near the shooter first, then widen the search if the meter is missing."
            onChange={value => editPreference('poseMeterSearch', value)} />
          <Toggle label="Use pose for shot timing" checked={poseDetection && poseShotGrouping}
            disabled={preferencesDisabled || !poseDetection}
            description="Use movement, catches and defensive pressure to choose the shot’s timing group."
            onChange={value => editPreference('poseShotGrouping', value)} />
        </div>
      </div>
      {livePreferences && hasDraft && (
        <div className="button-group meter-game-actions">
          <Button variant="primary" disabled={preferencesDisabled || !validCount}
            busy={busy === 'feedbackTuningSet'} onClick={() => void applyPreferences()}>Apply settings</Button>
          <Button disabled={working} onClick={() => setDraft({})}>Discard changes</Button>
        </div>
      )}
      {preferencesChanged && settingsActions}
    </Card>

    <Card title="Game settings" description="NBA 2K27 settings shared across all shot profiles.">
      <div className="meter-game-grid">
        <Field label="Gamertag" info="Exact displayed text and capitalization across all shot profiles for automatic capture setup. Some game modes show the build's Last Name instead, which you set in Edit profile.">
          <Input value={config.gamertag ?? ''} maxLength={32} disabled={savingLocked || working} placeholder="Displayed gamertag"
            onChange={e => edit('gamertag', e.target.value)} />
        </Field>
        <Field label="Game mode" info="Keeps latency baselines isolated per venue (CrewHQ, Theater, REC, MyCAREER) while sharing your jumper deltas.">
          <Select value={activeGameMode.id} disabled={savingLocked || working} onValueChange={v => edit('gameMode', v)}>
            {GAME_MODES.map(mode => (
              <SelectOption key={mode.id} value={mode.id}>{mode.label}</SelectOption>
            ))}
          </Select>
        </Field>
        <Field label="Shot Meter Graphic" info="Match your NBA 2K27 Shot Meter Graphic setting. Curve is currently supported.">
          <Select value={config.shotMeterGraphic} disabled={savingLocked || working} onValueChange={v => edit('shotMeterGraphic', v)}>
            <SelectOption value="Curve">Curve</SelectOption>
          </Select>
        </Field>
        <Field label="Shot Meter Size" info="Match your NBA 2K27 Shot Meter Size setting. Large is currently supported.">
          <Select value={config.shotMeterSize} disabled={savingLocked || working} onValueChange={v => edit('shotMeterSize', v)}>
            <SelectOption value="Large">Large</SelectOption>
          </Select>
        </Field>
        <Field label="Shot Meter Placement" info="Match your NBA 2K27 Shot Meter Placement setting. To The Side is currently supported.">
          <Select value={config.shotMeterPlacement} disabled={savingLocked || working} onValueChange={v => edit('shotMeterPlacement', v)}>
            <SelectOption value="To The Side">To The Side</SelectOption>
          </Select>
        </Field>
      </div>
      {config.shotMeterGraphic === 'Arrow 2' && (
        <Notice>Arrow 2 detection uses preview geometry and still needs a real rhythm-shot recording to verify and tune its rising fill and tempo tick.</Notice>
      )}
      {!preferencesChanged && !humanizationChanged && settingsActions}
    </Card>

    <Card title="Shot notifications" description={!profile ? 'Choose a shot profile to change these settings.'
      : !livePreferences ? 'Turn on auto-assistance once with this profile to change these settings.'
      : 'Messages over the game in the native player. These choices save right away and apply to every shot profile.'}>
      <div className="meter-shot-controls" role="group" aria-label="Shot notifications">
        <Toggle label="Show shot notifications" checked={notices.enabled} disabled={noticesDisabled}
          description="Shows the result, the gap from the top of the meter and your timing before and after."
          onChange={on => void changeNotice('enabled', on)} />
        {noticeEvents.map(([key, label, description]) => (
          <Toggle key={key} label={label} description={description} checked={notices.enabled && notices[key]}
            disabled={noticesDisabled || !notices.enabled} onChange={on => void changeNotice(key, on)} />
        ))}
      </div>
    </Card>

    <Card title="Profile presets" description="Switch presets for different builds, modes, or jump shots.">
      <div className="meter-profile-row">
        <ProfilePicker
          label="Shot profile"
          value={profile?.id ?? ''}
          disabled={switchingBlocked}
          options={[{ id: '', name: 'Choose a shot profile', disabled: true }, ...(state.profiles ?? [])]}
          onSelect={id => { void switchProfile(id); }}
          onCreate={() => editProfile()}
        />
        <Button disabled={!profile || savingLocked || working || dirty || hasDraft} onClick={() => editProfile(profile)}><Icon name="pencil" size={16} />Edit profile</Button>
        <Button disabled={!profile || switchingBlocked} onClick={() => setCopying(true)}><Icon name="copy" size={16} />Duplicate</Button>
      </div>
      {copying && profile && (
        <div className="meter-profile-row meter-copy-row">
          <p className="subtle">Duplicate <strong>{profile.name}</strong>?</p>
          <Button variant="primary" disabled={switchingBlocked} busy={busy === 'profileDuplicate'} onClick={() => { void duplicateProfile(); }}>Save copy</Button>
          <Button disabled={working} onClick={() => setCopying(false)}>Cancel</Button>
        </div>
      )}
      {profile && (
        <p className="subtle meter-profile-summary">{activeGameMode.label} ({activeGameMode.isOnline ? 'Online' : 'Offline'}) · {profile.cameraView} camera · {inputLabel} · {activationLabel} · {profile.usesShotMeter ? 'Meter on' : 'Meter off'}</p>
      )}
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
      {!direct && <GameplayPreview status={s} window={captureWindow} onError={setError} />}
      <div className="meter-controls">
        <Card title="Detection and feedback">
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
            {session.running && profile?.usesShotMeter &&
              config.inputMode === 'rhythm' && config.shotMeterGraphic === 'Curve' &&
              Number.isFinite(calibration.minimalGreenSeedMs) && (
              <TimingFeedback latest={s.ocrFeedback} history={s.ocrHistory} profileId={profile.id}
                configurationKey={calibration.key} generation={output.sessionGeneration}
                normalMs={strokeCorrection} seedMs={calibration.minimalGreenSeedMs}
                tuning={tuningActive} savedMinimalMs={preset?.minimalGreen} />
            )}
            {(ocr?.message || s.ocrHistory?.length > 0) && <div className="meter-ocr-box">
              {ocr?.message && (ocr.autoTuneEnabled ?? true) === tuning && (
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

    <ShotDistribution
      history={s.ocrHistory}
      historyPath={s.ocrHistoryPath}
      profileId={profile?.id}
      command={command}
      supportsHistoryRead={!!state.supportsFeedbackHistory}
    />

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
        <Button active={diagnosticsOn} aria-pressed={undefined}
          busy={startingDiagnostics}
          onClick={() => void toggleDiagnostics()}>
          {diagnosticsOn ? 'Stop diagnostic recording' : 'Record diagnostics'}
        </Button>
        {diagnostic?.isFinalized && (
          <Button disabled={working} onClick={() => invoke('openDiagnosticFolder')}>Open diagnostic folder</Button>
        )}
      </div>
      {game && <>
        <Toggle label="Also record the whole game" checked={wholeGame} disabled={diagnosticsOn || startingDiagnostics} onChange={setWholeGame} />
        <StatusText>Uses about 11.5 GB an hour from an Xbox. Open or delete recordings on the Capture page.</StatusText>
        {recordingGame && <StatusText live>Whole game: {game.current.message} {Math.floor(game.current.seconds / 60)} min · {(game.current.bytes / 1e9).toFixed(1)} GB</StatusText>}
        {!recordingGame && game.forDiagnostics && game.current && <StatusText tone={game.current.failed ? 'danger' : 'muted'}>Whole game: {game.current.message}</StatusText>}
      </>}
      {diagnosticError && <Notice tone="danger">{diagnosticError}</Notice>}
      {diagnostic && (
        <div className="stack-sm">
          <StatusText live>{diagnostic.message}</StatusText>
          <StatusText>{diagnostic.savedClips ?? 0} clips saved · {diagnostic.storedFrames ?? 0} unique frames saved · {diagnostic.droppedFrames ?? 0} frames skipped</StatusText>
        </div>
      )}
      {diagnostic?.failed && <Notice tone="danger">The diagnostic recording could not finish. Open its folder to inspect any saved evidence.</Notice>}
    </Disclosure>

    {profile?.usesShotMeter && config.inputMode === 'rhythm' && (
      <Card
        title="Input humanization & curve easing"
        description="Shape stick acceleration and add biological timing, tempo, micro-tremor, and horizontal drift around your target."
      >
        <div className="stack">
          <div className="nba-humanization-grid">
            <Field label="Stroke curve easing" info="Controls how virtual right-stick velocity ramps up and tapers off during the flick.">
              <Select
                value={config.strokeCurve ?? (config.smoothStroke ? 'smoothstep' : 'linear')}
                disabled={working || savingLocked}
                onValueChange={v => { setConfig((old: any) => ({ ...old, strokeCurve: v, smoothStroke: v !== 'linear' })); setDirty(true); }}
              >
                {curveOptions.map(([value, label]) => (
                  <SelectOption key={value} value={value}>{label}</SelectOption>
                ))}
              </Select>
            </Field>
            <Field label="Jitter distribution" info="Gaussian produces a natural bell curve with occasional late outliers. Uniform produces a flat box shape.">
              <Select
                value={config.jitterDistribution ?? 'gaussian'}
                disabled={working || savingLocked || !config.humanizationEnabled}
                onValueChange={v => edit('jitterDistribution', v)}
              >
                <SelectOption value="gaussian">Gaussian bell curve (biological)</SelectOption>
                <SelectOption value="uniform">Uniform flat (legacy)</SelectOption>
              </Select>
            </Field>
          </div>

          <Toggle
            label="Enable input humanization"
            description="Applies fresh OS-entropy timing jitter, tempo jitter, X-axis wobble, micro-tremor, and contextual drift per shot."
            checked={!!config.humanizationEnabled}
            disabled={working || savingLocked}
            onChange={checked => edit('humanizationEnabled', checked)}
          />

          <div className="nba-humanization-grid">
            <Field label="Timing jitter · ±ms" info="Offset around the release anchor (typical 2–4 ms). Stays inside your green window while breaking up identical timestamps.">
              <Input type="number" min={0} max={15} step={0.5}
                value={config.timingJitterMs}
                disabled={working || savingLocked || !config.humanizationEnabled}
                onChange={e => edit('timingJitterMs', e.target.value === '' ? NaN : +e.target.value)} />
            </Field>
            <Field label="Tempo jitter · ±ms" info="Offset applied to the upward flick duration, correlated with timing when contextual drift is active.">
              <Input type="number" min={0} max={15} step={0.5}
                value={config.tempoJitterMs}
                disabled={working || savingLocked || !config.humanizationEnabled}
                onChange={e => edit('tempoJitterMs', e.target.value === '' ? NaN : +e.target.value)} />
            </Field>
            <Field label="Fat-tail outlier chance · %" info="Probability of an occasional wider late-biased spike mimicking nerves, fatigue, or a late closeout. Ignored by auto-tuning.">
              <Input type="number" min={0} max={25} step={1}
                value={Math.round((config.fatTailProbability ?? 0) * 100)}
                disabled={working || savingLocked || !config.humanizationEnabled || config.jitterDistribution === 'uniform'}
                onChange={e => edit('fatTailProbability', e.target.value === '' ? NaN : +e.target.value / 100)} />
            </Field>
            <Field label="X-axis drift min · %" info="Minimum horizontal stick wobble left or right mid-flick (typical 2–8%).">
              <Input type="number" min={0} max={20} step={0.5}
                aria-invalid={driftInvalid}
                value={config.axisDriftMinPercent}
                disabled={working || savingLocked || !config.humanizationEnabled}
                onChange={e => edit('axisDriftMinPercent', e.target.value === '' ? NaN : +e.target.value)} />
            </Field>
            <Field label="X-axis drift max · %" info="Maximum horizontal stick wobble left or right mid-flick."
              hint={driftInvalid ? 'Max must be between Min and 20%.' : undefined}>
              <Input type="number" min={0} max={20} step={0.5}
                aria-invalid={driftInvalid}
                value={config.axisDriftMaxPercent}
                disabled={working || savingLocked || !config.humanizationEnabled}
                onChange={e => edit('axisDriftMaxPercent', e.target.value === '' ? NaN : +e.target.value)} />
            </Field>
            <Field label="Micro-tremor · %" info="Per-sample stick friction and thumb micro-tremor overlaid along the flick to break smooth velocity derivatives.">
              <Input type="number" min={0} max={5} step={0.1}
                value={config.microTremorPercent}
                disabled={working || savingLocked || !config.humanizationEnabled}
                onChange={e => edit('microTremorPercent', e.target.value === '' ? NaN : +e.target.value)} />
            </Field>
            <Field label="Contextual drift · %" info="Couples variance and drift to live context load (moving, contested, minimal-green, or stream uncertainty).">
              <Input type="number" min={0} max={100} step={5}
                value={Math.round((config.contextualDrift ?? 0) * 100)}
                disabled={working || savingLocked || !config.humanizationEnabled}
                onChange={e => edit('contextualDrift', e.target.value === '' ? NaN : +e.target.value / 100)} />
            </Field>
          </div>
          {!preferencesChanged && humanizationChanged && settingsActions}
        </div>
      </Card>
    )}

    {profile?.usesShotMeter && config.inputMode === 'rhythm' && calibration.stickTrajectory && (
      <StickTrajectoryGraph stroke={calibration.stickTrajectory} correctionMs={strokeCorrection} />
    )}

    <Disclosure title="Advanced settings" className="meter-advanced">
      {s.ocrReaderStatus && (
        <StatusText>{s.ocrReaderStatus}{typeof s.ocrEffectiveTimingMs === 'number' ? ` Normal timing correction ${milliseconds(s.ocrEffectiveTimingMs)} ms.` : ''}</StatusText>
      )}
      <Toggle
        label="Monitor Xbox stream statistics"
        checked={timing.streamTelemetry?.enabled !== false}
        disabled={working || savingLocked}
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
                disabled={working || savingLocked}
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
          <Input value={config.gameBuild} maxLength={80} disabled={working || savingLocked} onChange={e => edit('gameBuild', e.target.value)} />
        </Field>
        {number('Stroke duration · ms', 'strokeDurationMs', 8, 500, 1, 'How fast the virtual right stick flips from down to up for a rhythm shot. Lower = faster tempo; higher = slower tempo.')}
        {number('Timing anchor · axis fraction', 'anchorFraction', 0, 1, 0.05, 'Point along the stick flip that counts as your release timing point (0.5 = center crossing; 0.85 = near full-up).')}
        {number('Full-up hold · ms', 'upHoldMs', 0, 500, 1, 'How long the virtual stick stays held at full-up after flipping so NBA 2K27 reliably registers the finish.')}
        {config.activation === 'hold' && number('Hold qualification · ms', 'holdMs', 0, 250, 1, 'How long you must hold the assigned shot control before meter tracking starts.')}
        {number('Target fill', 'targetProgress', 0.7, 1.1, 0.01, 'How full the shot meter reaches (for example, 0.75 = 75%) before triggering the reversal so it finishes inside the green window after stream delay.')}
        <Field label="Stroke curve" info="How the stick moves during the flip. Linear moves at constant speed; eased curves accelerate and taper like a thumbstick motion.">
          <Select value={config.strokeCurve ?? (config.smoothStroke ? 'smoothstep' : 'linear')} disabled={working || savingLocked}
            onValueChange={v => { setConfig((old: any) => ({ ...old, strokeCurve: v, smoothStroke: v !== 'linear' })); setDirty(true); }}>
            {curveOptions.map(([value, label]) => (
              <SelectOption key={value} value={value}>{label}</SelectOption>
            ))}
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
              step={key === 'minimumConfidence' ? 0.05 : key === 'correctionMs' ? 0.125 : 1}
              value={timing[key] ?? 0} disabled={working || savingLocked}
              onChange={e => editTiming(key, e.target.value === '' ? NaN : +e.target.value)} />
          </Field>
        ))}
        {config.inputMode === 'button' && (
          <Field label="Shoot button" info="Xbox controller button Studio holds and releases when Shooting input is set to Shoot button.">
            <Select value={timing.shootButton ?? 'x'} disabled={working || savingLocked}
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
              disabled={working || savingLocked} onChange={e => edit('viewport', { ...config.viewport, [key]: +e.target.value })} />
          </Field>
        ))}
      </div>
      <div className="button-group">
        <Button variant="primary" disabled={cannotApply} busy={busy === 'signalConfigure'}
          onClick={() => { void save(config, false).catch(() => {}); }}>Apply settings</Button>
        {dirty && (
          <Button disabled={working} onClick={() => setDirty(false)}>Discard changes</Button>
        )}
      </div>
    </Disclosure>
  </div>;
}
