import { React, useEffect, useRef, useState, Button, Card, Field, Input, Notice, Select, SelectOption, ProfilePicker, GameplayPreview, Icon, Checkbox, useUnsavedChanges } from './host.js';
import { adjustMeterCalibration, successfulMeterResult } from './MeterCalibration.js';
import { StickTrajectoryGraph } from './StickTrajectory.js';
import { suggestedCopyName } from './ShotProfile.js';
export const meterDefaults = { version: 1, enabled: true, inputMode: 'rhythm', trigger: 'largeRight', activation: 'hold', style: 'curved', viewport: { left: 0, top: 0, width: 1, height: 1 },
    targetRed: 80, targetGreen: 210, targetBlue: 95, colorToleranceDegrees: 30, holdMs: 70, acquisitionWindowMs: 800, strokeDurationMs: 56, anchorFraction: .85,
    upHoldMs: 48, targetProgress: .75, smoothStroke: false, autoOcrTiming: true, calibrationTrial: false, confirmed: false, gameBuild: '', results: [], calibratedWidth: 0, calibratedHeight: 0 };
export function meterArguments(configuration, settings) {
    return { configuration, videoDelayMs: settings.estimatedVideoDelayMs ?? 0, inputDelayMs: settings.estimatedInputDelayMs ?? 0,
        correctionMs: settings.correctionMs ?? 0, tempoCorrectionMs: settings.tempoCorrectionMs ?? 0,
        minimumConfidence: settings.minimumConfidence ?? .65, maximumUncertaintyMs: settings.maximumUncertaintyMs ?? 12,
        shootButton: settings.shootButton ?? 'x', streamTelemetry: settings.streamTelemetry ?? { enabled: true, region: { left: .45, top: 0, width: .55, height: .22 } } };
}
const fmt = (v, digits = 1) => typeof v === 'number' && Number.isFinite(v) ? v.toFixed(digits) : '—';
const paddleTriggers = ['largeRight', 'largeLeft', 'smallRight', 'smallLeft'];
const triggerLabels = {
    a: 'A', b: 'B', x: 'X', y: 'Y', leftBumper: 'LB', rightBumper: 'RB', leftTrigger: 'LT', rightTrigger: 'RT',
    dPadUp: 'D-pad up', dPadDown: 'D-pad down', dPadLeft: 'D-pad left', dPadRight: 'D-pad right',
    leftStick: 'Left stick click', rightStick: 'Right stick click', menu: 'Menu', view: 'View',
    leftUp: 'Left stick up', leftDown: 'Left stick down', leftLeft: 'Left stick left', leftRight: 'Left stick right',
    rightUp: 'Right stick up', rightDown: 'Right stick down', rightLeft: 'Right stick left', rightRight: 'Right stick right',
    largeRight: 'P4 · Large right paddle', largeLeft: 'P3 · Large left paddle',
    smallRight: 'P2 · Small right paddle', smallLeft: 'P1 · Small left paddle', physicalStick: 'Physical right-stick down'
};
const timingOptions = [['early', 'Early'], ['slightlyEarly', 'Slightly early'], ['excellent', 'Excellent'], ['slightlyLate', 'Slightly late'], ['late', 'Late']];
const tempoOptions = [['none', 'No tempo shown'], ['fast', 'Fast'], ['slightlyFast', 'Slightly fast'], ['excellent', 'Excellent'], ['slightlySlow', 'Slightly slow'], ['slow', 'Slow']];
const initialConfig = (s) => {
    const p = s.pluginAssistance;
    const hasExcellent = p?.results?.some((r) => successfulMeterResult(r, p.inputMode));
    const legacyUncalibrated = p && !p.confirmed && !hasExcellent && (p.inputMode ?? 'rhythm') === 'rhythm'
        && (p.targetProgress === 1 || p.targetProgress === .88);
    const legacyStick = p && p.confirmed && !p.trigger ? { trigger: 'physicalStick' } : {};
    return { ...meterDefaults, ...p, ...legacyStick, ...(legacyUncalibrated ? { strokeDurationMs: 56, anchorFraction: .85, targetProgress: .75 } : {}),
        enabled: true, gameBuild: p?.gameBuild || s.trainingCapture?.gameBuild || '' };
};
const initialTiming = (s) => {
    const p = s.pluginAssistance;
    const hasExcellent = p?.results?.some((r) => successfulMeterResult(r, p.inputMode));
    const uncalibrated = !p?.confirmed && !hasExcellent;
    const zeroDelays = (s.estimatedVideoDelayMs ?? 0) === 0 && (s.estimatedInputDelayMs ?? 0) === 0 && (s.correctionMs ?? 0) === 0;
    const legacyLateTarget = uncalibrated && (p?.inputMode ?? 'rhythm') === 'rhythm' && (p?.targetProgress === 1 || p?.targetProgress === .88);
    return { ...s, minimumConfidence: p?.enabled ? s.minimumConfidence : .65,
        maximumUncertaintyMs: p?.enabled ? s.maximumUncertaintyMs : 12,
        ...(uncalibrated && zeroDelays ? { estimatedVideoDelayMs: 60, estimatedInputDelayMs: 15 } : {}),
        ...(legacyLateTarget && (s.correctionMs ?? 0) < 0 ? { correctionMs: 0 } : {}) };
};
const practiceTrial = (before = '') => ({ active: false, before, autoReceipt: '', pauseStarted: false, pausePromise: null });
const emptySettings = {};
export function MeterAssistance({ state = {}, status, command, captureWindow, editProfile }) {
    const saved = state.settings ?? emptySettings, s = status ?? state.status ?? {}, session = s.session ?? {}, signal = s.signal ?? {}, profile = state.selectedProfile;
    const [config, setConfig] = useState(() => initialConfig(saved)), [timing, setTiming] = useState(() => initialTiming(saved));
    const [dirty, setDirty] = useState(false), [busy, setBusy] = useState(''), [error, setError] = useState('');
    const [feedback, setFeedback] = useState({ timing: '', tempo: '', shotType: '' }), [skipped, setSkipped] = useState('');
    const [savedResult, setSavedResult] = useState('');
    const [autoSubmitPractice, setAutoSubmitPractice] = useState(false);
    const feedbackEpoch = useRef(0);
    const [resultMessage, setResultMessage] = useState('');
    const [adjustmentFailed, setAdjustmentFailed] = useState(false);
    const [copying, setCopying] = useState(false);
    const [copyName, setCopyName] = useState('');
    const savingFeedback = useRef(false);
    const appliedAdjustment = useRef(null);
    const rearmProfile = useRef('');
    const previousProfileId = useRef(profile?.id ?? '');
    const [connectionConfirmed, setConnectionConfirmed] = useState(false);
    const trial = useRef(practiceTrial());
    const commandRef = useRef(command), lifecycle = useRef({ mounted: false, epoch: 0 });
    const starting = useRef(null);
    commandRef.current = command;
    useEffect(() => {
        lifecycle.current.mounted = true;
        lifecycle.current.epoch++;
        return () => {
            lifecycle.current.mounted = false;
            lifecycle.current.epoch++;
            const pending = starting.current;
            if (pending) {
                pending.cancelled = true;
                void cleanupStart(pending);
            }
            else if (trial.current.active)
                void pauseTrial(trial.current);
        };
    }, []);
    useUnsavedChanges(dirty);
    useEffect(() => {
        const profileChanged = previousProfileId.current !== (profile?.id ?? '');
        if (profileChanged)
            previousProfileId.current = profile?.id ?? '';
        if (dirty && !profileChanged)
            return;
        const expected = appliedAdjustment.current;
        if (!profileChanged && expected && (saved.correctionMs !== expected.correctionMs || saved.pluginAssistance?.strokeDurationMs !== expected.strokeDurationMs))
            return;
        appliedAdjustment.current = null;
        if (profileChanged)
            setDirty(false);
        setConfig(initialConfig(saved));
        setTiming(initialTiming(saved));
    }, [saved, dirty, profile?.id]);
    const locked = !!session.running || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized), working = !!busy || !!s.busy;
    const output = s.output ?? {}, calibration = state.assistance ?? {}, receipt = s.lastAction;
    const savedTrial = saved.pluginAssistance?.calibrationTrial ?? !saved.pluginAssistance?.confirmed;
    const savedCorrection = (savedTrial ? undefined : saved.feedbackTimingCorrections?.[calibration.key]) ?? saved.correctionMs ?? 0;
    const strokeCorrection = session.running && session.modelReady && Number.isFinite(s.ocrEffectiveTimingMs)
        ? s.ocrEffectiveTimingMs : savedCorrection;
    const diagnostic = s.diagnosticRecording, recordingDiagnostics = !!diagnostic?.isRecording;
    const savingDiagnostics = !!diagnostic && !diagnostic.isRecording && !diagnostic.isFinalized;
    const switchingBlocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording || working || dirty;
    const nativeStats = s.streamTelemetry?.direct;
    const streamStats = nativeStats ?? s.streamTelemetry?.latest;
    const signature = receipt ? `${receipt.runId}:${receipt.id}` : '';
    const matching = !!receipt && receipt.configurationKey === calibration.key
        && (!s.lastAttempt || (s.lastAttempt.id === receipt.id && s.lastAttempt.runId === receipt.runId && s.lastAttempt.outcome !== 'cancelled'));
    const used = (calibration.currentResults ?? []).some((r) => r.receiptId === receipt?.id && r.runId === receipt?.runId);
    const connected = s.controllerConnection?.connected ?? connectionConfirmed;
    const inputMissing = s.controllerConnection?.inputConnected === false;
    const source = s.selectedSourceId ?? state.selectedSourceId;
    const differentSize = session.captureWidth > 0 && config.calibratedWidth > 0
        && (session.captureWidth !== config.calibratedWidth || session.captureHeight !== config.calibratedHeight);
    const accepted = !!calibration.accepted && !differentSize, successes = differentSize ? 0 : calibration.successfulTrials ?? 0;
    const awaitingFeedback = !accepted && matching && !used && signature !== skipped;
    const ocr = s.ocrFeedback;
    const ocrMatches = !!ocr && !!receipt && ocr.receiptId === receipt.id && ocr.runId === receipt.runId;
    // A result belongs to the trial this page started. Never adopt an old receipt
    // when opening the page, switching profiles or enabling automatic practice.
    useEffect(() => () => { cancelFeedback(); cancelStart(); }, [profile?.id, source]);
    useEffect(() => {
        const owner = trial.current;
        if (!owner.active || owner.pauseStarted || !matching || signature === owner.before)
            return;
        if (autoSubmitPractice && awaitingFeedback)
            owner.autoReceipt = signature;
        void pauseTrial(owner);
    }, [signature, matching]);
    const automaticReady = autoSubmitPractice && config.autoOcrTiming && !accepted && !!profile?.usesShotMeter && !!source
        && connected && !inputMissing && session.running && !session.sourceStale && !s.stopping;
    useEffect(() => {
        const pending = trial.current.autoReceipt;
        if (!automaticReady || (pending && (signature !== pending || s.lastAttempt?.outcome === 'cancelled')))
            cancelAutomatic();
    }, [automaticReady, signature, s.lastAttempt?.outcome]);
    useEffect(() => { setFeedback({ timing: '', tempo: '', shotType: '' }); }, [signature]);
    useEffect(() => {
        if (!awaitingFeedback || !ocrMatches || !config.autoOcrTiming || ocr.feedbackEligible === false || receipt?.eligibleForFeedback === false)
            return;
        const nextFeedback = {
            shotType: config.inputMode === 'rhythm' ? (ocr.shotType || 'rhythm') : '',
            timing: ocr.timing || '',
            tempo: config.inputMode === 'rhythm' ? (ocr.shotType === 'timing' ? 'none' : (ocr.tempo || 'none')) : 'none'
        };
        setFeedback(old => (old.timing || old.shotType ? old : nextFeedback));
        if (automaticReady && !dirty && trial.current.autoReceipt === signature && nextFeedback.timing
            && (config.inputMode !== 'rhythm' || (nextFeedback.shotType && nextFeedback.tempo))) {
            void saveFeedbackWith(nextFeedback, true);
        }
    }, [awaitingFeedback, ocrMatches, signature, config.autoOcrTiming, automaticReady, ocr?.timing, ocr?.tempo,
        ocr?.shotType, ocr?.feedbackEligible, receipt?.eligibleForFeedback]);
    async function run(action, args) {
        if (lifecycle.current.mounted) {
            setBusy(action);
            setError('');
        }
        try {
            return await commandRef.current(action, args);
        }
        catch (e) {
            if (lifecycle.current.mounted)
                setError(e instanceof Error ? e.message : String(e));
            throw e;
        }
        finally {
            if (lifecycle.current.mounted)
                setBusy('');
        }
    }
    const invoke = (action, args) => { void run(action, args).catch(() => { }); };
    async function pauseTrial(owner, force = false) {
        if (owner.pausePromise) {
            const message = await owner.pausePromise;
            if (!force)
                return message;
        }
        if (!owner.active && !force)
            return '';
        owner.pauseStarted = true;
        if (lifecycle.current.mounted)
            setBusy('armedSet');
        owner.pausePromise = (async () => {
            try {
                await commandRef.current('armedSet', { armed: false });
                owner.active = false;
                return '';
            }
            catch (e) {
                owner.autoReceipt = '';
                let message = `Could not pause automatic reversal: ${e instanceof Error ? e.message : String(e)}`;
                try {
                    await commandRef.current('stop');
                    owner.active = false;
                    message += ' Preview stopped to disable assistance.';
                }
                catch (stopError) {
                    message += ` Preview could not be stopped: ${stopError instanceof Error ? stopError.message : String(stopError)}`;
                }
                if (lifecycle.current.mounted)
                    setError(message);
                return message;
            }
        })();
        try {
            return await owner.pausePromise;
        }
        finally {
            owner.pausePromise = null;
            if (lifecycle.current.mounted)
                setBusy('');
        }
    }
    function startOperation(automatic) {
        const operation = { epoch: lifecycle.current.epoch, automatic, cancelled: false, armAttempted: false, trial: practiceTrial(signature) };
        starting.current = operation;
        return operation;
    }
    const currentStart = (operation) => lifecycle.current.mounted && !operation.cancelled
        && operation.epoch === lifecycle.current.epoch && starting.current === operation;
    async function cleanupStart(operation, afterArm = false) {
        const errors = [];
        if (operation.armAttempted) {
            const message = await pauseTrial(operation.trial, afterArm || !operation.trial.active);
            if (message)
                errors.push(message);
        }
        return errors;
    }
    function cancelStart() { if (starting.current)
        starting.current.cancelled = true; }
    function cancelFeedback() { feedbackEpoch.current++; trial.current.autoReceipt = ''; }
    function cancelAutomatic() {
        if (trial.current.autoReceipt)
            cancelFeedback();
        const pending = starting.current;
        if (pending?.automatic && !pending.cancelled) {
            pending.cancelled = true;
            void cleanupStart(pending);
        }
    }
    async function pauseAssistance() {
        cancelFeedback();
        cancelStart();
        rearmProfile.current = '';
        await pauseTrial(trial.current, true);
    }
    async function stopPreview() {
        cancelFeedback();
        cancelStart();
        rearmProfile.current = '';
        try {
            await run('stop');
            trial.current.active = false;
        }
        catch { /* Keep ownership so navigation can retry disabling this trial. */ }
    }
    const edit = (key, value) => { setConfig((old) => ({ ...old, [key]: value })); setDirty(true); };
    const editTiming = (key, value) => { setTiming((old) => ({ ...old, [key]: value })); setDirty(true); };
    function changeActivation(value) {
        if (dirty || !profile)
            edit('activation', value);
        else
            void save({ ...config, activation: value }, !!session.running).catch(() => { });
    }
    async function save(next = config, restart = false) {
        if (appliedAdjustment.current)
            appliedAdjustment.current = { correctionMs: timing.correctionMs ?? 0, strokeDurationMs: next.strokeDurationMs };
        await run('signalConfigure', { ...meterArguments(next, timing), restart });
        setConfig(next);
        setDirty(false);
        if (savedResult)
            setResultMessage('Result saved. Timing settings applied for the next trial. Start the next practice trial when ready.');
        setAdjustmentFailed(false);
    }
    async function preview() {
        const operation = startOperation(false);
        try {
            await save({ ...config, calibrationTrial: !accepted });
            if (currentStart(operation))
                await run('start', { loadModel: true });
        }
        catch { /* shown beside actions */ }
        finally {
            if (starting.current === operation)
                starting.current = null;
        }
    }
    async function connect() {
        try {
            const result = await run('connectOutput');
            if (result?.connected === true)
                setConnectionConfirmed(true);
        }
        catch { /* shown beside actions */ }
    }
    async function begin(automatic = false) {
        if (!automatic)
            setSavedResult('');
        const operation = startOperation(automatic);
        trial.current = operation.trial;
        operation.trial.active = !accepted;
        try {
            if (!automatic && prepare) {
                const next = { ...config, calibrationTrial: !accepted };
                await run('signalConfigure', { ...meterArguments(next, timing), restart: !!session.running });
                if (!currentStart(operation))
                    return;
                setConfig(next);
                setDirty(false);
                if (savedResult)
                    setResultMessage('Result saved. Timing settings applied for the next trial. Start the next practice trial when ready.');
                setAdjustmentFailed(false);
            }
            if (!automatic && (!session.running || session.modelReady === false)) {
                if (session.running && !prepare)
                    await run('stop');
                if (!currentStart(operation))
                    return;
                operation.armAttempted = true;
                await run('start', { loadModel: true, armed: true });
            }
            else {
                operation.armAttempted = true;
                await run('armedSet', { armed: true });
            }
            if (!currentStart(operation))
                await cleanupStart(operation, true);
        }
        catch {
            await cleanupStart(operation, true);
        }
        finally {
            if (starting.current === operation)
                starting.current = null;
        }
    }
    useEffect(() => {
        if (!rearmProfile.current || profile?.id !== rearmProfile.current || !session.running || !session.canArm || !accepted || output.armed)
            return;
        rearmProfile.current = '';
        void begin();
    }, [profile?.id, session.running, session.canArm, accepted, output.armed]);
    async function switchProfile(id) {
        if (!id || id === profile?.id)
            return;
        const wasArmed = !!output.armed;
        cancelFeedback();
        cancelStart();
        rearmProfile.current = '';
        const epoch = feedbackEpoch.current;
        try {
            if (wasArmed && await pauseTrial(trial.current, true))
                return;
            if (!lifecycle.current.mounted || feedbackEpoch.current !== epoch)
                return;
            rearmProfile.current = wasArmed ? id : '';
            await run('profileSelect', { id, restart: !!session.running });
        }
        catch {
            rearmProfile.current = '';
        }
    }
    async function duplicateProfile() {
        const trimmed = copyName.trim();
        if (!profile || !trimmed)
            return;
        const wasArmed = !!output.armed;
        cancelFeedback();
        cancelStart();
        rearmProfile.current = '';
        const epoch = feedbackEpoch.current;
        try {
            if (wasArmed && await pauseTrial(trial.current, true))
                return;
            if (!lifecycle.current.mounted || feedbackEpoch.current !== epoch)
                return;
            const created = await run('profileDuplicate', { id: profile.id, name: trimmed, restart: !!session.running });
            rearmProfile.current = wasArmed && created?.id ? created.id : '';
            setCopying(false);
        }
        catch {
            rearmProfile.current = '';
        }
    }
    async function saveFeedbackWith(chosen = feedback, automatic = false) {
        if (savingFeedback.current)
            return;
        const owner = trial.current, epoch = feedbackEpoch.current;
        const current = () => lifecycle.current.mounted && owner === trial.current && feedbackEpoch.current === epoch
            && (!automatic || owner.autoReceipt === signature);
        savingFeedback.current = true;
        setAdjustmentFailed(false);
        let resultSaved = false;
        try {
            cancelStart();
            if (owner.pausePromise && await owner.pausePromise)
                return;
            if (!current())
                return;
            if (output.armed && !owner.pauseStarted)
                await run('armedSet', { armed: false });
            if (!current())
                return;
            owner.active = false;
            await run('signalFeedback', { receiptId: receipt.id, runId: receipt.runId,
                feedback: config.inputMode === 'rhythm' ? chosen : { timing: chosen.timing, tempo: 'none' } });
            if (!current())
                return;
            resultSaved = true;
            setSkipped(signature);
            setSavedResult(signature);
            const adjustment = adjustMeterCalibration(config, timing, chosen, calibration.tuningContextKey);
            setFeedback({ timing: '', tempo: '', shotType: '' });
            if (adjustment.changed) {
                // Save the receipt against its original settings first. The host retains
                // that history when configuring the next trial and restarts disarmed.
                setDirty(true);
                setConfig(adjustment.configuration);
                setTiming(adjustment.timing);
                appliedAdjustment.current = { correctionMs: adjustment.timing.correctionMs, strokeDurationMs: adjustment.configuration.strokeDurationMs };
                await run('signalConfigure', { ...meterArguments(adjustment.configuration, adjustment.timing), restart: true });
                if (!current())
                    return;
                setDirty(false);
            }
            const completed = successes + Number(successfulMeterResult(chosen, config.inputMode)) >= 3;
            if (automatic && !completed && (config.inputMode !== 'rhythm' || chosen.shotType === 'rhythm')) {
                setResultMessage(`Result saved. ${adjustment.message}`);
                await begin(true);
                return;
            }
            setResultMessage(completed ? 'Three matching results saved. Save calibration to finish.'
                : `Result saved. ${adjustment.message} Start the next practice trial when ready.`);
        }
        catch {
            if (current() && resultSaved) {
                setAdjustmentFailed(true);
                setResultMessage('Result saved, but the next-trial adjustment could not be applied. Retry the adjustment before starting another trial.');
            }
            // Keep selections if saving failed; keep the proposed settings if applying failed.
        }
        finally {
            owner.autoReceipt = '';
            savingFeedback.current = false;
        }
    }
    async function confirm() {
        try {
            cancelStart();
            if (output.armed)
                await run('armedSet', { armed: false });
            trial.current.active = false;
            await run('signalFeedback', { receiptId: receipt.id, runId: receipt.runId, feedback: { confirmOnly: true } });
            await save({ ...config, calibrationTrial: false }, true);
        }
        catch { /* shown beside actions */ }
    }
    const prepare = !accepted && (!saved.pluginAssistance?.calibrationTrial
        || (saved.pluginAssistance?.targetProgress != null && saved.pluginAssistance.targetProgress !== config.targetProgress));
    const ready = !!profile?.usesShotMeter && !!source && connected && !inputMissing && !dirty && !s.stopping && !(session.running && session.sourceStale)
        && (!session.running || session.canArm || prepare);
    const nextStep = !profile ? 'Choose your shot profile.' : !profile.usesShotMeter ? 'Enable the shot meter in this profile and in NBA 2K27.'
        : !source ? (s.xbox?.direct ? 'Connect your Xbox above.' : 'Choose a capture source above.')
            : session.sourceStale ? 'Resume the Remote Play stream in your browser.' : inputMissing ? 'Connect your physical controller.'
                : dirty ? 'Apply or discard your settings changes before starting a trial.'
                    : !connected ? 'Connect controller output below.'
                        : !session.running ? (accepted ? 'Start assistance to begin capture and automatic reversal.' : 'Start a practice trial to begin capture and one automatic reversal.')
                            : !accepted && successes >= 3 ? matching ? 'Three matching results are saved. Save this calibration to continue.' : 'Complete a trial in this session to confirm your saved results.'
                                : !session.canArm && !prepare ? session.message || 'Waiting for live capture.' : accepted
                                    ? 'Start assistance to enable automatic reversal.' : 'Start a practice trial to enable one automatic reversal.';
    function number(label, key, min, max, step = 1, info) {
        return React.createElement(Field, { key: key, label: label, info: info },
            React.createElement(Input, { type: "number", min: min, max: max, step: step, value: config[key], disabled: working || !!output.armed, onChange: e => edit(key, e.target.value === '' ? NaN : +e.target.value) }));
    }
    const directional = config.inputMode === 'rhythm' && (config.trigger === 'physicalStick' || /^(left|right)(Up|Down|Left|Right)$/.test(config.trigger));
    const activationHelp = config.activation === 'tap'
        ? directional ? 'Push the stick in the assigned direction once. You can center it immediately.' : 'Tap the assigned control once. You can release it immediately.'
        : 'Hold the assigned control through the shot.';
    return React.createElement("div", { className: "page-stack meter-workflow" },
        React.createElement("style", null, styles),
        React.createElement(Card, { title: "Profile presets", description: "Save separate calibrated presets for different modes or jumpshots and switch live." },
            React.createElement("div", { className: "meter-profile-row" },
                React.createElement(ProfilePicker, { label: "Shot profile", value: profile?.id ?? '', disabled: switchingBlocked, options: [{ id: '', name: 'Choose a shot profile', disabled: true }, ...(state.profiles ?? [])], onSelect: id => { void switchProfile(id); }, onCreate: () => editProfile() }),
                React.createElement(Button, { disabled: !profile || locked || working || dirty, onClick: () => editProfile(profile) },
                    React.createElement(Icon, { name: "pencil", size: 16 }),
                    "Edit profile"),
                React.createElement(Button, { disabled: !profile || switchingBlocked, onClick: () => { setCopyName(suggestedCopyName(profile.name)); setCopying(true); } },
                    React.createElement(Icon, { name: "copy", size: 16 }),
                    "Duplicate"),
                React.createElement(Field, { label: "Shooting input" },
                    React.createElement(Select, { value: config.inputMode, disabled: locked || working, onValueChange: v => edit('inputMode', v) },
                        React.createElement(SelectOption, { value: "rhythm" }, "Rhythm \u00B7 right stick"),
                        React.createElement(SelectOption, { value: "button" }, "Shoot button"))),
                config.inputMode === 'rhythm' && React.createElement(Field, { label: "Shot trigger" },
                    React.createElement(Select, { value: config.trigger ?? 'largeRight', disabled: locked || working, onValueChange: v => edit('trigger', v) }, Object.entries(triggerLabels).map(([value, label]) => React.createElement(SelectOption, { key: value, value: value }, label)))),
                React.createElement(Field, { label: "Shot activation" },
                    React.createElement(Select, { value: config.activation, disabled: working || !!output.armed || !!s.stopping || (!!diagnostic && !diagnostic.isFinalized), onValueChange: changeActivation },
                        React.createElement(SelectOption, { value: "tap" }, directional ? 'Push once' : 'Tap once'),
                        React.createElement(SelectOption, { value: "hold" }, "Hold through shot")))),
            copying && profile && React.createElement("div", { className: "meter-profile-row meter-copy-row" },
                React.createElement(Field, { label: "New profile name" },
                    React.createElement(Input, { value: copyName, maxLength: 80, autoFocus: true, placeholder: "For example, MyCourt, Rec, or Park", onChange: e => setCopyName(e.target.value) })),
                React.createElement(Button, { variant: "primary", disabled: switchingBlocked || !copyName.trim(), busy: busy === 'profileDuplicate', onClick: () => { void duplicateProfile(); } }, "Save copy"),
                React.createElement(Button, { disabled: working, onClick: () => setCopying(false) }, "Cancel")),
            profile && React.createElement("p", { className: "subtle meter-profile-summary" },
                profile.cameraView,
                " camera \u00B7 ",
                profile.meterReleaseType || 'Release cue not set',
                " \u00B7 ",
                profile.usesShotMeter ? 'Meter on' : 'Meter off'),
            React.createElement("p", { className: "subtle meter-profile-summary" },
                config.inputMode === 'rhythm' && paddleTriggers.includes(config.trigger) && 'Map the selected paddle to its PC Profile Numpad key in Xbox Accessories. ',
                activationHelp)),
        React.createElement(Card, { title: "Xbox stream statistics", description: s.xbox?.direct ? 'Studio reads network and decoder statistics from the active Xbox stream.' : 'Enable the statistics overlay in the Xbox app so Studio can read it during window capture.' },
            React.createElement("p", { role: "status" }, s.streamTelemetry?.message || 'Statistics will appear when gameplay capture starts.'),
            s.streamTelemetryReader && React.createElement("p", { className: "subtle" }, s.streamTelemetryReader),
            React.createElement("div", { className: "meter-readings" }, [[nativeStats?.rttSource === 'ICMP to selected LAN peer' ? 'LAN ping' : nativeStats ? 'ICE RTT' : 'Ping', nativeStats ? nativeStats.rttMs : streamStats?.pingMs, 'ms'], ['Jitter', streamStats?.jitterMs, 'ms'],
                ['Decode', streamStats?.decodeMs, 'ms'], ['Stream FPS', streamStats?.fps, 'FPS']].map(([label, value, unit]) => React.createElement("div", { key: label },
                React.createElement("span", null, label),
                React.createElement("strong", null, typeof value !== 'number' ? '—' : `${fmt(value)} ${unit}`)))),
            React.createElement("p", { className: "subtle" }, "Unstable or unreadable statistics pause automatic tuning. Reliable repeated shot feedback tunes the effective correction; ping is never subtracted directly from release timing."),
            receipt?.eligibleForFeedback === false && s.lastAttempt?.outcome !== 'cancelled' && React.createElement(Notice, null, "Local output timing was not validated. This attempt is diagnostic only; complete a new practice trial."),
            s.lastAttempt?.outcome === 'cancelled' && React.createElement(Notice, null,
                "Attempt cancelled: ",
                s.lastAttempt.cancellationReason,
                ". ",
                output.holdingCancelledTriggerShot ? 'Release the shot control to return the stick to neutral.' : 'No successful release was recorded.')),
        React.createElement("div", { className: "meter-layout" },
            React.createElement(GameplayPreview, { status: s, window: captureWindow, onError: setError, actions: locked
                    ? React.createElement(Button, { active: !!session.running, disabled: !!s.stopping, onClick: () => void stopPreview() }, "Stop preview")
                    : React.createElement(Button, { active: false, disabled: working || !profile?.usesShotMeter || !source, busy: busy === 'start', onClick: () => void preview() }, "Start preview") }),
            React.createElement("div", { className: "meter-controls" },
                React.createElement(Card, { title: accepted ? 'Meter assistance' : 'Calibrate your shot', className: "meter-practice" },
                    React.createElement("div", { className: "meter-readiness", "aria-label": "Connection readiness" },
                        React.createElement("div", null,
                            React.createElement("span", null, "Gameplay"),
                            React.createElement("strong", null, session.sourceStale ? 'Stream paused' : session.running ? 'Capture running' : 'Preview stopped')),
                        React.createElement("div", null,
                            React.createElement("span", null, "Controller output"),
                            connected ? React.createElement("strong", { className: "meter-connected" },
                                React.createElement(Icon, { name: "check", size: 17 }),
                                "Connected")
                                : React.createElement(Button, { active: false, disabled: working || inputMissing, busy: busy === 'connectOutput', onClick: () => void connect() }, busy === 'connectOutput' ? 'Connecting…' : 'Connect controller'))),
                    error && React.createElement(Notice, { tone: "danger" }, error),
                    savedResult && (!signature || savedResult === signature) && resultMessage && React.createElement(Notice, { tone: "info" }, resultMessage),
                    adjustmentFailed && dirty && React.createElement(Button, { disabled: working || !!output.armed, onClick: () => { void save(config, true).catch(() => { }); } }, "Retry adjustment"),
                    !output.armed && !awaitingFeedback && React.createElement("p", { role: "status" }, nextStep),
                    output.armed ? React.createElement("div", { className: "stack" },
                        React.createElement(Notice, { tone: "info" }, accepted ? 'Meter assistance is on.'
                            : config.activation === 'tap' || config.inputMode === 'button' ? `Take one stationary shot. ${activationHelp}`
                                : (config.trigger ?? 'largeRight') !== 'physicalStick'
                                    ? `Take one stationary shot. Hold ${triggerLabels[config.trigger ?? 'largeRight'] ?? 'the assigned control'} down through the automatic reversal, then release it.${['rightUp', 'rightDown', 'rightLeft', 'rightRight'].includes(config.trigger) ? '' : ' Keep the right stick centered.'}`
                                    : 'Take one stationary shot. Hold the right stick down through the automatic reversal, then return to neutral.'),
                        output.message && React.createElement("p", { role: "status" }, output.message),
                        React.createElement(Button, { active: true, onClick: () => void pauseAssistance() },
                            "Pause ",
                            accepted ? 'assistance' : 'trial'))
                        : !awaitingFeedback && (accepted || successes < 3 || !matching) && React.createElement(Button, { active: false, className: "meter-primary", disabled: working || !ready, busy: busy === 'start' || busy === 'armedSet' || busy === 'signalConfigure', onClick: () => void begin() },
                            React.createElement(Icon, { name: "play", size: 18 }),
                            accepted ? 'Start assistance' : 'Start practice trial'),
                    !accepted && React.createElement(React.Fragment, null,
                        React.createElement("div", { className: "meter-progress", "aria-label": `${successes} of 3 matching Excellent results` },
                            React.createElement("strong", null,
                                successes,
                                " of 3"),
                            React.createElement("span", null, "matching Excellent results")),
                        awaitingFeedback ? React.createElement("div", { className: "meter-feedback" },
                            React.createElement("h3", null, "What did NBA 2K27 report?"),
                            React.createElement("p", { className: "subtle" }, config.inputMode === 'rhythm'
                                ? "Copy the game's feedback heading and result. RHYTHM Excellent counts without a separate tempo grade. TIMING alone does not confirm a rhythm shot."
                                : 'Enter the timing shown by the game. Saving adjusts the next trial; Excellent settings stay unchanged.'),
                            config.inputMode === 'rhythm' && React.createElement(Field, { label: "Feedback heading" },
                                React.createElement(Select, { value: feedback.shotType, disabled: working, onValueChange: v => setFeedback(old => ({ ...old, shotType: v, tempo: v === 'timing' ? 'none' : old.tempo || 'none' })) },
                                    React.createElement(SelectOption, { value: "", disabled: true }, "Choose heading\u2026"),
                                    React.createElement(SelectOption, { value: "rhythm" }, "RHYTHM"),
                                    React.createElement(SelectOption, { value: "timing" }, "TIMING"))),
                            React.createElement(Field, { label: "Shot timing" },
                                React.createElement(Select, { value: feedback.timing, disabled: working, onValueChange: v => setFeedback(old => ({ ...old, timing: v })) },
                                    React.createElement(SelectOption, { value: "", disabled: true }, "Choose timing\u2026"),
                                    timingOptions.map(([value, label]) => React.createElement(SelectOption, { key: value, value: value }, label)))),
                            config.inputMode === 'rhythm' && React.createElement(Field, { label: "Shot tempo" },
                                React.createElement(Select, { value: feedback.tempo, disabled: working || feedback.shotType === 'timing', onValueChange: v => setFeedback(old => ({ ...old, tempo: v })) },
                                    React.createElement(SelectOption, { value: "", disabled: true }, "Choose tempo\u2026"),
                                    tempoOptions.map(([value, label]) => React.createElement(SelectOption, { key: value, value: value }, label)))),
                            React.createElement("div", { className: "button-group" },
                                React.createElement(Button, { variant: "primary", busy: busy === 'signalFeedback', disabled: working || dirty || receipt?.eligibleForFeedback === false || !feedback.timing || (config.inputMode === 'rhythm' && (!feedback.shotType || !feedback.tempo)), onClick: () => void saveFeedbackWith() }, "Save result"),
                                React.createElement(Button, { disabled: working, onClick: () => { setSkipped(signature); setFeedback({ timing: '', tempo: '', shotType: '' }); } }, "Skip this result")))
                            : React.createElement("p", { className: "subtle" }, used ? 'Result saved. Start another practice trial when ready.' : 'Shot feedback appears here after Studio completes a controller action.'),
                        successes >= 3 && React.createElement(Button, { variant: "primary", disabled: working || !matching || awaitingFeedback, onClick: () => void confirm() }, "Save calibration")),
                    accepted && React.createElement("p", { className: "subtle" }, "Calibration saved for this profile, capture size and timing setup."),
                    React.createElement("div", { className: "meter-ocr-box" },
                        React.createElement("label", { className: "meter-ocr-toggle" },
                            React.createElement(Checkbox, { checked: config.autoOcrTiming !== false, disabled: working || !!output.armed, onChange: e => { const next = { ...config, autoOcrTiming: e.target.checked }; setConfig(next); if (profile)
                                    void save(next, true).catch(() => { }); } }),
                            React.createElement("span", null, "Auto-adapt timing from shot feedback (OCR)")),
                        s.ocrReaderStatus && React.createElement("p", { role: "status" },
                            s.ocrReaderStatus,
                            typeof s.ocrEffectiveTimingMs === 'number'
                                ? ` Current timing correction ${fmt(s.ocrEffectiveTimingMs)} ms.` : ''),
                        !accepted && React.createElement("label", { className: "meter-ocr-toggle" },
                            React.createElement(Checkbox, { checked: autoSubmitPractice, disabled: !autoSubmitPractice && (working || config.autoOcrTiming === false), onChange: e => { if (!e.target.checked)
                                    cancelAutomatic(); setAutoSubmitPractice(e.target.checked); } }),
                            React.createElement("span", null, "Auto-save OCR practice results & re-arm")),
                        ocr?.message && React.createElement("p", { className: "subtle", role: "status" },
                            ocr.message,
                            ocr.distance || ocr.coverage ? ` [${[ocr.distance, ocr.coverage].filter(Boolean).join(' · ')}]` : '',
                            ocr.rawText ? ` (${ocr.rawText})` : ''),
                        Array.isArray(s.ocrHistory) && s.ocrHistory.length > 0 && React.createElement("details", { className: "meter-ocr-history" },
                            React.createElement("summary", null,
                                "Shot feedback log (",
                                s.ocrHistory.length,
                                ")"),
                            React.createElement("div", { className: "meter-ocr-summary" }, Object.entries(s.ocrHistory.reduce((acc, r) => {
                                const key = r.distance || 'Distance unknown';
                                const g = acc[key] ?? { total: 0, excellent: 0, early: 0, late: 0, fast: 0, slow: 0 };
                                g.total++;
                                if (r.timing === 'excellent')
                                    g.excellent++;
                                else if (r.timing === 'early' || r.timing === 'slightlyEarly')
                                    g.early++;
                                else if (r.timing === 'late' || r.timing === 'slightlyLate')
                                    g.late++;
                                if (r.tempo === 'fast' || r.tempo === 'slightlyFast')
                                    g.fast++;
                                else if (r.tempo === 'slow' || r.tempo === 'slightlySlow')
                                    g.slow++;
                                acc[key] = g;
                                return acc;
                            }, {})).map(([dist, g]) => React.createElement("p", { key: dist, className: "subtle" },
                                dist,
                                ": ",
                                g.total,
                                " shots \u00B7 ",
                                g.excellent,
                                " excellent \u00B7 ",
                                g.early,
                                " early \u00B7 ",
                                g.late,
                                " late \u00B7 ",
                                g.fast,
                                " fast \u00B7 ",
                                g.slow,
                                " slow"))),
                            s.ocrHistoryPath && React.createElement("p", { className: "subtle" },
                                "Saved to ",
                                s.ocrHistoryPath)))),
                React.createElement("details", { className: "meter-diagnostics" },
                    React.createElement("summary", null, "Detection details"),
                    React.createElement("p", { role: "status" }, signal.message || 'Detection runs when you hold the shooting input.'),
                    React.createElement("div", { className: "meter-readings" }, [['Fill', `${fmt(signal.progress * 100)}%`], ['Predicted target', `${fmt(signal.timeToTargetMs)} ms`],
                        ['Fill velocity', signal.continueCommittedAction ? '—' : `${fmt(signal.velocityPerMs * 1000 * 100)}% / s`], ['Samples', signal.samples ?? 0],
                        ['Action phase', signal.continueCommittedAction ? output.armed ? 'Finishing anchored stroke' : 'Observation only — assistance off'
                                : signal.invalidateAttempt ? 'Attempt cancelled' : signal.timeToTargetMs != null ? output.armed ? 'Live forecast' : 'Observation only — assistance off' : 'Observing'],
                        ['Uncertainty', signal.continueCommittedAction ? '—' : `${fmt(signal.uncertaintyMs)} ms`], ['Processing', `${fmt(signal.processingMs, 2)} ms`], ['Geometry score', fmt(signal.confidence, 2)]].map(([label, value]) => React.createElement("div", { key: label },
                        React.createElement("span", null, label),
                        React.createElement("strong", null, value))))),
                React.createElement("details", { className: "meter-diagnostics" },
                    React.createElement("summary", null, "Diagnostic recording"),
                    React.createElement("div", { className: "stack", style: { marginTop: '12px' } },
                        React.createElement("p", { className: "subtle", style: { margin: 0 } },
                            "Save gameplay frames and detection telemetry continuously until you stop recording. ",
                            output.armed
                                ? accepted
                                    ? 'Automatic reversal is on; recording captures your live assisted shots.'
                                    : 'Automatic reversal is on for one practice shot.'
                                : 'Automatic reversal is off; recording captures observations only.'),
                        React.createElement("div", { className: "button-group" },
                            React.createElement(Button, { active: recordingDiagnostics, disabled: savingDiagnostics || (!recordingDiagnostics && (working || !session.running || !!s.stopping || !!s.training?.isRecording)), busy: busy === 'diagnosticStart', onClick: () => invoke(recordingDiagnostics ? 'diagnosticStop' : 'diagnosticStart') }, recordingDiagnostics ? 'Stop diagnostic recording' : 'Record diagnostics'),
                            diagnostic?.isFinalized && React.createElement(Button, { disabled: working, onClick: () => invoke('openDiagnosticFolder') }, "Open diagnostic folder")),
                        diagnostic && React.createElement("div", { role: "status", "aria-live": "polite" },
                            React.createElement("p", { style: { margin: 0 } }, diagnostic.message),
                            React.createElement("p", { className: "subtle", style: { margin: 0 } },
                                diagnostic.observedFrames ?? 0,
                                " frames analyzed \u00B7 ",
                                diagnostic.storedFrames ?? 0,
                                " images saved \u00B7 ",
                                diagnostic.droppedFrames ?? 0,
                                " images skipped")),
                        diagnostic?.failed && React.createElement(Notice, { tone: "danger" }, "The diagnostic recording could not finish. Open its folder to inspect any saved evidence."))))),
        profile?.usesShotMeter && config.inputMode === 'rhythm' && calibration.stickTrajectory &&
            React.createElement(StickTrajectoryGraph, { stroke: calibration.stickTrajectory, correctionMs: strokeCorrection }),
        React.createElement("details", { className: "meter-advanced" },
            React.createElement("summary", null, "Advanced settings"),
            React.createElement(Card, { title: "Timing & detection" },
                React.createElement("label", { className: "meter-ocr-toggle" },
                    React.createElement(Checkbox, { checked: timing.streamTelemetry?.enabled !== false, disabled: working || !!output.armed, onChange: e => { setTiming((old) => ({ ...old, streamTelemetry: { ...meterArguments(config, old).streamTelemetry, enabled: e.target.checked } })); setDirty(true); } }),
                    "Monitor Xbox stream statistics"),
                !s.xbox?.direct && React.createElement("div", { className: "form-grid" }, ['left', 'top', 'width', 'height'].map(key => React.createElement(Field, { key: key, label: `Statistics region ${key} · %` },
                    React.createElement(Input, { type: "number", min: 0, max: 100, step: 1, value: Math.round(meterArguments(config, timing).streamTelemetry.region[key] * 100), disabled: working || !!output.armed, onChange: e => { const stats = meterArguments(config, timing).streamTelemetry; setTiming((old) => ({ ...old, streamTelemetry: { ...stats, region: { ...stats.region, [key]: +e.target.value / 100 } } })); setDirty(true); } })))),
                React.createElement("div", { className: "form-grid" },
                    React.createElement(Field, { label: "Game build", info: "Tracks the NBA 2K27 patch version for this calibration so results are kept separate across game updates." },
                        React.createElement(Input, { value: config.gameBuild, maxLength: 80, disabled: working || !!output.armed, onChange: e => edit('gameBuild', e.target.value) })),
                    number('Stroke duration · ms', 'strokeDurationMs', 8, 500, 1, 'How fast the virtual right stick flips from down to up for a rhythm shot. Lower = faster tempo; higher = slower tempo.'),
                    number('Timing anchor · axis fraction', 'anchorFraction', 0, 1, .05, 'Point along the stick flip that counts as your release timing point (0.5 = center crossing; 0.85 = near full-up).'),
                    number('Full-up hold · ms', 'upHoldMs', 0, 500, 1, 'How long the virtual stick stays held at full-up after flipping so NBA 2K27 reliably registers the finish.'),
                    config.activation === 'hold' && number('Hold qualification · ms', 'holdMs', 0, 250, 1, 'How long you must hold the assigned shot control before meter tracking starts.'),
                    number('Target fill', 'targetProgress', .7, 1.1, .01, 'How full the shot meter reaches (for example, 0.75 = 75%) before triggering the reversal so it finishes inside the green window after stream delay.'),
                    React.createElement(Field, { label: "Stroke curve", info: "How the stick moves during the flip. Linear moves at constant speed; Smooth eases in and out like a thumbstick motion." },
                        React.createElement(Select, { value: config.smoothStroke ? 'smooth' : 'linear', disabled: working || !!output.armed, onValueChange: v => edit('smoothStroke', v === 'smooth') },
                            React.createElement(SelectOption, { value: "linear" }, "Linear"),
                            React.createElement(SelectOption, { value: "smooth" }, "Smooth"))),
                    [
                        ['estimatedVideoDelayMs', 'Video delay estimate · ms', 'Estimated time between NBA 2K27 rendering a frame on Xbox and it appearing on your PC screen (typically 50–80 ms on Remote Play).'],
                        ['estimatedInputDelayMs', 'Input delay estimate · ms', 'Estimated time for a controller command from Studio to reach NBA 2K27 on this Remote Play setup.'],
                        ['correctionMs', 'Timing correction · ms', 'Fine-tune release offset in milliseconds. Negative values (for example, -5) release earlier to fix Late; positive values release later to fix Early.'],
                        ['tempoCorrectionMs', 'Tempo correction · ms', 'Fine-tune live stick-flip duration offset in milliseconds. Positive values slow a Fast flip; negative values speed up a Slow flip.'],
                        ['maximumUncertaintyMs', 'Maximum uncertainty · ms', 'Largest prediction error in milliseconds allowed before releasing. Lower is stricter; higher tolerates noisier streams.'],
                        ['minimumConfidence', 'Minimum geometry score', 'Minimum visual match score (0–1) needed to trust that the detected bar on screen is actually the NBA 2K27 shot meter.']
                    ].map(([key, label, info]) => React.createElement(Field, { key: key, label: label, info: info },
                        React.createElement(Input, { type: "number", min: key === 'correctionMs' ? -1000 : key === 'tempoCorrectionMs' ? -200 : 0, max: key === 'minimumConfidence' ? 1 : key === 'tempoCorrectionMs' ? 200 : 1000, step: key === 'minimumConfidence' ? .05 : 1, value: timing[key] ?? 0, disabled: working || !!output.armed, onChange: e => editTiming(key, e.target.value === '' ? NaN : +e.target.value) }))),
                    config.inputMode === 'button' && React.createElement(Field, { label: "Shoot button", info: "Xbox controller button Studio holds and releases when Shooting input is set to Shoot button." },
                        React.createElement(Select, { value: timing.shootButton ?? 'x', disabled: working || !!output.armed, onValueChange: v => { setTiming((old) => ({ ...old, shootButton: v })); setDirty(true); } }, [['x', 'X'], ['y', 'Y'], ['a', 'A'], ['b', 'B'], ['leftBumper', 'LB'], ['rightBumper', 'RB']].map(([value, label]) => React.createElement(SelectOption, { key: value, value: value }, label))))),
                React.createElement("p", { className: "subtle" }, "A 0.5 timing anchor is the neutral crossing. Negative timing correction sends earlier; positive sends later. Applying changes pauses assistance and resumes the preview."),
                React.createElement("details", null,
                    React.createElement("summary", null, "Meter appearance & gameplay viewport"),
                    React.createElement("div", { className: "form-grid" },
                        number('Acquisition window · ms', 'acquisitionWindowMs', 100, 3000, 1, 'Maximum time after pressing shot input that Studio keeps scanning for the shot meter to appear.'),
                        number('Target red', 'targetRed', 0, 255, 1, 'Expected red channel (0–255) of the shot meter bar color used for visual matching.'),
                        number('Target green', 'targetGreen', 0, 255, 1, 'Expected green channel (0–255) of the shot meter bar color used for visual matching.'),
                        number('Target blue', 'targetBlue', 0, 255, 1, 'Expected blue channel (0–255) of the shot meter bar color used for visual matching.'),
                        number('Hue tolerance · degrees', 'colorToleranceDegrees', 5, 60, 1, 'How far (in hue degrees) pixels may differ from the target meter color and still count. Higher handles dimmer courts; lower rejects background noise.'),
                        [
                            ['left', 'Left edge of the gameplay area inside the captured window (0–1 fraction) so black bars or browser tabs are ignored.'],
                            ['top', 'Top edge of the gameplay area inside the captured window (0–1 fraction) so title bars or browser chrome are ignored.'],
                            ['width', 'Width of the gameplay area inside the captured window (0–1 fraction).'],
                            ['height', 'Height of the gameplay area inside the captured window (0–1 fraction).']
                        ].map(([key, info]) => React.createElement(Field, { key: key, label: `Gameplay ${key} · fraction`, info: info },
                            React.createElement(Input, { type: "number", min: 0, max: 1, step: .01, value: config.viewport[key], disabled: working || !!output.armed, onChange: e => edit('viewport', { ...config.viewport, [key]: +e.target.value }) }))))),
                React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { variant: "primary", disabled: working || !!output.armed || !profile || !dirty, busy: busy === 'signalConfigure', onClick: () => { void save(config, true).catch(() => { }); } }, "Apply settings"),
                    dirty && React.createElement(Button, { disabled: working, onClick: () => {
                            appliedAdjustment.current = null;
                            setDirty(false);
                            setAdjustmentFailed(false);
                            if (savedResult)
                                setResultMessage('Result saved. Proposed timing changes discarded. The previous timing settings will be used.');
                        } }, "Discard changes")))));
}
const styles = `
.meter-profile-row{display:flex;align-items:end;gap:16px;flex-wrap:wrap}.meter-profile-row>.field,.meter-profile-row>.profile-picker{flex:1;min-width:220px}.meter-copy-row{margin-top:12px;padding-top:12px;border-top:1px solid var(--line)}.meter-profile-summary{margin:16px 0 0}
.meter-layout{display:grid;grid-template-columns:minmax(0,1.35fr) minmax(340px,.85fr);gap:20px;align-items:start}.meter-layout>*{min-width:0}.meter-controls{display:grid;gap:16px}
.meter-readiness{display:grid;margin-bottom:16px}.meter-readiness>div{display:flex;align-items:center;justify-content:space-between;gap:16px;min-height:52px;padding:10px 0;border-bottom:1px solid var(--line)}
.meter-connected{display:flex;align-items:center;gap:6px;color:var(--success)}.meter-primary{width:100%;margin:4px 0 12px}.meter-progress{display:flex;align-items:baseline;gap:10px;padding:16px 0;border-bottom:1px solid var(--line)}
.meter-progress strong{font-size:24px}.meter-progress span{font-size:14px;color:var(--muted)}.meter-feedback{display:grid;gap:12px;margin-top:16px}.meter-feedback h3,.meter-feedback p{margin:0}
.meter-diagnostics,.meter-advanced{border:1px solid var(--line);border-radius:12px;background:var(--surface);padding:16px}.meter-diagnostics summary,.meter-advanced>summary{cursor:pointer;font-weight:600;font-size:14px}
.meter-advanced[open]>summary{margin-bottom:16px}.meter-advanced>.card{border:0;padding:8px 0 0}.meter-readings{display:grid;grid-template-columns:repeat(auto-fit,minmax(115px,1fr));gap:12px;margin-top:16px}
.meter-readings>div{display:grid;gap:6px}.meter-readings span{font-size:14px;color:var(--muted)}
.nba-stick-graph{container-type:inline-size;margin:0;font-size:clamp(14px,1vw,16px);font-variant-numeric:tabular-nums}
.nba-stick-key{display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:4px 16px;color:var(--ink)}
.nba-stick-key span:last-child{display:inline-flex;align-items:center;gap:7px}.nba-stick-key i,.nba-stick-anchor{width:11px;height:11px;border-radius:50%;background:var(--roi-feedback);box-shadow:0 0 0 2px var(--surface)}
.nba-stick-chart{display:grid;grid-template-columns:max-content minmax(0,1fr);gap:12px;height:clamp(190px,25cqi,360px);margin:24px 18px 0 0}
.nba-stick-levels,.nba-stick-grid{position:relative}.nba-stick-levels{width:8ch;color:var(--muted)}
.nba-stick-levels span{position:absolute;right:0;transform:translateY(-50%);white-space:nowrap}.nba-stick-levels span:nth-child(2){top:50%}.nba-stick-levels span:last-child{top:100%}
.nba-stick-grid{display:flex;box-shadow:inset 0 1px var(--line),inset 0 -1px var(--line)}.nba-stick-grid::before{content:"";position:absolute;top:50%;width:100%;border-top:1px dashed var(--line)}
.nba-stick-lead,.nba-stick-timed{position:relative}.nba-stick-lead{flex:0 0 clamp(52px,10%,84px)}.nba-stick-timed{flex:1;min-width:0}
.nba-stick-graph svg{position:absolute;inset:0;width:100%;height:100%;overflow:visible}
.nba-stick-curve,.nba-stick-break{fill:none;stroke:var(--accent);stroke-width:3;stroke-linejoin:round;vector-effect:non-scaling-stroke}.nba-stick-break{stroke:var(--muted);stroke-width:1.5}
.nba-stick-tick{position:absolute;height:100%;border-left:1px dotted var(--line)}.nba-stick-tick span,.nba-stick-onset{position:absolute;top:100%;margin-top:7px;color:var(--muted)}
.nba-stick-tick span{transform:translateX(-50%)}.nba-stick-anchor{position:absolute;transform:translate(-50%,-50%)}
.nba-stick-axis{text-align:center;margin:32px 0 10px;color:var(--ink)}.nba-stick-graph figcaption{margin:0}
.meter-ocr-box{display:grid;gap:8px;margin-top:14px;padding-top:12px;border-top:1px solid var(--line)}.meter-ocr-toggle{display:flex;align-items:center;gap:8px;font-size:14px;cursor:pointer}.meter-ocr-box p{margin:0}.meter-ocr-history summary{cursor:pointer;font-size:13px;font-weight:600;color:var(--muted)}.meter-ocr-summary{display:grid;gap:4px;margin:6px 0}
@media(max-width:1080px){.meter-layout{grid-template-columns:minmax(0,1fr)}}
`;
