import {
  React, useEffect, useRef, useState, Badge, Button, Card, DiscardDialog, Disclosure, Field, Icon, Input, Modal, Notice,
  Select, SelectOption, Slider, StatusText, Toggle, useUnsavedChanges,
} from './host.js';
import { NumberField, type Run } from './VisionShared.js';
import { HumanizationPreview, type RecordedFlickTemplate } from './StickTrajectory.js';
import {
  DEFAULT_GOAT_BUILD_ID, GOAT_BUILDS, MAX_HEIGHT_INCHES, LAST_NAME_MODES, MAX_LAST_NAME_LENGTH, MAX_NICKNAME_LENGTH, MAX_WINGSPAN_OFFSET_INCHES, MIN_HEIGHT_INCHES, POSITIONS,
  findGoatBuild, formatFeetInches, inferProfileName, initialConfig, initialTiming, isDirectionalTrigger, meterArguments,
  normalizePosition, paddleTriggers, parseFeetInches, splitFeetInches, triggerLabels,
  type BuildType, type PositionCode,
} from './ShotProfile.js';

const curveOptions: readonly [string, string][] = [
  ['smoothstep', 'Smoothstep'],
  ['cubicEaseInOut', 'Cubic ease in-out'],
  ['cubicBezier', 'Cubic Bezier'],
  ['smootherstep', 'Smootherstep'],
];

function normalizeBuildType(value: unknown): BuildType {
  return value === 'goat' ? 'goat' : 'custom';
}

function ProfilePage({ title, description, footer, children }: Parameters<typeof Modal>[0]) {
  return <div role="region" aria-label={String(title)}><Card title={title} description={description}>
    <div className="stack">
      {children}
      <div className="button-group">{footer}</div>
    </div>
  </Card></div>;
}

export function ProfileEditorModal({ page = false, profile, isSaved, fingerprint, settings, status, command, assistance, supportsProfileControls = false, saveControlsOnCreate = false, locked = false, run, busy, error, close }: {
  page?: boolean; profile: any; isSaved: boolean; fingerprint: string; settings?: any; status?: any; command?: (action: string, args?: any) => Promise<any>; assistance?: any; supportsProfileControls?: boolean; saveControlsOnCreate?: boolean; locked?: boolean; run: Run; busy: boolean; error: string; close: () => void;
}) {
  const initialBuildType = normalizeBuildType(profile.buildType);
  const initialGoatPreset = initialBuildType === 'goat'
    ? (findGoatBuild(profile.goatBuild) ?? GOAT_BUILDS[0])
    : undefined;
  const fallbackHeight = initialGoatPreset?.heightInches
    ?? (typeof profile.heightInches === 'number' && Number.isFinite(profile.heightInches) ? profile.heightInches : 78);
  const initialPosition: PositionCode = initialGoatPreset?.position
    ?? normalizePosition(profile.position, fallbackHeight, profile.name);
  const initialHeight = splitFeetInches(fallbackHeight);
  const initialWingspanValue = initialGoatPreset?.wingspanInches
    ?? (typeof profile.wingspanInches === 'number' && Number.isFinite(profile.wingspanInches) ? profile.wingspanInches : fallbackHeight);
  const initialWingspan = splitFeetInches(initialWingspanValue);
  const baselineProfile = {
    ...profile,
    isOnline: !!profile.isOnline,
    buildType: initialBuildType,
    goatBuild: initialGoatPreset?.id ?? '',
    position: initialPosition,
    ...(initialGoatPreset ? {
      heightInches: initialGoatPreset.heightInches,
      wingspanInches: initialGoatPreset.wingspanInches,
      base: initialGoatPreset.base,
      upperRelease1: initialGoatPreset.upperRelease1,
      upperRelease2: initialGoatPreset.upperRelease2,
      release1Percent: initialGoatPreset.release1Percent,
    } : {}),
  };
  // A new player starts with the defaults, never the selected player's calibration.
  const source = isSaved ? settings : undefined;
  const baseConfig = initialConfig(source, assistance);
  const baseTiming = initialTiming(source);
  const initialControls = {
    inputMode: 'rhythm',
    trigger: baseConfig.trigger ?? 'largeRight',
    activation: baseConfig.activation ?? 'hold',
    shootButton: baseTiming.shootButton ?? 'x',
  };
  const initialHumanization = {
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

  const [p, setP] = useState(baselineProfile);
  const [operation, setOperation] = useState<'edit' | 'copy' | 'delete'>('edit');
  const [feet, setFeet] = useState(initialHeight.feet);
  const [inches, setInches] = useState(initialHeight.inches);
  const [wingspanFeet, setWingspanFeet] = useState(initialWingspan.feet);
  const [wingspanInches, setWingspanInches] = useState(initialWingspan.inches);
  const [controls, setControls] = useState(initialControls);
  const [humanization, setHumanization] = useState(initialHumanization);
  const [targetFlicks, setTargetFlicks] = useState(15);
  const [captureError, setCaptureError] = useState('');
  const [captureBusy, setCaptureBusy] = useState(false);
  const [pending, setPending] = useState<(() => void) | null>(null);
  const [savedDraft, setSavedDraft] = useState('');
  const rawCapture = status?.strokeCapture;
  const strokeCapture = rawCapture && (!rawCapture.profileId || rawCapture.profileId === p.id) ? rawCapture : null;
  const capturingFlicks = !!strokeCapture?.active;
  const captureRunning = !!status?.session?.running;
  const assistanceArmed = !!status?.output?.armed;
  const canStartFlickCapture = captureRunning && !assistanceArmed && !!command;
  const capturingRef = useRef(capturingFlicks);
  capturingRef.current = capturingFlicks;

  function mergeFlicks(existing: RecordedFlickTemplate[], incoming?: RecordedFlickTemplate[]): RecordedFlickTemplate[] {
    if (!Array.isArray(incoming) || incoming.length === 0) return existing;
    const seen = new Set(existing.map(t => t.id));
    const added = incoming.filter(t => t && t.id && !seen.has(t.id));
    if (added.length === 0) return existing;
    return [...existing, ...added].slice(0, 32);
  }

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
    if (capturingRef.current && command) void command('strokeCaptureStop').catch(() => {});
  }, [command]);
  const lastGoatId = useRef(initialGoatPreset?.id ?? DEFAULT_GOAT_BUILD_ID);
  const customDraft = useRef<{
    position: PositionCode; feet: string; inches: string; wingspanFeet: string; wingspanInches: string;
    threePointRating: number; shotSpeed: number; base: string; upperRelease1: string; upperRelease2: string; release1Percent: number;
  }>({
    position: initialBuildType === 'custom' ? initialPosition : 'PG',
    feet: initialBuildType === 'custom' ? initialHeight.feet : '6',
    inches: initialBuildType === 'custom' ? initialHeight.inches : '6',
    wingspanFeet: initialBuildType === 'custom' ? initialWingspan.feet : '6',
    wingspanInches: initialBuildType === 'custom' ? initialWingspan.inches : '6',
    threePointRating: initialBuildType === 'custom' ? (profile.threePointRating ?? 80) : 80,
    shotSpeed: profile.shotSpeed ?? 4,
    base: initialBuildType === 'custom' ? (profile.base ?? '') : '',
    upperRelease1: initialBuildType === 'custom' ? (profile.upperRelease1 ?? '') : '',
    upperRelease2: initialBuildType === 'custom' ? (profile.upperRelease2 ?? '') : '',
    release1Percent: initialBuildType === 'custom' ? (profile.release1Percent ?? 50) : 50,
  });

  const controlsChanged = JSON.stringify(controls) !== JSON.stringify(initialControls);
  const humanizationChanged = JSON.stringify(humanization) !== JSON.stringify(initialHumanization);
  const profileChanged = !isSaved
    || JSON.stringify(p) !== JSON.stringify(baselineProfile)
    || feet !== initialHeight.feet
    || inches !== initialHeight.inches
    || wingspanFeet !== initialWingspan.feet
    || wingspanInches !== initialWingspan.inches;
  const shouldSaveControls = controlsChanged || humanizationChanged || (!isSaved && saveControlsOnCreate)
    || (!p.usesShotMeter && !!source?.pluginAssistance?.enabled) || !!savedDraft;
  const changed = profileChanged || controlsChanged || humanizationChanged;
  useUnsavedChanges(changed);

  const leave = (action: () => void) => {
    if (busy) return;
    if (changed) setPending(() => action);
    else action();
  };
  const reset = () => {
    setP(baselineProfile);
    setFeet(initialHeight.feet);
    setInches(initialHeight.inches);
    setWingspanFeet(initialWingspan.feet);
    setWingspanInches(initialWingspan.inches);
    setControls(initialControls);
    setHumanization(initialHumanization);
  };
  const edit = (key: string, value: any) => setP((old: any) => ({ ...old, [key]: value }));
  const editControl = (key: keyof typeof initialControls, value: string) =>
    setControls(old => ({ ...old, [key]: value }));
  const editHumanization = (key: keyof typeof initialHumanization, value: any) =>
    setHumanization(old => ({ ...old, [key]: value }));

  const humanizationVisible = !page && !!p.usesShotMeter && controls.inputMode === 'rhythm';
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
  const saveBlocked = locked || (operation === 'edit' && (driftInvalid || holdSpreadInvalid || jitterInvalid));

  async function toggleFlickCapture() {
    if (!command) return;
    setCaptureBusy(true); setCaptureError('');
    try {
      const reply = capturingFlicks
        ? await command('strokeCaptureStop')
        : await command('strokeCaptureStart', {
            profileId: p.id,
            targetCount: Math.max(5, Math.min(20, Math.round(targetFlicks || 15))),
            existingCount: humanization.recordedFlicks.length,
            countdownSeconds: 3,
          });
      if (Array.isArray(reply?.templates) && reply.templates.length > 0 && (!reply.profileId || reply.profileId === p.id)) {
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
    if (command) await command('strokeCaptureClear').catch(() => {});
  }
  const availableCurves: readonly [string, string][] =
    initialHumanization.strokeCurve === 'linear' || humanization.strokeCurve === 'linear'
      ? [...curveOptions, ['linear', 'Linear (legacy)']]
      : curveOptions;

  const isGoat = normalizeBuildType(p.buildType) === 'goat';
  const activeGoat = isGoat ? (findGoatBuild(p.goatBuild) ?? GOAT_BUILDS[0]) : undefined;

  function applyGoatPreset(id: string) {
    const preset = findGoatBuild(id) ?? GOAT_BUILDS[0];
    lastGoatId.current = preset.id;
    const nextHeight = splitFeetInches(preset.heightInches);
    const nextWingspan = splitFeetInches(preset.wingspanInches);
    setFeet(nextHeight.feet);
    setInches(nextHeight.inches);
    setWingspanFeet(nextWingspan.feet);
    setWingspanInches(nextWingspan.inches);
    setP((old: any) => ({
      ...old,
      buildType: 'goat',
      goatBuild: preset.id,
      position: preset.position,
      heightInches: preset.heightInches,
      wingspanInches: preset.wingspanInches,
      threePointRating: preset.threePointRating,
      shotSpeed: preset.defaultShotSpeed,
      base: preset.base,
      upperRelease1: preset.upperRelease1,
      upperRelease2: preset.upperRelease2,
      release1Percent: preset.release1Percent,
    }));
  }

  function selectBuildType(nextType: BuildType) {
    if (nextType === (isGoat ? 'goat' : 'custom')) return;
    if (nextType === 'goat') {
      customDraft.current = {
        position: normalizePosition(p.position, parseFeetInches(feet, inches), p.name),
        feet, inches, wingspanFeet, wingspanInches,
        threePointRating: p.threePointRating,
        shotSpeed: p.shotSpeed,
        base: p.base,
        upperRelease1: p.upperRelease1,
        upperRelease2: p.upperRelease2,
        release1Percent: p.release1Percent,
      };
      applyGoatPreset(lastGoatId.current);
      return;
    }
    if (p.goatBuild) lastGoatId.current = p.goatBuild;
    const savedCustom = customDraft.current;
    const h = parseFeetInches(savedCustom.feet, savedCustom.inches);
    const w = parseFeetInches(savedCustom.wingspanFeet, savedCustom.wingspanInches);
    setFeet(savedCustom.feet);
    setInches(savedCustom.inches);
    setWingspanFeet(savedCustom.wingspanFeet);
    setWingspanInches(savedCustom.wingspanInches);
    setP((old: any) => ({
      ...old,
      buildType: 'custom',
      goatBuild: '',
      position: savedCustom.position,
      heightInches: Number.isFinite(h) ? h : 78,
      wingspanInches: Number.isFinite(w) ? w : 78,
      threePointRating: savedCustom.threePointRating,
      shotSpeed: savedCustom.shotSpeed,
      base: savedCustom.base,
      upperRelease1: savedCustom.upperRelease1,
      upperRelease2: savedCustom.upperRelease2,
      release1Percent: savedCustom.release1Percent,
    }));
  }

  const parsedHeight = parseFeetInches(feet, inches);
  const parsedWingspan = parseFeetInches(wingspanFeet, wingspanInches);
  const validHeight = Number.isFinite(parsedHeight) && parsedHeight >= MIN_HEIGHT_INCHES && parsedHeight <= MAX_HEIGHT_INCHES;
  const activeHeight = activeGoat?.heightInches ?? (validHeight ? parsedHeight : fallbackHeight);
  const activePosition: PositionCode = activeGoat?.position ?? normalizePosition(p.position, activeHeight, p.name);
  const minWingspan = activeGoat ? activeGoat.wingspanInches : activeHeight;
  const maxWingspan = activeGoat ? activeGoat.wingspanInches : activeHeight + MAX_WINGSPAN_OFFSET_INCHES;
  const inferredName = inferProfileName({
    nickname: p.nickname,
    buildType: isGoat ? 'goat' : 'custom',
    goatBuild: activeGoat?.id,
    position: activePosition,
    heightInches: activeGoat?.heightInches ?? (Number.isFinite(parsedHeight) ? parsedHeight : fallbackHeight),
    wingspanInches: activeGoat?.wingspanInches ?? (Number.isFinite(parsedWingspan) ? parsedWingspan : activeHeight),
  });

  function syncWingspanToHeight(nextFeet: string, nextInches: string) {
    if (isGoat) return;
    const h = parseFeetInches(nextFeet, nextInches);
    if (!Number.isFinite(h) || h < MIN_HEIGHT_INCHES || h > MAX_HEIGHT_INCHES) return;
    const w = parseFeetInches(wingspanFeet, wingspanInches);
    if (!Number.isFinite(w)) return;
    const clamped = Math.min(h + MAX_WINGSPAN_OFFSET_INCHES, Math.max(h, w));
    if (clamped !== w) {
      const split = splitFeetInches(clamped);
      setWingspanFeet(split.feet);
      setWingspanInches(split.inches);
    }
  }

  const directional = isDirectionalTrigger(controls.inputMode, controls.trigger);

  function saveProfile() {
    if (saveBlocked || busy) return;
    const nextConfig = {
      ...baseConfig,
      ...humanization,
      smoothStroke: humanization.strokeCurve !== 'linear',
      enabled: !!p.usesShotMeter && (saveControlsOnCreate || !!source?.pluginAssistance?.enabled),
      inputMode: controls.inputMode,
      trigger: controls.trigger,
      activation: controls.activation,
    };
    const nextTiming = { ...baseTiming, shootButton: controls.shootButton };
    const binding = {
      ...meterArguments(nextConfig, nextTiming), initialize: nextConfig.enabled && !source?.pluginAssistance,
    };
    const configureControls = () => run('signalConfigure', {
      ...binding, restart: true, controlsOnly: true, profileId: p.id,
    }, close);
    const nextHeight = parseFeetInches(feet, inches);
    const nextWingspan = parseFeetInches(wingspanFeet, wingspanInches);
    const resolvedHeight = isGoat && activeGoat ? activeGoat.heightInches : (Number.isFinite(nextHeight) ? nextHeight : null);
    const resolvedWingspan = isGoat && activeGoat ? activeGoat.wingspanInches : (Number.isFinite(nextWingspan) ? nextWingspan : null);
    const nextProfile = {
      ...p,
      name: inferredName,
      nickname: (p.nickname ?? '').trim(),
      lastName: (p.lastName ?? '').trim(),
      position: activePosition,
      isOnline: !!p.isOnline,
      buildType: isGoat ? 'goat' : 'custom',
      goatBuild: isGoat && activeGoat ? activeGoat.id : '',
      heightInches: resolvedHeight,
      wingspanInches: resolvedWingspan,
      ...(isGoat && activeGoat ? {
        base: activeGoat.base,
        upperRelease1: activeGoat.upperRelease1,
        upperRelease2: activeGoat.upperRelease2,
        release1Percent: activeGoat.release1Percent,
      } : {}),
    };
    const draft = JSON.stringify(nextProfile);
    if (shouldSaveControls && (!profileChanged || savedDraft === draft)) {
      void configureControls();
      return;
    }
    // Studio resumes detection and assistance after the save if they were on.
    const args = { profile: nextProfile, expectedFingerprint: fingerprint };
    if (!shouldSaveControls || supportsProfileControls) {
      void run('profileSave', shouldSaveControls ? { ...args, controls: binding } : args, close);
      return;
    }
    // Older Studio builds save these separately. Keep the dialog busy through
    // both commands and retry just the controls if the second command fails.
    void run('profileSave', args, async () => {
      setSavedDraft(draft);
      await configureControls();
    });
  }

  const Surface = page ? ProfilePage : Modal;
  return <>
    <Surface
      open
      title={operation === 'delete' ? 'Delete this shot profile?' : operation === 'copy' ? 'Duplicate shot profile' : isSaved ? 'Edit shot profile' : 'Create a shot profile'}
      onClose={() => leave(close)}
      wide={operation === 'edit'}
      description={operation === 'delete' ? 'The saved shot profile will be removed. Recorded clips remain on disk.' : page ? 'Match the player build and jump shot you use in NBA 2K27.' : 'Match the player build, shooting controls, and jump shot you use in NBA 2K27.'}
      footer={<>
        <Button disabled={busy} onClick={() => leave(close)}>{operation === 'delete' ? 'Keep profile' : 'Cancel'}</Button>
        <Button variant={operation === 'delete' ? 'danger' : 'primary'} disabled={busy || saveBlocked} onClick={() => {
          if (saveBlocked) return;
          if (operation === 'delete') void run('profileDelete', { id: p.id, stopDetection: true }, close);
          else if (operation === 'copy') void run('profileDuplicate', { id: p.id, name: inferredName }, close);
          else saveProfile();
        }}>
          {operation === 'delete' ? 'Delete profile' : operation === 'copy' ? 'Create copy' : 'Save shot profile'}
        </Button>
      </>}
    >
      <div className="stack">
        {error && <Notice tone="danger">{error}</Notice>}
        {savedDraft && error && <Notice tone="warning">The profile was saved. Save again to retry the shooting controls.</Notice>}
        {locked && <Notice tone="warning">Wait for any active recording or shutdown to finish before saving shot profile or shooting control changes.</Notice>}
        {operation === 'delete' ? (
          <p>Delete <strong>{profile.name}</strong> from AccessRelay Studio?</p>
        ) : operation === 'copy' ? (
          <p>Create a duplicate of <strong>{inferredName}</strong>? You can change its nickname afterward.</p>
        ) : (
          <>
            <Field label="Nickname (optional)" hint="Shown before the build name. Use it to tell apart two shot setups for the same player.">
              <Input value={p.nickname ?? ''} maxLength={MAX_NICKNAME_LENGTH} onChange={e => edit('nickname', e.target.value)} />
            </Field>
            <Field label="Last Name" hint={`From MyCAREER → Appearance → Vitals. ${LAST_NAME_MODES} show it under your player instead of your gamertag.`}>
              <Input value={p.lastName ?? ''} maxLength={MAX_LAST_NAME_LENGTH} onChange={e => edit('lastName', e.target.value)} />
            </Field>
            <Field label="Build Type">
              <div className="nba-build-type-switch" role="group" aria-label="Build Type">
                <Button
                  variant={!isGoat ? 'primary' : 'ghost'}
                  aria-pressed={!isGoat}
                  onClick={() => selectBuildType('custom')}
                >
                  Custom
                </Button>
                <Button
                  variant={isGoat ? 'primary' : 'ghost'}
                  aria-pressed={isGoat}
                  onClick={() => selectBuildType('goat')}
                >
                  GOAT
                </Button>
              </div>
            </Field>
            {isGoat && activeGoat && (
              <Field label="GOAT Build">
                <Select value={activeGoat.id} onValueChange={applyGoatPreset}>
                  {GOAT_BUILDS.map(build => (
                    <SelectOption key={build.id} value={build.id}>
                      {build.position} · {build.name} ({formatFeetInches(build.heightInches)} · {formatFeetInches(build.wingspanInches)} wingspan)
                    </SelectOption>
                  ))}
                </Select>
              </Field>
            )}
            <Field label="Position">
              <Select value={activePosition} disabled={isGoat} onValueChange={v => edit('position', v)}>
                {POSITIONS.map(pos => (
                  <SelectOption key={pos.id} value={pos.id}>{pos.label}</SelectOption>
                ))}
              </Select>
            </Field>
            <div className="form-grid">
              <div className="vision-height-group">
                <div className="vision-height-fields">
                  <Field label="Height feet">
                    <Input type="number" min={5} max={isGoat ? 9 : 7} step={1} value={feet} disabled={isGoat}
                      onChange={e => { setFeet(e.target.value); syncWingspanToHeight(e.target.value, inches); }} />
                  </Field>
                  <Field label="Height inches">
                    <Input type="number" min={0} max={11} step={1} value={inches} disabled={isGoat}
                      onChange={e => { setInches(e.target.value); syncWingspanToHeight(feet, e.target.value); }} />
                  </Field>
                </div>
                <p className="field-hint">
                  {activeGoat
                    ? `Fixed to ${activeGoat.name} GOAT build (${formatFeetInches(activeGoat.heightInches)} · expands past Custom limits).`
                    : `NBA 2K27 MyPLAYER range: ${formatFeetInches(MIN_HEIGHT_INCHES)}–${formatFeetInches(MAX_HEIGHT_INCHES)}.`}
                </p>
              </div>
              <div className="vision-height-group">
                <div className="vision-height-fields">
                  <Field label="Wingspan feet">
                    <Input type="number" min={Math.floor(minWingspan / 12)} max={isGoat ? 10 : Math.floor(maxWingspan / 12)} step={1} value={wingspanFeet} disabled={isGoat}
                      onChange={e => setWingspanFeet(e.target.value)} />
                  </Field>
                  <Field label="Wingspan inches">
                    <Input type="number" min={0} max={11} step={1} value={wingspanInches} disabled={isGoat}
                      onChange={e => setWingspanInches(e.target.value)} />
                  </Field>
                </div>
                <p className="field-hint">
                  {activeGoat
                    ? `Fixed to ${activeGoat.name} GOAT build (${formatFeetInches(activeGoat.wingspanInches)}).`
                    : `Range for ${formatFeetInches(activeHeight)}: ${formatFeetInches(minWingspan)}–${formatFeetInches(maxWingspan)}.`}
                </p>
              </div>
            </div>
            {!page && (
              <>
                <Toggle
                  label="Visibility for Shots (shot meter on)"
                  description="Live meter assistance requires the shot meter enabled in NBA 2K27. Meter-off evaluation has a separate capture purpose."
                  checked={p.usesShotMeter}
                  onChange={value => { edit('usesShotMeter', value); if (!value) edit('meterReleaseType', ''); }}
                />
                <div className="form-grid">
                  <Field label="Shooting input" info="Rhythm shooting is currently supported for tempo and green-window timing.">
                    <Select value={controls.inputMode} onValueChange={v => editControl('inputMode', v)}>
                      <SelectOption value="rhythm">Rhythm · right stick</SelectOption>
                    </Select>
                  </Field>
                  <Field label="Shot activation" info="Assign Auto-Green Shot to a button or paddle on Studio's Controller page.">
                    <Select value={controls.activation} onValueChange={v => editControl('activation', v)}>
                      <SelectOption value="tap">{directional ? 'Push once' : 'Tap once'}</SelectOption>
                      <SelectOption value="hold">Hold through shot</SelectOption>
                    </Select>
                  </Field>
                  <Field label="Camera">
                    <Select value={p.cameraView} onValueChange={v => edit('cameraView', v)}>
                      {['2K', '2K Low', '2K Legacy'].map(camera => <SelectOption key={camera} value={camera}>{camera}</SelectOption>)}
                    </Select>
                  </Field>
                </div>
              </>
            )}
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
                        {`Capture complete! ${humanization.recordedFlicks.length} Excellent Tempo flicks captured for this shot profile. Click Save shot profile to keep them.`}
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
            <Disclosure title="Player &amp; jump shot details (optional)">
              <div className="stack">
                <div className="form-grid">
                  <NumberField label="Three-point rating" min={0} max={100} value={p.threePointRating} onChange={v => edit('threePointRating', v)} />
                  <Field label="Release Speed">
                    <Select value={p.shotSpeed} onValueChange={v => edit('shotSpeed', +v)}>
                      {[0, 1, 2, 3, 4].map(speed => (
                        <SelectOption key={speed} value={speed}>
                          {speed} / 4 ({speed * 25}%){speed === 0 ? ' · slowest' : speed === 4 ? ' · fastest' : ''}
                        </SelectOption>
                      ))}
                    </Select>
                  </Field>
                  {!page && p.usesShotMeter && (
                    <Field label="Shot Timing Visual Cue">
                      <Input value={p.meterReleaseType} maxLength={120} placeholder="Optional (e.g., Push, Set Point, Release)"
                        onChange={e => edit('meterReleaseType', e.target.value)} />
                    </Field>
                  )}
                  {([['base', 'Base'], ['upperRelease1', 'Upper Release 1'], ['upperRelease2', 'Upper Release 2']] as const).map(([key, label]) => (
                    <Field label={label} key={key}><Input value={p[key]} maxLength={120} disabled={isGoat} onChange={e => edit(key, e.target.value)} /></Field>
                  ))}
                  <Field label="Animation Blending" valueText={`${p.release1Percent}% / ${100 - p.release1Percent}%`}>
                    <div className="vision-blend"><span>{p.release1Percent}% release 1</span><span>{100 - p.release1Percent}% release 2</span></div>
                    <Slider aria-label="Upper release 1 allocation" min={0} max={100} value={p.release1Percent} disabled={isGoat}
                      onChange={e => edit('release1Percent', +e.target.value)} />
                  </Field>
                </div>
              </div>
            </Disclosure>
            {isSaved && (
              <div className="vision-profile-tools">
                <Button variant="ghost" disabled={busy} onClick={() => leave(() => setOperation('copy'))}><Icon name="copy" size={16} />Duplicate saved profile</Button>
                <Button variant="danger" disabled={busy} onClick={() => leave(() => setOperation('delete'))}><Icon name="trash" size={16} />Delete saved profile</Button>
              </div>
            )}
          </>
        )}
      </div>
    </Surface>
    <DiscardDialog open={pending !== null} onKeep={() => setPending(null)} onDiscard={() => {
      const action = pending; setPending(null); reset(); action?.();
    }} />
  </>;
}
