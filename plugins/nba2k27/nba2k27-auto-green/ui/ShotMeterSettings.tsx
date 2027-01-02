import {
  React, useEffect, useRef, useState, Badge, Button, Card, Disclosure, Field, Icon, Input, Notice,
  Select, SelectOption, StatusText, Toggle, useUnsavedChanges,
} from './host.js';
import { HumanizationPreview, type RecordedFlickTemplate } from './StickTrajectory.js';
import { initialConfig, initialTiming, isDirectionalTrigger, meterArguments } from './ShotProfile.js';

const curveOptions: readonly [string, string][] = [
  ['smoothstep', 'Smoothstep'],
  ['cubicEaseInOut', 'Cubic ease in-out'],
  ['cubicBezier', 'Cubic Bezier'],
  ['smootherstep', 'Smootherstep'],
];

function readControls(source: any, assistance: any) {
  const baseConfig = initialConfig(source, assistance);
  const baseTiming = initialTiming(source);
  return {
    inputMode: 'rhythm',
    trigger: baseConfig.trigger ?? 'largeRight',
    activation: baseConfig.activation ?? 'hold',
    shootButton: baseTiming.shootButton ?? 'x',
  };
}

function readHumanization(source: any, assistance: any) {
  const baseConfig = initialConfig(source, assistance);
  return {
    strokeCurve: baseConfig.strokeCurve ?? (baseConfig.smoothStroke === true ? 'smoothstep' : 'cubicBezier'),
    humanizationEnabled: !!baseConfig.humanizationEnabled,
    jitterDistribution: baseConfig.jitterDistribution === 'uniform' ? 'uniform' : 'gaussian',
    timingJitterMs: baseConfig.timingJitterMs,
    tempoJitterMs: baseConfig.tempoJitterMs,
    fatTailProbability: baseConfig.fatTailProbability,
    axisDriftMinPercent: baseConfig.axisDriftMinPercent,
    axisDriftMaxPercent: baseConfig.axisDriftMaxPercent,
    microTremorPercent: baseConfig.microTremorPercent,
    contextualDrift: baseConfig.contextualDrift,
    controlPointJitter: baseConfig.controlPointJitter ?? 0.15,
    endHoldMinMs: baseConfig.endHoldMinMs ?? 30,
    endHoldMaxMs: baseConfig.endHoldMaxMs ?? 90,
    useRecordedFlicks: !!baseConfig.useRecordedFlicks,
    recordedFlicks: (Array.isArray(baseConfig.recordedFlicks) ? baseConfig.recordedFlicks : []) as RecordedFlickTemplate[],
  };
}

function mergeFlicks(existing: RecordedFlickTemplate[], incoming?: RecordedFlickTemplate[]): RecordedFlickTemplate[] {
  if (!Array.isArray(incoming) || incoming.length === 0) return existing;
  const seen = new Set(existing.map(t => t.id));
  const added = incoming.filter(t => t && t.id && !seen.has(t.id));
  if (added.length === 0) return existing;
  return [...existing, ...added].slice(0, 32);
}

export function ShotMeterSettingsCard({
  profile,
  fingerprint,
  settings,
  status,
  command,
  assistance,
  supportsProfileControls = false,
  locked = false,
}: {
  profile: any;
  fingerprint: string;
  settings?: any;
  status?: any;
  command: (action: string, args?: any) => Promise<any>;
  assistance?: any;
  supportsProfileControls?: boolean;
  locked?: boolean;
}) {
  const source = profile ? settings : undefined;
  const baseConfig = initialConfig(source, assistance);
  const baseTiming = initialTiming(source);
  const baselineUsesMeter = !!profile?.usesShotMeter;
  const baselineReleaseType = String(profile?.meterReleaseType ?? '');
  const baselineControls = readControls(source, assistance);
  const baselineHumanization = readHumanization(source, assistance);

  const [usesShotMeter, setUsesShotMeter] = useState(baselineUsesMeter);
  const [meterReleaseType, setMeterReleaseType] = useState(baselineReleaseType);
  const [controls, setControls] = useState(baselineControls);
  const [humanization, setHumanization] = useState(baselineHumanization);
  const [targetFlicks, setTargetFlicks] = useState(15);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [captureError, setCaptureError] = useState('');
  const [captureBusy, setCaptureBusy] = useState(false);
  const [savedDraft, setSavedDraft] = useState('');

  const profileFieldsChanged = !!profile && (usesShotMeter !== baselineUsesMeter || meterReleaseType !== baselineReleaseType);
  const controlsChanged = !!profile && JSON.stringify(controls) !== JSON.stringify(baselineControls);
  const humanizationChanged = !!profile && JSON.stringify(humanization) !== JSON.stringify(baselineHumanization);
  const changed = profileFieldsChanged || controlsChanged || humanizationChanged;
  useUnsavedChanges(changed);

  const previousProfileId = useRef<string>(profile?.id ?? '');
  useEffect(() => {
    const nextId = profile?.id ?? '';
    const switched = previousProfileId.current !== nextId;
    if (switched) previousProfileId.current = nextId;
    if (!switched && changed) return;
    setUsesShotMeter(!!profile?.usesShotMeter);
    setMeterReleaseType(String(profile?.meterReleaseType ?? ''));
    setControls(readControls(profile ? settings : undefined, assistance));
    setHumanization(readHumanization(profile ? settings : undefined, assistance));
    setError('');
    setSavedDraft('');
  }, [profile?.id, profile?.usesShotMeter, profile?.meterReleaseType, settings, assistance, changed]);

  const rawCapture = status?.strokeCapture;
  const strokeCapture = rawCapture && (!rawCapture.profileId || rawCapture.profileId === profile?.id) ? rawCapture : null;
  const capturingFlicks = !!strokeCapture?.active;
  const captureRunning = !!status?.session?.running;
  const assistanceArmed = !!status?.output?.armed;
  const canStartFlickCapture = !!profile && captureRunning && !assistanceArmed;
  const capturingRef = useRef(capturingFlicks);
  capturingRef.current = capturingFlicks;

  useEffect(() => {
    const incoming = strokeCapture?.templates as RecordedFlickTemplate[] | undefined;
    const shouldAutoEnable = !!strokeCapture?.completed;
    setHumanization(old => {
      const merged = Array.isArray(incoming) && incoming.length > 0 ? mergeFlicks(old.recordedFlicks, incoming) : old.recordedFlicks;
      const nextUse = shouldAutoEnable && merged.length > 0 ? true : old.useRecordedFlicks;
      if (merged === old.recordedFlicks && nextUse === old.useRecordedFlicks) return old;
      return { ...old, recordedFlicks: merged, useRecordedFlicks: nextUse };
    });
  }, [strokeCapture?.count, strokeCapture?.completed, strokeCapture?.profileId]);

  useEffect(() => () => {
    if (capturingRef.current) void command('strokeCaptureStop').catch(() => {});
  }, [command]);

  const editControl = (key: keyof typeof baselineControls, value: string) =>
    setControls(old => ({ ...old, [key]: value }));
  const editHumanization = (key: keyof typeof baselineHumanization, value: any) =>
    setHumanization(old => ({ ...old, [key]: value }));

  const humanizationVisible = !!profile && !!usesShotMeter && controls.inputMode === 'rhythm';
  const driftInvalid = humanizationVisible && (
    !Number.isFinite(humanization.axisDriftMinPercent)
    || !Number.isFinite(humanization.axisDriftMaxPercent)
    || humanization.axisDriftMinPercent < 0
    || humanization.axisDriftMaxPercent > 20
    || humanization.axisDriftMinPercent > humanization.axisDriftMaxPercent
  );
  const holdSpreadInvalid = humanizationVisible && (
    !Number.isFinite(humanization.endHoldMinMs)
    || !Number.isFinite(humanization.endHoldMaxMs)
    || humanization.endHoldMinMs < 0
    || humanization.endHoldMinMs > 250
    || humanization.endHoldMaxMs < 0
    || humanization.endHoldMaxMs > 300
    || humanization.endHoldMinMs > humanization.endHoldMaxMs
    || (humanization.endHoldMaxMs > 0 && humanization.endHoldMaxMs < 2)
  );
  const jitterInvalid = humanizationVisible && (
    !Number.isFinite(humanization.timingJitterMs) || humanization.timingJitterMs < 0 || humanization.timingJitterMs > 15
    || !Number.isFinite(humanization.tempoJitterMs) || humanization.tempoJitterMs < 0 || humanization.tempoJitterMs > 15
    || !Number.isFinite(humanization.fatTailProbability) || humanization.fatTailProbability < 0 || humanization.fatTailProbability > 0.25
    || !Number.isFinite(humanization.microTremorPercent) || humanization.microTremorPercent < 0 || humanization.microTremorPercent > 5
    || !Number.isFinite(humanization.contextualDrift) || humanization.contextualDrift < 0 || humanization.contextualDrift > 1
    || !Number.isFinite(humanization.controlPointJitter) || humanization.controlPointJitter < 0 || humanization.controlPointJitter > 0.35
  );
  const saveBlocked = locked || driftInvalid || holdSpreadInvalid || jitterInvalid;
  const directional = isDirectionalTrigger(controls.inputMode, controls.trigger);
  const availableCurves: readonly [string, string][] =
    baselineHumanization.strokeCurve === 'linear' || humanization.strokeCurve === 'linear'
      ? [...curveOptions, ['linear', 'Linear (legacy)']]
      : curveOptions;

  function reset() {
    setUsesShotMeter(baselineUsesMeter);
    setMeterReleaseType(baselineReleaseType);
    setControls(baselineControls);
    setHumanization(baselineHumanization);
    setError('');
    setSavedDraft('');
  }

  async function toggleFlickCapture() {
    if (!profile) return;
    setCaptureBusy(true); setCaptureError('');
    try {
      const reply = capturingFlicks
        ? await command('strokeCaptureStop')
        : await command('strokeCaptureStart', {
            profileId: profile.id,
            targetCount: Math.max(5, Math.min(20, Math.round(targetFlicks || 15))),
            existingCount: humanization.recordedFlicks.length,
            countdownSeconds: 3,
          });
      if (Array.isArray(reply?.templates) && reply.templates.length > 0 && (!reply.profileId || reply.profileId === profile.id)) {
        setHumanization(old => {
          const merged = mergeFlicks(old.recordedFlicks, reply.templates);
          const nextUse = reply.completed && merged.length > 0 ? true : old.useRecordedFlicks;
          return { ...old, recordedFlicks: merged, useRecordedFlicks: nextUse };
        });
      }
    } catch (e) {
      setCaptureError(e instanceof Error ? e.message : String(e));
    } finally {
      setCaptureBusy(false);
    }
  }

  async function clearFlicks() {
    setCaptureError('');
    setHumanization(old => ({ ...old, recordedFlicks: [], useRecordedFlicks: false }));
    await command('strokeCaptureClear').catch(() => {});
  }

  async function saveMeterSettings() {
    if (!profile || saveBlocked || busy || !changed) return;
    const nextConfig = {
      ...baseConfig,
      ...humanization,
      smoothStroke: humanization.strokeCurve !== 'linear',
      enabled: !!usesShotMeter,
      inputMode: controls.inputMode,
      trigger: controls.trigger,
      activation: controls.activation,
    };
    const nextTiming = { ...baseTiming, shootButton: controls.shootButton };
    const binding = {
      ...meterArguments(nextConfig, nextTiming),
      initialize: nextConfig.enabled && !settings?.pluginAssistance,
    };
    const needsControls = controlsChanged || humanizationChanged || (!!usesShotMeter !== !!settings?.pluginAssistance?.enabled) || !!savedDraft;
    const nextProfile = {
      ...profile,
      usesShotMeter: !!usesShotMeter,
      meterReleaseType: usesShotMeter ? meterReleaseType : '',
    };
    const draft = JSON.stringify(nextProfile);

    setBusy(true); setError('');
    try {
      if (profileFieldsChanged && savedDraft !== draft) {
        if (!needsControls || supportsProfileControls) {
          await command('profileSave', needsControls
            ? { profile: nextProfile, expectedFingerprint: fingerprint, controls: binding }
            : { profile: nextProfile, expectedFingerprint: fingerprint });
        } else {
          await command('profileSave', { profile: nextProfile, expectedFingerprint: fingerprint });
          setSavedDraft(draft);
          await command('signalConfigure', { ...binding, restart: true, controlsOnly: true, profileId: profile.id });
        }
      } else {
        await command('signalConfigure', { ...binding, restart: true, controlsOnly: true, profileId: profile.id });
      }
      setSavedDraft('');
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card
      title="Shot stick settings"
      description={profile ? `Shot profile · ${profile.name}` : 'Choose or create a shot profile on the Shot Profile tab.'}
    >
      <div className="stack">
        {!profile ? (
          <StatusText>Choose or create a shot profile on the Shot Profile tab to configure shot stick settings.</StatusText>
        ) : (
          <>
            {error && <Notice tone="danger">{error}</Notice>}
            {savedDraft && error && <Notice tone="warning">The profile was saved. Save again to retry the shooting controls.</Notice>}
            {locked && <Notice tone="warning">Wait for any active recording or shutdown to finish before saving shot stick settings.</Notice>}

            <Toggle
              label="Visibility for Shots (shot meter on)"
              description="Live meter assistance requires the shot meter enabled in NBA 2K27. Meter-off evaluation has a separate capture purpose."
              checked={usesShotMeter}
              disabled={busy || locked}
              onChange={value => {
                setUsesShotMeter(value);
                if (!value) setMeterReleaseType('');
              }}
            />

            <div className="form-grid">
              <Field label="Shooting input" info="Rhythm shooting is currently supported for tempo and green-window timing.">
                <Select value={controls.inputMode} disabled={busy || locked} onValueChange={v => editControl('inputMode', v)}>
                  <SelectOption value="rhythm">Rhythm · right stick</SelectOption>
                </Select>
              </Field>
              <Field label="Shot activation" info="Assign Auto-Green Shot to a button or paddle on Studio's Controller page.">
                <Select value={controls.activation} disabled={busy || locked} onValueChange={v => editControl('activation', v)}>
                  <SelectOption value="tap">{directional ? 'Push once' : 'Tap once'}</SelectOption>
                  <SelectOption value="hold">Hold through shot</SelectOption>
                </Select>
              </Field>
              {usesShotMeter && (
                <Field
                  label="Shot Timing Visual Cue"
                  info="Optional — not required to start Auto-assistance. Only used to keep saved timing separate if you change your in-game visual cue."
                >
                  <Input
                    value={meterReleaseType}
                    maxLength={120}
                    disabled={busy || locked}
                    placeholder="Optional (e.g., Push, Set Point, Release)"
                    onChange={e => setMeterReleaseType(e.target.value)}
                  />
                </Field>
              )}
            </div>

            {humanizationVisible && (
              <Disclosure title="Input humanization &amp; curve easing" defaultOpen>
                <div className="stack">
                  <div className="nba-humanization-grid">
                    <Field label="Stroke curve easing" info="Controls how virtual right-stick velocity ramps up and tapers off during the flick to mimic a human thumb.">
                      <Select
                        value={humanization.strokeCurve}
                        disabled={busy || locked}
                        onValueChange={v => editHumanization('strokeCurve', v)}
                      >
                        {availableCurves.map(([value, label]) => (
                          <SelectOption key={value} value={value}>{label}</SelectOption>
                        ))}
                      </Select>
                    </Field>
                    <Field label="Jitter distribution" info="Gaussian produces a natural bell curve with occasional late outliers. Uniform produces a flat box shape.">
                      <Select
                        value={humanization.jitterDistribution}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onValueChange={v => editHumanization('jitterDistribution', v)}
                      >
                        <SelectOption value="gaussian">Gaussian bell curve (biological)</SelectOption>
                        <SelectOption value="uniform">Uniform flat (legacy)</SelectOption>
                      </Select>
                    </Field>
                  </div>

                  <HumanizationPreview
                    strokeCurve={humanization.strokeCurve}
                    anchorFraction={assistance?.stickTrajectory?.anchorFraction ?? baseConfig.anchorFraction ?? 0.85}
                    humanizationEnabled={!!humanization.humanizationEnabled}
                    jitterDistribution={humanization.jitterDistribution === 'uniform' ? 'uniform' : 'gaussian'}
                    timingJitterMs={Number.isFinite(humanization.timingJitterMs) ? humanization.timingJitterMs : 0}
                    fatTailProbability={Number.isFinite(humanization.fatTailProbability) ? humanization.fatTailProbability : 0}
                    microTremorPercent={Number.isFinite(humanization.microTremorPercent) ? humanization.microTremorPercent : 0}
                    contextualDrift={Number.isFinite(humanization.contextualDrift) ? humanization.contextualDrift : 0}
                    controlPointJitter={Number.isFinite(humanization.controlPointJitter) ? humanization.controlPointJitter : 0}
                    endHoldMinMs={Number.isFinite(humanization.endHoldMinMs) ? humanization.endHoldMinMs : 0}
                    endHoldMaxMs={Number.isFinite(humanization.endHoldMaxMs) ? humanization.endHoldMaxMs : 0}
                    useRecordedFlicks={!!humanization.useRecordedFlicks}
                    recordedFlicks={humanization.recordedFlicks}
                  />

                  <Toggle
                    label="Enable input humanization"
                    description="Applies fresh OS-entropy timing jitter, tempo jitter, X-axis wobble, micro-tremor, and contextual drift per shot."
                    checked={!!humanization.humanizationEnabled}
                    disabled={busy || locked}
                    onChange={checked => editHumanization('humanizationEnabled', checked)}
                  />

                  <div className="nba-humanization-grid">
                    <Field label="Timing jitter · ±ms" info="Offset around the release anchor (typical 2–4 ms). Stays inside your green window while breaking up identical timestamps.">
                      <Input type="number" min={0} max={15} step={0.5}
                        value={humanization.timingJitterMs}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('timingJitterMs', e.target.value === '' ? NaN : +e.target.value)} />
                    </Field>
                    <Field label="Tempo jitter · ±ms" info="Offset applied to the upward flick duration, correlated with timing when contextual drift is active.">
                      <Input type="number" min={0} max={15} step={0.5}
                        value={humanization.tempoJitterMs}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('tempoJitterMs', e.target.value === '' ? NaN : +e.target.value)} />
                    </Field>
                    <Field label="Fat-tail outlier chance · %" info="Probability of an occasional wider late-biased spike mimicking nerves, fatigue, or a late closeout. Ignored by auto-tuning unless it pushes with the miss.">
                      <Input type="number" min={0} max={25} step={1}
                        value={Math.round((humanization.fatTailProbability ?? 0) * 100)}
                        disabled={busy || locked || !humanization.humanizationEnabled || humanization.jitterDistribution === 'uniform'}
                        onChange={e => editHumanization('fatTailProbability', e.target.value === '' ? NaN : +e.target.value / 100)} />
                    </Field>
                    <Field label="X-axis drift min · %" info="Minimum horizontal stick wobble left or right mid-flick (typical 2–8%).">
                      <Input type="number" min={0} max={20} step={0.5}
                        aria-invalid={driftInvalid}
                        value={humanization.axisDriftMinPercent}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('axisDriftMinPercent', e.target.value === '' ? NaN : +e.target.value)} />
                    </Field>
                    <Field label="X-axis drift max · %" info="Maximum horizontal stick wobble left or right mid-flick."
                      hint={driftInvalid ? 'Max must be between Min and 20%.' : undefined}>
                      <Input type="number" min={0} max={20} step={0.5}
                        aria-invalid={driftInvalid}
                        value={humanization.axisDriftMaxPercent}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('axisDriftMaxPercent', e.target.value === '' ? NaN : +e.target.value)} />
                    </Field>
                    <Field label="Micro-tremor · %" info="Per-sample stick friction and thumb micro-tremor overlaid along the flick to break smooth velocity derivatives.">
                      <Input type="number" min={0} max={5} step={0.1}
                        value={humanization.microTremorPercent}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('microTremorPercent', e.target.value === '' ? NaN : +e.target.value)} />
                    </Field>
                    <Field label="Contextual drift · %" info="Couples variance and drift to live context load (moving, contested, minimal-green, or stream uncertainty).">
                      <Input type="number" min={0} max={100} step={5}
                        value={Math.round((humanization.contextualDrift ?? 0) * 100)}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('contextualDrift', e.target.value === '' ? NaN : +e.target.value / 100)} />
                    </Field>
                    <Field label="Curve shape spread · %" info="Randomizes the interior Bezier control points per shot so some flicks ramp earlier (front-loaded) and others later (back-loaded) while keeping the release anchor exact.">
                      <Input type="number" min={0} max={35} step={1}
                        value={Math.round((humanization.controlPointJitter ?? 0) * 100)}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('controlPointJitter', e.target.value === '' ? NaN : +e.target.value / 100)} />
                    </Field>
                    <Field label="Hold spread min · ms" info="Lower bound for the post-release full-up hold phase. Automatically floors at ceil(2000 / min(fps, 60)) + 2 ms (36 ms at 60 Hz) so the game always sees at least 2 full-up frames.">
                      <Input type="number" min={0} max={250} step={1}
                        aria-invalid={holdSpreadInvalid}
                        value={humanization.endHoldMinMs}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('endHoldMinMs', e.target.value === '' ? NaN : +e.target.value)} />
                    </Field>
                    <Field label="Hold spread max · ms" info="Upper bound for the post-release full-up hold phase."
                      hint={holdSpreadInvalid ? 'Max must be between Min and 300 ms (or 0 to disable).' : undefined}>
                      <Input type="number" min={0} max={300} step={1}
                        aria-invalid={holdSpreadInvalid}
                        value={humanization.endHoldMaxMs}
                        disabled={busy || locked || !humanization.humanizationEnabled}
                        onChange={e => editHumanization('endHoldMaxMs', e.target.value === '' ? NaN : +e.target.value)} />
                    </Field>
                  </div>

                  <div className="nba-flick-recorder">
                    <div className="nba-flick-recorder-head">
                      <p className="nba-flick-recorder-title">Recorded human flicks (this shot profile)</p>
                      <Badge tone={humanization.recordedFlicks.length >= targetFlicks ? 'success' : 'neutral'}>
                        {`${humanization.recordedFlicks.length} / ${targetFlicks} flicks`}
                      </Badge>
                    </div>
                    <Toggle
                      label="Replay recorded physical flicks"
                      description="Randomly picks a verified Excellent Tempo flick for this profile and time-stretches it to match the live shot speed."
                      checked={!!humanization.useRecordedFlicks}
                      disabled={busy || locked || humanization.recordedFlicks.length === 0}
                      onChange={checked => editHumanization('useRecordedFlicks', checked)}
                    />
                    <div className="nba-humanization-grid">
                      <Field label="Target flicks" info="How many verified Excellent Tempo flicks to capture before auto-completing (5–20 recommended).">
                        <Input type="number" min={5} max={20} step={1}
                          value={targetFlicks}
                          disabled={busy || locked || capturingFlicks}
                          onChange={e => {
                            const n = Math.round(+e.target.value);
                            if (Number.isFinite(n)) setTargetFlicks(Math.max(5, Math.min(20, n)));
                          }} />
                      </Field>
                    </div>
                    <p className="nba-flick-recorder-count">
                      {`${humanization.recordedFlicks.length} / ${targetFlicks} Excellent Tempo flicks captured${strokeCapture?.discardedCount ? ` · ${strokeCapture.discardedCount} discarded` : ''}`}
                    </p>
                    {!captureRunning && !capturingFlicks && (
                      <StatusText>Start live gameplay capture (with Auto-assistance off) to record verified Excellent Tempo flicks for this profile.</StatusText>
                    )}
                    {captureRunning && assistanceArmed && !capturingFlicks && (
                      <StatusText>Turn off Auto-assistance first so you can shoot manually.</StatusText>
                    )}
                    {strokeCapture?.completed && humanization.recordedFlicks.length > 0 && (
                      <Notice tone="success">
                        {`Capture complete! ${humanization.recordedFlicks.length} Excellent Tempo flicks captured for this shot profile. Click Save shot stick settings to keep them.`}
                      </Notice>
                    )}
                    {strokeCapture?.message && !strokeCapture.completed && (
                      <StatusText live={capturingFlicks}>
                        {strokeCapture.phase === 'Countdown' && strokeCapture.countdownSeconds > 0
                          ? `Starting in ${strokeCapture.countdownSeconds}…`
                          : strokeCapture.message}
                      </StatusText>
                    )}
                    {captureError && <Notice tone="danger">{captureError}</Notice>}
                    <div className="nba-flick-recorder-actions">
                      <Button variant={capturingFlicks ? 'danger' : 'secondary'}
                        disabled={busy || locked || captureBusy || (!capturingFlicks && !canStartFlickCapture)}
                        onClick={() => void toggleFlickCapture()}>
                        <Icon name={capturingFlicks ? 'stop' : 'radio'} size={16} />
                        {capturingFlicks ? 'Stop recording' : 'Record physical flicks'}
                      </Button>
                      <Button variant="ghost" disabled={busy || locked || captureBusy || humanization.recordedFlicks.length === 0}
                        onClick={() => void clearFlicks()}>
                        <Icon name="trash" size={16} />Clear flicks
                      </Button>
                    </div>
                  </div>
                </div>
              </Disclosure>
            )}

            <div className="button-group">
              <Button variant="primary" disabled={busy || saveBlocked || !changed} onClick={() => void saveMeterSettings()}>
                Save shot stick settings
              </Button>
              {changed && (
                <Button disabled={busy} onClick={reset}>Discard changes</Button>
              )}
            </div>
          </>
        )}
      </div>
    </Card>
  );
}
