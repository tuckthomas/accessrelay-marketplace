import {
  React, Badge, Button, Card, Disclosure, EmptyState, Field, Input, KeyValueList,
  Notice, Select, SelectOption, StatusText, Toggle, useEffect, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';
import { pluginStyles } from './pluginStyles.js';

type ColabSettings = {
  localOnly: boolean;
  subscriberEmailLabel: string;
  venvDirectory: string;
  marketplaceRoot: string;
  pythonExecutable: string;
  includedAllowanceConfirmed: boolean;
  includedUnitsAllowance: number;
  sessionUnitCeiling: number;
  reserveUnits: number;
  maxDurationMinutes: number;
  reuseIdleMinutes: number;
  accelerator: string;
  enabledWorkloads: string[];
};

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

type ActiveJobState = {
  sessionId: string;
  jobId: string;
  state: string;
  percent: number;
  failure?: string;
  publishedDirectory?: string | null;
  recipeId?: string;
};

type ColabState = {
  nativeWindows: boolean;
  requiresWsl: boolean;
  cliPin: string;
  cli: { installed: boolean; executablePath: string; versionOutput: string; error?: string | null } | null;
  signIn: { signedIn: boolean; pending: boolean; message?: string | null };
  settings: ColabSettings;
  status: {
    state: string;
    sessionId: string | null;
    activeJobId: string | null;
    cleanup: string;
    failure: string;
    accountUsage: { balance: number; unitsPerHour: number; activeAssignments: number; observedAt: string } | null;
    estimatedAccountHours: number | null;
    cleanupInstructions: string | null;
    lastRefreshedAt: string | null;
    phase: string;
    phaseMessage: string;
    lastError: string | null;
  };
  recipes: ColabRecipe[];
  candidateDirectory: string;
};

const mlWorkloads = [
  { id: 'PolicyTraining', label: 'Autopilot ML policy training' },
  { id: 'PolicyExperiment', label: 'Autopilot ML policy experiments' },
  { id: 'VisionTraining', label: 'Vision model training' },
  { id: 'VisionExperiment', label: 'Vision experiments' },
] as const;

const accelerators = ['T4', 'L4', 'A100', 'H100', 'G4'] as const;
const phases = ['Setup', 'Transfer', 'Execution', 'Download', 'Validation', 'Cleanup'] as const;

const stateTone = (state?: string) => {
  if (state === 'Running') return 'success';
  if (state === 'CleanupUnconfirmed' || state === 'Stopping') return 'warning';
  return 'neutral';
};

export function ColabWorkspace({ command, subscribe }: SidebarPageProps) {
  const [view, setView] = useState<ColabState | null>(null);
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
  const [workloads, setWorkloads] = useState<string[]>([]);

  // Training job drafts
  const [recipeId, setRecipeId] = useState('');
  const [datasetPath, setDatasetPath] = useState('');
  const [epochs, setEpochs] = useState('10');
  const [jobMinutes, setJobMinutes] = useState('30');
  const [jobUnits, setJobUnits] = useState('2');
  const [preview, setPreview] = useState<ColabPreview | null>(null);
  const [consent, setConsent] = useState(false);
  const [activeJob, setActiveJob] = useState<ActiveJobState | null>(null);
  const [phaseCheckNonce, setPhaseCheckNonce] = useState(0);
  const [evalResult, setEvalResult] = useState<CandidateEvalResult | null>(null);
  const [livePhase, setLivePhase] = useState('');
  const [authCode, setAuthCode] = useState('');

  function applyState(next: ColabState) {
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

  async function run(action: string, args?: any, okMessage?: string) {
    setBusy(action);
    setError('');
    setMessage('');
    try {
      const next = await command(action, args) as ColabState | null;
      if (next?.settings && next?.status) applyState(next);
      if (okMessage) setMessage(okMessage);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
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
        const p = evt.payload as { phase?: string; percent?: number; message?: string };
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
    if (!activeJob || activeJob.state !== 'Running') return;
    const { sessionId, jobId } = activeJob;
    let cancelled = false;

    const poll = async () => {
      try {
        const res = await command('observeJob', { sessionId, jobId });
        if (cancelled || !res) return;
        const nextState = String(res.state ?? 'Running');
        setActiveJob(prev => prev && prev.jobId === jobId ? {
          ...prev,
          state: nextState,
          percent: Number(res.percent ?? prev.percent),
          failure: typeof res.failure === 'string' ? res.failure : undefined,
          publishedDirectory: res.publishedDirectory ?? prev.publishedDirectory ?? null,
        } : prev);
        if (nextState === 'Completed' || nextState === 'Failed' || nextState === 'Cancelled' || nextState === 'Rejected') {
          const refreshed = await command('getState') as ColabState | null;
          if (!cancelled && refreshed?.settings && refreshed?.status) applyState(refreshed);
        }
      } catch {
        // Keep polling while job state is active; transient errors do not stop the job.
      }
    };

    if (phaseCheckNonce > 0) void poll();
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
    if (busy || !recipeId || !datasetPath.trim()) return;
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
      }) as ColabPreview;
      setPreview(res);
      setMessage('Local audit passed. Review upload details before submitting.');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  async function submitJob() {
    if (busy || !preview || !consent || activeJob?.state === 'Running') return;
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
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  async function evaluateCandidate() {
    if (busy || !activeJob?.publishedDirectory) return;
    setBusy('evaluateCandidate');
    setError('');
    setEvalResult(null);
    try {
      const res = await command('evaluateCandidate', {
        candidateDirectory: activeJob.publishedDirectory,
        datasetPath: datasetPath.trim(),
        split: 'test',
      }) as CandidateEvalResult;
      setEvalResult(res);
      setMessage(res.passed
        ? 'Local candidate evaluation passed safety checks. Explicit promotion is still required.'
        : 'Local candidate evaluation reported errors or safety violations.');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  async function cancelJob() {
    if (!activeJob || busy) return;
    setBusy('cancelJob');
    setError('');
    try {
      const res = await command('cancelJob', { sessionId: activeJob.sessionId, jobId: activeJob.jobId });
      setActiveJob(prev => prev ? { ...prev, state: res.state } : null);
      setMessage(`Job cancelled (${res.state}). Confirm cleanup state before starting another session.`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  async function completeSignIn() {
    if (busy || !authCode.trim()) return;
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

  return <div className="gc-root">
    <style>{pluginStyles}</style>

    <Card
      title="Google Colab ML Training"
      description="Optional native-Windows GPU offloading for reviewed Autopilot ML and vision training jobs. No WSL or Linux required."
      actions={<div className="gc-row">
        <Badge tone={localOnly ? 'neutral' : stateTone(st?.state)}>
          {localOnly ? 'Local only' : st?.state ?? 'Disconnected'}
        </Badge>
        <Badge tone="neutral">{view?.cli?.installed ? `CLI ${view.cliPin} ready` : `Native Windows · CLI ${view?.cliPin ?? '0.8.1'}`}</Badge>
      </div>}
    >
      <div className="gc-stack">
        <Notice>
          Uses existing Colab units only. No automatic purchases. Hourly usage rate is account-wide, so other active notebooks affect estimates.
        </Notice>
        {error && <Notice tone="danger">{error}</Notice>}
        {st?.lastError && <Notice tone="warning">{`Last status: ${st.lastError}`}</Notice>}
        {staleWarning && <Notice tone="warning">Balance or usage rate is unavailable or stale. Remote allocation stays blocked.</Notice>}
        {cleanupPending && <Notice tone="danger">
          {st?.cleanupInstructions || 'Previous session cleanup is unconfirmed. Reconcile before starting another runtime.'}
        </Notice>}
        {message && <StatusText live>{message}</StatusText>}

        <KeyValueList items={[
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
        ]} />

        <div className="gc-row">
          {!signedIn ? (
            <Button variant="primary" disabled={!!busy} busy={busy === 'beginSignIn'}
              onClick={() => void run('beginSignIn')}>
              Sign in with Google
            </Button>
          ) : (
            <>
              <Button
                variant={localOnly ? 'primary' : 'secondary'}
                disabled={!!busy}
                onClick={() => void run('localOnly', { enabled: !localOnly }, !localOnly ? 'Switched to local-only mode.' : 'Remote opt-in unlocked.')}
              >
                {localOnly ? 'Keep local only (on)' : 'Switch to local only'}
              </Button>
              <Button disabled={!!busy || !canConnect} busy={busy === 'refresh'}
                onClick={() => void run('refresh', undefined, 'Balance refreshed.')}>
                Refresh balance
              </Button>
              <Button variant="primary" disabled={!!busy || !canConnect || isRunning || cleanupPending || !confirmed}
                busy={busy === 'start'} onClick={() => void run('start')}>
                Start session
              </Button>
              <Button variant="danger" disabled={!!busy || !isRunning} busy={busy === 'stop'}
                onClick={() => void run('stop', undefined, 'Stop requested.')}>
                Stop session
              </Button>
              <Button disabled={!!busy} busy={busy === 'signOut'}
                onClick={() => void run('signOut', undefined, 'Signed out and cleared credentials from Windows Credential Manager.')}>
                Sign out
              </Button>
            </>
          )}
          {cleanupPending && <Button disabled={!!busy} busy={busy === 'reconcile'}
            onClick={() => void run('reconcile', { manualCleanupConfirmed: false })}>
            Reconcile cleanup
          </Button>}
        </div>

        {signInPending && <Card title="Finish Google sign-in" description={view?.signIn?.message || 'Paste the one-time authorization code shown by Google.'}>
          <div className="gc-stack">
            <Field label="Google authorization code" hint="Piped straight to Google's CLI and never saved or logged by this add-on.">
              <Input
                type="password"
                value={authCode}
                onChange={event => setAuthCode(event.target.value)}
                placeholder="Paste Google authorization code"
                autoComplete="off"
              />
            </Field>
            <div className="gc-row">
              <Button variant="primary" disabled={!!busy || !authCode.trim()} busy={busy === 'completeSignIn'}
                onClick={() => void completeSignIn()}>
                Complete sign-in
              </Button>
              <Button disabled={!!busy} onClick={() => void run('openSignInBrowser')}>Open browser again</Button>
              <Button disabled={!!busy} onClick={() => { setAuthCode(''); void run('cancelSignIn'); }}>Cancel</Button>
            </div>
          </div>
        </Card>}

        {view?.cli?.error && <Notice tone="warning">{view.cli.error}</Notice>}

        <Disclosure title="Session limits and ML workload opt-in">
          <div className="gc-stack">
            <p className="gc-muted">
              Voice cloning, reference speech, voice training, live microphone conversion, voice commands, live gameplay inference, and Xbox audio always stay local.
            </p>
            <div className="gc-grid-2">
              <Field label="Account email label" hint="Used for local identity matching only.">
                <Input value={email} onChange={event => setEmail(event.target.value)} placeholder="subscriber@example.com" autoComplete="off" />
              </Field>
              <Field label="Accelerator">
                <Select value={accelerator} onValueChange={setAccelerator}>
                  {accelerators.map(item => <SelectOption key={item} value={item}>{item}</SelectOption>)}
                </Select>
              </Field>
            </div>
            <div className="gc-grid-2">
              <Field label="Private Python venv directory">
                <Input value={venvDir} onChange={event => setVenvDir(event.target.value)} />
              </Field>
              <Field label="Marketplace root (for local audits & recipes)">
                <Input value={marketplaceRoot} onChange={event => setMarketplaceRoot(event.target.value)} />
              </Field>
            </div>
            <div className="gc-grid-3">
              <Field label="Confirmed included units">
                <Input type="number" min={0} step="1" value={allowance} onChange={event => setAllowance(event.target.value)} />
              </Field>
              <Field label="Session unit ceiling">
                <Input type="number" min={0.1} step="0.5" value={ceiling} onChange={event => setCeiling(event.target.value)} />
              </Field>
              <Field label="Reserve units">
                <Input type="number" min={0} step="1" value={reserve} onChange={event => setReserve(event.target.value)} />
              </Field>
            </div>
            <div className="gc-grid-2">
              <Field label="Max session duration (minutes)">
                <Input type="number" min={1} max={1440} value={maxMinutes} onChange={event => setMaxMinutes(event.target.value)} />
              </Field>
              <Field label="Idle reuse window (minutes, 0 stops after job)">
                <Input type="number" min={0} max={10} value={reuseMinutes} onChange={event => setReuseMinutes(event.target.value)} />
              </Field>
            </div>
            <Toggle
              checked={confirmed}
              onChange={checked => setConfirmed(checked)}
              label="I confirm this allowance comes from my existing subscription included units"
            />
            <div className="gc-stack">
              <p className="gc-muted">Eligible ML training workloads</p>
              {mlWorkloads.map(item => (
                <Toggle
                  key={item.id}
                  checked={workloads.includes(item.id)}
                  onChange={checked => setWorkloads(prev => checked ? Array.from(new Set([...prev, item.id])) : prev.filter(x => x !== item.id))}
                  label={item.label}
                />
              ))}
            </div>
            <div className="gc-row">
              <Button variant="primary" busy={busy === 'saveConfig'} disabled={!!busy} onClick={() => void saveConfig()}>
                Save Colab settings
              </Button>
              <Button disabled={!!busy} busy={busy === 'checkCli'} onClick={() => void run('checkCli')}>
                Check CLI
              </Button>
            </div>
          </div>
        </Disclosure>
      </div>
    </Card>

    <Card
      title="ML training job"
      description="Audit reviewed Autopilot ML or vision datasets locally before uploading to your private Colab session. Candidates never replace active models automatically."
      actions={jobRunning ? <Button variant="danger" onClick={() => void cancelJob()}>Cancel job</Button> : undefined}
    >
      <div className="gc-stack">
        {!view || view.recipes.length === 0 ? (
          <EmptyState icon="zap" title="No ML recipes discovered"
            description="Set your Marketplace root in Session limits above so Autopilot ML and Auto-Green Vision recipes can be audited locally." />
        ) : <>
          <KeyValueList items={[
            { label: 'Workflow phases', value: phases.join(' → ') },
            ...(livePhase ? [{ label: 'Live phase', value: livePhase }] : []),
            ...(view.candidateDirectory ? [{ label: 'Candidate output folder', value: view.candidateDirectory, mono: true }] : []),
          ]} />
          <Field label="Typed ML recipe">
            <Select value={recipeId} onValueChange={value => { setRecipeId(value); setPreview(null); setConsent(false); }}>
              {view.recipes.map(r => (
                <SelectOption key={r.recipeId} value={r.recipeId}>
                  {`${r.title} (${r.available ? r.recipeId : 'missing scripts'})`}
                </SelectOption>
              ))}
            </Select>
          </Field>
          <Field label="Reviewed dataset path" hint="Path to dataset-manifest.json or reviewed dataset folder.">
            <Input value={datasetPath} onChange={event => { setDatasetPath(event.target.value); setPreview(null); setConsent(false); }}
              placeholder="plugins/nba2k27-autopilot/..." />
          </Field>
          <div className="gc-grid-3">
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
          <div className="gc-row">
            <Button disabled={!!busy || jobRunning || !recipeId || !datasetPath.trim()} busy={busy === 'previewUpload'}
              onClick={() => void previewUpload()}>
              Audit and preview upload
            </Button>
          </div>
          {preview && <Card title="Upload preview" description={preview.auditSummary}>
            <div className="gc-stack">
              <KeyValueList items={[
                { label: 'Recipe', value: preview.recipeId, mono: true },
                { label: 'Destination account', value: preview.destinationAccount },
                { label: 'Files', value: String(preview.fileCount) },
                { label: 'Total bytes', value: String(preview.totalBytes) },
                { label: 'Categories', value: preview.categories.join(', ') },
                { label: 'Manifest SHA-256', value: preview.manifestSha256.slice(0, 16) + '…', mono: true },
              ]} />
              <Toggle
                checked={consent}
                onChange={checked => setConsent(checked)}
                label="I approve uploading only this audited dataset to my private Colab session"
              />
              <Button variant="primary" disabled={!!busy || jobRunning || !consent || st?.state !== 'Running'}
                busy={busy === 'submitJob'} onClick={() => void submitJob()}>
                Submit Colab training job
              </Button>
            </div>
          </Card>}
          {activeJob?.publishedDirectory && (activeJob.recipeId ?? recipeId).startsWith('policy-') && (
            <Card title="Candidate result" description="Downloaded candidate is isolated and never replaces active models automatically.">
              <div className="gc-stack">
                <KeyValueList items={[
                  { label: 'Published candidate directory', value: activeJob.publishedDirectory, mono: true },
                  { label: 'Job state', value: `${activeJob.state} (${activeJob.percent}%)` },
                ]} />
                <div className="gc-row">
                  <Button
                    variant="primary"
                    disabled={!!busy || !datasetPath.trim()}
                    busy={busy === 'evaluateCandidate'}
                    onClick={() => void evaluateCandidate()}
                  >
                    Evaluate candidate locally
                  </Button>
                </div>
                {evalResult && (
                  <>
                    {evalResult.error && <Notice tone="danger">{evalResult.error}</Notice>}
                    <KeyValueList items={[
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
                    ]} />
                  </>
                )}
              </div>
            </Card>
          )}
        </>}
      </div>
    </Card>
  </div>;
}
