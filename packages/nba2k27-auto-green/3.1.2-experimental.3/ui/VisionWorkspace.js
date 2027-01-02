import { React, useEffect, useRef, useState, Badge, Button, Card, DiscardDialog, Disclosure, EmptyState, Field, Icon, Input, MetricGrid, MetricTile, Notice, ProfilePicker, Select, SelectOption, StatusText, Tabs, hasUnsavedChanges, } from './host.js';
import { MeterAssistance, meterArguments } from './MeterAssistance.js';
import { findGameMode, initialConfig } from './ShotProfile.js';
import { AnchorOverlay, NumberField, areas, fresh, num } from './VisionShared.js';
import { ProfileEditorModal } from './ProfileEditorModal.js';
import { AutomaticCaptureReview, LayoutEditor } from './CaptureReviewModals.js';
import { ClipReviewPanel } from './ClipReviewPanel.js';
import { nbaPluginStyles } from './pluginStyles.js';
import { ProfileManager, useVersions } from './Profiles.js';
import { Calibration } from './Performance.js';
import { ShotReview } from './Review.js';
import { GameModes } from './GameModes.js';
const tools = [
    { id: 'settings', label: 'Game Settings' },
    { id: 'profile', label: 'Shot Profile' },
    { id: 'meter', label: 'Shot Stick' },
    { id: 'modes', label: 'Game Modes' },
    { id: 'dashboard', label: 'Dashboard' },
    { id: 'calibration', label: 'Calibration' },
    { id: 'feedback', label: 'Analytics' },
    { id: 'review', label: 'Shot Review' },
    { id: 'diagnostics', label: 'Diagnostics' },
];
export function Nba2K27VisionWorkspace(props) {
    const versions = useVersions(props.mode === 'training' ? undefined : props.state);
    const [method, setMethod] = useState('settings');
    const [revision, setRevision] = useState(0);
    const [editor, setEditor] = useState(null);
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const [copying, setCopying] = useState(false);
    const [pendingAction, setPendingAction] = useState(null);
    const s = props.status ?? props.state?.status ?? {};
    const session = s.session ?? {};
    const profile = props.state?.selectedProfile;
    const activeGameMode = findGameMode(initialConfig(props.state?.settings, props.state?.assistance).gameMode) ?? findGameMode('street-kings');
    const diagnostic = s.diagnosticRecording;
    const recordingDiagnostics = !!diagnostic?.isRecording;
    const savingDiagnostics = !!diagnostic && !diagnostic.isRecording && !diagnostic.isFinalized;
    const modalLocked = !!s.stopping || (!!diagnostic && !diagnostic.isFinalized) || !!s.training?.isRecording;
    const profileSwitchBlocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording || busy;
    // A tab only shows a tool. It never stops, starts or configures one.
    // Leaving the meter page cancels a start that is still under way, so that one case waits.
    const [starting, setStarting] = useState(false);
    const [waitingTab, setWaitingTab] = useState(null);
    useEffect(() => {
        if (starting || waitingTab === null)
            return;
        openTab(waitingTab);
        setWaitingTab(null);
    }, [starting, waitingTab]);
    const openTab = (next, selected = props.state?.selectedProfile) => {
        if (starting) {
            setWaitingTab(next);
            return;
        }
        setEditor(next === 'profile' ? (selected ? { ...selected } : fresh()) : null);
        setCopying(false);
        setError('');
        setMethod(next);
    };
    const guardDraft = (action) => {
        if (hasUnsavedChanges())
            setPendingAction(() => action);
        else
            action();
    };
    const savedId = props.state?.selectedProfile?.id;
    useEffect(() => {
        if (method === 'profile' && savedId)
            setEditor(props.state?.selectedProfile);
    }, [savedId]);
    const switchProfile = async (id) => {
        if (!id || id === profile?.id)
            return;
        setBusy(true);
        setError('');
        try {
            await props.command('profileSelect', { id, restart: !!session.running });
        }
        catch (e) {
            setError(e instanceof Error ? e.message : String(e));
        }
        finally {
            setBusy(false);
        }
    };
    const duplicateProfile = async () => {
        if (!profile)
            return;
        setBusy(true);
        setError('');
        try {
            await props.command('profileDuplicate', { id: profile.id, name: profile.name, restart: !!session.running });
            setCopying(false);
        }
        catch (e) {
            setError(e instanceof Error ? e.message : String(e));
        }
        finally {
            setBusy(false);
        }
    };
    // Training owns clip recording and review regardless of the selected Live
    // assistance method. Opening training must never configure or enable output.
    if (props.mode === 'training')
        return React.createElement(TrainingWorkspace, { ...props, includeStyles: true });
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, nbaPluginStyles),
        React.createElement(Tabs, { value: method, onChange: next => {
                if (busy)
                    return;
                if (next === method) {
                    setWaitingTab(null);
                    return;
                }
                guardDraft(() => openTab(next));
            }, ariaLabel: "NBA 2K27 tools", items: tools }),
        waitingTab && React.createElement(StatusText, { live: true },
            "Opening ",
            tools.find(tool => tool.id === waitingTab)?.label,
            " when Auto-assistance has started."),
        method === 'calibration' && React.createElement(Calibration, { ...props }),
        method === 'review' && React.createElement(ShotReview, { ...props }),
        method === 'profile' && (React.createElement(React.Fragment, null,
            React.createElement(Card, { title: "Profile presets", description: "Switch, create, or duplicate presets for different builds, modes, or jump shots." },
                React.createElement("div", { className: "meter-profile-row" },
                    React.createElement(ProfilePicker, { label: "Shot profile", value: profile?.id ?? '', disabled: profileSwitchBlocked, options: [{ id: '', name: 'Choose a shot profile', disabled: true }, ...(props.state?.profiles ?? [])], onSelect: id => guardDraft(() => { void switchProfile(id); }), onCreate: () => guardDraft(() => { setCopying(false); setError(''); setEditor(fresh()); }) }),
                    React.createElement(Button, { disabled: !profile || profileSwitchBlocked, onClick: () => setCopying(true) },
                        React.createElement(Icon, { name: "copy", size: 16 }),
                        "Duplicate")),
                copying && profile && (React.createElement("div", { className: "meter-profile-row meter-copy-row" },
                    React.createElement("p", { className: "subtle" },
                        "Duplicate ",
                        React.createElement("strong", null, profile.name),
                        "?"),
                    React.createElement(Button, { variant: "primary", disabled: profileSwitchBlocked, busy: busy, onClick: () => { void duplicateProfile(); } }, "Save copy"),
                    React.createElement(Button, { disabled: busy, onClick: () => setCopying(false) }, "Cancel"))),
                profile && (React.createElement("p", { className: "subtle meter-profile-summary" },
                    activeGameMode.label,
                    " (",
                    activeGameMode.isOnline ? 'Online' : 'Offline',
                    ") \u00B7 ",
                    profile.cameraView,
                    " camera \u00B7 ",
                    profile.usesShotMeter ? 'Meter on' : 'Meter off'))),
            React.createElement(ProfileManager, { ...props, ...versions, busy: busy, setBusy: setBusy }))),
        method === 'modes' && React.createElement(GameModes, { ...props }),
        method !== 'modes' && method !== 'profile' && method !== 'calibration' && method !== 'review' && (React.createElement(MeterAssistance, { key: revision, ...props, page: method, onStarting: setStarting })),
        React.createElement(DiscardDialog, { open: pendingAction !== null, onKeep: () => setPendingAction(null), onDiscard: () => {
                const next = pendingAction;
                setPendingAction(null);
                setRevision(value => value + 1);
                next?.();
            } }),
        editor && (React.createElement(ProfileEditorModal, { key: editor.id + ":" + (props.state?.selectedFingerprint ?? ""), profile: props.state?.selectedProfile?.id === editor.id ? props.state.selectedProfile : editor, isSaved: (props.state?.profiles ?? []).some((p) => p.id === editor.id), fingerprint: editor.id === props.state?.selectedProfile?.id ? props.state?.selectedFingerprint : '', settings: props.state?.settings, status: s, command: props.command, assistance: props.state?.assistance, supportsProfileControls: props.state?.supportsProfileControls, page: true, saveControlsOnCreate: true, locked: modalLocked, busy: busy, error: error, close: () => { setEditor(props.state?.selectedProfile ? { ...props.state.selectedProfile } : fresh()); setError(''); }, run: async (action, args, done) => {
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
function TrainingWorkspace({ state = {}, status, command, mode, captureWindow, includeStyles = false }) {
    const [tab, setTab] = useState('capture');
    const [busy, setBusy] = useState('');
    const [error, setError] = useState('');
    const [editor, setEditor] = useState(null);
    const [frozen, setFrozen] = useState(null);
    const [review, setReview] = useState(state?.review);
    const [epochs, setEpochs] = useState(20);
    const [trainingDevice, setTrainingDevice] = useState('cpu');
    const [nextAction, setNextAction] = useState(null);
    const [draftEpoch, setDraftEpoch] = useState(0);
    const savedGamertag = String(state?.assistance?.gameSettings?.gamertag ?? state?.settings?.pluginAssistance?.gamertag ?? state?.selectedProfile?.gamertag ?? '');
    const showsLastName = !!findGameMode(initialConfig(state?.settings, state?.assistance).gameMode)?.showsLastName;
    const [gamertagDraft, setGamertagDraft] = useState(savedGamertag);
    useEffect(() => { setGamertagDraft(savedGamertag); }, [savedGamertag]);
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
    const ready = (s.captureLayoutConfirmed ?? !!state?.settings?.trainingCapture?.configured)
        && (mode !== 'training' || ['automatic', 'anchored'].includes(state?.settings?.trainingCapture?.evidenceMode));
    const recordHint = !profile ? 'Choose a saved shot profile first.'
        : !selectedSourceId ? (s.xbox?.direct ? 'Connect your Xbox first.' : 'Choose a capture source first.')
            : !ready ? 'Detect the NBA capture areas before recording.'
                : saving ? 'The previous clip is finishing.'
                    : working ? 'Another vision action is finishing.'
                        : 'Save up to 10 seconds of gameplay and controller input.';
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
    return React.createElement("div", { className: "page-stack vision-page" },
        includeStyles && React.createElement("style", null, nbaPluginStyles),
        mode === 'training' && (React.createElement(Tabs, { value: tab, onChange: next => { if (next !== tab)
                transition(() => setTab(next)); }, ariaLabel: "Training workspace", items: [
                { id: 'capture', label: 'Record Clips' },
                { id: 'clips', label: 'Clips & Review' },
                { id: 'train', label: 'Train Model' },
            ] })),
        error && React.createElement(Notice, { tone: "danger" }, error),
        (tab === 'capture') && (React.createElement(Card, { title: "Your player and game", description: "One setup keeps your jump shot and camera together." },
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
        editor && (React.createElement(ProfileEditorModal, { key: editor.id, profile: editor, isSaved: (state?.profiles ?? []).some((p) => p.id === editor.id), fingerprint: editor.id === profile?.id ? state?.selectedFingerprint : '', settings: state?.settings, assistance: state?.assistance, supportsProfileControls: state?.supportsProfileControls, locked: saving || recording || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized), run: run, busy: working, error: error, close: () => setEditor(null) })),
        frozen?.automatic && (React.createElement(AutomaticCaptureReview, { frozen: frozen, busy: working, error: error, close: () => run('layoutCancel', undefined, () => setFrozen(null)), save: layout => run('layoutSave', { token: frozen.token, layout, player: frozen.player }, () => setFrozen(null)) })),
        frozen && !frozen.automatic && (React.createElement(LayoutEditor, { frozen: frozen, profile: profile, busy: working, error: error, close: () => setFrozen(null), save: (layout, player) => run('layoutSave', { token: frozen.token, layout, player }, () => setFrozen(null)) })),
        React.createElement(DiscardDialog, { open: nextAction !== null, onKeep: () => setNextAction(null), onDiscard: () => {
                const action = nextAction;
                setNextAction(null);
                setDraftEpoch(value => value + 1);
                action?.();
            } }));
}
