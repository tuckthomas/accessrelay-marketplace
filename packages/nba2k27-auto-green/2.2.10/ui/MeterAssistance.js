import { React, useEffect, useRef, useState, Button, Card, Disclosure, Field, GameplayPreview, Icon, Input, MetricGrid, MetricTile, Notice, ProfilePicker, Select, SelectOption, StatusText, Toggle, useUnsavedChanges, } from './host.js';
import { StickTrajectoryGraph } from './StickTrajectory.js';
import { Analytics, Dashboard } from './Performance.js';
import { Guardrails, policyValid } from './Profiles.js';
import { OfflineTests } from './Review.js';
import { milliseconds, TimingFeedback } from './TimingFeedback.js';
import { GAME_MODES, findGameMode, initialConfig, initialTiming, isDirectionalTrigger, meterArguments, meterDefaults, triggerLabels, } from './ShotProfile.js';
export { meterArguments, meterDefaults };
function cancellationMessage(reason) {
    const detail = reason?.trim();
    if (!detail)
        return 'Attempt cancelled.';
    return `Attempt cancelled: ${detail}${/[.!?]$/.test(detail) ? '' : '.'}`;
}
const fmt = (v, digits = 1) => typeof v === 'number' && Number.isFinite(v) ? v.toFixed(digits) : '—';
const emptySettings = {};
// Matches the plugin's defaults, which apply until a choice is saved.
const noticeDefaults = { enabled: true, missAdjusted: true, excellentAdjusted: true, missHeld: false, excellentHeld: false };
const noticeEvents = [
    ['missAdjusted', 'Missed shot, timing changed', 'An Early or Late result that moved your timing.'],
    ['excellentAdjusted', 'Excellent shot, timing changed', 'An Excellent that finished far enough from the top to move your timing.'],
    ['missHeld', 'Missed shot, timing kept', 'An Early or Late result that did not move your timing yet.'],
    ['excellentHeld', 'Excellent shot, timing kept', 'An Excellent that needed no change.'],
];
const maxMissCount = 2_147_483_647; // The plugin stores this as an Int32.
const preferenceKeys = ['consecutiveMissesRequired', 'poseDetection', 'poseMeterSearch', 'poseShotGrouping'];
export function MeterAssistance({ state = {}, status, command, controller, captureWindow, page, editProfile, onStarting }) {
    const saved = state.settings ?? emptySettings;
    const s = status ?? state.status ?? {};
    const session = s.session ?? {};
    const direct = (s.xbox ?? state.xbox)?.direct === true;
    const signal = s.signal ?? {};
    const profile = state.selectedProfile;
    const [config, setConfig] = useState(() => initialConfig(saved, state.assistance));
    const [timing, setTiming] = useState(() => initialTiming(saved));
    const [settingsDirty, setSettingsDirty] = useState(false);
    const [cameraDraft, setCamera] = useState(null);
    const camera = cameraDraft ?? profile?.cameraView ?? '2K';
    const cameraChanged = page === 'settings' && camera !== (profile?.cameraView ?? '2K');
    const dirty = settingsDirty || cameraChanged;
    function setDirty(value) {
        setSettingsDirty(value);
        if (!value)
            setCamera(null);
    }
    // Save only changed preferences while a session is running. Game edits stay separate.
    const [draft, setDraft] = useState({});
    const hasDraft = Object.keys(draft).length !== 0;
    const [busy, setBusy] = useState('');
    const [error, setError] = useState('');
    const [startingDiagnostics, setStartingDiagnostics] = useState(false);
    const [diagnosticError, setDiagnosticError] = useState('');
    const savedNotices = state.assistance?.gameSettings?.shotNotices;
    const [notices, setNotices] = useState({ ...noticeDefaults, ...savedNotices });
    const [wholeGame, setWholeGame] = useState(true);
    const [copying, setCopying] = useState(false);
    const profileEpoch = useRef(0);
    const previousProfileId = useRef(profile?.id ?? '');
    const [connectionConfirmed, setConnectionConfirmed] = useState(false);
    const commandRef = useRef(command);
    const lifecycle = useRef({ mounted: false, epoch: 0 });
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
                if (pending.armAttempted)
                    void pauseOutput();
            }
        };
    }, []);
    useUnsavedChanges(dirty || hasDraft);
    useEffect(() => {
        const profileChanged = previousProfileId.current !== (profile?.id ?? '');
        if (profileChanged)
            previousProfileId.current = profile?.id ?? '';
        if (dirty && !profileChanged)
            return;
        if (profileChanged) {
            setDirty(false);
            setDraft({});
        }
        setConfig(initialConfig(saved, state.assistance));
        setCamera(null);
        setTiming(initialTiming(saved));
    }, [saved, state.assistance, dirty, profile?.id, profile?.cameraView]);
    useEffect(() => { setNotices({ ...noticeDefaults, ...savedNotices }); }, [savedNotices]);
    const locked = !!session.running || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized);
    const working = !!busy || !!s.busy;
    const output = s.output ?? {};
    const calibration = state.assistance ?? {};
    const tuning = !config.policy?.locked && config.autoOcrTiming !== false;
    // The saved choice waits while assistance is off, so nothing tunes unseen.
    const tuningActive = !!profile?.usesShotMeter && !!output.armed && tuning;
    const liveTuning = !!state.supportsFeedbackTuning && !!saved.pluginAssistance?.enabled;
    const livePreferences = !!state.supportsFeedbackPreferences && !!saved.pluginAssistance?.enabled && !!calibration.key;
    const preset = saved.pluginAssistance?.timingPresets?.[calibration.key];
    const tracking = Number(output.shotToken) > 0;
    const lastAttempt = tracking ? undefined : s.lastAttempt;
    const receipt = tracking ? undefined : lastAttempt ?? s.lastAction;
    const savedCorrection = saved.feedbackTimingCorrections?.[calibration.key] ?? calibration.startingCorrectionMs ?? saved.correctionMs ?? 0;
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
    const preferencesBlocked = !profile ? 'Choose a shot profile to change these settings.'
        : livePreferences ? ''
            : recordingDiagnostics || savingDiagnostics || s.training?.isRecording ? 'Finish recording to change these settings.'
                : output.armed ? 'Pause auto-assistance to change these settings.' : '';
    const savingLocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording;
    const preferencesDisabled = working || !!s.stopping || !!preferencesBlocked;
    const noticesDisabled = working || !!s.stopping || !profile || !livePreferences;
    const cannotApply = !policyValid(config.policy) || working || savingLocked || !profile || !dirty || (!livePreferences && !validCount)
        || (preferencesChanged && !!preferencesBlocked);
    const switchingBlocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording || working || dirty || hasDraft;
    const connected = s.controllerConnection?.connected ?? connectionConfirmed;
    const inputMissing = s.controllerConnection?.inputConnected === false;
    const source = s.selectedSourceId ?? state.selectedSourceId;
    const ocr = tracking || (receipt && s.ocrFeedback?.receiptId != null &&
        (s.ocrFeedback.receiptId !== receipt.id || s.ocrFeedback.runId !== receipt.runId)) ? undefined : s.ocrFeedback;
    const backupFeedback = receipt?.usedTimingBackup && ocr?.receiptId === receipt.id && ocr?.runId === receipt.runId
        ? ocr : undefined;
    const backupMessage = backupFeedback?.backupReason && backupFeedback.message;
    const shotContext = [ocr?.distance, ocr?.coverage].filter(Boolean).join(' · ');
    useEffect(() => () => { profileEpoch.current++; cancelStart(); }, [profile?.id, source]);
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
    async function pauseOutput() {
        try {
            await run('armedSet', { armed: false });
            return true;
        }
        catch (e) {
            let message = e instanceof Error ? e.message : String(e);
            try {
                await run('stop');
                message += ' Detection stopped to disable assistance.';
            }
            catch (stopError) {
                message += ' Could not stop detection. ' + String(stopError);
            }
            if (lifecycle.current.mounted)
                setError(message);
            return false;
        }
    }
    function startOperation() {
        const operation = { epoch: lifecycle.current.epoch, cancelled: false, armAttempted: false };
        starting.current = operation;
        return operation;
    }
    const currentStart = (operation) => lifecycle.current.mounted && !operation.cancelled
        && operation.epoch === lifecycle.current.epoch && starting.current === operation;
    function cancelStart() { if (starting.current)
        starting.current.cancelled = true; }
    function cancelPending() { profileEpoch.current++; cancelStart(); }
    async function pauseAssistance() {
        cancelPending();
        await pauseOutput();
    }
    async function toggleDiagnostics() {
        if (diagnosticsOn) {
            await run('diagnosticStop').catch(() => { });
            return;
        }
        // Recording only observes. It never waits for other actions or changes a running session,
        // and it uses the saved settings, so unsaved edits stay as they are.
        setStartingDiagnostics(true);
        setDiagnosticError('');
        try {
            if (!session.running && !working) {
                const analyze = !!profile?.usesShotMeter;
                if (analyze && !saved.pluginAssistance?.enabled)
                    await save();
                await run('start', { loadModel: analyze, armed: false });
            }
            await commandRef.current('diagnosticStart', game && wholeGame
                ? { wholeGame: true, context: { gameMode: saved.pluginAssistance?.gameMode ?? null } } : undefined);
        }
        catch (e) {
            if (lifecycle.current.mounted) {
                setError('');
                setDiagnosticError(e instanceof Error ? e.message : String(e));
            }
        }
        finally {
            if (lifecycle.current.mounted)
                setStartingDiagnostics(false);
        }
    }
    const edit = (key, value) => { setConfig((old) => ({ ...old, [key]: value })); setDirty(true); };
    const editTiming = (key, value) => { setTiming((old) => ({ ...old, [key]: value })); setDirty(true); };
    async function save(next = config, restart = false) {
        if (profile && cameraChanged) {
            await run('profileSave', { profile: { ...profile, cameraView: camera }, expectedFingerprint: state.selectedFingerprint,
                ...(settingsDirty ? { stopDetection: true } : {}) });
        }
        if (!cameraChanged || settingsDirty)
            await run('signalConfigure', { ...meterArguments(next, timing), restart, stopDetection: !restart });
        if (lifecycle.current.mounted) {
            setConfig(next);
            setDirty(false);
        }
    }
    function editPreference(key, value) {
        if (!livePreferences)
            return edit(key, value);
        setDraft(old => {
            const next = { ...old, [key]: value };
            if (value === config[key])
                delete next[key];
            return next;
        });
    }
    async function applyPreferences() {
        if (!livePreferences || !profile || !validCount || !hasDraft)
            return;
        try {
            await run('feedbackTuningSet', { profileId: profile.id, configurationKey: calibration.key, preferences: draft });
            if (lifecycle.current.mounted && previousProfileId.current === profile.id) {
                setConfig((old) => ({ ...old, ...draft }));
                setDraft({});
            }
        }
        catch { /* Keep the draft for retry or discard. */ }
    }
    async function changeTuning(enabled) {
        const epoch = profileEpoch.current;
        try {
            await run('feedbackTuningSet', { profileId: profile.id, configurationKey: calibration.key, enabled });
            if (lifecycle.current.mounted && epoch === profileEpoch.current)
                setConfig((old) => ({ ...old, autoOcrTiming: enabled }));
        }
        catch { /* Keep the last saved setting and show the host error. */ }
    }
    async function changeNotice(key, on) {
        try {
            await run('feedbackTuningSet', { profileId: profile.id, configurationKey: calibration.key, preferences: { shotNotices: { [key]: on } } });
            if (lifecycle.current.mounted)
                setNotices((old) => ({ ...old, [key]: on }));
        }
        catch { /* Keep the last saved choice and show the host error. */ }
    }
    async function connect() {
        try {
            const result = await run('connectOutput');
            if (result?.connected === true)
                setConnectionConfirmed(true);
        }
        catch { /* shown beside actions */ }
    }
    async function begin() {
        if (starting.current)
            return;
        const operation = startOperation();
        onStarting?.(true);
        try {
            if (!session.running || session.modelReady === false) {
                if (session.running)
                    await run('stop');
                if (!currentStart(operation))
                    return;
                if (!saved.pluginAssistance?.enabled)
                    await save();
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
                await pauseOutput();
        }
        catch (e) {
            if (operation.armAttempted && await pauseOutput() && lifecycle.current.mounted)
                setError(e instanceof Error ? e.message : String(e));
        }
        finally {
            if (starting.current === operation)
                starting.current = null;
            onStarting?.(false);
        }
    }
    async function switchProfile(id) {
        if (!id || id === profile?.id)
            return;
        cancelPending();
        // Studio turns assistance back on afterwards if it was on. Pausing it here would hide that.
        await run('profileSelect', { id, restart: !!session.running }).catch(() => { });
    }
    async function duplicateProfile() {
        if (!profile)
            return;
        cancelPending();
        try {
            await run('profileDuplicate', { id: profile.id, name: profile.name, restart: !!session.running });
            if (lifecycle.current.mounted)
                setCopying(false);
        }
        catch { /* Keep the copy open for retry. */ }
    }
    const controllerProfile = controller?.state?.activeProfile;
    const controllerControls = controller?.state?.controls || [];
    const controllerLuaScripts = controllerProfile?.luaScripts || [];
    const assignedControls = controllerProfile
        ? (controllerProfile.bindings || [])
            .filter((item) => {
            if (item.enabled === false)
                return false;
            if (item.script === 'pluginAction' && item.pluginId === 'nba2k27-auto-green' && item.pluginActionId === 'auto-green-shot') {
                return true;
            }
            if (item.script === 'lua' && item.luaScriptId) {
                const script = controllerLuaScripts.find(s => s.id === item.luaScriptId);
                return Array.isArray(script?.referencedPluginActions) && script.referencedPluginActions.some((ref) => ref.pluginId === 'nba2k27-auto-green' && ref.actionId === 'auto-green-shot');
            }
            return false;
        })
            .map((item) => {
            const label = controllerControls.find(c => c.id === item.control)?.label || triggerLabels[item.control] || item.control;
            if (item.script === 'lua' && item.luaScriptId) {
                const script = controllerLuaScripts.find(s => s.id === item.luaScriptId);
                if (script?.name)
                    return `${label} (${script.name})`;
            }
            return label;
        })
        : [];
    const needsControllerAssignment = !!controller && !!controllerProfile && assignedControls.length === 0;
    const ready = !!profile?.usesShotMeter && !!source && connected && !inputMissing && !needsControllerAssignment && !dirty && !s.stopping
        && !(session.running && session.sourceStale) && (!session.running || session.canArm || session.modelReady === false);
    const nextStep = !profile ? 'Choose your shot profile.'
        : !profile.usesShotMeter ? 'Enable the shot meter in this profile and in NBA 2K27.'
            : !source ? (direct ? 'Connect your Xbox above.' : 'Choose a capture source above.')
                : session.sourceStale ? 'Resume the Remote Play stream.'
                    : inputMissing ? 'Connect your physical controller.'
                        : needsControllerAssignment ? 'Assign Auto-Green Shot to a button or paddle on the Controller page.'
                            : dirty ? 'Apply or discard your changes to start assistance.'
                                : !connected ? 'Connect controller output.'
                                    : !ready ? session.message || 'Waiting for live capture.' : '';
    function number(label, key, min, max, step = 1, info) {
        return React.createElement(Field, { key: key, label: label, info: info },
            React.createElement(Input, { type: "number", min: min, max: max, step: step, value: config[key], disabled: working || savingLocked, onChange: e => edit(key, e.target.value === '' ? NaN : +e.target.value) }));
    }
    const directional = isDirectionalTrigger(config.inputMode, config.trigger ?? 'largeRight');
    const activationLabel = config.activation === 'tap'
        ? (directional ? 'Push once' : 'Tap once')
        : 'Hold through shot';
    const inputLabel = config.inputMode === 'rhythm'
        ? controller && controllerProfile
            ? `Rhythm (${assignedControls.length > 0 ? assignedControls.join(', ') : 'Not assigned in Controller'})`
            : `Rhythm (${triggerLabels[config.trigger ?? 'largeRight'] ?? config.trigger})`
        : `Button (${String(timing.shootButton ?? 'x').toUpperCase()})`;
    const activeGameMode = findGameMode(config.gameMode) ?? GAME_MODES[0];
    const modeOffsets = state.assistance?.gameSettings?.modeTimingOffsets ?? {};
    const activeModeBaseline = modeOffsets[activeGameMode.id];
    const settingsActions = dirty && profile && (React.createElement("div", { className: "button-group meter-game-actions" },
        React.createElement(Button, { variant: "primary", disabled: cannotApply, busy: busy === 'signalConfigure', onClick: () => { void save(config, false).catch(() => { }); } }, "Apply settings"),
        React.createElement(Button, { disabled: working, onClick: () => setDirty(false) }, "Discard changes")));
    return React.createElement("div", { className: "page-stack meter-workflow" },
        error && React.createElement(Notice, { tone: "danger" }, error),
        page === 'dashboard' && React.createElement(Dashboard, { state: state, status: s, command: command, mode: "live", checks: [
                ['Shot profile', !!profile?.usesShotMeter], ['Capture source', !!source], ['Fresh frames', !!session.running && !session.sourceStale],
                ['Controller input', !inputMissing], ['Controller output', !!connected], ['Shot assignment', !needsControllerAssignment],
                ['Output ready', ready && !!session.running && !!session.canArm],
            ] }),
        page === 'meter' && React.createElement(React.Fragment, null,
            React.createElement(Card, { title: "Meter assistance", description: profile ? `Shot profile · ${profile.name}` : undefined },
                React.createElement("div", { className: "stack" },
                    React.createElement("div", { className: "meter-shot-controls", role: "group", "aria-label": "Shot controls" },
                        React.createElement(Toggle, { label: "Auto-assistance", checked: !!output.armed, description: output.armed ? 'On. Releases your shot using the current timing.'
                                : busy === 'start' || busy === 'armedSet' ? 'Updating assistance…'
                                    : 'Off. Turn on to time your release when you press the shot control.', disabled: !output.armed && (working || !ready), onChange: enabled => { if (enabled)
                                void begin();
                            else
                                void pauseAssistance(); } }),
                        React.createElement(Toggle, { label: "Auto-tune shot timing", checked: tuningActive, description: !profile?.usesShotMeter ? 'Requires a profile with the shot meter on.'
                                : !output.armed ? 'Off until auto-assistance is on. Your timings stay as they are.'
                                    : !liveTuning ? 'Update Studio to change this setting during play.'
                                        : tuning ? 'On. Automatically saves each timing adjustment for this profile and shot type.'
                                            : `Off. Keeps your saved timings. Normal timing is ${milliseconds(strokeCorrection)} ms.`, disabled: !profile?.usesShotMeter || !output.armed || working || !!s.stopping || !liveTuning || !!config.policy?.locked, onChange: enabled => void changeTuning(enabled) })),
                    needsControllerAssignment && (React.createElement(Notice, { tone: "warning" }, "Assign Auto-Green Shot to a button or paddle on Studio\u2019s Controller \u2192 Button mapping page before enabling Auto-assistance.")),
                    !output.armed && nextStep && React.createElement(StatusText, { live: true }, nextStep),
                    output.armed && output.message && React.createElement(StatusText, null, output.message))),
            React.createElement(Card, { title: "Profile presets", description: "Switch presets for different builds, modes, or jump shots." },
                React.createElement("div", { className: "meter-profile-row" },
                    React.createElement(ProfilePicker, { label: "Shot profile", value: profile?.id ?? '', disabled: switchingBlocked, options: [{ id: '', name: 'Choose a shot profile', disabled: true }, ...(state.profiles ?? [])], onSelect: id => { void switchProfile(id); }, onCreate: () => editProfile() }),
                    React.createElement(Button, { disabled: !profile || savingLocked || working || dirty || hasDraft, onClick: () => editProfile(profile) },
                        React.createElement(Icon, { name: "pencil", size: 16 }),
                        "Edit profile"),
                    React.createElement(Button, { disabled: !profile || switchingBlocked, onClick: () => setCopying(true) },
                        React.createElement(Icon, { name: "copy", size: 16 }),
                        "Duplicate")),
                copying && profile && (React.createElement("div", { className: "meter-profile-row meter-copy-row" },
                    React.createElement("p", { className: "subtle" },
                        "Duplicate ",
                        React.createElement("strong", null, profile.name),
                        "?"),
                    React.createElement(Button, { variant: "primary", disabled: switchingBlocked, busy: busy === 'profileDuplicate', onClick: () => { void duplicateProfile(); } }, "Save copy"),
                    React.createElement(Button, { disabled: working, onClick: () => setCopying(false) }, "Cancel"))),
                profile && (React.createElement("p", { className: "subtle meter-profile-summary" },
                    activeGameMode.label,
                    " (",
                    activeGameMode.isOnline ? 'Online' : 'Offline',
                    ") \u00B7 ",
                    profile.cameraView,
                    " camera \u00B7 ",
                    inputLabel,
                    " \u00B7 ",
                    activationLabel,
                    " \u00B7 ",
                    profile.usesShotMeter ? 'Meter on' : 'Meter off'))),
            React.createElement("div", { className: direct ? 'meter-layout meter-direct' : 'meter-layout' },
                !direct && React.createElement(GameplayPreview, { status: s, window: captureWindow, onError: setError }),
                React.createElement("div", { className: "meter-controls" },
                    React.createElement(Card, { title: "Detection and feedback" },
                        React.createElement("div", { className: "stack" },
                            React.createElement("div", { className: "meter-readiness", "aria-label": "Connection readiness" },
                                React.createElement("div", null,
                                    React.createElement("span", null, direct ? 'Shot detection' : 'Gameplay'),
                                    React.createElement("strong", null, session.sourceStale ? 'Stream paused' : direct ? (session.running ? 'Running' : 'Off') : session.running ? 'Capture running' : 'Preview stopped')),
                                React.createElement("div", null,
                                    React.createElement("span", null, "Controller output"),
                                    connected ? (React.createElement("strong", { className: "meter-connected" },
                                        React.createElement(Icon, { name: "check", size: 17 }),
                                        "Connected")) : (React.createElement(Button, { active: false, "aria-pressed": undefined, disabled: working || inputMissing, busy: busy === 'connectOutput', onClick: () => void connect() }, busy === 'connectOutput' ? 'Connecting…' : 'Connect controller')))),
                            receipt?.eligibleForFeedback === false && lastAttempt?.outcome !== 'cancelled' && (React.createElement(Notice, null,
                                backupMessage || (receipt.usedCaptureGapTiming ? 'Video paused during this shot. Timing unchanged.'
                                    : receipt.usedTimingBackup && backupFeedback?.backupOutputValidated === true ? 'Backup timing was used. Live timing unchanged.'
                                        : receipt.usedTimingBackup && backupFeedback?.backupOutputValidated == null ? 'Backup timing was used. Waiting for shot feedback.'
                                            : 'Local output timing was not validated. This shot will not change your timing.'),
                                backupMessage && shotContext ? ` [${shotContext}]` : '')),
                            lastAttempt?.outcome === 'cancelled' && (React.createElement(Notice, null,
                                cancellationMessage(lastAttempt.cancellationReason),
                                " ",
                                output.holdingCancelledTriggerShot ? 'Release the shot control to return the stick to neutral.' : 'No successful release was recorded.')),
                            direct && session.captureFailed && React.createElement(Notice, { tone: "danger" }, session.message || 'Xbox capture stopped.'),
                            session.running && profile?.usesShotMeter &&
                                config.inputMode === 'rhythm' && config.shotMeterGraphic === 'Curve' &&
                                Number.isFinite(calibration.minimalGreenSeedMs) && (React.createElement(TimingFeedback, { latest: s.ocrFeedback, history: s.ocrHistory, profileId: profile.id, configurationKey: calibration.key, generation: output.sessionGeneration, normalMs: strokeCorrection, seedMs: calibration.minimalGreenSeedMs, tuning: tuningActive, savedMinimalMs: preset?.minimalGreen })),
                            ocr?.message && !backupMessage && React.createElement("div", { className: "meter-ocr-box" }, ocr?.message && (ocr.autoTuneEnabled ?? true) === tuning && (React.createElement(StatusText, null,
                                ocr.message,
                                shotContext ? ` [${shotContext}]` : '')))))))),
        page === 'settings' && React.createElement(React.Fragment, null,
            React.createElement(Card, { title: "Game settings", description: "NBA 2K27 settings shared across all shot profiles." },
                React.createElement("div", { className: "meter-game-grid" },
                    React.createElement(Field, { label: "Gamertag", info: "Exact displayed text and capitalization across all shot profiles for automatic capture setup. Some game modes show the build's Last Name instead, which you set on the Shot profile page." },
                        React.createElement(Input, { value: config.gamertag ?? '', maxLength: 32, disabled: savingLocked || working, placeholder: "Displayed gamertag", onChange: e => edit('gamertag', e.target.value) })),
                    React.createElement(Field, { label: "Game mode", info: "Choose the matching team size for The Theater, The Park, and Proving Grounds. Each format saves its own timing and calibration." },
                        React.createElement(Select, { value: activeGameMode.id, disabled: savingLocked || working, onValueChange: v => edit('gameMode', v) }, GAME_MODES.map(mode => (React.createElement(SelectOption, { key: mode.id, value: mode.id }, mode.label))))),
                    React.createElement(Field, { label: "Camera view", info: "Match the in-game camera for the selected shot profile. Each camera uses separate timing." },
                        React.createElement(Select, { value: camera, disabled: !profile || savingLocked || working, onValueChange: setCamera }, (state.cameraViews?.length ? state.cameraViews : ['2K', '2K Low', '2K Legacy']).map((view) => React.createElement(SelectOption, { key: view, value: view }, view)))),
                    React.createElement(Field, { label: "Shot Meter Graphic", info: "Match your NBA 2K27 Shot Meter Graphic setting. Curve is currently supported." },
                        React.createElement(Select, { value: config.shotMeterGraphic, disabled: savingLocked || working, onValueChange: v => edit('shotMeterGraphic', v) },
                            React.createElement(SelectOption, { value: "Curve" }, "Curve"))),
                    React.createElement(Field, { label: "Shot Meter Size", info: "Match your NBA 2K27 Shot Meter Size setting. Large is currently supported." },
                        React.createElement(Select, { value: config.shotMeterSize, disabled: savingLocked || working, onValueChange: v => edit('shotMeterSize', v) },
                            React.createElement(SelectOption, { value: "Large" }, "Large"))),
                    React.createElement(Field, { label: "Shot Meter Placement", info: "Match your NBA 2K27 Shot Meter Placement setting. To The Side is currently supported." },
                        React.createElement(Select, { value: config.shotMeterPlacement, disabled: savingLocked || working, onValueChange: v => edit('shotMeterPlacement', v) },
                            React.createElement(SelectOption, { value: "To The Side" }, "To The Side")))),
                config.shotMeterGraphic === 'Arrow 2' && (React.createElement(Notice, null, "Arrow 2 detection uses preview geometry and still needs a real rhythm-shot recording to verify and tune its rising fill and tempo tick.")),
                React.createElement(Toggle, { label: "Lock game mode", description: "Keep the chosen mode until you change it. Turn off to allow scoreboard detection.", checked: config.modeLocked ?? calibration.gameSettings?.modeLocked ?? true, disabled: !profile || savingLocked || working, onChange: v => edit('modeLocked', v) }),
                React.createElement(Guardrails, { config: config, edit: edit, disabled: !profile || savingLocked || working }),
                !preferencesChanged && settingsActions),
            React.createElement(Card, { title: "Plugin settings", description: preferencesBlocked || 'Changes apply to this profile starting with the next shot.' },
                React.createElement("div", { className: "stack" },
                    React.createElement(Field, { label: "Consecutive misses required", className: "meter-miss-count", info: "Auto-tuning counts consecutive Early or Late results separately for each timing group in this profile.", hint: missCount > maxMissCount ? 'Enter a value no higher than 2,147,483,647.'
                            : !validCount ? 'Enter a whole number of at least 1.'
                                : 'Set to 1 to adjust on the first eligible miss. Once the count is reached, each matching miss can adjust timing until the fill stops at the top or the direction changes.' },
                        React.createElement(Input, { type: "number", required: true, min: 1, max: maxMissCount, step: 1, "aria-invalid": !validCount, value: missCount, disabled: preferencesDisabled, onChange: e => editPreference('consecutiveMissesRequired', e.target.value === '' ? '' : e.target.valueAsNumber) })),
                    React.createElement("div", { className: "meter-shot-controls", role: "group", "aria-label": "Pose settings" },
                        React.createElement(Toggle, { label: "Pose detection", checked: poseDetection, disabled: preferencesDisabled, description: !poseDetection ? 'Off. Your pose settings are saved for when you turn detection back on.'
                                : !poseMeterSearch && !poseShotGrouping ? 'Diagnostics only. Pose data has no effect on shot timing or meter search.'
                                    : 'Tracks the shooter’s movement at the start of each rhythm shot.', onChange: value => editPreference('poseDetection', value) }),
                        React.createElement(Toggle, { label: "Use pose to find the meter", checked: poseDetection && poseMeterSearch, disabled: preferencesDisabled || !poseDetection, description: "Search near the shooter first, then widen the search if the meter is missing.", onChange: value => editPreference('poseMeterSearch', value) }),
                        React.createElement(Toggle, { label: "Use pose for shot timing", checked: poseDetection && poseShotGrouping, disabled: preferencesDisabled || !poseDetection, description: "Use movement, catches and defensive pressure to choose the shot\u2019s timing group.", onChange: value => editPreference('poseShotGrouping', value) }))),
                livePreferences && hasDraft && (React.createElement("div", { className: "button-group meter-game-actions" },
                    React.createElement(Button, { variant: "primary", disabled: preferencesDisabled || !validCount, busy: busy === 'feedbackTuningSet', onClick: () => void applyPreferences() }, "Apply settings"),
                    React.createElement(Button, { disabled: working, onClick: () => setDraft({}) }, "Discard changes"))),
                preferencesChanged && settingsActions),
            React.createElement(Card, { title: "Shot notifications", description: !profile ? 'Choose a shot profile to change these settings.'
                    : !livePreferences ? 'Turn on auto-assistance once with this profile to change these settings.'
                        : 'Messages over the game in the native player. These choices save right away and apply to every shot profile.' },
                React.createElement("div", { className: "meter-shot-controls", role: "group", "aria-label": "Shot notifications" },
                    React.createElement(Toggle, { label: "Show shot notifications", checked: notices.enabled, disabled: noticesDisabled, description: "Shows the result, the gap from the top of the meter and your timing before and after.", onChange: on => void changeNotice('enabled', on) }),
                    noticeEvents.map(([key, label, description]) => (React.createElement(Toggle, { key: key, label: label, description: description, checked: notices.enabled && notices[key], disabled: noticesDisabled || !notices.enabled, onChange: on => void changeNotice(key, on) }))))),
            React.createElement(Disclosure, { title: "Advanced settings", className: "meter-advanced" },
                s.ocrReaderStatus && (React.createElement(StatusText, null,
                    s.ocrReaderStatus,
                    typeof s.ocrEffectiveTimingMs === 'number' ? ` Normal timing correction ${milliseconds(s.ocrEffectiveTimingMs)} ms.` : '')),
                React.createElement("div", { className: "form-grid" },
                    React.createElement(Field, { label: "Game build", info: "Optional. Use a patch number to keep timing corrections separate after a game update." },
                        React.createElement(Input, { value: config.gameBuild, maxLength: 80, disabled: working || savingLocked, onChange: e => edit('gameBuild', e.target.value) })),
                    number('Stroke duration · ms', 'strokeDurationMs', 8, 500, 1, 'How fast the virtual right stick flips from down to up for a rhythm shot. Lower = faster tempo; higher = slower tempo.'),
                    number('Timing anchor · axis fraction', 'anchorFraction', 0, 1, 0.05, 'Point along the stick flip that counts as your release timing point (0.5 = center crossing; 0.85 = near full-up).'),
                    number('Full-up hold · ms', 'upHoldMs', 0, 500, 1, 'How long the virtual stick stays held at full-up after flipping so NBA 2K27 reliably registers the finish.'),
                    config.activation === 'hold' && number('Hold qualification · ms', 'holdMs', 0, 250, 1, 'How long you must hold the assigned shot control before meter tracking starts.'),
                    number('Target fill', 'targetProgress', 0.7, 1.1, 0.01, 'Target point along the shot meter (1.0 = top of the bar). Forecasting 1.0 scales release lead automatically for fast, slow, contested, and post-fade shots.'),
                    [
                        ['estimatedVideoDelayMs', 'Video delay estimate · ms', 'Estimated time between NBA 2K27 rendering a frame on Xbox and it appearing on your PC screen (typically 50–80 ms on Remote Play).'],
                        ['estimatedInputDelayMs', 'Input delay estimate · ms', 'Estimated time for a controller command from Studio to reach NBA 2K27 on this Remote Play setup.'],
                        ['correctionMs', 'Timing correction · ms', 'Fine-tune release offset in milliseconds. Negative values (for example, -5) release earlier to fix Late; positive values release later to fix Early.'],
                        ['tempoCorrectionMs', 'Tempo correction · ms', 'Fine-tune live stick-flip duration offset in milliseconds. Positive values slow a Fast flip; negative values speed up a Slow flip.'],
                        ['maximumUncertaintyMs', 'Maximum uncertainty · ms', 'Largest prediction error in milliseconds allowed before releasing. Lower is stricter; higher tolerates noisier streams.'],
                        ['minimumConfidence', 'Minimum geometry score', 'Minimum visual match score (0–1) needed to trust that the detected bar on screen is actually the NBA 2K27 shot meter.'],
                    ].map(([key, label, info]) => (React.createElement(Field, { key: key, label: label, info: info },
                        React.createElement(Input, { type: "number", min: key === 'correctionMs' ? -1000 : key === 'tempoCorrectionMs' ? -200 : 0, max: key === 'minimumConfidence' ? 1 : key === 'tempoCorrectionMs' ? 200 : 1000, step: key === 'minimumConfidence' ? 0.05 : key === 'correctionMs' ? 0.125 : 1, value: timing[key] ?? 0, disabled: working || savingLocked, onChange: e => editTiming(key, e.target.value === '' ? NaN : +e.target.value) })))),
                    config.inputMode === 'button' && (React.createElement(Field, { label: "Shoot button", info: "Xbox controller button Studio holds and releases when Shooting input is set to Shoot button." },
                        React.createElement(Select, { value: timing.shootButton ?? 'x', disabled: working || savingLocked, onValueChange: v => { setTiming((old) => ({ ...old, shootButton: v })); setDirty(true); } }, [['x', 'X'], ['y', 'Y'], ['a', 'A'], ['b', 'B'], ['leftBumper', 'LB'], ['rightBumper', 'RB']].map(([value, label]) => (React.createElement(SelectOption, { key: value, value: value }, label))))))),
                React.createElement("div", { className: "vision-divider" }),
                React.createElement("h3", null, "Meter appearance & gameplay viewport"),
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
                        ['height', 'Height of the gameplay area inside the captured window (0–1 fraction).'],
                    ].map(([key, info]) => (React.createElement(Field, { key: key, label: `Gameplay ${key} · fraction`, info: info },
                        React.createElement(Input, { type: "number", min: 0, max: 1, step: 0.01, value: config.viewport[key], disabled: working || savingLocked, onChange: e => edit('viewport', { ...config.viewport, [key]: +e.target.value }) }))))),
                React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { variant: "primary", disabled: cannotApply, busy: busy === 'signalConfigure', onClick: () => { void save(config, false).catch(() => { }); } }, "Apply settings"),
                    dirty && (React.createElement(Button, { disabled: working, onClick: () => setDirty(false) }, "Discard changes"))))),
        page === 'feedback' && React.createElement(React.Fragment, null,
            React.createElement(Analytics, { state: state, status: s, command: command, mode: "live" }),
            Array.isArray(s.ocrHistory) && s.ocrHistory.length > 0 && (React.createElement(Disclosure, { title: `Shot feedback log (${s.ocrHistory.length})` },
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
                }, {})).map(([dist, g]) => (React.createElement(StatusText, { key: dist },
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
                    " slow")))),
                ocr?.rawText && React.createElement(StatusText, null, ocr.rawText),
                s.ocrHistoryPath && React.createElement(StatusText, null,
                    "Saved to ",
                    s.ocrHistoryPath)))),
        page === 'diagnostics' && React.createElement(React.Fragment, null,
            React.createElement(Disclosure, { title: "Replay and compare recordings" },
                React.createElement(OfflineTests, { state: state, status: s, command: command, mode: "live" })),
            React.createElement(Disclosure, { title: "Detection details", defaultOpen: true },
                React.createElement(StatusText, null, signal.message || 'Detection runs when you hold the shooting input.'),
                React.createElement(MetricGrid, { columns: 4, className: "meter-results" },
                    React.createElement(MetricTile, { label: "Fill", value: `${fmt(signal.progress * 100)}%` }),
                    React.createElement(MetricTile, { label: "Predicted target", value: `${fmt(signal.timeToTargetMs)} ms` }),
                    React.createElement(MetricTile, { label: "Fill velocity", value: signal.continueCommittedAction ? '—' : `${fmt(signal.velocityPerMs * 1000 * 100)}% / s` }),
                    React.createElement(MetricTile, { label: "Samples", value: signal.samples ?? 0 }),
                    React.createElement(MetricTile, { label: "Action phase", value: signal.continueCommittedAction
                            ? (output.armed ? 'Finishing anchored stroke' : 'Observation only — assistance off')
                            : signal.invalidateAttempt ? 'Attempt cancelled'
                                : signal.timeToTargetMs != null ? (output.armed ? 'Live forecast' : 'Observation only — assistance off') : 'Observing' }),
                    React.createElement(MetricTile, { label: "Uncertainty", value: signal.continueCommittedAction ? '—' : `${fmt(signal.uncertaintyMs)} ms` }),
                    React.createElement(MetricTile, { label: "Processing", value: `${fmt(signal.processingMs, 2)} ms` }),
                    React.createElement(MetricTile, { label: "Geometry score", value: fmt(signal.confidence, 2) }))),
            React.createElement(Disclosure, { title: "Diagnostic recording", defaultOpen: true },
                React.createElement("p", { className: "subtle" },
                    "Each press of the assigned shooting control saves a video starting up to 0.3 seconds before the press. It ends 0.5 seconds after feedback or 4 seconds after the press if feedback is missing.",
                    ' ',
                    output.armed ? 'Automatic reversal is on.' : 'Automatic reversal is off. Recording captures observations only.'),
                React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { active: diagnosticsOn, "aria-pressed": undefined, busy: startingDiagnostics, onClick: () => void toggleDiagnostics() }, diagnosticsOn ? 'Stop diagnostic recording' : 'Record diagnostics'),
                    diagnostic?.isFinalized && (React.createElement(Button, { disabled: working, onClick: () => invoke('openDiagnosticFolder') }, "Open diagnostic folder"))),
                game && React.createElement(React.Fragment, null,
                    React.createElement(Toggle, { label: "Also record the whole game", checked: wholeGame, disabled: diagnosticsOn || startingDiagnostics, onChange: setWholeGame }),
                    React.createElement(StatusText, null, "Uses about 11.5 GB an hour from an Xbox. Open or delete recordings on the Capture page."),
                    recordingGame && React.createElement(StatusText, { live: true },
                        "Whole game: ",
                        game.current.message,
                        " ",
                        Math.floor(game.current.seconds / 60),
                        " min \u00B7 ",
                        (game.current.bytes / 1e9).toFixed(1),
                        " GB"),
                    !recordingGame && game.forDiagnostics && game.current && React.createElement(StatusText, { tone: game.current.failed ? 'danger' : 'muted' },
                        "Whole game: ",
                        game.current.message)),
                diagnosticError && React.createElement(Notice, { tone: "danger" }, diagnosticError),
                diagnostic && (React.createElement("div", { className: "stack-sm" },
                    React.createElement(StatusText, { live: true }, diagnostic.message),
                    React.createElement(StatusText, null,
                        diagnostic.savedClips ?? 0,
                        " clips saved \u00B7 ",
                        diagnostic.storedFrames ?? 0,
                        " unique frames saved \u00B7 ",
                        diagnostic.droppedFrames ?? 0,
                        " frames skipped"))),
                diagnostic?.failed && React.createElement(Notice, { tone: "danger" }, "The diagnostic recording could not finish. Open its folder to inspect any saved evidence.")),
            profile?.usesShotMeter && config.inputMode === 'rhythm' && calibration.stickTrajectory && (React.createElement(StickTrajectoryGraph, { stroke: calibration.stickTrajectory, correctionMs: strokeCorrection }))));
}
