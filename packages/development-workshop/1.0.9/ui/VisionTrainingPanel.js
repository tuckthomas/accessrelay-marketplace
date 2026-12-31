import { React, Badge, Button, Card, EmptyState, Field, Input, KeyValueList, Notice, Select, SelectOption, StatusText, Toggle, useEffect, useRef, useState, } from './host.js';
const phases = ['Setup', 'Transfer', 'Execution', 'Download', 'Validation', 'Cleanup'];
export function VisionTrainingPanel({ command, subscribe, colabInstalled = false, llmCommand, }) {
    const [target, setTarget] = useState('local');
    // Local workflow state
    const [workflows, setWorkflows] = useState([]);
    const [selected, setSelected] = useState('');
    const [extraArgs, setExtraArgs] = useState('');
    const [running, setRunning] = useState(false);
    const [output, setOutput] = useState('');
    const [status, setStatus] = useState('');
    const [error, setError] = useState('');
    // Colab workflow state
    const [recipes, setRecipes] = useState([]);
    const [colabSessionState, setColabSessionState] = useState('Disconnected');
    const [recipeId, setRecipeId] = useState('');
    const [datasetPath, setDatasetPath] = useState('');
    const [epochs, setEpochs] = useState('10');
    const [jobMinutes, setJobMinutes] = useState('30');
    const [jobUnits, setJobUnits] = useState('2');
    const [preview, setPreview] = useState(null);
    const [consent, setConsent] = useState(false);
    const [cacheInDrive, setCacheInDrive] = useState(false);
    const [activeJob, setActiveJob] = useState(null);
    const [evalResult, setEvalResult] = useState(null);
    const [colabBusy, setColabBusy] = useState('');
    const [colabMsg, setColabMsg] = useState('');
    const [livePhase, setLivePhase] = useState('');
    const [monitorError, setMonitorError] = useState('');
    const monitorRequest = useRef(0);
    const targetSelected = useRef(false);
    function invalidatePreview() {
        setPreview(null);
        setConsent(false);
        setColabMsg('');
    }
    async function discover() {
        setError('');
        try {
            const res = await command('visionDiscover');
            const list = res?.workflows ?? [];
            setWorkflows(list);
            if (list.length > 0 && !selected)
                setSelected(list[0].path);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
    }
    async function loadColab() {
        if (!colabInstalled || !llmCommand)
            return;
        const request = ++monitorRequest.current;
        try {
            const res = await llmCommand('providerAction', { id: 'google-colab', action: 'getState' });
            if (request !== monitorRequest.current)
                return;
            const st = res?.status;
            if (!st)
                throw new Error('Colab status unavailable.');
            setMonitorError('');
            const list = res?.recipes ?? [];
            setRecipes(list);
            setColabSessionState(st.state);
            const jobId = st.activeJobId ?? st.jobId;
            const sessionId = st.jobSessionId ?? st.sessionId;
            if (jobId && sessionId && st.jobState) {
                if (!targetSelected.current)
                    setTarget('colab');
                setActiveJob({
                    sessionId, jobId, state: st.jobState, recipeId: st.jobRecipeId, percent: st.percent ?? 0,
                    failure: st.jobFailure, publishedDirectory: st.publishedDirectory, checkpointEpoch: st.checkpointEpoch,
                });
                setLivePhase(st.jobState === 'Running' ? st.phaseMessage || st.phase || '' : '');
            }
            else {
                setActiveJob(null);
                setLivePhase('');
            }
            setRecipeId(prev => prev || list.find(item => item.recipeId === st.jobRecipeId)?.recipeId || list[0]?.recipeId || '');
        }
        catch (reason) {
            if (request === monitorRequest.current) {
                setMonitorError('Colab status is out of date. ' + (reason instanceof Error ? reason.message : String(reason)));
            }
        }
    }
    useEffect(() => { void discover(); }, []);
    useEffect(() => {
        if (!colabInstalled || !llmCommand || colabBusy)
            return;
        let stopped = false;
        let timer;
        async function poll() {
            await loadColab();
            if (!stopped && target === 'colab')
                timer = setTimeout(poll, 2000);
        }
        void poll();
        return () => { stopped = true; monitorRequest.current++; clearTimeout(timer); };
    }, [target, colabInstalled, llmCommand, colabBusy]);
    useEffect(() => {
        return subscribe(evt => {
            if (evt.type === 'job.output') {
                const data = evt.payload;
                if (data?.jobId?.startsWith('vision-') && data.line) {
                    setOutput(prev => (prev ? prev + '\n' : '') + data.line);
                }
            }
            if (evt.type === 'job.done') {
                const data = evt.payload;
                if (data?.jobId?.startsWith('vision-')) {
                    setRunning(false);
                    setStatus(data.cancelled ? 'Workflow cancelled.' : `Finished with exit code ${data.exitCode ?? 0}.`);
                }
            }
        });
    }, [subscribe]);
    async function launch() {
        if (!selected || running)
            return;
        setError('');
        setOutput('');
        setStatus('Running vision workflow…');
        setRunning(true);
        try {
            const res = await command('visionRun', { scriptPath: selected, args: extraArgs });
            if (res?.result) {
                setOutput(prev => prev || [res.result.stdout, res.result.stderr].filter(Boolean).join('\n'));
                setStatus(res.result.cancelled ? 'Cancelled.' : `Exited with code ${res.result.exitCode}.`);
            }
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setRunning(false);
        }
    }
    async function previewColabUpload() {
        if (!llmCommand || colabBusy || !recipeId || !datasetPath.trim())
            return;
        setColabBusy('previewUpload');
        setError('');
        setPreview(null);
        setConsent(false);
        try {
            const res = await llmCommand('providerAction', {
                id: 'google-colab',
                action: 'previewUpload',
                payload: {
                    cacheInDrive,
                    recipeId,
                    datasetPath: datasetPath.trim(),
                    epochs: Number(epochs) || 10,
                    maxDurationMinutes: Number(jobMinutes) || 30,
                    maxComputeUnits: Number(jobUnits) || 2,
                },
            });
            setPreview(res);
            setColabMsg('Local audit passed. Review upload details before submitting.');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setColabBusy('');
        }
    }
    async function submitColabJob() {
        if (!llmCommand || colabBusy || !preview?.auditPassed || !consent || monitorError || activeJob?.state === 'Running')
            return;
        setColabBusy('submitJob');
        setError('');
        setEvalResult(null);
        try {
            const res = await llmCommand('providerAction', {
                id: 'google-colab',
                action: 'submitJob',
                payload: {
                    cacheInDrive,
                    recipeId,
                    datasetPath: datasetPath.trim(),
                    epochs: Number(epochs) || 10,
                    maxDurationMinutes: Number(jobMinutes) || 30,
                    maxComputeUnits: Number(jobUnits) || 2,
                    uploadConsent: true,
                    manifestSha256: preview.manifestSha256,
                },
            });
            setActiveJob({
                sessionId: res.sessionId,
                jobId: res.jobId,
                state: res.state,
                percent: res.percent ?? 0,
                recipeId,
            });
            invalidatePreview();
            setCacheInDrive(false);
            if (res.state === 'Rejected')
                setError('Training was rejected. ' + (res.failure ?? 'Review the session limits.'));
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setColabBusy('');
        }
    }
    async function cancelColabJob() {
        if (!llmCommand || !activeJob || colabBusy)
            return;
        setColabBusy('cancelJob');
        setError('');
        try {
            const res = await llmCommand('providerAction', {
                id: 'google-colab',
                action: 'cancelJob',
                payload: { sessionId: activeJob.sessionId, jobId: activeJob.jobId },
            });
            setActiveJob(prev => prev ? { ...prev, state: res.state } : null);
            setColabMsg(res.state === 'Cancelled' ? 'Training cancelled.' : '');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setColabBusy('');
        }
    }
    async function evaluateColabCandidate() {
        if (!llmCommand || !activeJob?.publishedDirectory || colabBusy)
            return;
        setColabBusy('evaluateCandidate');
        setError('');
        setEvalResult(null);
        try {
            const res = await llmCommand('providerAction', {
                id: 'google-colab',
                action: 'evaluateCandidate',
                payload: {
                    candidateDirectory: activeJob.publishedDirectory,
                    datasetPath: datasetPath.trim(),
                    split: 'test',
                },
            });
            setEvalResult(res);
            setColabMsg(res.passed
                ? 'Local evaluation passed safety checks. Explicit promotion is still required.'
                : 'Local evaluation reported errors or safety violations.');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setColabBusy('');
        }
    }
    const jobRunning = activeJob?.state === 'Running';
    return React.createElement(Card, { title: "Vision & ML model training", description: "Audit, train, evaluate, and run experiments locally \u2014 or offload reviewed Autopilot ML and vision recipes to your active Google Colab GPU session.", actions: React.createElement("div", { className: "dw-row" },
            target === 'local' && React.createElement(Button, { disabled: running, onClick: () => void discover() }, "Refresh scripts"),
            target === 'local' && running && React.createElement(Button, { variant: "danger", onClick: () => void command('jobCancel') }, "Cancel job"),
            target === 'colab' && React.createElement(Button, { disabled: !!colabBusy, onClick: () => void loadColab() }, "Refresh Colab recipes"),
            target === 'colab' && jobRunning && React.createElement(Button, { variant: "danger", onClick: () => void cancelColabJob() }, "Cancel job")) },
        React.createElement("div", { className: "dw-stack" },
            error && React.createElement(Notice, { tone: "danger" }, error),
            colabInstalled && (React.createElement(Field, { label: "Execution target" },
                React.createElement(Select, { value: target, onValueChange: v => { targetSelected.current = true; setTarget(v === 'colab' ? 'colab' : 'local'); } },
                    React.createElement(SelectOption, { value: "local" }, "Local PC"),
                    React.createElement(SelectOption, { value: "colab" }, "Google Colab GPU")))),
            target === 'local' ? React.createElement(React.Fragment, null,
                workflows.length === 0 ? (React.createElement(EmptyState, { icon: "camera", title: "No vision training scripts discovered", description: "Verify your Marketplace workspace path in the Setup tab to scan plugins for Audit, Train, Evaluate, and Experiment scripts." })) : React.createElement(React.Fragment, null,
                    React.createElement(Field, { label: "Workflow script" },
                        React.createElement(Select, { value: selected, onValueChange: setSelected }, workflows.map(w => React.createElement(SelectOption, { key: w.path, value: w.path }, `${w.plugin} / ${w.name}`)))),
                    React.createElement(Field, { label: "Arguments (optional)", hint: "Example: --help or --dataset <path>" },
                        React.createElement(Input, { value: extraArgs, onChange: event => setExtraArgs(event.target.value), placeholder: "--help" })),
                    React.createElement("div", { className: "dw-row" },
                        React.createElement(Button, { variant: "primary", busy: running, disabled: !selected || running, onClick: () => void launch() }, "Run workflow"),
                        status && React.createElement(Badge, { tone: running ? 'warning' : 'neutral' }, status))),
                status && React.createElement(StatusText, { live: true }, status),
                output && React.createElement("pre", { className: "dw-pre" }, output)) : React.createElement(React.Fragment, null,
                React.createElement(Notice, null, "Uses existing Colab units only. Select Google Colab as the active AI provider above to sign in or start a GPU session."),
                colabMsg && React.createElement(StatusText, { live: true }, colabMsg),
                monitorError && React.createElement(Notice, { tone: "warning" }, monitorError),
                activeJob && React.createElement(Card, { title: jobRunning ? 'Current training job' : 'Last training job' },
                    React.createElement(KeyValueList, { items: [
                            { label: 'Recipe', value: activeJob.recipeId ?? recipeId },
                            { label: 'Job ID', value: activeJob.jobId, mono: true },
                            { label: 'Training status', value: `${activeJob.state} (${activeJob.percent}%)` },
                            ...(jobRunning && livePhase ? [{ label: 'Current step', value: livePhase }] : []),
                            ...(activeJob.checkpointEpoch ? [{ label: 'Saved checkpoint', value: 'Epoch ' + activeJob.checkpointEpoch }] : []),
                            ...(activeJob.failure && activeJob.failure !== 'None' ? [{ label: 'Reason', value: activeJob.failure }] : []),
                            ...(activeJob.publishedDirectory ? [{ label: 'Candidate folder', value: activeJob.publishedDirectory, mono: true }] : []),
                        ] })),
                recipes.length === 0 ? (React.createElement(EmptyState, { icon: "zap", title: "No Colab ML recipes discovered", description: "Verify your Marketplace root in Google Colab settings above so Autopilot ML and Auto-Green Vision recipes can be audited locally." })) : React.createElement(React.Fragment, null,
                    React.createElement(KeyValueList, { items: [
                            { label: 'Colab session state', value: colabSessionState },
                            { label: 'Workflow phases', value: phases.join(' → ') },
                        ] }),
                    React.createElement(Field, { label: "Typed ML recipe" },
                        React.createElement(Select, { disabled: !!colabBusy || jobRunning, value: recipeId, onValueChange: value => { setRecipeId(value); invalidatePreview(); } }, recipes.map(r => (React.createElement(SelectOption, { key: r.recipeId, value: r.recipeId }, `${r.title} (${r.available ? r.recipeId : 'missing scripts'})`))))),
                    React.createElement(Field, { label: "Reviewed dataset path", hint: "Path to dataset-manifest.json or reviewed dataset folder." },
                        React.createElement(Input, { disabled: !!colabBusy || jobRunning, value: datasetPath, onChange: event => { setDatasetPath(event.target.value); invalidatePreview(); }, placeholder: "plugins/nba2k27/nba2k27-autopilot/..." })),
                    React.createElement("div", { className: "dw-grid-3" },
                        React.createElement(Field, { label: "Epochs" },
                            React.createElement(Input, { disabled: !!colabBusy || jobRunning, type: "number", min: 1, max: 200, value: epochs, onChange: event => { setEpochs(event.target.value); invalidatePreview(); } })),
                        React.createElement(Field, { label: "Max minutes" },
                            React.createElement(Input, { disabled: !!colabBusy || jobRunning, type: "number", min: 1, max: 120, value: jobMinutes, onChange: event => { setJobMinutes(event.target.value); invalidatePreview(); } })),
                        React.createElement(Field, { label: "Max units" },
                            React.createElement(Input, { disabled: !!colabBusy || jobRunning, type: "number", min: 0.5, max: 50, step: "0.5", value: jobUnits, onChange: event => { setJobUnits(event.target.value); invalidatePreview(); } }))),
                    React.createElement(Toggle, { disabled: jobRunning || !!colabBusy, label: "Reuse the audited archive across Colab runtimes", description: "Requires Google Drive already connected to this runtime. Saves the reviewed data and scripts in My Drive / AccessRelay Training until removed. Check folder sharing before enabling.", checked: cacheInDrive, onChange: checked => { setCacheInDrive(checked); invalidatePreview(); } }),
                    React.createElement("div", { className: "dw-row" },
                        React.createElement(Button, { disabled: !!colabBusy || jobRunning || !recipeId || !datasetPath.trim(), busy: colabBusy === 'previewUpload', onClick: () => void previewColabUpload() }, "Audit and preview upload")),
                    preview && (React.createElement(Card, { title: "Upload preview", description: preview.auditSummary },
                        React.createElement("div", { className: "dw-stack" },
                            React.createElement(KeyValueList, { items: [
                                    { label: 'Recipe', value: preview.recipeId, mono: true },
                                    { label: 'Destination account', value: preview.destinationAccount },
                                    ...(cacheInDrive ? [{ label: 'Persistent archive', value: 'Connected Google Drive / My Drive / AccessRelay Training' }] : []),
                                    { label: 'Files', value: String(preview.fileCount) },
                                    { label: 'Total bytes', value: String(preview.totalBytes) },
                                    { label: 'Categories', value: preview.categories.join(', ') },
                                    ...(preview.resumeEpoch ? [
                                        { label: 'Resume from', value: 'Epoch ' + preview.resumeEpoch + ' of ' + preview.epochs },
                                        { label: 'Additional checkpoint bytes', value: String(preview.checkpointBytes) },
                                    ] : []),
                                ] }),
                            React.createElement(Toggle, { checked: consent, onChange: checked => setConsent(checked), label: preview.resumeEpoch ? 'Upload the audited dataset and matching checkpoint to the private Colab session' :
                                    'Upload the audited dataset to the private Colab session' }),
                            React.createElement(Button, { variant: "primary", disabled: !!colabBusy || !!monitorError || jobRunning || !preview.auditPassed || !consent || colabSessionState !== 'Running', busy: colabBusy === 'submitJob', onClick: () => void submitColabJob() }, preview.resumeEpoch ? 'Resume Colab training' : 'Submit Colab training job')))),
                    activeJob?.publishedDirectory && (activeJob.recipeId ?? recipeId).startsWith('policy-') && (React.createElement(Card, { title: "Candidate result", description: "Downloaded candidate is isolated and never replaces active models automatically." },
                        React.createElement("div", { className: "dw-stack" },
                            React.createElement(Button, { variant: "primary", disabled: !!colabBusy || !datasetPath.trim(), busy: colabBusy === 'evaluateCandidate', onClick: () => void evaluateColabCandidate() }, "Evaluate candidate locally"),
                            evalResult && (React.createElement(KeyValueList, { items: [
                                    { label: 'Evaluation status', value: evalResult.passed ? 'Passed' : 'Failed' },
                                    { label: 'Backend', value: evalResult.backend || 'Unavailable' },
                                    { label: 'Top-1 accuracy', value: typeof evalResult.top1Accuracy === 'number' ? `${(evalResult.top1Accuracy * 100).toFixed(1)}%` : 'N/A' },
                                    { label: 'Out-of-zone requests', value: String(evalResult.outOfZoneRequests ?? 'N/A') },
                                    { label: 'Promotion approved', value: 'No — explicit promotion required' },
                                ] })))))))));
}
