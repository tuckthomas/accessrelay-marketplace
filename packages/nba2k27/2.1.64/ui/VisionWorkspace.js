import { React, useEffect, useRef, useState, Badge, Button, Card, DataTable, DiscardDialog, Disclosure, EmptyState, Field, GameplayPreview, Icon, Input, MetricGrid, MetricTile, Modal, Notice, ProfilePicker, Select, SelectOption, StatusText, Tabs, Toggle, ControllerTrainer, hasUnsavedChanges, useUnsavedChanges, } from './host.js';
import { MeterAssistance, meterArguments } from './MeterAssistance.js';
import { findGameMode, initialConfig } from './ShotProfile.js';
import { AnchorOverlay, NumberField, areas, fresh, num } from './VisionShared.js';
import { ProfileEditorModal } from './ProfileEditorModal.js';
import { AutomaticCaptureReview, LayoutEditor } from './CaptureReviewModals.js';
import { DribbleMoves } from './DribbleMoves.js';
import { ClipReviewPanel } from './ClipReviewPanel.js';
import { nbaPluginStyles } from './pluginStyles.js';
const tools = [
    { id: 'meter', label: 'Shot meter' },
    { id: 'animation', label: 'Animation model' },
    { id: 'trainer', label: 'Lua shot trainer' },
    { id: 'dribble', label: 'Dribble moves' },
];
export function Nba2K27VisionWorkspace(props) {
    const [method, setMethod] = useState(props.state?.settings?.pluginAssistance?.enabled === false ? 'animation' : 'meter');
    const [editor, setEditor] = useState(null);
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const [pendingMethod, setPendingMethod] = useState(null);
    const s = props.status ?? props.state?.status ?? {};
    const modalLocked = !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized) || !!s.training?.isRecording;
    // A tab only shows a tool. It never stops, starts or configures one.
    // Leaving the meter page cancels a start that is still under way, so that one case waits.
    const [starting, setStarting] = useState(false);
    const [waitingTab, setWaitingTab] = useState(null);
    useEffect(() => {
        if (starting || waitingTab === null)
            return;
        setMethod(waitingTab);
        setWaitingTab(null);
    }, [starting, waitingTab]);
    const openTab = (next) => { if (starting)
        setWaitingTab(next);
    else
        setMethod(next); };
    // Training owns clip recording and review regardless of the selected Live
    // assistance method. Opening training must never configure or enable output.
    if (props.mode === 'training')
        return React.createElement(AnimationWorkspace, { ...props, includeStyles: true });
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, nbaPluginStyles),
        React.createElement(Tabs, { value: method, onChange: next => {
                if (next === method) {
                    setWaitingTab(null);
                    return;
                }
                if (hasUnsavedChanges())
                    setPendingMethod(next);
                else
                    openTab(next);
            }, ariaLabel: "NBA 2K27 tools", items: tools }),
        waitingTab && React.createElement(StatusText, { live: true },
            "Opening ",
            tools.find(tool => tool.id === waitingTab)?.label,
            " when Auto-assistance has started."),
        error && React.createElement(Notice, { tone: "danger" }, error),
        method === 'meter' ? (React.createElement(MeterAssistance, { ...props, onStarting: setStarting, editProfile: profile => setEditor(profile ? { ...profile } : fresh()) })) : method === 'animation' ? (React.createElement(AnimationWorkspace, { ...props })) : method === 'dribble' ? (React.createElement(DribbleMoves, { controller: props.controller, status: s, settings: props.state?.settings })) : (React.createElement(NbaLuaShotTrainer, { controller: props.controller })),
        React.createElement(DiscardDialog, { open: pendingMethod !== null, onKeep: () => setPendingMethod(null), onDiscard: () => {
                const next = pendingMethod;
                setPendingMethod(null);
                if (next)
                    openTab(next);
            } }),
        editor && (React.createElement(ProfileEditorModal, { key: editor.id, profile: editor, isSaved: (props.state?.profiles ?? []).some((p) => p.id === editor.id), fingerprint: editor.id === props.state?.selectedProfile?.id ? props.state?.selectedFingerprint : '', settings: props.state?.settings, status: s, command: props.command, assistance: props.state?.assistance, supportsProfileControls: props.state?.supportsProfileControls, saveControlsOnCreate: method === 'meter', locked: modalLocked, busy: busy, error: error, close: () => setEditor(null), run: async (action, args, done) => {
                setBusy(true);
                setError('');
                try {
                    const result = await props.command(action, args);
                    await done?.(result);
                    return result;
                }
                catch (e) {
                    setError(e instanceof Error ? e.message : String(e));
                }
                finally {
                    setBusy(false);
                }
            } })));
}
function NbaLuaShotTrainer({ controller }) {
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [message, setMessage] = useState('');
    if (!controller || !ControllerTrainer) {
        return React.createElement(Card, { title: "Lua shot trainer" },
            React.createElement("p", { className: "subtle" }, "Controller scripting integration is unavailable in this host."));
    }
    const packs = controller.state?.trainerPacks || controller.state?.gamePacks || [];
    const profile = controller.state?.activeProfile;
    const current = profile?.gamePack;
    const trainers = packs.filter(item => item.manifest?.controllerTrainer && (item.manifest?.gameId === 'nba2k27' || item.manifest?.id === 'nba2k27'));
    // A newer package can coexist with recordings pinned to an earlier, verified trainer.
    const pinned = trainers.find(item => current?.id === item.manifest.id && current?.version === item.manifest.version && current?.manifestSha256 === item.manifestSha256);
    const pack = pinned || trainers[0];
    if (!pack) {
        return React.createElement(Card, { title: "Lua shot trainer" },
            React.createElement("p", { className: "subtle" }, "Reinstall or refresh the NBA 2K27 add-on to enable the Lua shot trainer."));
    }
    const setup = async () => {
        setBusy(true);
        setError('');
        setMessage('');
        try {
            const result = await controller.command('packCreateSetup', { key: pack.key, values: {} });
            setMessage(result?.message || 'NBA 2K27 controller profile created. Select a shot below to record your baseline.');
        }
        catch (e) {
            setError(e instanceof Error ? e.message : String(e));
        }
        finally {
            setBusy(false);
        }
    };
    return React.createElement("div", { className: "page-stack" },
        error && React.createElement(Notice, { tone: "danger" }, error),
        message && React.createElement(Notice, { tone: "success" }, message),
        !pinned ? (React.createElement(Card, { title: "Lua shot trainer", description: "Record Standing Still, Off-Dribble, and Fade-Away physical baselines into standalone Lua scripts and tune timing/tempo from feedback." },
            React.createElement("div", { className: "stack" },
                React.createElement("p", { className: "subtle" },
                    "Active controller profile: ",
                    React.createElement("strong", null, profile?.name || 'None'),
                    ". Creating a trainer profile keeps your existing controller profiles intact."),
                React.createElement(Button, { variant: "primary", busy: busy, onClick: () => void setup() }, "Create NBA 2K27 trainer profile")))) : (React.createElement(ControllerTrainer, { key: pack.key + ':' + profile.id, state: controller.state, status: controller.status, command: controller.command, pack: pack, actionName: "shot", recordingHelp: "Record one complete shot, then release the shot button or return the right stick to center. Only the selected shot input is recorded and replayed. Move and dribble manually. Other controls stay live during playback. Idle time before and after the shot is removed." })));
}
function AnimationWorkspace({ state = {}, status, command, mode, captureWindow, includeStyles = false }) {
    const [tab, setTab] = useState('capture');
    const [busy, setBusy] = useState('');
    const [error, setError] = useState('');
    const [editor, setEditor] = useState(null);
    const [frozen, setFrozen] = useState(null);
    const [review, setReview] = useState(state?.review);
    const [settings, setSettings] = useState(state?.settings ?? {});
    const [dirty, setDirty] = useState(false);
    const [runName, setRunName] = useState('Vision practice run');
    const [epochs, setEpochs] = useState(20);
    const [trainingDevice, setTrainingDevice] = useState('cpu');
    const [nextAction, setNextAction] = useState(null);
    const [draftEpoch, setDraftEpoch] = useState(0);
    const savedGamertag = String(state?.assistance?.gameSettings?.gamertag ?? state?.settings?.pluginAssistance?.gamertag ?? state?.selectedProfile?.gamertag ?? '');
    const showsLastName = !!findGameMode(initialConfig(state?.settings, state?.assistance).gameMode)?.showsLastName;
    const [gamertagDraft, setGamertagDraft] = useState(savedGamertag);
    useEffect(() => { setGamertagDraft(savedGamertag); }, [savedGamertag]);
    useUnsavedChanges(dirty);
    const transition = (action) => { if (hasUnsavedChanges())
        setNextAction(() => action);
    else
        action(); };
    const s = status ?? state?.status ?? {};
    const session = s.session ?? {};
    const direct = (s.xbox ?? state?.xbox)?.direct === true;
    const training = s.training ?? {};
    const profile = state?.selectedProfile;
    const selectedSourceId = s.selectedSourceId ?? state?.selectedSourceId ?? '';
    const locked = !!session.running || !!s.stopping;
    const saving = !!training.hasTake && !training.isFinalized;
    const recording = !!training.isRecording;
    const job = s.trainingJob ?? state.trainingJob ?? {};
    const working = !!busy || !!s.busy || job.state === 'running';
    const context = !!profile && !!selectedSourceId;
    // One method times shots at a time. The shot meter takes over again when Auto-assistance is turned on.
    const meterInUse = mode === 'live' && state?.settings?.pluginAssistance?.enabled === true;
    const ready = (s.captureLayoutConfirmed ?? !!state?.settings?.trainingCapture?.configured)
        && (mode !== 'training' || ['automatic', 'anchored'].includes(state?.settings?.trainingCapture?.evidenceMode));
    const gpuPreparation = settings.preprocessingBackend === 'd3D11Cuda';
    const recordHint = !profile ? 'Choose a saved shot profile first.'
        : !selectedSourceId ? (s.xbox?.direct ? 'Connect your Xbox first.' : 'Choose a capture source first.')
            : !ready ? 'Detect the NBA capture areas before recording.'
                : saving ? 'The previous clip is finishing.'
                    : working ? 'Another vision action is finishing.'
                        : 'Save up to 10 seconds of gameplay and controller input.';
    useEffect(() => { if (!dirty)
        setSettings(state?.settings ?? {}); }, [state?.settings, dirty]);
    useEffect(() => setReview(state?.review), [state?.review]);
    const seenProposal = useRef('');
    useEffect(() => {
        const proposal = s.captureProposal;
        if (proposal?.token && proposal.token !== seenProposal.current) {
            seenProposal.current = proposal.token;
            setFrozen(proposal);
        }
    }, [s.captureProposal]);
    const run = async (action, args, done) => {
        setError('');
        setBusy(action);
        try {
            const result = await command(action, args);
            await done?.(result);
            return result;
        }
        catch (e) {
            setError(e instanceof Error ? e.message : String(e));
            return undefined;
        }
        finally {
            setBusy('');
        }
    };
    const change = (key, value) => { setSettings((old) => ({ ...old, [key]: value })); setDirty(true); };
    return React.createElement("div", { className: "page-stack vision-page" },
        includeStyles && React.createElement("style", null, nbaPluginStyles),
        mode === 'training' && (React.createElement(Tabs, { value: tab, onChange: next => { if (next !== tab)
                transition(() => setTab(next)); }, ariaLabel: "Training workspace", items: [
                { id: 'capture', label: 'Record clips' },
                { id: 'clips', label: 'Clips & review' },
                { id: 'train', label: 'Train model' },
            ] })),
        error && React.createElement(Notice, { tone: "danger" }, error),
        (mode === 'live' || tab === 'capture') && (React.createElement(Card, { title: "Your player and game", description: "One setup keeps your jump shot and camera together." },
            React.createElement("div", { className: "vision-context-grid" },
                React.createElement(ProfilePicker, { label: "Shot profile", value: profile?.id ?? '', disabled: locked || working, options: [{ id: '', name: 'Choose a shot profile', disabled: true }, ...(state?.profiles ?? [])], onSelect: id => transition(() => run('profileSelect', { id })), onCreate: () => setEditor(fresh()) }),
                React.createElement(Button, { variant: "ghost", disabled: !profile || saving || recording || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized) || working, onClick: () => setEditor({ ...profile }) },
                    React.createElement(Icon, { name: "pencil", size: 16 }),
                    "Edit")),
            profile && (React.createElement("div", { className: "vision-summary" },
                React.createElement("span", null, profile.isOnline ? 'Online' : 'Offline'),
                profile.heightInches > 0 && React.createElement("span", null,
                    Math.floor(profile.heightInches / 12),
                    "\u2032 ",
                    profile.heightInches % 12,
                    "\u2033",
                    profile.wingspanInches && profile.wingspanInches !== profile.heightInches ? ` · ${Math.floor(profile.wingspanInches / 12)}′ ${profile.wingspanInches % 12}″ wingspan` : '',
                    " \u00B7 ",
                    profile.threePointRating,
                    " three-point"),
                profile.base && React.createElement("span", null, profile.base),
                React.createElement("span", null,
                    profile.cameraView,
                    " camera"),
                React.createElement(Badge, { tone: "mint" }, profile.usesShotMeter ? 'Meter on' : 'Meter off'))))),
        mode === 'training' && tab === 'capture' && React.createElement(React.Fragment, null,
            s.tracking && React.createElement(Notice, { tone: s.tracking.valid ? 'info' : 'warning' }, s.tracking.message),
            React.createElement("div", { className: "vision-capture-grid" },
                React.createElement("section", { className: "vision-preview" },
                    React.createElement("div", { className: "vision-preview-head" },
                        React.createElement("div", null, direct ? React.createElement("h2", null, "Xbox recording") : React.createElement(React.Fragment, null,
                            React.createElement("p", { className: "eyebrow" }, "Gameplay preview"),
                            React.createElement("h2", null, session.running ? 'Your live view' : 'Check the picture first'))),
                        React.createElement("div", { className: "vision-preview-actions" },
                            locked ? (React.createElement(Button, { active: !!session.running, "aria-pressed": undefined, onClick: () => run('stop') },
                                React.createElement(Icon, { name: "stop", size: 16 }),
                                direct ? 'Stop capture' : 'Stop preview')) : (React.createElement(Button, { active: false, "aria-pressed": undefined, disabled: !context || working, busy: busy === 'start', onClick: () => run('start', { loadModel: false }) },
                                React.createElement(Icon, { name: "play", size: 17 }),
                                direct ? 'Start capture' : 'Start preview')),
                            recording ? (React.createElement(Button, { active: true, "aria-pressed": undefined, "aria-label": "Stop training clip recording", onClick: () => run('recordStop') },
                                React.createElement(Icon, { name: "stop", size: 16 }),
                                "Stop recording")) : (React.createElement(Button, { active: false, "aria-pressed": undefined, disabled: !context || !ready || working || saving, busy: busy === 'recordStart', title: recordHint, "aria-describedby": "vision-recording-hint", onClick: () => run('recordStart') },
                                React.createElement(Icon, { name: "circle", size: 16 }),
                                "Record training clip")))),
                    React.createElement("div", { className: "vision-recording-state", id: "vision-recording-hint", role: "status" },
                        React.createElement(Icon, { name: recording ? 'circle' : training.isComplete ? 'check' : 'info', size: 16 }),
                        React.createElement("span", null, recording
                            ? `Recording · ${(training.storedFrames ?? 0).toLocaleString()} frames written`
                            : saving ? 'Saving your training clip…'
                                : training.isComplete ? `Clip saved · ${(training.storedFrames ?? 0).toLocaleString()} frames`
                                    : ready ? 'Viewing only · Use Record training clip to save footage.'
                                        : recordHint)),
                    !direct && React.createElement("div", { className: "vision-stage" }, captureWindow?.detached ? (React.createElement("div", { className: "vision-stage-empty" },
                        React.createElement("p", null, "Capture is open in a separate window."),
                        React.createElement(Button, { onClick: () => { void captureWindow.attach?.().catch(e => setError(String(e.message))); } }, "Bring back"))) : s.preview?.url ? (React.createElement(React.Fragment, null,
                        React.createElement("img", { src: s.preview.url, alt: session.running ? 'Live gameplay capture' : 'Last captured gameplay preview' }),
                        s.tracking && React.createElement(AnchorOverlay, { tracking: s.tracking, width: s.preview.sourceWidth, height: s.preview.sourceHeight }))) : (React.createElement("div", { className: "vision-stage-empty" },
                        React.createElement("span", null,
                            React.createElement(Icon, { name: "camera", size: 40 })),
                        React.createElement("h3", null, "Your gameplay belongs here"),
                        React.createElement("p", null, context ? 'Start a preview to check the picture before recording.' : (s.xbox?.direct ? 'Choose a shot profile and connect your Xbox.' : 'Choose a shot profile and the window showing Remote Play.')),
                        !profile && React.createElement(Button, { onClick: () => setEditor(fresh()) }, "Create a shot profile")))),
                    React.createElement("div", { className: "vision-preview-foot" },
                        React.createElement("span", null, direct ? (session.captureWidth ? session.captureWidth + ' × ' + session.captureHeight : 'Xbox player') : s.preview?.sourceWidth ? `${s.preview.sourceWidth} × ${s.preview.sourceHeight}` : 'Source resolution appears here'),
                        React.createElement("span", null, session.frames ? `${session.frames.toLocaleString()} frames viewed` : 'Viewing alone does not save footage'))),
                React.createElement("div", { className: "vision-aside" },
                    React.createElement(Card, { title: "Capture areas", description: state?.settings?.trainingCapture?.configured && state.settings.trainingCapture.evidenceMode === 'anchored'
                            ? 'Manual appearance setup; player identity is not verified.'
                            : showsLastName
                                ? `Detect your player by Last Name (${profile?.lastName || 'add it in Edit profile'}) and body joints.`
                                : 'Detect your player by gamertag and body joints.' },
                        React.createElement("div", { className: "stack" },
                            React.createElement("div", { className: "vision-areas" }, [areas[1], areas[2], areas[4], areas[3]].map(([label, color]) => (React.createElement("div", { key: label },
                                React.createElement("i", { style: { background: color } }),
                                label,
                                React.createElement(Icon, { name: ready ? 'check' : 'circle', size: 15 }))))),
                            React.createElement(Field, { label: "Gamertag" },
                                React.createElement("div", { className: "meter-profile-row" },
                                    React.createElement(Input, { value: gamertagDraft, maxLength: 32, disabled: !profile || locked || working || saving, placeholder: "Your displayed gamertag", onChange: e => setGamertagDraft(e.target.value) }),
                                    gamertagDraft.trim() !== savedGamertag.trim() && (React.createElement(Button, { disabled: !profile || locked || working || saving, busy: busy === 'signalConfigure', onClick: () => run('signalConfigure', {
                                            ...meterArguments({
                                                ...initialConfig(state?.settings, state?.assistance),
                                                enabled: !!profile?.usesShotMeter && !!state?.settings?.pluginAssistance?.enabled,
                                                gamertag: gamertagDraft.trim(),
                                            }, state?.settings ?? {}),
                                            controlsOnly: true, profileId: profile.id, restart: false,
                                        }) }, "Save gamertag")))),
                            React.createElement(Button, { disabled: !context || !savedGamertag.trim() || locked || working || saving, busy: busy === 'detectAreas', onClick: () => run('detectAreas', undefined, result => { if (result?.token)
                                    setFrozen(result); }) },
                                React.createElement(Icon, { name: "search", size: 17 }),
                                "Detect capture areas"),
                            React.createElement(Disclosure, { title: "Manual capture setup" },
                                React.createElement(Button, { disabled: !context || working || saving, onClick: () => run('freeze', { nextShot: !!profile?.usesShotMeter }, result => setFrozen(result)) }, "Open manual setup")))),
                    React.createElement(Card, { title: recording ? 'Recording your clip' : saving ? 'Saving your clip' : training.isComplete ? 'Your last clip is saved' : 'Record evidence', description: recording ? 'Return to Remote Play. Keep playing through the shot feedback.'
                            : saving ? 'Images and controller samples are being finalized.'
                                : training.isComplete ? `${training.storedFrames?.toLocaleString() ?? 0} synchronized frames saved.`
                                    : 'Full gameplay and controller input. Up to 10 seconds.' },
                        React.createElement("div", { className: "stack" },
                            recording ? (React.createElement(Button, { active: true, "aria-pressed": undefined, onClick: () => run('recordStop') },
                                React.createElement(Icon, { name: "stop", size: 17 }),
                                "Stop recording")) : (React.createElement(Button, { active: false, "aria-pressed": undefined, disabled: !context || !ready || working || saving, busy: busy === 'recordStart', onClick: () => run('recordStart') },
                                React.createElement(Icon, { name: "circle", size: 16 }),
                                "Record a clip")),
                            training.isComplete && (React.createElement(Button, { disabled: working, onClick: () => run('reviewOpen', { latest: true }, result => { if (result) {
                                    setReview(result);
                                    setTab('clips');
                                } }) },
                                React.createElement(Icon, { name: "eye", size: 17 }),
                                "Review last clip")),
                            !!training.droppedFrames && React.createElement(StatusText, null,
                                training.droppedFrames.toLocaleString(),
                                " capture frames dropped."),
                            training.hasTake && training.isFinalized && !training.isComplete && (React.createElement(Notice, { tone: "warning" }, "This clip is incomplete. Retained evidence is available in its folder.")),
                            training.hasTake && React.createElement(Button, { variant: "ghost", onClick: () => run('openClipFolder') },
                                React.createElement(Icon, { name: "folder", size: 16 }),
                                "Open clip folder"))))),
            s.notice && React.createElement(StatusText, { live: true, className: "vision-status-line" },
                React.createElement(Icon, { name: "info", size: 17 }),
                s.notice),
            React.createElement(Disclosure, { title: "How clips become training evidence" },
                React.createElement("p", { className: "subtle" }, "Meter-on footage records progression, tempo, and later shot feedback. Meter-off validation uses a separate purpose and the actual meter-off setup."),
                React.createElement("p", { className: "subtle" }, "The full gameplay scene and controller trace are retained. Review player framing, shot coverage, and target phases before training."))),
        mode === 'training' && tab === 'clips' && React.createElement(React.Fragment, null,
            React.createElement(Card, { title: "Find a useful moment", description: "Review the player, meter, and shot feedback on one timeline.", actions: React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { disabled: !training.isComplete || working, onClick: () => transition(() => run('reviewOpen', { latest: true }, result => result && setReview(result))) }, "Open last clip"),
                    React.createElement(Button, { variant: "primary", disabled: working, onClick: () => transition(() => run('reviewOpen', {}, result => result && setReview(result))) },
                        React.createElement(Icon, { name: "folder", size: 17 }),
                        "Open a clip")) },
                review?.preparation && (React.createElement(StatusText, null,
                    review.preparation.retainedFrameCount,
                    " of ",
                    review.preparation.sourceFrameCount,
                    " frames have usable player crops. Excluded frames remain in the original clip.")),
                !review && (React.createElement(EmptyState, { icon: "camera", title: "Give every shot some context", description: "Open a completed clip to inspect its regions, mark shot intervals, and save reviewed labels." }))),
            review && React.createElement(ClipReviewPanel, { key: review.token + ':' + draftEpoch, review: review, busy: working, save: labels => run('reviewSave', { token: review.token, labels }) })),
        mode === 'training' && tab === 'train' && (React.createElement(Card, { title: "Train NBA 2K27 model", description: profile ? profile.name : 'Choose a shot profile in Record clips first.' },
            React.createElement("div", { className: "stack" },
                React.createElement("div", { className: "form-grid" },
                    React.createElement(Field, { label: "Training device" },
                        React.createElement(Select, { value: trainingDevice, disabled: working, onValueChange: setTrainingDevice },
                            React.createElement(SelectOption, { value: "cpu" }, "CPU"),
                            React.createElement(SelectOption, { value: "cuda" }, "NVIDIA GPU \u00B7 CUDA"))),
                    React.createElement(NumberField, { label: "Training passes (epochs)", min: 1, max: 200, value: epochs, disabled: working, onChange: setEpochs })),
                React.createElement("p", { className: "subtle" }, "Use reviewed meter-on training clips, meter-off validation clips, and a separate meter-off clip saved as Configuration reference."),
                React.createElement("div", { className: "button-group" },
                    job.state === 'running' ? (React.createElement(Button, { variant: "danger", onClick: () => run('trainingCancel') }, "Stop training")) : (React.createElement(Button, { variant: "primary", disabled: locked || working || !profile, onClick: () => run('trainingStart', { epochs, device: trainingDevice }) }, "Train and validate")),
                    job.result?.trainingSucceeded && React.createElement(Button, { disabled: locked || working, onClick: () => run('trainingImport') }, "Import candidate for observation"),
                    job.directory && React.createElement(Button, { onClick: () => run('trainingOpenFolder') }, "Open results folder")),
                job.message && React.createElement(Notice, { tone: job.state === 'failed' ? 'danger' : job.state === 'running' ? 'info' : 'success' }, job.message),
                job.result?.validationError && React.createElement(Notice, { tone: "warning" }, job.result.validationError),
                job.result?.metrics && (React.createElement(MetricGrid, { columns: 2 },
                    React.createElement(MetricTile, { label: "Timing error p99", value: num(job.result.metrics.timingP99ms), unit: "ms" }),
                    React.createElement(MetricTile, { label: "Target shot coverage", value: num(job.result.metrics.targetShotCoverage * 100), unit: "%" }))),
                job.result && React.createElement("p", { className: "subtle" }, "This is an experimental candidate. Held-out evaluation and hardware timing remain separate.")))),
        meterInUse && (React.createElement(Card, { title: "The shot meter times your shots", description: locked
                ? 'You can look around here. Stop capture to change it to the animation model.'
                : 'Change it to the animation model to analyze shots here. Auto-assistance changes it back.' },
            React.createElement(Button, { variant: "primary", disabled: locked || working || !profile, busy: busy === 'signalConfigure', onClick: () => transition(() => run('signalConfigure', meterArguments({
                    ...initialConfig(state?.settings, state?.assistance), enabled: false,
                }, state?.settings ?? {}))) }, "Use the animation model"))),
        mode === 'live' && React.createElement(React.Fragment, null,
            React.createElement(GameplayPreview, { status: s, window: captureWindow, onError: setError, actions: locked
                    ? React.createElement(Button, { active: true, "aria-pressed": undefined, disabled: !!s.stopping, onClick: () => run('stop') },
                        React.createElement(Icon, { name: "stop", size: 17 }),
                        "Stop capture")
                    : React.createElement(Button, { active: false, "aria-pressed": undefined, disabled: !context || working, busy: busy === 'start', onClick: () => run('start', { loadModel: false }) },
                        React.createElement(Icon, { name: "play", size: 17 }),
                        "Start capture") }),
            React.createElement(Card, { title: "A model for this shot", description: "Capture and clip review work without a model. Import a compatible package when ready.", actions: React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { disabled: locked || working, onClick: () => run('modelRefresh') },
                        React.createElement(Icon, { name: "refresh", size: 16 }),
                        "Refresh"),
                    React.createElement(Button, { variant: "primary", disabled: locked || working, busy: busy === 'modelImport', onClick: () => run('modelImport') },
                        React.createElement(Icon, { name: "upload", size: 17 }),
                        "Import model package")) },
                state?.models?.length ? (React.createElement("div", { className: "stack" },
                    React.createElement(Field, { label: "Installed model" },
                        React.createElement(Select, { value: state.selectedModelId ?? '', disabled: locked || working, onValueChange: selectionValue => run('modelSelect', { id: selectionValue }) },
                            React.createElement(SelectOption, { value: "" }, "No model \u00B7 capture only"),
                            state.models.map((model) => (React.createElement(SelectOption, { key: model.id, value: model.id, disabled: !model.compatible },
                                model.name,
                                " \u00B7 ",
                                model.version,
                                !model.compatible ? ' · another setup' : ''))))),
                    state.models.filter((model) => model.id === state.selectedModelId).map((model) => (React.createElement(StatusText, { key: model.id, tone: model.evidenceAccepted ? 'success' : 'muted' }, model.status))))) : (React.createElement(EmptyState, { icon: "folder", title: state?.modelScanComplete === false ? 'Checking your model library' : 'No gameplay model installed', description: "Community detectors are possible building blocks. A validated no-meter release model is not bundled with this beta." })),
                (state?.modelErrors ?? []).map((message) => React.createElement(Notice, { tone: "warning", key: message }, message))),
            React.createElement("div", { className: "vision-assistance-grid" },
                React.createElement(Card, { title: "Live analysis", description: "Observe the model before enabling release assistance." },
                    React.createElement("div", { className: "stack" },
                        React.createElement("div", { className: "button-group" },
                            React.createElement(Button, { active: !meterInUse && !!session.running && !!session.modelReady, "aria-pressed": undefined, disabled: !state?.selectedModelId || !context || locked || working || meterInUse, onClick: () => run('start', { loadModel: true }) },
                                React.createElement(Icon, { name: "play", size: 17 }),
                                "Start analysis"),
                            React.createElement(Button, { variant: "secondary", disabled: !locked, onClick: () => run('stop') }, "Stop"),
                            React.createElement(Button, { active: !!s.controllerConnection?.connected, "aria-pressed": undefined, disabled: working, onClick: () => run('connectOutput') }, s.controllerConnection?.connected ? 'Controller connected' : 'Connect controller output')),
                        React.createElement(Toggle, { label: "Automatic release", description: "Off by default. The model must pass accuracy and hardware timing checks.", checked: !meterInUse && !!s.output?.armed, disabled: meterInUse || gpuPreparation || !session.canArm || working, onChange: armed => run('armedSet', { armed }) }),
                        gpuPreparation && React.createElement(StatusText, { tone: "warning" }, "Experimental GPU image preparation supports analysis only. Choose CPU image preparation for automatic release. CUDA inference can stay on."),
                        React.createElement(StatusText, null, s.output?.message ?? session.message ?? 'Choose the shot profile, source, and model first.'))),
                React.createElement(Card, { title: "Timing on this PC", description: "Local pipeline measurements. Remote Play\u2019s upstream delay is separate." },
                    React.createElement("div", { className: "stack" },
                        React.createElement(MetricGrid, { columns: 2 },
                            React.createElement(MetricTile, { label: "Decision p95", value: num(s.performance?.frameToDecision?.p95Ms), unit: "ms" }),
                            React.createElement(MetricTile, { label: "Decision p99", value: num(s.performance?.frameToDecision?.p99Ms), unit: "ms" }),
                            React.createElement(MetricTile, { label: "Model decisions", value: s.performance?.totalDecisions ?? 0 }),
                            React.createElement(MetricTile, { label: "Missed deadlines", value: s.performance?.missedDeadlines ?? 0 })),
                        React.createElement(StatusText, null,
                            s.performance?.executionProvider ?? 'No analysis running',
                            s.performance?.preprocessingBackend === 'd3d11-cuda-rgb-v2-experimental' ? ' · Experimental GPU preparation' : s.performance?.modelManifestHash ? ' · CPU preparation' : '',
                            session.excludedTimingFrames ? ` · ${session.excludedTimingFrames.toLocaleString()} invalid timing samples excluded` : '')))),
            React.createElement(Disclosure, { title: "Analysis settings & measured calibration" },
                React.createElement("div", { className: "form-grid" },
                    React.createElement(Field, { label: "Inference device" },
                        React.createElement(Select, { disabled: locked, value: settings.executionProvider ?? 'cuda', onValueChange: selectionValue => {
                                change('executionProvider', selectionValue);
                                if (selectionValue === 'cpu')
                                    change('preprocessingBackend', 'cpu');
                            } },
                            React.createElement(SelectOption, { value: "cuda" }, "NVIDIA GPU \u00B7 CUDA"),
                            React.createElement(SelectOption, { value: "cpu" }, "CPU"))),
                    React.createElement(Field, { label: "Image preparation", hint: "This setting applies to the animation model. Live pose detection uses separate image processing." },
                        React.createElement(Select, { disabled: locked || working, value: settings.preprocessingBackend ?? 'cpu', onValueChange: selectionValue => change('preprocessingBackend', selectionValue) },
                            React.createElement(SelectOption, { value: "cpu" }, "CPU \u00B7 compatible default"),
                            React.createElement(SelectOption, { value: "d3D11Cuda", disabled: (settings.executionProvider ?? 'cuda') !== 'cuda' }, "GPU \u00B7 experimental"))),
                    React.createElement(Field, { label: "Shoot button" },
                        React.createElement(Select, { disabled: locked, value: settings.shootButton ?? 'x', onValueChange: selectionValue => change('shootButton', selectionValue) }, ['x', 'a', 'b', 'y', 'leftBumper', 'rightBumper', 'leftStick', 'rightStick'].map(value => (React.createElement(SelectOption, { key: value, value: value }, value.length === 1 ? value.toUpperCase() : value.replace(/([A-Z])/g, ' $1')))))),
                    [
                        ['minimumConfidence', 'Minimum confidence (%)', 0, 100, 0.9, 100],
                        ['maximumUncertaintyMs', 'Maximum uncertainty (ms)', 0, 1000, 5, 1],
                        ['maximumFrameAgeMs', 'Maximum local frame age (ms)', 1, 1000, 80, 1],
                        ['estimatedVideoDelayMs', 'Estimated stream delay (ms)', 0, 1000, 0, 1],
                        ['estimatedInputDelayMs', 'Estimated input delay (ms)', 0, 1000, 0, 1],
                        ['correctionMs', 'Timing correction (ms)', -1000, 1000, 0, 1],
                        ['maximumLatenessMs', 'Maximum lateness (ms)', 0, 100, 5, 1],
                    ].map(([key, label, min, max, fallback, scale]) => (React.createElement(NumberField, { key: key, label: label, value: (settings[key] ?? fallback) * scale, min: min, max: max, disabled: locked, onChange: value => change(key, value / scale) })))),
                React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { variant: "primary", disabled: !dirty || locked || working, onClick: () => run('settingsSave', { settings }, () => setDirty(false)) }, "Save analysis settings"),
                    React.createElement(Button, { disabled: locked || working, onClick: () => run('settingsImport') }, "Import settings"),
                    React.createElement(Button, { disabled: locked || working, onClick: () => run('settingsExport') }, "Export settings")),
                React.createElement("div", { className: "vision-divider" }),
                React.createElement("h3", null, "Use measured calibration"),
                React.createElement("p", { className: "subtle" }, "Calibration uses reviewed, measured millisecond errors."),
                React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { disabled: locked || working || !state?.selectedModelId, onClick: () => run('calibrationExport') }, "Export measurement template"),
                    React.createElement(Button, { disabled: locked || working || !state?.selectedModelId, onClick: () => run('calibrationImport') }, "Review measured calibration"))),
            React.createElement(Disclosure, { title: "Performance runs & diagnostics" },
                React.createElement(DataTable, { caption: "Stage timing diagnostics", headers: ['Stage', 'Samples', 'p50', 'p95', 'p99'], rows: [
                        ['Capture readback + copy', 'captureReadback'],
                        ['Receipt to processing start', 'frameAge'],
                        ['Receipt to decision', 'frameToDecision'],
                        ['All-frame processing', 'processing'],
                        ['RGB preparation + sync', 'preprocessing'],
                        ['Inference + transfers', 'inferenceWithTransfers'],
                        ['Preview/recording readback', 'optionalImageReadback'],
                    ].map(([label, key]) => {
                        const metric = s.performance?.[key] ?? {};
                        return { key, cells: [label, metric.samples ?? 0, `${num(metric.p50Ms)} ms`, `${num(metric.p95Ms)} ms`, `${num(metric.p99Ms)} ms`] };
                    }) }),
                s.performance?.runtimeLocks && (React.createElement(DataTable, { caption: "Controller lock wait diagnostics", headers: ['Controller path', 'Samples', 'Window', 'p95 wait', 'p99 wait'], rows: [
                        ['Input polling', 'inputPoll'],
                        ['Vision reads', 'visionRead'],
                        ['Observation submission', 'visionSubmission'],
                        ['Release deadline', 'releaseDeadline'],
                    ].map(([label, key]) => {
                        const metric = s.performance.runtimeLocks[key] || {};
                        return { key, cells: [label, metric.samples ?? 0, `${num(metric.windowSpanMs)} ms`, `${num(metric.p95Ms)} ms`, `${num(metric.p99Ms)} ms`] };
                    }) })),
                React.createElement(Field, { label: "Performance run name" },
                    React.createElement(Input, { value: runName, maxLength: 80, onChange: e => setRunName(e.target.value) })),
                React.createElement("div", { className: "button-group" },
                    React.createElement(Button, { disabled: working || !session.frames, onClick: () => run('performanceSave', { label: runName }) }, "Save run"),
                    React.createElement(Button, { disabled: working, onClick: () => run('performanceLoad') }, "Load comparison run"),
                    React.createElement(Button, { disabled: working || !session.frames, onClick: () => run('diagnosticsExport') }, "Export diagnostics")),
                state?.baseline && (React.createElement("div", { className: "vision-baseline" },
                    React.createElement("strong", null, state.baseline.label),
                    React.createElement("span", null, s.comparison?.message ?? 'Waiting for comparable model decisions.'),
                    s.comparison?.comparable && (React.createElement("span", null,
                        "p95 change ",
                        num(s.comparison.frameToDecisionP95ChangeMs),
                        " ms \u00B7 p99 change ",
                        num(s.comparison.frameToDecisionP99ChangeMs),
                        " ms")),
                    React.createElement(Button, { variant: "ghost", onClick: () => run('performanceClear') }, "Clear comparison"))),
                React.createElement("p", { className: "subtle" },
                    "Image readback: ",
                    num((s.performance?.windowOptionalImageReadbackBytes ?? 0) / 1048576),
                    " MiB. Freshness metadata: ",
                    s.performance?.windowFreshnessReadbackBytes ?? 0,
                    " bytes."))),
        editor && (React.createElement(ProfileEditorModal, { key: editor.id, profile: editor, isSaved: (state?.profiles ?? []).some((p) => p.id === editor.id), fingerprint: editor.id === profile?.id ? state?.selectedFingerprint : '', settings: state?.settings, assistance: state?.assistance, supportsProfileControls: state?.supportsProfileControls, locked: saving || recording || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized), run: run, busy: working, error: error, close: () => setEditor(null) })),
        frozen?.automatic && (React.createElement(AutomaticCaptureReview, { frozen: frozen, busy: working, error: error, close: () => run('layoutCancel', undefined, () => setFrozen(null)), save: layout => run('layoutSave', { token: frozen.token, layout, player: frozen.player }, () => setFrozen(null)) })),
        frozen && !frozen.automatic && (React.createElement(LayoutEditor, { frozen: frozen, profile: profile, busy: working, error: error, close: () => setFrozen(null), save: (layout, player) => run('layoutSave', { token: frozen.token, layout, player }, () => setFrozen(null)) })),
        React.createElement(Modal, { open: !!state?.calibration, title: "Review measured correction", description: "These are measured errors from reviewed attempts, not a gameplay accuracy certificate.", onClose: () => run('calibrationCancel'), footer: React.createElement(React.Fragment, null,
                React.createElement(Button, { onClick: () => run('calibrationCancel') }, "Keep current timing"),
                React.createElement(Button, { variant: "primary", disabled: locked || working, onClick: () => run('calibrationApply', { token: state.calibration.token }) }, "Apply measured correction")) }, state?.calibration && (React.createElement(MetricGrid, { columns: 2 },
            React.createElement(MetricTile, { label: "Reviewed attempts", value: state.calibration.estimate.reviewedAttempts }),
            React.createElement(MetricTile, { label: "Proposed correction", value: num(state.calibration.estimate.recommendedCorrectionMs), unit: "ms" }),
            React.createElement(MetricTile, { label: "Median error", value: num(state.calibration.estimate.medianSignedErrorMs), unit: "ms" }),
            React.createElement(MetricTile, { label: "Residual p95", value: num(state.calibration.estimate.residualP95Ms), unit: "ms" })))),
        React.createElement(DiscardDialog, { open: nextAction !== null, onKeep: () => setNextAction(null), onDiscard: () => {
                const action = nextAction;
                setNextAction(null);
                setDirty(false);
                setSettings(state?.settings ?? {});
                setDraftEpoch(value => value + 1);
                action?.();
            } }));
}
