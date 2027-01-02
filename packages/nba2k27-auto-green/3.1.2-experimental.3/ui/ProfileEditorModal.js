import { React, useEffect, useRef, useState, Badge, Button, Card, DiscardDialog, Disclosure, Field, Icon, Input, Modal, Notice, Select, SelectOption, Slider, StatusText, Toggle, useUnsavedChanges, } from './host.js';
import { NumberField } from './VisionShared.js';
import { HumanizationPreview } from './StickTrajectory.js';
import { DEFAULT_GOAT_BUILD_ID, GOAT_BUILDS, MAX_HEIGHT_INCHES, LAST_NAME_MODES, MAX_LAST_NAME_LENGTH, MAX_NICKNAME_LENGTH, MAX_WINGSPAN_OFFSET_INCHES, MIN_HEIGHT_INCHES, POSITIONS, findGoatBuild, formatFeetInches, inferProfileName, initialConfig, initialTiming, isDirectionalTrigger, meterArguments, normalizePosition, parseFeetInches, splitFeetInches, } from './ShotProfile.js';
const curveOptions = [
    ['smoothstep', 'Smoothstep'],
    ['cubicEaseInOut', 'Cubic ease in-out'],
    ['cubicBezier', 'Cubic Bezier'],
    ['smootherstep', 'Smootherstep'],
];
function normalizeBuildType(value) {
    return value === 'goat' ? 'goat' : 'custom';
}
function ProfilePage({ title, description, footer, children }) {
    return React.createElement("div", { role: "region", "aria-label": String(title) },
        React.createElement(Card, { title: title, description: description },
            React.createElement("div", { className: "stack" },
                children,
                React.createElement("div", { className: "button-group" }, footer))));
}
export function ProfileEditorModal({ page = false, profile, isSaved, fingerprint, settings, status, command, assistance, supportsProfileControls = false, saveControlsOnCreate = false, locked = false, run, busy, error, close }) {
    const initialBuildType = normalizeBuildType(profile.buildType);
    const initialGoatPreset = initialBuildType === 'goat'
        ? (findGoatBuild(profile.goatBuild) ?? GOAT_BUILDS[0])
        : undefined;
    const fallbackHeight = initialGoatPreset?.heightInches
        ?? (typeof profile.heightInches === 'number' && Number.isFinite(profile.heightInches) ? profile.heightInches : 78);
    const initialPosition = initialGoatPreset?.position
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
        recordedFlicks: (Array.isArray(baseConfig.recordedFlicks) ? baseConfig.recordedFlicks : []),
    };
    const [p, setP] = useState(baselineProfile);
    const [operation, setOperation] = useState('edit');
    const [feet, setFeet] = useState(initialHeight.feet);
    const [inches, setInches] = useState(initialHeight.inches);
    const [wingspanFeet, setWingspanFeet] = useState(initialWingspan.feet);
    const [wingspanInches, setWingspanInches] = useState(initialWingspan.inches);
    const [controls, setControls] = useState(initialControls);
    const [humanization, setHumanization] = useState(initialHumanization);
    const [targetFlicks, setTargetFlicks] = useState(15);
    const [captureError, setCaptureError] = useState('');
    const [captureBusy, setCaptureBusy] = useState(false);
    const [pending, setPending] = useState(null);
    const [savedDraft, setSavedDraft] = useState('');
    const rawCapture = status?.strokeCapture;
    const strokeCapture = rawCapture && (!rawCapture.profileId || rawCapture.profileId === p.id) ? rawCapture : null;
    const capturingFlicks = !!strokeCapture?.active;
    const captureRunning = !!status?.session?.running;
    const assistanceArmed = !!status?.output?.armed;
    const canStartFlickCapture = captureRunning && !assistanceArmed && !!command;
    const capturingRef = useRef(capturingFlicks);
    capturingRef.current = capturingFlicks;
    function mergeFlicks(existing, incoming) {
        if (!Array.isArray(incoming) || incoming.length === 0)
            return existing;
        const seen = new Set(existing.map(t => t.id));
        const added = incoming.filter(t => t && t.id && !seen.has(t.id));
        if (added.length === 0)
            return existing;
        return [...existing, ...added].slice(0, 32);
    }
    useEffect(() => {
        const incoming = strokeCapture?.templates;
        const shouldAutoEnable = !!strokeCapture?.completed;
        setHumanization(old => {
            const merged = Array.isArray(incoming) && incoming.length > 0 ? mergeFlicks(old.recordedFlicks, incoming) : old.recordedFlicks;
            const nextUse = shouldAutoEnable && merged.length > 0 ? true : old.useRecordedFlicks;
            if (merged === old.recordedFlicks && nextUse === old.useRecordedFlicks)
                return old;
            return { ...old, recordedFlicks: merged, useRecordedFlicks: nextUse };
        });
    }, [strokeCapture?.count, strokeCapture?.completed, strokeCapture?.profileId]);
    useEffect(() => () => {
        if (capturingRef.current && command)
            void command('strokeCaptureStop').catch(() => { });
    }, [command]);
    const lastGoatId = useRef(initialGoatPreset?.id ?? DEFAULT_GOAT_BUILD_ID);
    const customDraft = useRef({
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
    const leave = (action) => {
        if (busy)
            return;
        if (changed)
            setPending(() => action);
        else
            action();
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
    const edit = (key, value) => setP((old) => ({ ...old, [key]: value }));
    const editControl = (key, value) => setControls(old => ({ ...old, [key]: value }));
    const editHumanization = (key, value) => setHumanization(old => ({ ...old, [key]: value }));
    const humanizationVisible = !page && !!p.usesShotMeter && controls.inputMode === 'rhythm';
    const driftInvalid = humanizationVisible && (!Number.isFinite(humanization.axisDriftMinPercent)
        || !Number.isFinite(humanization.axisDriftMaxPercent)
        || humanization.axisDriftMinPercent < 0
        || humanization.axisDriftMaxPercent > 20
        || humanization.axisDriftMinPercent > humanization.axisDriftMaxPercent);
    const holdSpreadInvalid = humanizationVisible && (!Number.isFinite(humanization.endHoldMinMs)
        || !Number.isFinite(humanization.endHoldMaxMs)
        || humanization.endHoldMinMs < 0
        || humanization.endHoldMinMs > 250
        || humanization.endHoldMaxMs < 0
        || humanization.endHoldMaxMs > 300
        || humanization.endHoldMinMs > humanization.endHoldMaxMs
        || (humanization.endHoldMaxMs > 0 && humanization.endHoldMaxMs < 2));
    const jitterInvalid = humanizationVisible && (!Number.isFinite(humanization.timingJitterMs) || humanization.timingJitterMs < 0 || humanization.timingJitterMs > 15
        || !Number.isFinite(humanization.tempoJitterMs) || humanization.tempoJitterMs < 0 || humanization.tempoJitterMs > 15
        || !Number.isFinite(humanization.fatTailProbability) || humanization.fatTailProbability < 0 || humanization.fatTailProbability > 0.25
        || !Number.isFinite(humanization.microTremorPercent) || humanization.microTremorPercent < 0 || humanization.microTremorPercent > 5
        || !Number.isFinite(humanization.contextualDrift) || humanization.contextualDrift < 0 || humanization.contextualDrift > 1
        || !Number.isFinite(humanization.controlPointJitter) || humanization.controlPointJitter < 0 || humanization.controlPointJitter > 0.35);
    const saveBlocked = locked || (operation === 'edit' && (driftInvalid || holdSpreadInvalid || jitterInvalid));
    async function toggleFlickCapture() {
        if (!command)
            return;
        setCaptureBusy(true);
        setCaptureError('');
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
        }
        catch (e) {
            setCaptureError(e instanceof Error ? e.message : String(e));
        }
        finally {
            setCaptureBusy(false);
        }
    }
    async function clearFlicks() {
        setCaptureError('');
        setHumanization(old => ({ ...old, recordedFlicks: [], useRecordedFlicks: false }));
        if (command)
            await command('strokeCaptureClear').catch(() => { });
    }
    const availableCurves = initialHumanization.strokeCurve === 'linear' || humanization.strokeCurve === 'linear'
        ? [...curveOptions, ['linear', 'Linear (legacy)']]
        : curveOptions;
    const isGoat = normalizeBuildType(p.buildType) === 'goat';
    const activeGoat = isGoat ? (findGoatBuild(p.goatBuild) ?? GOAT_BUILDS[0]) : undefined;
    function applyGoatPreset(id) {
        const preset = findGoatBuild(id) ?? GOAT_BUILDS[0];
        lastGoatId.current = preset.id;
        const nextHeight = splitFeetInches(preset.heightInches);
        const nextWingspan = splitFeetInches(preset.wingspanInches);
        setFeet(nextHeight.feet);
        setInches(nextHeight.inches);
        setWingspanFeet(nextWingspan.feet);
        setWingspanInches(nextWingspan.inches);
        setP((old) => ({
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
    function selectBuildType(nextType) {
        if (nextType === (isGoat ? 'goat' : 'custom'))
            return;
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
        if (p.goatBuild)
            lastGoatId.current = p.goatBuild;
        const savedCustom = customDraft.current;
        const h = parseFeetInches(savedCustom.feet, savedCustom.inches);
        const w = parseFeetInches(savedCustom.wingspanFeet, savedCustom.wingspanInches);
        setFeet(savedCustom.feet);
        setInches(savedCustom.inches);
        setWingspanFeet(savedCustom.wingspanFeet);
        setWingspanInches(savedCustom.wingspanInches);
        setP((old) => ({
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
    const activePosition = activeGoat?.position ?? normalizePosition(p.position, activeHeight, p.name);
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
    function syncWingspanToHeight(nextFeet, nextInches) {
        if (isGoat)
            return;
        const h = parseFeetInches(nextFeet, nextInches);
        if (!Number.isFinite(h) || h < MIN_HEIGHT_INCHES || h > MAX_HEIGHT_INCHES)
            return;
        const w = parseFeetInches(wingspanFeet, wingspanInches);
        if (!Number.isFinite(w))
            return;
        const clamped = Math.min(h + MAX_WINGSPAN_OFFSET_INCHES, Math.max(h, w));
        if (clamped !== w) {
            const split = splitFeetInches(clamped);
            setWingspanFeet(split.feet);
            setWingspanInches(split.inches);
        }
    }
    const directional = isDirectionalTrigger(controls.inputMode, controls.trigger);
    function saveProfile() {
        if (saveBlocked || busy)
            return;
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
    return React.createElement(React.Fragment, null,
        React.createElement(Surface, { open: true, title: operation === 'delete' ? 'Delete this shot profile?' : operation === 'copy' ? 'Duplicate shot profile' : isSaved ? 'Edit shot profile' : 'Create a shot profile', onClose: () => leave(close), wide: operation === 'edit', description: operation === 'delete' ? 'The saved shot profile will be removed. Recorded clips remain on disk.' : page ? 'Match the player build and jump shot you use in NBA 2K27.' : 'Match the player build, shooting controls, and jump shot you use in NBA 2K27.', footer: React.createElement(React.Fragment, null,
                React.createElement(Button, { disabled: busy, onClick: () => leave(close) }, operation === 'delete' ? 'Keep profile' : 'Cancel'),
                React.createElement(Button, { variant: operation === 'delete' ? 'danger' : 'primary', disabled: busy || saveBlocked, onClick: () => {
                        if (saveBlocked)
                            return;
                        if (operation === 'delete')
                            void run('profileDelete', { id: p.id, stopDetection: true }, close);
                        else if (operation === 'copy')
                            void run('profileDuplicate', { id: p.id, name: inferredName }, close);
                        else
                            saveProfile();
                    } }, operation === 'delete' ? 'Delete profile' : operation === 'copy' ? 'Create copy' : 'Save shot profile')) },
            React.createElement("div", { className: "stack" },
                error && React.createElement(Notice, { tone: "danger" }, error),
                savedDraft && error && React.createElement(Notice, { tone: "warning" }, "The profile was saved. Save again to retry the shooting controls."),
                locked && React.createElement(Notice, { tone: "warning" }, "Wait for any active recording or shutdown to finish before saving shot profile or shooting control changes."),
                operation === 'delete' ? (React.createElement("p", null,
                    "Delete ",
                    React.createElement("strong", null, profile.name),
                    " from AccessRelay Studio?")) : operation === 'copy' ? (React.createElement("p", null,
                    "Create a duplicate of ",
                    React.createElement("strong", null, inferredName),
                    "? You can change its nickname afterward.")) : (React.createElement(React.Fragment, null,
                    React.createElement(Field, { label: "Nickname (optional)", hint: "Shown before the build name. Use it to tell apart two shot setups for the same player." },
                        React.createElement(Input, { value: p.nickname ?? '', maxLength: MAX_NICKNAME_LENGTH, onChange: e => edit('nickname', e.target.value) })),
                    React.createElement(Field, { label: "Last Name", hint: `From MyCAREER → Appearance → Vitals. ${LAST_NAME_MODES} show it under your player instead of your gamertag.` },
                        React.createElement(Input, { value: p.lastName ?? '', maxLength: MAX_LAST_NAME_LENGTH, onChange: e => edit('lastName', e.target.value) })),
                    React.createElement(Field, { label: "Build Type" },
                        React.createElement("div", { className: "nba-build-type-switch", role: "group", "aria-label": "Build Type" },
                            React.createElement(Button, { variant: !isGoat ? 'primary' : 'ghost', "aria-pressed": !isGoat, onClick: () => selectBuildType('custom') }, "Custom"),
                            React.createElement(Button, { variant: isGoat ? 'primary' : 'ghost', "aria-pressed": isGoat, onClick: () => selectBuildType('goat') }, "GOAT"))),
                    isGoat && activeGoat && (React.createElement(Field, { label: "GOAT Build" },
                        React.createElement(Select, { value: activeGoat.id, onValueChange: applyGoatPreset }, GOAT_BUILDS.map(build => (React.createElement(SelectOption, { key: build.id, value: build.id },
                            build.position,
                            " \u00B7 ",
                            build.name,
                            " (",
                            formatFeetInches(build.heightInches),
                            " \u00B7 ",
                            formatFeetInches(build.wingspanInches),
                            " wingspan)")))))),
                    React.createElement(Field, { label: "Position" },
                        React.createElement(Select, { value: activePosition, disabled: isGoat, onValueChange: v => edit('position', v) }, POSITIONS.map(pos => (React.createElement(SelectOption, { key: pos.id, value: pos.id }, pos.label))))),
                    React.createElement("div", { className: "form-grid" },
                        React.createElement("div", { className: "vision-height-group" },
                            React.createElement("div", { className: "vision-height-fields" },
                                React.createElement(Field, { label: "Height feet" },
                                    React.createElement(Input, { type: "number", min: 5, max: isGoat ? 9 : 7, step: 1, value: feet, disabled: isGoat, onChange: e => { setFeet(e.target.value); syncWingspanToHeight(e.target.value, inches); } })),
                                React.createElement(Field, { label: "Height inches" },
                                    React.createElement(Input, { type: "number", min: 0, max: 11, step: 1, value: inches, disabled: isGoat, onChange: e => { setInches(e.target.value); syncWingspanToHeight(feet, e.target.value); } }))),
                            React.createElement("p", { className: "field-hint" }, activeGoat
                                ? `Fixed to ${activeGoat.name} GOAT build (${formatFeetInches(activeGoat.heightInches)} · expands past Custom limits).`
                                : `NBA 2K27 MyPLAYER range: ${formatFeetInches(MIN_HEIGHT_INCHES)}–${formatFeetInches(MAX_HEIGHT_INCHES)}.`)),
                        React.createElement("div", { className: "vision-height-group" },
                            React.createElement("div", { className: "vision-height-fields" },
                                React.createElement(Field, { label: "Wingspan feet" },
                                    React.createElement(Input, { type: "number", min: Math.floor(minWingspan / 12), max: isGoat ? 10 : Math.floor(maxWingspan / 12), step: 1, value: wingspanFeet, disabled: isGoat, onChange: e => setWingspanFeet(e.target.value) })),
                                React.createElement(Field, { label: "Wingspan inches" },
                                    React.createElement(Input, { type: "number", min: 0, max: 11, step: 1, value: wingspanInches, disabled: isGoat, onChange: e => setWingspanInches(e.target.value) }))),
                            React.createElement("p", { className: "field-hint" }, activeGoat
                                ? `Fixed to ${activeGoat.name} GOAT build (${formatFeetInches(activeGoat.wingspanInches)}).`
                                : `Range for ${formatFeetInches(activeHeight)}: ${formatFeetInches(minWingspan)}–${formatFeetInches(maxWingspan)}.`))),
                    !page && (React.createElement(React.Fragment, null,
                        React.createElement(Toggle, { label: "Visibility for Shots (shot meter on)", description: "Live meter assistance requires the shot meter enabled in NBA 2K27. Meter-off evaluation has a separate capture purpose.", checked: p.usesShotMeter, onChange: value => { edit('usesShotMeter', value); if (!value)
                                edit('meterReleaseType', ''); } }),
                        React.createElement("div", { className: "form-grid" },
                            React.createElement(Field, { label: "Shooting input", info: "Rhythm shooting is currently supported for tempo and green-window timing." },
                                React.createElement(Select, { value: controls.inputMode, onValueChange: v => editControl('inputMode', v) },
                                    React.createElement(SelectOption, { value: "rhythm" }, "Rhythm \u00B7 right stick"))),
                            React.createElement(Field, { label: "Shot activation", info: "Assign Auto-Green Shot to a button or paddle on Studio's Controller page." },
                                React.createElement(Select, { value: controls.activation, onValueChange: v => editControl('activation', v) },
                                    React.createElement(SelectOption, { value: "tap" }, directional ? 'Push once' : 'Tap once'),
                                    React.createElement(SelectOption, { value: "hold" }, "Hold through shot"))),
                            React.createElement(Field, { label: "Camera" },
                                React.createElement(Select, { value: p.cameraView, onValueChange: v => edit('cameraView', v) }, ['2K', '2K Low', '2K Legacy'].map(camera => React.createElement(SelectOption, { key: camera, value: camera }, camera))))))),
                    humanizationVisible && (React.createElement(Disclosure, { title: "Input humanization & curve easing", defaultOpen: true },
                        React.createElement("div", { className: "stack" },
                            React.createElement("div", { className: "nba-humanization-grid" },
                                React.createElement(Field, { label: "Stroke curve easing", info: "Controls how virtual right-stick velocity ramps up and tapers off during the flick to mimic a human thumb." },
                                    React.createElement(Select, { value: humanization.strokeCurve, disabled: busy || locked, onValueChange: v => editHumanization('strokeCurve', v) }, availableCurves.map(([value, label]) => (React.createElement(SelectOption, { key: value, value: value }, label))))),
                                React.createElement(Field, { label: "Jitter distribution", info: "Gaussian produces a natural bell curve with occasional late outliers. Uniform produces a flat box shape." },
                                    React.createElement(Select, { value: humanization.jitterDistribution, disabled: busy || locked || !humanization.humanizationEnabled, onValueChange: v => editHumanization('jitterDistribution', v) },
                                        React.createElement(SelectOption, { value: "gaussian" }, "Gaussian bell curve (biological)"),
                                        React.createElement(SelectOption, { value: "uniform" }, "Uniform flat (legacy)")))),
                            React.createElement(HumanizationPreview, { strokeCurve: humanization.strokeCurve, anchorFraction: assistance?.stickTrajectory?.anchorFraction ?? baseConfig.anchorFraction ?? 0.85, humanizationEnabled: !!humanization.humanizationEnabled, jitterDistribution: humanization.jitterDistribution === 'uniform' ? 'uniform' : 'gaussian', timingJitterMs: Number.isFinite(humanization.timingJitterMs) ? humanization.timingJitterMs : 0, fatTailProbability: Number.isFinite(humanization.fatTailProbability) ? humanization.fatTailProbability : 0, microTremorPercent: Number.isFinite(humanization.microTremorPercent) ? humanization.microTremorPercent : 0, contextualDrift: Number.isFinite(humanization.contextualDrift) ? humanization.contextualDrift : 0, controlPointJitter: Number.isFinite(humanization.controlPointJitter) ? humanization.controlPointJitter : 0, endHoldMinMs: Number.isFinite(humanization.endHoldMinMs) ? humanization.endHoldMinMs : 0, endHoldMaxMs: Number.isFinite(humanization.endHoldMaxMs) ? humanization.endHoldMaxMs : 0, useRecordedFlicks: !!humanization.useRecordedFlicks, recordedFlicks: humanization.recordedFlicks }),
                            React.createElement(Toggle, { label: "Enable input humanization", description: "Applies fresh OS-entropy timing jitter, tempo jitter, X-axis wobble, micro-tremor, and contextual drift per shot.", checked: !!humanization.humanizationEnabled, disabled: busy || locked, onChange: checked => editHumanization('humanizationEnabled', checked) }),
                            React.createElement("div", { className: "nba-humanization-grid" },
                                React.createElement(Field, { label: "Timing jitter \u00B7 \u00B1ms", info: "Offset around the release anchor (typical 2\u20134 ms). Stays inside your green window while breaking up identical timestamps." },
                                    React.createElement(Input, { type: "number", min: 0, max: 15, step: 0.5, value: humanization.timingJitterMs, disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('timingJitterMs', e.target.value === '' ? NaN : +e.target.value) })),
                                React.createElement(Field, { label: "Tempo jitter \u00B7 \u00B1ms", info: "Offset applied to the upward flick duration, correlated with timing when contextual drift is active." },
                                    React.createElement(Input, { type: "number", min: 0, max: 15, step: 0.5, value: humanization.tempoJitterMs, disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('tempoJitterMs', e.target.value === '' ? NaN : +e.target.value) })),
                                React.createElement(Field, { label: "Fat-tail outlier chance \u00B7 %", info: "Probability of an occasional wider late-biased spike mimicking nerves, fatigue, or a late closeout. Ignored by auto-tuning unless it pushes with the miss." },
                                    React.createElement(Input, { type: "number", min: 0, max: 25, step: 1, value: Math.round((humanization.fatTailProbability ?? 0) * 100), disabled: busy || locked || !humanization.humanizationEnabled || humanization.jitterDistribution === 'uniform', onChange: e => editHumanization('fatTailProbability', e.target.value === '' ? NaN : +e.target.value / 100) })),
                                React.createElement(Field, { label: "X-axis drift min \u00B7 %", info: "Minimum horizontal stick wobble left or right mid-flick (typical 2\u20138%)." },
                                    React.createElement(Input, { type: "number", min: 0, max: 20, step: 0.5, "aria-invalid": driftInvalid, value: humanization.axisDriftMinPercent, disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('axisDriftMinPercent', e.target.value === '' ? NaN : +e.target.value) })),
                                React.createElement(Field, { label: "X-axis drift max \u00B7 %", info: "Maximum horizontal stick wobble left or right mid-flick.", hint: driftInvalid ? 'Max must be between Min and 20%.' : undefined },
                                    React.createElement(Input, { type: "number", min: 0, max: 20, step: 0.5, "aria-invalid": driftInvalid, value: humanization.axisDriftMaxPercent, disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('axisDriftMaxPercent', e.target.value === '' ? NaN : +e.target.value) })),
                                React.createElement(Field, { label: "Micro-tremor \u00B7 %", info: "Per-sample stick friction and thumb micro-tremor overlaid along the flick to break smooth velocity derivatives." },
                                    React.createElement(Input, { type: "number", min: 0, max: 5, step: 0.1, value: humanization.microTremorPercent, disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('microTremorPercent', e.target.value === '' ? NaN : +e.target.value) })),
                                React.createElement(Field, { label: "Contextual drift \u00B7 %", info: "Couples variance and drift to live context load (moving, contested, minimal-green, or stream uncertainty)." },
                                    React.createElement(Input, { type: "number", min: 0, max: 100, step: 5, value: Math.round((humanization.contextualDrift ?? 0) * 100), disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('contextualDrift', e.target.value === '' ? NaN : +e.target.value / 100) })),
                                React.createElement(Field, { label: "Curve shape spread \u00B7 %", info: "Randomizes the interior Bezier control points per shot so some flicks ramp earlier (front-loaded) and others later (back-loaded) while keeping the release anchor exact." },
                                    React.createElement(Input, { type: "number", min: 0, max: 35, step: 1, value: Math.round((humanization.controlPointJitter ?? 0) * 100), disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('controlPointJitter', e.target.value === '' ? NaN : +e.target.value / 100) })),
                                React.createElement(Field, { label: "Hold spread min \u00B7 ms", info: "Lower bound for the post-release full-up hold phase. Automatically floors at ceil(2000 / min(fps, 60)) + 2 ms (36 ms at 60 Hz) so the game always sees at least 2 full-up frames." },
                                    React.createElement(Input, { type: "number", min: 0, max: 250, step: 1, "aria-invalid": holdSpreadInvalid, value: humanization.endHoldMinMs, disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('endHoldMinMs', e.target.value === '' ? NaN : +e.target.value) })),
                                React.createElement(Field, { label: "Hold spread max \u00B7 ms", info: "Upper bound for the post-release full-up hold phase.", hint: holdSpreadInvalid ? 'Max must be between Min and 300 ms (or 0 to disable).' : undefined },
                                    React.createElement(Input, { type: "number", min: 0, max: 300, step: 1, "aria-invalid": holdSpreadInvalid, value: humanization.endHoldMaxMs, disabled: busy || locked || !humanization.humanizationEnabled, onChange: e => editHumanization('endHoldMaxMs', e.target.value === '' ? NaN : +e.target.value) }))),
                            React.createElement("div", { className: "nba-flick-recorder" },
                                React.createElement("div", { className: "nba-flick-recorder-head" },
                                    React.createElement("p", { className: "nba-flick-recorder-title" }, "Recorded human flicks (this shot profile)"),
                                    React.createElement(Badge, { tone: humanization.recordedFlicks.length >= targetFlicks ? 'success' : 'neutral' }, `${humanization.recordedFlicks.length} / ${targetFlicks} flicks`)),
                                React.createElement(Toggle, { label: "Replay recorded physical flicks", description: "Randomly picks a verified Excellent Tempo flick for this profile and time-stretches it to match the live shot speed.", checked: !!humanization.useRecordedFlicks, disabled: busy || locked || humanization.recordedFlicks.length === 0, onChange: checked => editHumanization('useRecordedFlicks', checked) }),
                                React.createElement("div", { className: "nba-humanization-grid" },
                                    React.createElement(Field, { label: "Target flicks", info: "How many verified Excellent Tempo flicks to capture before auto-completing (5\u201320 recommended)." },
                                        React.createElement(Input, { type: "number", min: 5, max: 20, step: 1, value: targetFlicks, disabled: busy || locked || capturingFlicks, onChange: e => {
                                                const n = Math.round(+e.target.value);
                                                if (Number.isFinite(n))
                                                    setTargetFlicks(Math.max(5, Math.min(20, n)));
                                            } }))),
                                React.createElement("p", { className: "nba-flick-recorder-count" }, `${humanization.recordedFlicks.length} / ${targetFlicks} Excellent Tempo flicks captured${strokeCapture?.discardedCount ? ` · ${strokeCapture.discardedCount} discarded` : ''}`),
                                !captureRunning && !capturingFlicks && (React.createElement(StatusText, null, "Start live gameplay capture (with Auto-assistance off) to record verified Excellent Tempo flicks for this profile.")),
                                captureRunning && assistanceArmed && !capturingFlicks && (React.createElement(StatusText, null, "Turn off Auto-assistance first so you can shoot manually.")),
                                strokeCapture?.completed && humanization.recordedFlicks.length > 0 && (React.createElement(Notice, { tone: "success" }, `Capture complete! ${humanization.recordedFlicks.length} Excellent Tempo flicks captured for this shot profile. Click Save shot profile to keep them.`)),
                                strokeCapture?.message && !strokeCapture.completed && (React.createElement(StatusText, { live: capturingFlicks }, strokeCapture.phase === 'Countdown' && strokeCapture.countdownSeconds > 0
                                    ? `Starting in ${strokeCapture.countdownSeconds}…`
                                    : strokeCapture.message)),
                                captureError && React.createElement(Notice, { tone: "danger" }, captureError),
                                React.createElement("div", { className: "nba-flick-recorder-actions" },
                                    React.createElement(Button, { variant: capturingFlicks ? 'danger' : 'secondary', disabled: busy || locked || captureBusy || (!capturingFlicks && !canStartFlickCapture), onClick: () => void toggleFlickCapture() },
                                        React.createElement(Icon, { name: capturingFlicks ? 'stop' : 'radio', size: 16 }),
                                        capturingFlicks ? 'Stop recording' : 'Record physical flicks'),
                                    React.createElement(Button, { variant: "ghost", disabled: busy || locked || captureBusy || humanization.recordedFlicks.length === 0, onClick: () => void clearFlicks() },
                                        React.createElement(Icon, { name: "trash", size: 16 }),
                                        "Clear flicks")))))),
                    React.createElement(Disclosure, { title: "Player & jump shot details (optional)" },
                        React.createElement("div", { className: "stack" },
                            React.createElement("div", { className: "form-grid" },
                                React.createElement(NumberField, { label: "Three-point rating", min: 0, max: 100, value: p.threePointRating, onChange: v => edit('threePointRating', v) }),
                                React.createElement(Field, { label: "Release Speed" },
                                    React.createElement(Select, { value: p.shotSpeed, onValueChange: v => edit('shotSpeed', +v) }, [0, 1, 2, 3, 4].map(speed => (React.createElement(SelectOption, { key: speed, value: speed },
                                        speed,
                                        " / 4 (",
                                        speed * 25,
                                        "%)",
                                        speed === 0 ? ' · slowest' : speed === 4 ? ' · fastest' : ''))))),
                                !page && p.usesShotMeter && (React.createElement(Field, { label: "Shot Timing Visual Cue" },
                                    React.createElement(Input, { value: p.meterReleaseType, maxLength: 120, placeholder: "Optional (e.g., Push, Set Point, Release)", onChange: e => edit('meterReleaseType', e.target.value) }))),
                                [['base', 'Base'], ['upperRelease1', 'Upper Release 1'], ['upperRelease2', 'Upper Release 2']].map(([key, label]) => (React.createElement(Field, { label: label, key: key },
                                    React.createElement(Input, { value: p[key], maxLength: 120, disabled: isGoat, onChange: e => edit(key, e.target.value) })))),
                                React.createElement(Field, { label: "Animation Blending", valueText: `${p.release1Percent}% / ${100 - p.release1Percent}%` },
                                    React.createElement("div", { className: "vision-blend" },
                                        React.createElement("span", null,
                                            p.release1Percent,
                                            "% release 1"),
                                        React.createElement("span", null,
                                            100 - p.release1Percent,
                                            "% release 2")),
                                    React.createElement(Slider, { "aria-label": "Upper release 1 allocation", min: 0, max: 100, value: p.release1Percent, disabled: isGoat, onChange: e => edit('release1Percent', +e.target.value) }))))),
                    isSaved && (React.createElement("div", { className: "vision-profile-tools" },
                        React.createElement(Button, { variant: "ghost", disabled: busy, onClick: () => leave(() => setOperation('copy')) },
                            React.createElement(Icon, { name: "copy", size: 16 }),
                            "Duplicate saved profile"),
                        React.createElement(Button, { variant: "danger", disabled: busy, onClick: () => leave(() => setOperation('delete')) },
                            React.createElement(Icon, { name: "trash", size: 16 }),
                            "Delete saved profile"))))))),
        React.createElement(DiscardDialog, { open: pending !== null, onKeep: () => setPending(null), onDiscard: () => {
                const action = pending;
                setPending(null);
                reset();
                action?.();
            } }));
}
