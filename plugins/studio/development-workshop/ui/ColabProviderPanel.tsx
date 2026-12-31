import {
  React, Badge, Button, Card, Disclosure, Field, Input, KeyValueList,
  Notice, Select, SelectOption, StatusText, Toggle, useEffect, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';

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
  chatModel?: string;
};

type ColabState = {
  nativeWindows: boolean;
  cliPin: string;
  cli: { installed: boolean; executablePath: string; versionOutput: string; error?: string | null } | null;
  signIn: { signedIn: boolean; pending: boolean; message?: string | null };
  settings: ColabSettings;
  allowlistedChatModels?: string[];
  status: {
    state: string;
    sessionId: string | null;
    activeJobId: string | null;
    backgroundTraining?: boolean;
    jobState?: string | null;
    percent?: number;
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
};

const mlWorkloads = [
  { id: 'PolicyTraining', label: 'Autopilot ML policy training' },
  { id: 'PolicyExperiment', label: 'Autopilot ML policy experiments' },
  { id: 'VisionTraining', label: 'Vision model training' },
  { id: 'VisionExperiment', label: 'Vision experiments' },
] as const;

const accelerators = ['T4', 'L4', 'A100', 'H100', 'G4'] as const;

const stateTone = (state?: string) => {
  if (state === 'Running') return 'success';
  if (state === 'CleanupUnconfirmed' || state === 'Stopping') return 'warning';
  return 'neutral';
};

export function ColabProviderPanel({
  llmCommand,
  onStateChanged,
}: {
  llmCommand: SidebarPageProps['llmCommand'];
  onStateChanged: () => Promise<void>;
}) {
  const [view, setView] = useState<ColabState | null>(null);
  const [busy, setBusy] = useState('');
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [authCode, setAuthCode] = useState('');

  // Draft settings
  const [chatModel, setChatModel] = useState('Qwen/Qwen2.5-3B-Instruct');
  const [accelerator, setAccelerator] = useState('T4');
  const [confirmed, setConfirmed] = useState(false);
  const [allowance, setAllowance] = useState('0');
  const [ceiling, setCeiling] = useState('5');
  const [reserve, setReserve] = useState('10');
  const [maxMinutes, setMaxMinutes] = useState('30');
  const [reuseMinutes, setReuseMinutes] = useState('0');
  const [marketplaceRoot, setMarketplaceRoot] = useState('');
  const [workloads, setWorkloads] = useState<string[]>([]);

  function applyState(next: ColabState) {
    setView(next);
    const s = next.settings;
    setChatModel(s.chatModel || 'Qwen/Qwen2.5-3B-Instruct');
    setAccelerator(s.accelerator || 'T4');
    setConfirmed(Boolean(s.includedAllowanceConfirmed));
    setAllowance(String(s.includedUnitsAllowance ?? 0));
    setCeiling(String(s.sessionUnitCeiling ?? 5));
    setReserve(String(s.reserveUnits ?? 10));
    setMaxMinutes(String(s.maxDurationMinutes ?? 30));
    setReuseMinutes(String(s.reuseIdleMinutes ?? 0));
    setMarketplaceRoot(s.marketplaceRoot ?? '');
    setWorkloads(s.enabledWorkloads ?? []);
  }

  async function run(action: string, payload?: any, okMessage?: string, syncParent = false) {
    setBusy(action);
    setError('');
    setMessage('');
    try {
      const next = await llmCommand('providerAction', { id: 'google-colab', action, payload }) as ColabState | null;
      if (next?.settings && next?.status) applyState(next);
      if (okMessage) setMessage(okMessage);
      if (syncParent) await onStateChanged();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  useEffect(() => {
    void run('getState');
  }, []);

  // Refresh the local job monitor without resetting unsaved settings or making account queries.
  useEffect(() => {
    if (busy || !['Running', 'Starting', 'Stopping'].includes(view?.status.state ?? '')) return;
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    async function refresh() {
      try {
        const next = await llmCommand('providerAction', { id: 'google-colab', action: 'getState' });
        if (!stopped && next?.status) {
          setView(prev => prev ? { ...prev, status: next.status } : prev);
          if (next.status.state === 'Stopped') await onStateChanged();
        }
      } catch {
        // The supervisor may be reconnecting. Keep the last confirmed state until the next read.
      } finally {
        if (!stopped) timer = setTimeout(refresh, 3000);
      }
    }
    timer = setTimeout(refresh, 3000);
    return () => { stopped = true; clearTimeout(timer); };
  }, [busy, view?.status.state, llmCommand]);

  async function saveConfig() {
    await run('saveConfig', {
      localOnly: view?.settings.localOnly ?? true,
      chatModel,
      accelerator,
      includedAllowanceConfirmed: confirmed,
      includedUnitsAllowance: Math.max(0, Number(allowance) || 0),
      sessionUnitCeiling: Math.max(0.1, Number(ceiling) || 5),
      reserveUnits: Math.max(0, Number(reserve) || 0),
      maxDurationMinutes: Math.max(1, Number(maxMinutes) || 30),
      reuseIdleMinutes: Math.max(0, Math.min(10, Number(reuseMinutes) || 0)),
      marketplaceRoot: marketplaceRoot.trim(),
      enabledWorkloads: workloads,
    }, 'Colab settings saved. No GPU session was started.', true);
  }

  async function completeSignIn() {
    if (busy || !authCode.trim()) return;
    const submitted = authCode.trim();
    setAuthCode('');
    await run('completeSignIn', { code: submitted }, 'Signed in with Google and refreshed balance without starting a GPU.', true);
  }

  const st = view?.status;
  const usage = st?.accountUsage;
  const localOnly = view?.settings.localOnly ?? true;
  const isRunning = st?.state === 'Running' || st?.state === 'Starting';
  const cleanupPending = st?.state === 'CleanupUnconfirmed' || st?.cleanup === 'Unconfirmed';
  const signedIn = Boolean(view?.signIn?.signedIn || view?.settings.subscriberEmailLabel);
  const signInPending = Boolean(view?.signIn?.pending);
  const canConnect = signedIn && !localOnly;
  const chatModels = view?.allowlistedChatModels ?? [
    'Qwen/Qwen2.5-3B-Instruct',
    'Qwen/Qwen2.5-7B-Instruct',
    'Qwen/Qwen2.5-Coder-7B-Instruct',
    'Qwen/Qwen2.5-1.5B-Instruct',
  ];

  return <div className="dw-stack dw-colab-panel">
    <Notice>
      Uses existing Colab units only. No automatic purchases. Hourly usage rate is account-wide, so other active notebooks affect estimates.
    </Notice>
    {busy === 'beginSignIn' && (
      <Notice>Starting Google sign-in… (first use sets up the pinned Colab CLI, then opens your browser).</Notice>
    )}
    {error && <Notice tone="danger">{error}</Notice>}
    {st?.lastError && <Notice tone="warning">{`Last status: ${st.lastError}`}</Notice>}
    {cleanupPending && <Notice tone="danger">
      {st?.cleanupInstructions || 'Previous session cleanup is unconfirmed. Reconcile before starting another runtime.'}
    </Notice>}
    {message && <StatusText live>{message}</StatusText>}
    {st?.backgroundTraining && st.jobState === 'Running' && (
      <Notice>Training continues if Studio closes. Keep this PC awake. Return to Vision Training to check progress or cancel.</Notice>
    )}

    <div className="dw-row">
      <Badge tone={localOnly ? 'neutral' : stateTone(st?.state)}>
        {localOnly ? 'Local only' : st?.state ?? 'Disconnected'}
      </Badge>
      <Badge tone="neutral">{view?.cli?.installed ? `CLI ${view.cliPin} ready` : `Native Windows · CLI ${view?.cliPin ?? '0.8.1'}`}</Badge>
      {signedIn && <StatusText>{view?.settings.subscriberEmailLabel}</StatusText>}
    </div>

    <KeyValueList items={[
      { label: 'Observed balance', value: usage ? `${usage.balance} compute units` : 'Unavailable' },
      { label: 'Account-wide rate', value: usage ? `${usage.unitsPerHour} CU/hr` : 'Unavailable' },
      ...(typeof st?.estimatedAccountHours === 'number'
        ? [{ label: 'Estimated account hours', value: `${st.estimatedAccountHours.toFixed(1)} hr (estimate)` }]
        : []),
      { label: 'Selected accelerator', value: view?.settings.accelerator || 'T4' },
      { label: 'Chat model', value: view?.settings.chatModel || chatModels[0] },
      { label: 'Cleanup state', value: st?.cleanup || 'None' },
    ]} />

    <div className="dw-row">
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
            onClick={() => void run('localOnly', { enabled: !localOnly }, !localOnly ? 'Switched to local-only mode.' : 'Remote opt-in unlocked.', true)}
          >
            {localOnly ? 'Keep local only (on)' : 'Switch to local only'}
          </Button>
          <Button disabled={!!busy || !canConnect} busy={busy === 'refresh'}
            onClick={() => void run('refresh', undefined, 'Balance refreshed.', true)}>
            Refresh balance
          </Button>
          <Button variant="primary" disabled={!!busy || !canConnect || isRunning || cleanupPending}
            busy={busy === 'start'} onClick={() => void run('start', undefined, undefined, true)}>
            Start session
          </Button>
          <Button variant="danger" disabled={!!busy || !isRunning} busy={busy === 'stop'}
            onClick={() => void run('stop', undefined, 'Stop requested.', true)}>
            Stop session
          </Button>
          <Button disabled={!!busy} busy={busy === 'signOut'}
            onClick={() => void run('signOut', undefined, 'Signed out and cleared credentials from Windows Credential Manager.', true)}>
            Sign out
          </Button>
        </>
      )}
      {cleanupPending && <Button disabled={!!busy} busy={busy === 'reconcile'}
        onClick={() => void run('reconcile', { manualCleanupConfirmed: false }, undefined, true)}>
        Reconcile cleanup
      </Button>}
    </div>

    {signInPending && (
      <Card
        title="Finish Google sign-in"
        description={view?.signIn?.message || 'Google sign-in opened in your browser (check your taskbar if it opened behind Studio). Paste the one-time code below.'}
      >
        <div className="dw-stack">
          <Field label="Google authorization code" hint="Piped straight to Google's CLI and never saved or logged by this add-on.">
            <Input
              type="password"
              value={authCode}
              onChange={event => setAuthCode(event.target.value)}
              placeholder="Paste Google authorization code"
              autoComplete="off"
            />
          </Field>
          <div className="dw-row">
            <Button variant="primary" disabled={!!busy || !authCode.trim()} busy={busy === 'completeSignIn'}
              onClick={() => void completeSignIn()}>
              Complete sign-in
            </Button>
            <Button disabled={!!busy} onClick={() => void run('openSignInBrowser')}>Open browser again</Button>
            <Button disabled={!!busy} onClick={() => { setAuthCode(''); void run('cancelSignIn'); }}>Cancel</Button>
          </div>
        </div>
      </Card>
    )}

    <Disclosure title="Colab session limits, chat model & ML workloads">
      <div className="dw-stack">
        <p className="dw-muted">
          Live gameplay inference and Xbox audio always stay local.
        </p>
        <div className="dw-grid-2">
          <Field label="Approved open-weight chat model">
            <Select value={chatModel} onValueChange={setChatModel}>
              {chatModels.map(m => <SelectOption key={m} value={m}>{m}</SelectOption>)}
            </Select>
          </Field>
          <Field label="Accelerator">
            <Select value={accelerator} onValueChange={setAccelerator}>
              {accelerators.map(item => <SelectOption key={item} value={item}>{item}</SelectOption>)}
            </Select>
          </Field>
        </div>
        <div className="dw-grid-2">
          <Field label="Session unit ceiling">
            <Input type="number" min={0.1} step="0.5" value={ceiling} onChange={event => setCeiling(event.target.value)} />
          </Field>
          <Field label="Reserve units">
            <Input type="number" min={0} step="1" value={reserve} onChange={event => setReserve(event.target.value)} />
          </Field>
        </div>
        <div className="dw-grid-2">
          <Field label="Max session duration (minutes)">
            <Input type="number" min={1} max={1440} value={maxMinutes} onChange={event => setMaxMinutes(event.target.value)} />
          </Field>
          <Field label="Idle reuse window (minutes, 0 stops after job)">
            <Input type="number" min={0} max={10} value={reuseMinutes} onChange={event => setReuseMinutes(event.target.value)} />
          </Field>
        </div>
        <Field label="Marketplace root (for local audits & recipes)">
          <Input value={marketplaceRoot} onChange={event => setMarketplaceRoot(event.target.value)} />
        </Field>
        <div className="dw-stack">
          <p className="dw-muted">Eligible ML training workloads</p>
          {mlWorkloads.map(item => (
            <Toggle
              key={item.id}
              checked={workloads.includes(item.id)}
              onChange={checked => setWorkloads(prev => checked ? Array.from(new Set([...prev, item.id])) : prev.filter(x => x !== item.id))}
              label={item.label}
            />
          ))}
        </div>
        <div className="dw-row">
          <Button variant="primary" busy={busy === 'saveConfig'} disabled={!!busy} onClick={() => void saveConfig()}>
            Save Colab settings
          </Button>
          <Button disabled={!!busy} busy={busy === 'checkCli'} onClick={() => void run('checkCli')}>
            Check CLI
          </Button>
        </div>
      </div>
    </Disclosure>
  </div>;
}
