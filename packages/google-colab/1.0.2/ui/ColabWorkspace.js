import { React, Badge, Button, Card, Disclosure, EmptyState, Field, Input, KeyValueList, Notice, Select, SelectOption, StatusText, Toggle, useEffect, useState, } from './host.js';
import { pluginStyles } from './pluginStyles.js';
const mlWorkloads = [
    { id: 'PolicyTraining', label: 'Autopilot ML policy training' },
    { id: 'PolicyExperiment', label: 'Autopilot ML policy experiments' },
    { id: 'VisionTraining', label: 'Vision model training' },
    { id: 'VisionExperiment', label: 'Vision experiments' },
];
const accelerators = ['T4', 'L4', 'A100', 'H100', 'G4'];
const phases = ['Setup', 'Transfer', 'Execution', 'Download', 'Validation', 'Cleanup'];
const stateTone = (state) => {
    if (state === 'Running')
        return 'success';
    if (state === 'CleanupUnconfirmed' || state === 'Stopping')
        return 'warning';
    return 'neutral';
};
export function ColabWorkspace({ command, subscribe }) {
    const [view, setView] = useState(null);
    const [busy, setBusy] = useState('');
    const [error, setError] = useState('');
    const [message, setMessage] = useState('');
    // Settings drafts
    const [email, setEmail] = useState('');
    const [venvDir, setVenvDir] = useState('');
    const [marketplaceRoot, setMarketplaceRoot] = useState('');
    const [confirmed, setConfirmed] = useState(false);
    const [allowance, setAllowance] = useState('0');
    const [ceiling, setCeiling] = useState('5');
    const [reserve, setReserve] = useState('10');
    const [maxMinutes, setMaxMinutes] = useState('30');
    const [reuseMinutes, setReuseMinutes] = useState('0');
    const [accelerator, setAccelerator] = useState('T4');
    const [workloads, setWorkloads] = useState([]);
    // Training job drafts
    const [recipeId, setRecipeId] = useState('');
    const [datasetPath, setDatasetPath] = useState('');
    const [epochs, setEpochs] = useState('10');
    const [jobMinutes, setJobMinutes] = useState('30');
    const [jobUnits, setJobUnits] = useState('2');
    const [preview, setPreview] = useState(null);
    const [consent, setConsent] = useState(false);
    const [activeJob, setActiveJob] = useState(null);
    const [phaseCheckNonce, setPhaseCheckNonce] = useState(0);
    const [evalResult, setEvalResult] = useState(null);
    const [livePhase, setLivePhase] = useState('');
    const [authCode, setAuthCode] = useState('');
    function applyState(next) {
        setView(next);
        const s = next.settings;
        setEmail(s.subscriberEmailLabel ?? '');
        setVenvDir(s.venvDirectory ?? '');
        setMarketplaceRoot(s.marketplaceRoot ?? '');
        setConfirmed(Boolean(s.includedAllowanceConfirmed));
        setAllowance(String(s.includedUnitsAllowance ?? 0));
        setCeiling(String(s.sessionUnitCeiling ?? 5));
        setReserve(String(s.reserveUnits ?? 10));
        setMaxMinutes(String(s.maxDurationMinutes ?? 30));
        setReuseMinutes(String(s.reuseIdleMinutes ?? 0));
        setAccelerator(s.accelerator ?? 'T4');
        setWorkloads(s.enabledWorkloads ?? []);
        if (next.recipes.length > 0 && !recipeId) {
            setRecipeId(next.recipes[0].recipeId);
        }
    }
    async function run(action, args, okMessage) {
        setBusy(action);
        setError('');
        setMessage('');
        try {
            const next = await command(action, args);
            if (next?.settings && next?.status)
                applyState(next);
            if (okMessage)
                setMessage(okMessage);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy('');
        }
    }
    // Opening the page only reads saved state; it never starts a GPU runtime.
    useEffect(() => {
        void run('getState');
    }, []);
    useEffect(() => {
        return subscribe(evt => {
            if (evt.type === 'colab.phase') {
                const p = evt.payload;
                if (p?.phase) {
                    setLivePhase(`${p.phase} (${p.percent ?? 0}%) — ${p.message ?? ''}`);
                    if (p.phase === 'Completed' || p.phase === 'Failed' || p.phase === 'Cancelled') {
                        setPhaseCheckNonce(n => n + 1);
                    }
                }
            }
        });
    }, [subscribe]);
    useEffect(() => {
        if (!activeJob || activeJob.state !== 'Running')
            return;
        const { sessionId, jobId } = activeJob;
        let cancelled = false;
        const poll = async () => {
            try {
                const res = await command('observeJob', { sessionId, jobId });
                if (cancelled || !res)
                    return;
                const nextState = String(res.state ?? 'Running');
                setActiveJob(prev => prev && prev.jobId === jobId ? {
                    ...prev,
                    state: nextState,
                    percent: Number(res.percent ?? prev.percent),
                    failure: typeof res.failure === 'string' ? res.failure : undefined,
                    publishedDirectory: res.publishedDirectory ?? prev.publishedDirectory ?? null,
                } : prev);
                if (nextState === 'Completed' || nextState === 'Failed' || nextState === 'Cancelled' || nextState === 'Rejected') {
                    const refreshed = await command('getState');
                    if (!cancelled && refreshed?.settings && refreshed?.status)
                        applyState(refreshed);
                }
            }
            catch {
                // Keep polling while job state is active; transient errors do not stop the job.
            }
        };
        if (phaseCheckNonce > 0)
            void poll();
        const timer = setInterval(() => void poll(), 2000);
        return () => {
            cancelled = true;
            clearInterval(timer);
        };
    }, [activeJob?.sessionId, activeJob?.jobId, activeJob?.state, phaseCheckNonce, command]);
    async function saveConfig() {
        await run('saveConfig', {
            localOnly: view?.settings.localOnly ?? true,
            subscriberEmailLabel: email.trim(),
            venvDirectory: venvDir.trim(),
            marketplaceRoot: marketplaceRoot.trim(),
            includedAllowanceConfirmed: confirmed,
            includedUnitsAllowance: Math.max(0, Number(allowance) || 0),
            sessionUnitCeiling: Math.max(0.1, Number(ceiling) || 5),
            reserveUnits: Math.max(0, Number(reserve) || 0),
            maxDurationMinutes: Math.max(1, Number(maxMinutes) || 30),
            reuseIdleMinutes: Math.max(0, Math.min(10, Number(reuseMinutes) || 0)),
            accelerator,
            enabledWorkloads: workloads,
        }, 'Colab settings saved. No GPU session was started.');
    }
    async function previewUpload() {
        if (busy || !recipeId || !datasetPath.trim())
            return;
        setBusy('previewUpload');
        setError('');
        setPreview(null);
        setConsent(false);
        try {
            const res = await command('previewUpload', {
                recipeId,
                datasetPath: datasetPath.trim(),
                epochs: Number(epochs) || 10,
                maxDurationMinutes: Number(jobMinutes) || 30,
                maxComputeUnits: Number(jobUnits) || 2,
            });
            setPreview(res);
            setMessage('Local audit passed. Review upload details before submitting.');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy('');
        }
    }
    async function submitJob() {
        if (busy || !preview || !consent || activeJob?.state === 'Running')
            return;
        setBusy('submitJob');
        setError('');
        setEvalResult(null);
        try {
            const res = await command('submitJob', {
                recipeId,
                datasetPath: datasetPath.trim(),
                epochs: Number(epochs) || 10,
                maxDurationMinutes: Number(jobMinutes) || 30,
                maxComputeUnits: Number(jobUnits) || 2,
                uploadConsent: true,
            });
            setActiveJob({
                sessionId: res.sessionId,
                jobId: res.jobId,
                state: res.state,
                percent: res.percent ?? 0,
                recipeId,
                publishedDirectory: null,
            });
            setPhaseCheckNonce(0);
            setMessage(`Job ${res.jobId}: ${res.state}.`);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy('');
        }
    }
    async function evaluateCandidate() {
        if (busy || !activeJob?.publishedDirectory)
            return;
        setBusy('evaluateCandidate');
        setError('');
        setEvalResult(null);
        try {
            const res = await command('evaluateCandidate', {
                candidateDirectory: activeJob.publishedDirectory,
                datasetPath: datasetPath.trim(),
                split: 'test',
            });
            setEvalResult(res);
            setMessage(res.passed
                ? 'Local candidate evaluation passed safety checks. Explicit promotion is still required.'
                : 'Local candidate evaluation reported errors or safety violations.');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy('');
        }
    }
    async function cancelJob() {
        if (!activeJob || busy)
            return;
        setBusy('cancelJob');
        setError('');
        try {
            const res = await command('cancelJob', { sessionId: activeJob.sessionId, jobId: activeJob.jobId });
            setActiveJob(prev => prev ? { ...prev, state: res.state } : null);
            setMessage(`Job cancelled (${res.state}). Confirm cleanup state before starting another session.`);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy('');
        }
    }
    async function completeSignIn() {
        if (busy || !authCode.trim())
            return;
        const submitted = authCode.trim();
        setAuthCode('');
        await run('completeSignIn', { code: submitted }, 'Signed in with Google and refreshed balance without starting a GPU.');
    }
    const st = view?.status;
    const usage = st?.accountUsage;
    const localOnly = view?.settings.localOnly ?? true;
    const isRunning = st?.state === 'Running' || st?.state === 'Starting';
    const cleanupPending = st?.state === 'CleanupUnconfirmed' || st?.cleanup === 'Unconfirmed';
    const staleWarning = st?.failure === 'UsageUnknown';
    const signedIn = Boolean(view?.signIn?.signedIn || view?.settings.subscriberEmailLabel);
    const signInPending = Boolean(view?.signIn?.pending);
    const canConnect = signedIn && !localOnly;
    const jobRunning = activeJob?.state === 'Running';
    return React.createElement("div", { className: "gc-root" },
        React.createElement("style", null, pluginStyles),
        React.createElement(Card, { title: "Google Colab ML Training", description: "Optional native-Windows GPU offloading for reviewed Autopilot ML and vision training jobs. No WSL or Linux required.", actions: React.createElement("div", { className: "gc-row" },
                React.createElement(Badge, { tone: localOnly ? 'neutral' : stateTone(st?.state) }, localOnly ? 'Local only' : st?.state ?? 'Disconnected'),
                React.createElement(Badge, { tone: "neutral" }, view?.cli?.installed ? `CLI ${view.cliPin} ready` : `Native Windows · CLI ${view?.cliPin ?? '0.8.1'}`)) },
            React.createElement("div", { className: "gc-stack" },
                React.createElement(Notice, null, "Uses existing Colab units only. No automatic purchases. Hourly usage rate is account-wide, so other active notebooks affect estimates."),
                error && React.createElement(Notice, { tone: "danger" }, error),
                st?.lastError && React.createElement(Notice, { tone: "warning" }, `Last status: ${st.lastError}`),
                staleWarning && React.createElement(Notice, { tone: "warning" }, "Balance or usage rate is unavailable or stale. Remote allocation stays blocked."),
                cleanupPending && React.createElement(Notice, { tone: "danger" }, st?.cleanupInstructions || 'Previous session cleanup is unconfirmed. Reconcile before starting another runtime.'),
                message && React.createElement(StatusText, { live: true }, message),
                React.createElement(KeyValueList, { items: [
                        { label: 'Signed-in account label', value: view?.settings.subscriberEmailLabel || 'Not configured' },
                        { label: 'Observed balance', value: usage ? `${usage.balance} compute units` : 'Unavailable' },
                        { label: 'Account-wide rate', value: usage ? `${usage.unitsPerHour} CU/hr` : 'Unavailable' },
                        ...(typeof st?.estimatedAccountHours === 'number'
                            ? [{ label: 'Estimated account hours', value: `${st.estimatedAccountHours.toFixed(1)} hr (estimate)` }]
                            : []),
                        { label: 'Last balance refresh', value: st?.lastRefreshedAt || 'Not refreshed yet' },
                        { label: 'Selected accelerator', value: view?.settings.accelerator || 'T4' },
                        { label: 'Cleanup state', value: st?.cleanup || 'None' },
                        { label: 'Active job', value: activeJob?.jobId ?? st?.activeJobId ?? 'None', mono: Boolean(activeJob?.jobId || st?.activeJobId) },
                    ] }),
                React.createElement("div", { className: "gc-row" },
                    !signedIn ? (React.createElement(Button, { variant: "primary", disabled: !!busy, busy: busy === 'beginSignIn', onClick: () => void run('beginSignIn') }, "Sign in with Google")) : (React.createElement(React.Fragment, null,
                        React.createElement(Button, { variant: localOnly ? 'primary' : 'secondary', disabled: !!busy, onClick: () => void run('localOnly', { enabled: !localOnly }, !localOnly ? 'Switched to local-only mode.' : 'Remote opt-in unlocked.') }, localOnly ? 'Keep local only (on)' : 'Switch to local only'),
                        React.createElement(Button, { disabled: !!busy || !canConnect, busy: busy === 'refresh', onClick: () => void run('refresh', undefined, 'Balance refreshed.') }, "Refresh balance"),
                        React.createElement(Button, { variant: "primary", disabled: !!busy || !canConnect || isRunning || cleanupPending || !confirmed, busy: busy === 'start', onClick: () => void run('start') }, "Start session"),
                        React.createElement(Button, { variant: "danger", disabled: !!busy || !isRunning, busy: busy === 'stop', onClick: () => void run('stop', undefined, 'Stop requested.') }, "Stop session"),
                        React.createElement(Button, { disabled: !!busy, busy: busy === 'signOut', onClick: () => void run('signOut', undefined, 'Signed out and cleared credentials from Windows Credential Manager.') }, "Sign out"))),
                    cleanupPending && React.createElement(Button, { disabled: !!busy, busy: busy === 'reconcile', onClick: () => void run('reconcile', { manualCleanupConfirmed: false }) }, "Reconcile cleanup")),
                signInPending && React.createElement(Card, { title: "Finish Google sign-in", description: view?.signIn?.message || 'Paste the one-time authorization code shown by Google.' },
                    React.createElement("div", { className: "gc-stack" },
                        React.createElement(Field, { label: "Google authorization code", hint: "Piped straight to Google's CLI and never saved or logged by this add-on." },
                            React.createElement(Input, { type: "password", value: authCode, onChange: event => setAuthCode(event.target.value), placeholder: "Paste Google authorization code", autoComplete: "off" })),
                        React.createElement("div", { className: "gc-row" },
                            React.createElement(Button, { variant: "primary", disabled: !!busy || !authCode.trim(), busy: busy === 'completeSignIn', onClick: () => void completeSignIn() }, "Complete sign-in"),
                            React.createElement(Button, { disabled: !!busy, onClick: () => void run('openSignInBrowser') }, "Open browser again"),
                            React.createElement(Button, { disabled: !!busy, onClick: () => { setAuthCode(''); void run('cancelSignIn'); } }, "Cancel")))),
                view?.cli?.error && React.createElement(Notice, { tone: "warning" }, view.cli.error),
                React.createElement(Disclosure, { title: "Session limits and ML workload opt-in" },
                    React.createElement("div", { className: "gc-stack" },
                        React.createElement("p", { className: "gc-muted" }, "Voice cloning, reference speech, voice training, live microphone conversion, voice commands, live gameplay inference, and Xbox audio always stay local."),
                        React.createElement("div", { className: "gc-grid-2" },
                            React.createElement(Field, { label: "Account email label", hint: "Used for local identity matching only." },
                                React.createElement(Input, { value: email, onChange: event => setEmail(event.target.value), placeholder: "subscriber@example.com", autoComplete: "off" })),
                            React.createElement(Field, { label: "Accelerator" },
                                React.createElement(Select, { value: accelerator, onValueChange: setAccelerator }, accelerators.map(item => React.createElement(SelectOption, { key: item, value: item }, item))))),
                        React.createElement("div", { className: "gc-grid-2" },
                            React.createElement(Field, { label: "Private Python venv directory" },
                                React.createElement(Input, { value: venvDir, onChange: event => setVenvDir(event.target.value) })),
                            React.createElement(Field, { label: "Marketplace root (for local audits & recipes)" },
                                React.createElement(Input, { value: marketplaceRoot, onChange: event => setMarketplaceRoot(event.target.value) }))),
                        React.createElement("div", { className: "gc-grid-3" },
                            React.createElement(Field, { label: "Confirmed included units" },
                                React.createElement(Input, { type: "number", min: 0, step: "1", value: allowance, onChange: event => setAllowance(event.target.value) })),
                            React.createElement(Field, { label: "Session unit ceiling" },
                                React.createElement(Input, { type: "number", min: 0.1, step: "0.5", value: ceiling, onChange: event => setCeiling(event.target.value) })),
                            React.createElement(Field, { label: "Reserve units" },
                                React.createElement(Input, { type: "number", min: 0, step: "1", value: reserve, onChange: event => setReserve(event.target.value) }))),
                        React.createElement("div", { className: "gc-grid-2" },
                            React.createElement(Field, { label: "Max session duration (minutes)" },
                                React.createElement(Input, { type: "number", min: 1, max: 1440, value: maxMinutes, onChange: event => setMaxMinutes(event.target.value) })),
                            React.createElement(Field, { label: "Idle reuse window (minutes, 0 stops after job)" },
                                React.createElement(Input, { type: "number", min: 0, max: 10, value: reuseMinutes, onChange: event => setReuseMinutes(event.target.value) }))),
                        React.createElement(Toggle, { checked: confirmed, onChange: checked => setConfirmed(checked), label: "I confirm this allowance comes from my existing subscription included units" }),
                        React.createElement("div", { className: "gc-stack" },
                            React.createElement("p", { className: "gc-muted" }, "Eligible ML training workloads"),
                            mlWorkloads.map(item => (React.createElement(Toggle, { key: item.id, checked: workloads.includes(item.id), onChange: checked => setWorkloads(prev => checked ? Array.from(new Set([...prev, item.id])) : prev.filter(x => x !== item.id)), label: item.label })))),
                        React.createElement("div", { className: "gc-row" },
                            React.createElement(Button, { variant: "primary", busy: busy === 'saveConfig', disabled: !!busy, onClick: () => void saveConfig() }, "Save Colab settings"),
                            React.createElement(Button, { disabled: !!busy, busy: busy === 'checkCli', onClick: () => void run('checkCli') }, "Check CLI")))))),
        React.createElement(Card, { title: "ML training job", description: "Audit reviewed Autopilot ML or vision datasets locally before uploading to your private Colab session. Candidates never replace active models automatically.", actions: jobRunning ? React.createElement(Button, { variant: "danger", onClick: () => void cancelJob() }, "Cancel job") : undefined },
            React.createElement("div", { className: "gc-stack" }, !view || view.recipes.length === 0 ? (React.createElement(EmptyState, { icon: "zap", title: "No ML recipes discovered", description: "Set your Marketplace root in Session limits above so Autopilot ML and Auto-Green Vision recipes can be audited locally." })) : React.createElement(React.Fragment, null,
                React.createElement(KeyValueList, { items: [
                        { label: 'Workflow phases', value: phases.join(' → ') },
                        ...(livePhase ? [{ label: 'Live phase', value: livePhase }] : []),
                        ...(view.candidateDirectory ? [{ label: 'Candidate output folder', value: view.candidateDirectory, mono: true }] : []),
                    ] }),
                React.createElement(Field, { label: "Typed ML recipe" },
                    React.createElement(Select, { value: recipeId, onValueChange: value => { setRecipeId(value); setPreview(null); setConsent(false); } }, view.recipes.map(r => (React.createElement(SelectOption, { key: r.recipeId, value: r.recipeId }, `${r.title} (${r.available ? r.recipeId : 'missing scripts'})`))))),
                React.createElement(Field, { label: "Reviewed dataset path", hint: "Path to dataset-manifest.json or reviewed dataset folder." },
                    React.createElement(Input, { value: datasetPath, onChange: event => { setDatasetPath(event.target.value); setPreview(null); setConsent(false); }, placeholder: "plugins/nba2k27-autopilot/..." })),
                React.createElement("div", { className: "gc-grid-3" },
                    React.createElement(Field, { label: "Epochs" },
                        React.createElement(Input, { type: "number", min: 1, max: 200, value: epochs, onChange: event => setEpochs(event.target.value) })),
                    React.createElement(Field, { label: "Max minutes" },
                        React.createElement(Input, { type: "number", min: 1, max: 120, value: jobMinutes, onChange: event => setJobMinutes(event.target.value) })),
                    React.createElement(Field, { label: "Max units" },
                        React.createElement(Input, { type: "number", min: 0.5, max: 50, step: "0.5", value: jobUnits, onChange: event => setJobUnits(event.target.value) }))),
                React.createElement("div", { className: "gc-row" },
                    React.createElement(Button, { disabled: !!busy || jobRunning || !recipeId || !datasetPath.trim(), busy: busy === 'previewUpload', onClick: () => void previewUpload() }, "Audit and preview upload")),
                preview && React.createElement(Card, { title: "Upload preview", description: preview.auditSummary },
                    React.createElement("div", { className: "gc-stack" },
                        React.createElement(KeyValueList, { items: [
                                { label: 'Recipe', value: preview.recipeId, mono: true },
                                { label: 'Destination account', value: preview.destinationAccount },
                                { label: 'Files', value: String(preview.fileCount) },
                                { label: 'Total bytes', value: String(preview.totalBytes) },
                                { label: 'Categories', value: preview.categories.join(', ') },
                                { label: 'Manifest SHA-256', value: preview.manifestSha256.slice(0, 16) + '…', mono: true },
                            ] }),
                        React.createElement(Toggle, { checked: consent, onChange: checked => setConsent(checked), label: "I approve uploading only this audited dataset to my private Colab session" }),
                        React.createElement(Button, { variant: "primary", disabled: !!busy || jobRunning || !consent || st?.state !== 'Running', busy: busy === 'submitJob', onClick: () => void submitJob() }, "Submit Colab training job"))),
                activeJob?.publishedDirectory && (activeJob.recipeId ?? recipeId).startsWith('policy-') && (React.createElement(Card, { title: "Candidate result", description: "Downloaded candidate is isolated and never replaces active models automatically." },
                    React.createElement("div", { className: "gc-stack" },
                        React.createElement(KeyValueList, { items: [
                                { label: 'Published candidate directory', value: activeJob.publishedDirectory, mono: true },
                                { label: 'Job state', value: `${activeJob.state} (${activeJob.percent}%)` },
                            ] }),
                        React.createElement("div", { className: "gc-row" },
                            React.createElement(Button, { variant: "primary", disabled: !!busy || !datasetPath.trim(), busy: busy === 'evaluateCandidate', onClick: () => void evaluateCandidate() }, "Evaluate candidate locally")),
                        evalResult && (React.createElement(React.Fragment, null,
                            evalResult.error && React.createElement(Notice, { tone: "danger" }, evalResult.error),
                            React.createElement(KeyValueList, { items: [
                                    { label: 'Evaluation status', value: evalResult.passed ? 'Passed' : 'Failed' },
                                    { label: 'Backend', value: evalResult.backend || 'Unavailable' },
                                    { label: 'Split', value: evalResult.split },
                                    {
                                        label: 'Top-1 accuracy',
                                        value: typeof evalResult.top1Accuracy === 'number'
                                            ? `${(evalResult.top1Accuracy * 100).toFixed(1)}%`
                                            : 'N/A',
                                    },
                                    {
                                        label: 'Baseline accuracy',
                                        value: typeof evalResult.baselineTop1Accuracy === 'number'
                                            ? `${(evalResult.baselineTop1Accuracy * 100).toFixed(1)}%`
                                            : 'N/A',
                                    },
                                    { label: 'Out-of-zone requests', value: String(evalResult.outOfZoneRequests ?? 'N/A') },
                                    { label: 'Illegal masked requests', value: String(evalResult.illegalMaskedRequests ?? 'N/A') },
                                    { label: 'Promotion approved', value: 'No — explicit promotion required' },
                                ] }))))))))));
}
