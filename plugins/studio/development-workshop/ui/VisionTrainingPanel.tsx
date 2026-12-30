import {
  React, Badge, Button, Card, EmptyState, Field, Input, KeyValueList, Notice, Select, SelectOption,
  StatusText, Toggle, useEffect, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';

type Workflow = { plugin: string; name: string; path: string };

type ColabRecipe = {
  recipeId: string;
  pluginId: string;
  title: string;
  workload: string;
  description: string;
  maxEpochs: number;
  minimumFreeMiB: number;
  available: boolean;
};

type ColabPreview = {
  recipeId: string;
  workload: string;
  auditPassed: boolean;
  auditSummary: string;
  fileCount: number;
  totalBytes: number;
  categories: string[];
  destinationAccount: string;
  manifestSha256: string;
  epochs: number;
  maxDurationMinutes: number;
  maxComputeUnits: number;
  note: string;
};

type CandidateEvalResult = {
  passed: boolean;
  backend: string;
  split: string;
  top1Accuracy: number | null;
  baselineTop1Accuracy: number | null;
  top1AccuracyDelta: number | null;
  outOfZoneRequests: number | null;
  illegalMaskedRequests: number | null;
  promotionApproved: boolean;
  reportPath: string | null;
  error?: string | null;
};

type ActiveColabJob = {
  sessionId: string;
  jobId: string;
  state: string;
  percent: number;
  failure?: string;
  publishedDirectory?: string | null;
  recipeId?: string;
};

const phases = ['Setup', 'Transfer', 'Execution', 'Download', 'Validation', 'Cleanup'] as const;

export function VisionTrainingPanel({
  command,
  subscribe,
  colabInstalled = false,
  llmCommand,
}: {
  command: SidebarPageProps['command'];
  subscribe: SidebarPageProps['subscribe'];
  colabInstalled?: boolean;
  llmCommand?: SidebarPageProps['llmCommand'];
}) {
  const [target, setTarget] = useState<'local' | 'colab'>('local');

  // Local workflow state
  const [workflows, setWorkflows] = useState<Workflow[]>([]);
  const [selected, setSelected] = useState('');
  const [extraArgs, setExtraArgs] = useState('');
  const [running, setRunning] = useState(false);
  const [output, setOutput] = useState('');
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');

  // Colab workflow state
  const [recipes, setRecipes] = useState<ColabRecipe[]>([]);
  const [colabSessionState, setColabSessionState] = useState('Disconnected');
  const [recipeId, setRecipeId] = useState('');
  const [datasetPath, setDatasetPath] = useState('');
  const [epochs, setEpochs] = useState('10');
  const [jobMinutes, setJobMinutes] = useState('30');
  const [jobUnits, setJobUnits] = useState('2');
  const [preview, setPreview] = useState<ColabPreview | null>(null);
  const [consent, setConsent] = useState(false);
  const [activeJob, setActiveJob] = useState<ActiveColabJob | null>(null);
  const [evalResult, setEvalResult] = useState<CandidateEvalResult | null>(null);
  const [colabBusy, setColabBusy] = useState('');
  const [colabMsg, setColabMsg] = useState('');
  const [livePhase, setLivePhase] = useState('');

  async function discover() {
    setError('');
    try {
      const res = await command('visionDiscover');
      const list: Workflow[] = res?.workflows ?? [];
      setWorkflows(list);
      if (list.length > 0 && !selected) setSelected(list[0].path);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    }
  }

  async function loadColab() {
    if (!colabInstalled || !llmCommand) return;
    try {
      const res = await llmCommand('providerAction', { id: 'google-colab', action: 'getState' });
      const list: ColabRecipe[] = res?.recipes ?? [];
      setRecipes(list);
      setColabSessionState(res?.status?.state ?? 'Disconnected');
      if (list.length > 0 && !recipeId) setRecipeId(list[0].recipeId);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    }
  }

  useEffect(() => { void discover(); }, []);
  useEffect(() => {
    if (target === 'colab' && colabInstalled) void loadColab();
  }, [target, colabInstalled]);

  useEffect(() => {
    return subscribe(evt => {
      if (evt.type === 'job.output') {
        const data = evt.payload as { jobId?: string; line?: string };
        if (data?.jobId?.startsWith('vision-') && data.line) {
          setOutput(prev => (prev ? prev + '\n' : '') + data.line);
        }
      }
      if (evt.type === 'job.done') {
        const data = evt.payload as { jobId?: string; exitCode?: number; cancelled?: boolean };
        if (data?.jobId?.startsWith('vision-')) {
          setRunning(false);
          setStatus(data.cancelled ? 'Workflow cancelled.' : `Finished with exit code ${data.exitCode ?? 0}.`);
        }
      }
      if (evt.type === 'colab.phase') {
        const p = evt.payload as { phase?: string; percent?: number; message?: string };
        if (p?.phase) setLivePhase(`${p.phase} (${p.percent ?? 0}%) — ${p.message ?? ''}`);
      }
    });
  }, [subscribe]);

  useEffect(() => {
    if (!activeJob || activeJob.state !== 'Running' || !llmCommand) return;
    const { sessionId, jobId } = activeJob;
    let cancelled = false;
    const timer = setInterval(async () => {
      try {
        const res = await llmCommand('providerAction', {
          id: 'google-colab', action: 'observeJob', payload: { sessionId, jobId },
        });
        if (cancelled || !res) return;
        const nextState = String(res.state ?? 'Running');
        setActiveJob(prev => prev && prev.jobId === jobId ? {
          ...prev,
          state: nextState,
          percent: Number(res.percent ?? prev.percent),
          failure: typeof res.failure === 'string' ? res.failure : undefined,
          publishedDirectory: res.publishedDirectory ?? prev.publishedDirectory ?? null,
        } : prev);
        if (nextState !== 'Running') void loadColab();
      } catch {
        // Ignore transient poll errors while job is active.
      }
    }, 2000);
    return () => { cancelled = true; clearInterval(timer); };
  }, [activeJob?.sessionId, activeJob?.jobId, activeJob?.state, llmCommand]);

  async function launch() {
    if (!selected || running) return;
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
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setRunning(false);
    }
  }

  async function previewColabUpload() {
    if (!llmCommand || colabBusy || !recipeId || !datasetPath.trim()) return;
    setColabBusy('previewUpload');
    setError('');
    setPreview(null);
    setConsent(false);
    try {
      const res = await llmCommand('providerAction', {
        id: 'google-colab',
        action: 'previewUpload',
        payload: {
          recipeId,
          datasetPath: datasetPath.trim(),
          epochs: Number(epochs) || 10,
          maxDurationMinutes: Number(jobMinutes) || 30,
          maxComputeUnits: Number(jobUnits) || 2,
        },
      }) as ColabPreview;
      setPreview(res);
      setColabMsg('Local audit passed. Review upload details before submitting.');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setColabBusy('');
    }
  }

  async function submitColabJob() {
    if (!llmCommand || colabBusy || !preview || !consent || activeJob?.state === 'Running') return;
    setColabBusy('submitJob');
    setError('');
    setEvalResult(null);
    try {
      const res = await llmCommand('providerAction', {
        id: 'google-colab',
        action: 'submitJob',
        payload: {
          recipeId,
          datasetPath: datasetPath.trim(),
          epochs: Number(epochs) || 10,
          maxDurationMinutes: Number(jobMinutes) || 30,
          maxComputeUnits: Number(jobUnits) || 2,
          uploadConsent: true,
        },
      });
      setActiveJob({
        sessionId: res.sessionId,
        jobId: res.jobId,
        state: res.state,
        percent: res.percent ?? 0,
        recipeId,
      });
      setColabMsg(`Job ${res.jobId}: ${res.state}.`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setColabBusy('');
    }
  }

  async function cancelColabJob() {
    if (!llmCommand || !activeJob || colabBusy) return;
    setColabBusy('cancelJob');
    setError('');
    try {
      const res = await llmCommand('providerAction', {
        id: 'google-colab',
        action: 'cancelJob',
        payload: { sessionId: activeJob.sessionId, jobId: activeJob.jobId },
      });
      setActiveJob(prev => prev ? { ...prev, state: res.state } : null);
      setColabMsg(`Job cancelled (${res.state}).`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setColabBusy('');
    }
  }

  async function evaluateColabCandidate() {
    if (!llmCommand || !activeJob?.publishedDirectory || colabBusy) return;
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
      }) as CandidateEvalResult;
      setEvalResult(res);
      setColabMsg(res.passed
        ? 'Local evaluation passed safety checks. Explicit promotion is still required.'
        : 'Local evaluation reported errors or safety violations.');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setColabBusy('');
    }
  }

  const jobRunning = activeJob?.state === 'Running';

  return <Card
    title="Vision & ML model training"
    description="Audit, train, evaluate, and run experiments locally — or offload reviewed Autopilot ML and vision recipes to your active Google Colab GPU session."
    actions={<div className="dw-row">
      {target === 'local' && <Button disabled={running} onClick={() => void discover()}>Refresh scripts</Button>}
      {target === 'local' && running && <Button variant="danger" onClick={() => void command('jobCancel')}>Cancel job</Button>}
      {target === 'colab' && <Button disabled={!!colabBusy} onClick={() => void loadColab()}>Refresh Colab recipes</Button>}
      {target === 'colab' && jobRunning && <Button variant="danger" onClick={() => void cancelColabJob()}>Cancel job</Button>}
    </div>}>
    <div className="dw-stack">
      {error && <Notice tone="danger">{error}</Notice>}

      {colabInstalled && (
        <Field label="Execution target">
          <Select value={target} onValueChange={v => setTarget(v === 'colab' ? 'colab' : 'local')}>
            <SelectOption value="local">Local PC</SelectOption>
            <SelectOption value="colab">Google Colab GPU</SelectOption>
          </Select>
        </Field>
      )}

      {target === 'local' ? <>
        {workflows.length === 0 ? (
          <EmptyState icon="camera" title="No vision training scripts discovered"
            description="Verify your Marketplace workspace path in the Setup tab to scan plugins for Audit, Train, Evaluate, and Experiment scripts." />
        ) : <>
          <Field label="Workflow script">
            <Select value={selected} onValueChange={setSelected}>
              {workflows.map(w => <SelectOption key={w.path} value={w.path}>{`${w.plugin} / ${w.name}`}</SelectOption>)}
            </Select>
          </Field>
          <Field label="Arguments (optional)" hint="Example: --help or --dataset <path>">
            <Input value={extraArgs} onChange={event => setExtraArgs(event.target.value)} placeholder="--help" />
          </Field>
          <div className="dw-row">
            <Button variant="primary" busy={running} disabled={!selected || running} onClick={() => void launch()}>Run workflow</Button>
            {status && <Badge tone={running ? 'warning' : 'neutral'}>{status}</Badge>}
          </div>
        </>}
        {status && <StatusText live>{status}</StatusText>}
        {output && <pre className="dw-pre">{output}</pre>}
      </> : <>
        <Notice>Uses existing Colab units only. Select Google Colab as the active AI provider above to sign in or start a GPU session.</Notice>
        {colabMsg && <StatusText live>{colabMsg}</StatusText>}
        {recipes.length === 0 ? (
          <EmptyState icon="zap" title="No Colab ML recipes discovered"
            description="Verify your Marketplace root in Google Colab settings above so Autopilot ML and Auto-Green Vision recipes can be audited locally." />
        ) : <>
          <KeyValueList items={[
            { label: 'Colab session state', value: colabSessionState },
            { label: 'Workflow phases', value: phases.join(' → ') },
            ...(livePhase ? [{ label: 'Live phase', value: livePhase }] : []),
          ]} />
          <Field label="Typed ML recipe">
            <Select value={recipeId} onValueChange={value => { setRecipeId(value); setPreview(null); setConsent(false); }}>
              {recipes.map(r => (
                <SelectOption key={r.recipeId} value={r.recipeId}>
                  {`${r.title} (${r.available ? r.recipeId : 'missing scripts'})`}
                </SelectOption>
              ))}
            </Select>
          </Field>
          <Field label="Reviewed dataset path" hint="Path to dataset-manifest.json or reviewed dataset folder.">
            <Input value={datasetPath} onChange={event => { setDatasetPath(event.target.value); setPreview(null); setConsent(false); }}
              placeholder="plugins/nba2k27/nba2k27-autopilot/..." />
          </Field>
          <div className="dw-grid-3">
            <Field label="Epochs">
              <Input type="number" min={1} max={200} value={epochs} onChange={event => setEpochs(event.target.value)} />
            </Field>
            <Field label="Max minutes">
              <Input type="number" min={1} max={120} value={jobMinutes} onChange={event => setJobMinutes(event.target.value)} />
            </Field>
            <Field label="Max units">
              <Input type="number" min={0.5} max={50} step="0.5" value={jobUnits} onChange={event => setJobUnits(event.target.value)} />
            </Field>
          </div>
          <div className="dw-row">
            <Button disabled={!!colabBusy || jobRunning || !recipeId || !datasetPath.trim()} busy={colabBusy === 'previewUpload'}
              onClick={() => void previewColabUpload()}>
              Audit and preview upload
            </Button>
          </div>
          {preview && (
            <Card title="Upload preview" description={preview.auditSummary}>
              <div className="dw-stack">
                <KeyValueList items={[
                  { label: 'Recipe', value: preview.recipeId, mono: true },
                  { label: 'Destination account', value: preview.destinationAccount },
                  { label: 'Files', value: String(preview.fileCount) },
                  { label: 'Total bytes', value: String(preview.totalBytes) },
                  { label: 'Categories', value: preview.categories.join(', ') },
                ]} />
                <Toggle
                  checked={consent}
                  onChange={checked => setConsent(checked)}
                  label="I approve uploading only this audited dataset to my private Colab session"
                />
                <Button variant="primary" disabled={!!colabBusy || jobRunning || !consent || colabSessionState !== 'Running'}
                  busy={colabBusy === 'submitJob'} onClick={() => void submitColabJob()}>
                  Submit Colab training job
                </Button>
              </div>
            </Card>
          )}
          {activeJob?.publishedDirectory && (activeJob.recipeId ?? recipeId).startsWith('policy-') && (
            <Card title="Candidate result" description="Downloaded candidate is isolated and never replaces active models automatically.">
              <div className="dw-stack">
                <KeyValueList items={[
                  { label: 'Published candidate directory', value: activeJob.publishedDirectory, mono: true },
                  { label: 'Job state', value: `${activeJob.state} (${activeJob.percent}%)` },
                ]} />
                <Button variant="primary" disabled={!!colabBusy || !datasetPath.trim()} busy={colabBusy === 'evaluateCandidate'}
                  onClick={() => void evaluateColabCandidate()}>
                  Evaluate candidate locally
                </Button>
                {evalResult && (
                  <KeyValueList items={[
                    { label: 'Evaluation status', value: evalResult.passed ? 'Passed' : 'Failed' },
                    { label: 'Backend', value: evalResult.backend || 'Unavailable' },
                    { label: 'Top-1 accuracy', value: typeof evalResult.top1Accuracy === 'number' ? `${(evalResult.top1Accuracy * 100).toFixed(1)}%` : 'N/A' },
                    { label: 'Out-of-zone requests', value: String(evalResult.outOfZoneRequests ?? 'N/A') },
                    { label: 'Promotion approved', value: 'No — explicit promotion required' },
                  ]} />
                )}
              </div>
            </Card>
          )}
        </>}
      </>}
    </div>
  </Card>;
}
