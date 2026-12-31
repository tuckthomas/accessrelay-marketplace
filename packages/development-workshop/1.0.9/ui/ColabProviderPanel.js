import { React, Badge, Button, Card, Disclosure, Field, Input, KeyValueList, Notice, Select, SelectOption, StatusText, Toggle, useEffect, useState, } from './host.js';
const mlWorkloads = [
    { id: 'PolicyTraining', label: 'Autopilot ML policy training' },
    { id: 'PolicyExperiment', label: 'Autopilot ML policy experiments' },
    { id: 'VisionTraining', label: 'Vision model training' },
    { id: 'VisionExperiment', label: 'Vision experiments' },
];
const accelerators = ['T4', 'L4', 'A100', 'H100', 'G4'];
const stateTone = (state) => {
    if (state === 'Running')
        return 'success';
    if (state === 'CleanupUnconfirmed' || state === 'Stopping')
        return 'warning';
    return 'neutral';
};
export function ColabProviderPanel({ llmCommand, onStateChanged, }) {
    const [view, setView] = useState(null);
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
    const [workloads, setWorkloads] = useState([]);
    function applyState(next) {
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
    async function run(action, payload, okMessage, syncParent = false) {
        setBusy(action);
        setError('');
        setMessage('');
        try {
            const next = await llmCommand('providerAction', { id: 'google-colab', action, payload });
            if (next?.settings && next?.status)
                applyState(next);
            if (okMessage)
                setMessage(okMessage);
            if (syncParent)
                await onStateChanged();
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy('');
        }
    }
    useEffect(() => {
        void run('getState');
    }, []);
    // Refresh the local job monitor without resetting unsaved settings or making account queries.
    useEffect(() => {
        if (busy || !['Running', 'Starting', 'Stopping'].includes(view?.status.state ?? ''))
            return;
        let stopped = false;
        let timer;
        async function refresh() {
            try {
                const next = await llmCommand('providerAction', { id: 'google-colab', action: 'getState' });
                if (!stopped && next?.status) {
                    setView(prev => prev ? { ...prev, status: next.status } : prev);
                    if (next.status.state === 'Stopped')
                        await onStateChanged();
                }
            }
            catch {
                // The supervisor may be reconnecting. Keep the last confirmed state until the next read.
            }
            finally {
                if (!stopped)
                    timer = setTimeout(refresh, 3000);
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
        if (busy || !authCode.trim())
            return;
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
    return React.createElement("div", { className: "dw-stack dw-colab-panel" },
        React.createElement(Notice, null, "Uses existing Colab units only. No automatic purchases. Hourly usage rate is account-wide, so other active notebooks affect estimates."),
        busy === 'beginSignIn' && (React.createElement(Notice, null, "Starting Google sign-in\u2026 (first use sets up the pinned Colab CLI, then opens your browser).")),
        error && React.createElement(Notice, { tone: "danger" }, error),
        st?.lastError && React.createElement(Notice, { tone: "warning" }, `Last status: ${st.lastError}`),
        cleanupPending && React.createElement(Notice, { tone: "danger" }, st?.cleanupInstructions || 'Previous session cleanup is unconfirmed. Reconcile before starting another runtime.'),
        message && React.createElement(StatusText, { live: true }, message),
        st?.backgroundTraining && st.jobState === 'Running' && (React.createElement(Notice, null, "Training continues if Studio closes. Keep this PC awake. Return to Vision Training to check progress or cancel.")),
        React.createElement("div", { className: "dw-row" },
            React.createElement(Badge, { tone: localOnly ? 'neutral' : stateTone(st?.state) }, localOnly ? 'Local only' : st?.state ?? 'Disconnected'),
            React.createElement(Badge, { tone: "neutral" }, view?.cli?.installed ? `CLI ${view.cliPin} ready` : `Native Windows · CLI ${view?.cliPin ?? '0.8.1'}`),
            signedIn && React.createElement(StatusText, null, view?.settings.subscriberEmailLabel)),
        React.createElement(KeyValueList, { items: [
                { label: 'Observed balance', value: usage ? `${usage.balance} compute units` : 'Unavailable' },
                { label: 'Account-wide rate', value: usage ? `${usage.unitsPerHour} CU/hr` : 'Unavailable' },
                ...(typeof st?.estimatedAccountHours === 'number'
                    ? [{ label: 'Estimated account hours', value: `${st.estimatedAccountHours.toFixed(1)} hr (estimate)` }]
                    : []),
                { label: 'Selected accelerator', value: view?.settings.accelerator || 'T4' },
                { label: 'Chat model', value: view?.settings.chatModel || chatModels[0] },
                { label: 'Cleanup state', value: st?.cleanup || 'None' },
            ] }),
        React.createElement("div", { className: "dw-row" },
            !signedIn ? (React.createElement(Button, { variant: "primary", disabled: !!busy, busy: busy === 'beginSignIn', onClick: () => void run('beginSignIn') }, "Sign in with Google")) : (React.createElement(React.Fragment, null,
                React.createElement(Button, { variant: localOnly ? 'primary' : 'secondary', disabled: !!busy, onClick: () => void run('localOnly', { enabled: !localOnly }, !localOnly ? 'Switched to local-only mode.' : 'Remote opt-in unlocked.', true) }, localOnly ? 'Keep local only (on)' : 'Switch to local only'),
                React.createElement(Button, { disabled: !!busy || !canConnect, busy: busy === 'refresh', onClick: () => void run('refresh', undefined, 'Balance refreshed.', true) }, "Refresh balance"),
                React.createElement(Button, { variant: "primary", disabled: !!busy || !canConnect || isRunning || cleanupPending, busy: busy === 'start', onClick: () => void run('start', undefined, undefined, true) }, "Start session"),
                React.createElement(Button, { variant: "danger", disabled: !!busy || !isRunning, busy: busy === 'stop', onClick: () => void run('stop', undefined, 'Stop requested.', true) }, "Stop session"),
                React.createElement(Button, { disabled: !!busy, busy: busy === 'signOut', onClick: () => void run('signOut', undefined, 'Signed out and cleared credentials from Windows Credential Manager.', true) }, "Sign out"))),
            cleanupPending && React.createElement(Button, { disabled: !!busy, busy: busy === 'reconcile', onClick: () => void run('reconcile', { manualCleanupConfirmed: false }, undefined, true) }, "Reconcile cleanup")),
        signInPending && (React.createElement(Card, { title: "Finish Google sign-in", description: view?.signIn?.message || 'Google sign-in opened in your browser (check your taskbar if it opened behind Studio). Paste the one-time code below.' },
            React.createElement("div", { className: "dw-stack" },
                React.createElement(Field, { label: "Google authorization code", hint: "Piped straight to Google's CLI and never saved or logged by this add-on." },
                    React.createElement(Input, { type: "password", value: authCode, onChange: event => setAuthCode(event.target.value), placeholder: "Paste Google authorization code", autoComplete: "off" })),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { variant: "primary", disabled: !!busy || !authCode.trim(), busy: busy === 'completeSignIn', onClick: () => void completeSignIn() }, "Complete sign-in"),
                    React.createElement(Button, { disabled: !!busy, onClick: () => void run('openSignInBrowser') }, "Open browser again"),
                    React.createElement(Button, { disabled: !!busy, onClick: () => { setAuthCode(''); void run('cancelSignIn'); } }, "Cancel"))))),
        React.createElement(Disclosure, { title: "Colab session limits, chat model & ML workloads" },
            React.createElement("div", { className: "dw-stack" },
                React.createElement("p", { className: "dw-muted" }, "Live gameplay inference and Xbox audio always stay local."),
                React.createElement("div", { className: "dw-grid-2" },
                    React.createElement(Field, { label: "Approved open-weight chat model" },
                        React.createElement(Select, { value: chatModel, onValueChange: setChatModel }, chatModels.map(m => React.createElement(SelectOption, { key: m, value: m }, m)))),
                    React.createElement(Field, { label: "Accelerator" },
                        React.createElement(Select, { value: accelerator, onValueChange: setAccelerator }, accelerators.map(item => React.createElement(SelectOption, { key: item, value: item }, item))))),
                React.createElement("div", { className: "dw-grid-2" },
                    React.createElement(Field, { label: "Session unit ceiling" },
                        React.createElement(Input, { type: "number", min: 0.1, step: "0.5", value: ceiling, onChange: event => setCeiling(event.target.value) })),
                    React.createElement(Field, { label: "Reserve units" },
                        React.createElement(Input, { type: "number", min: 0, step: "1", value: reserve, onChange: event => setReserve(event.target.value) }))),
                React.createElement("div", { className: "dw-grid-2" },
                    React.createElement(Field, { label: "Max session duration (minutes)" },
                        React.createElement(Input, { type: "number", min: 1, max: 1440, value: maxMinutes, onChange: event => setMaxMinutes(event.target.value) })),
                    React.createElement(Field, { label: "Idle reuse window (minutes, 0 stops after job)" },
                        React.createElement(Input, { type: "number", min: 0, max: 10, value: reuseMinutes, onChange: event => setReuseMinutes(event.target.value) }))),
                React.createElement(Field, { label: "Marketplace root (for local audits & recipes)" },
                    React.createElement(Input, { value: marketplaceRoot, onChange: event => setMarketplaceRoot(event.target.value) })),
                React.createElement("div", { className: "dw-stack" },
                    React.createElement("p", { className: "dw-muted" }, "Eligible ML training workloads"),
                    mlWorkloads.map(item => (React.createElement(Toggle, { key: item.id, checked: workloads.includes(item.id), onChange: checked => setWorkloads(prev => checked ? Array.from(new Set([...prev, item.id])) : prev.filter(x => x !== item.id)), label: item.label })))),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { variant: "primary", busy: busy === 'saveConfig', disabled: !!busy, onClick: () => void saveConfig() }, "Save Colab settings"),
                    React.createElement(Button, { disabled: !!busy, busy: busy === 'checkCli', onClick: () => void run('checkCli') }, "Check CLI")))));
}
