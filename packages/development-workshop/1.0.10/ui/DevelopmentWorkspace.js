import { React, Badge, Button, Card, Field, Icon, Input, KeyValueList, Notice, Select, SelectOption, StatusText, Tabs, Toggle, useEffect, useState, } from './host.js';
import { pluginStyles } from './pluginStyles.js';
import { AgentChatPanel } from './AgentChatPanel.js';
import { ColabProviderPanel } from './ColabProviderPanel.js';
import { VisionTrainingPanel } from './VisionTrainingPanel.js';
import { DatasetStudioPanel } from './DatasetStudioPanel.js';
import { PluginBuilderPanel } from './PluginBuilderPanel.js';
import { WorkbenchPanel } from './WorkbenchPanel.js';
const tabs = [
    { id: 'chat', label: 'Agent Chat' },
    { id: 'datasets', label: 'Datasets' },
    { id: 'vision', label: 'Vision Training' },
    { id: 'plugins', label: 'Plugin Builder' },
    { id: 'workbench', label: 'Workbench' },
    { id: 'setup', label: 'Setup' },
];
export function DevelopmentWorkspace({ command, subscribe, llmCommand, openMarketplaceCategory, openSettings, }) {
    const [tab, setTab] = useState('chat');
    const [state, setState] = useState(null);
    const [providerId, setProviderId] = useState('');
    const [studioRoot, setStudioRoot] = useState('');
    const [marketplaceRoot, setMarketplaceRoot] = useState('');
    const [pythonExe, setPythonExe] = useState('');
    const [approvalMode, setApprovalMode] = useState('review');
    const [plugins, setPlugins] = useState([]);
    const [error, setError] = useState('');
    const [message, setMessage] = useState('');
    const [saving, setSaving] = useState(false);
    const [modelBusy, setModelBusy] = useState(null);
    async function load() {
        setError('');
        try {
            const next = await command('getState');
            setState(next);
            setProviderId(next.llm?.activeProviderId || next.llm?.providers?.[0]?.id || '');
            setStudioRoot(next.settings?.studioRoot || '');
            setMarketplaceRoot(next.settings?.marketplaceRoot || '');
            setPythonExe(next.settings?.pythonExecutable || '');
            setApprovalMode(next.settings?.approvalMode === 'auto' ? 'auto' : 'review');
            setPlugins(next.plugins || []);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
    }
    useEffect(() => { void load(); }, []);
    async function selectProvider(id) {
        setProviderId(id);
        try {
            await llmCommand('setActive', { id });
            await load();
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
    }
    async function startLocalModel() {
        setModelBusy('starting');
        setError('');
        setMessage('');
        try {
            await llmCommand('loadLocal', { id: providerId });
            await load();
            setMessage('Local model loaded into memory.');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setModelBusy(null);
        }
    }
    async function stopLocalModel() {
        setModelBusy('stopping');
        setError('');
        setMessage('');
        try {
            await llmCommand('unloadLocal');
            await load();
            setMessage('Local model unloaded from memory.');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setModelBusy(null);
        }
    }
    async function saveSettings(nextApproval) {
        setSaving(true);
        setError('');
        setMessage('');
        try {
            const mode = nextApproval ?? approvalMode;
            const res = await command('saveSettings', {
                studioRoot: studioRoot.trim(),
                marketplaceRoot: marketplaceRoot.trim(),
                pythonExecutable: pythonExe.trim(),
                approvalMode: mode,
            });
            setApprovalMode(mode);
            setState(prev => prev ? { ...prev, settings: res.settings, paths: res.paths } : prev);
            setMessage('Workspace settings saved.');
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setSaving(false);
        }
    }
    const activeProvider = state?.llm?.providers?.find(p => p.id === providerId) ?? state?.llm?.providers?.[0];
    const isLocalProvider = activeProvider?.kind === 'localGguf';
    const localLoaded = Boolean(state?.llm?.loadedLocalModelName) || state?.llm?.serverState === 'running';
    return React.createElement("div", { className: "dw-root" },
        React.createElement("style", null, pluginStyles),
        React.createElement(Card, { title: "Development Workshop", description: "Collaborate with a local GGUF LLM or cloud AI provider to build plugins, train vision models, and verify Studio.", actions: React.createElement("div", { className: "dw-row" },
                React.createElement(Button, { onClick: () => openMarketplaceCategory('llm-models') },
                    React.createElement(Icon, { name: "download", size: 16 }),
                    "Language models"),
                React.createElement(Button, { onClick: () => openSettings('ai') },
                    React.createElement(Icon, { name: "settings", size: 16 }),
                    "Provider settings")) },
            React.createElement("div", { className: "dw-stack" },
                error && React.createElement(Notice, { tone: "danger" }, error),
                message && React.createElement(Notice, { tone: "success" }, message),
                !state ? React.createElement("p", { role: "status" }, "Loading Development Workshop\u2026") : (React.createElement("div", { className: "dw-grid-2" },
                    React.createElement(Field, { label: "Active AI provider" },
                        React.createElement(Select, { value: providerId, onValueChange: v => void selectProvider(v) }, state.llm.providers.map(p => (React.createElement(SelectOption, { key: p.id, value: p.id }, `${p.name}${p.model ? ` (${p.model})` : ''}`))))),
                    React.createElement("div", { className: "dw-stack" },
                        React.createElement(StatusText, { tone: activeProvider?.available ? 'success' : 'muted' }, activeProvider?.statusMessage || (activeProvider ? `Context: ${activeProvider.contextLength.toLocaleString()} tokens` : 'No provider configured')),
                        React.createElement("div", { className: "dw-row" },
                            React.createElement(Badge, { tone: state.paths.studioValid ? 'success' : 'warning' }, state.paths.studioValid ? 'Studio repo ready' : 'Studio repo missing'),
                            React.createElement(Badge, { tone: state.paths.marketplaceValid ? 'success' : 'warning' }, state.paths.marketplaceValid ? 'Marketplace repo ready' : 'Marketplace repo missing'),
                            isLocalProvider && (React.createElement(Badge, { tone: localLoaded ? 'mint' : 'neutral' }, localLoaded ? `Loaded: ${state.llm.loadedLocalModelName || 'Local model'}` : 'Not loaded')),
                            isLocalProvider && (React.createElement(React.Fragment, null,
                                React.createElement(Button, { variant: "primary", busy: modelBusy === 'starting', disabled: !activeProvider?.available || localLoaded || modelBusy !== null, onClick: () => void startLocalModel() }, "Start"),
                                React.createElement(Button, { variant: "danger", busy: modelBusy === 'stopping', disabled: !localLoaded || modelBusy !== null, onClick: () => void stopLocalModel() }, "Stop"))))))),
                state && activeProvider?.kind === 'localGguf' && state.llm.vramWarning && (React.createElement(Notice, { tone: "warning" }, state.llm.vramWarning)),
                state && activeProvider?.id === 'google-colab' && (React.createElement(ColabProviderPanel, { llmCommand: llmCommand, onStateChanged: load })))),
        React.createElement(Tabs, { ariaLabel: "Development Workshop sections", value: tab, onChange: v => setTab(v), items: tabs }),
        state && tab === 'chat' && (React.createElement(AgentChatPanel, { command: command, subscribe: subscribe, activeProviderId: providerId, approvalMode: approvalMode, initialTranscript: state.transcript, initialApproval: state.pendingApproval })),
        state && tab === 'datasets' && (React.createElement(DatasetStudioPanel, { command: command })),
        state && tab === 'vision' && (React.createElement(VisionTrainingPanel, { command: command, subscribe: subscribe, colabInstalled: state.llm.providers.some(p => p.id === 'google-colab'), llmCommand: llmCommand })),
        state && tab === 'plugins' && (React.createElement(PluginBuilderPanel, { command: command, subscribe: subscribe, plugins: plugins, onPluginsChanged: setPlugins })),
        state && tab === 'workbench' && (React.createElement(WorkbenchPanel, { command: command })),
        state && tab === 'setup' && (React.createElement(Card, { title: "Workspace paths & approval policy", description: "All file reads, patches, and commands are restricted to these configured repositories." },
            React.createElement("div", { className: "dw-stack" },
                React.createElement(Field, { label: "AccessRelayStudio-Source path" },
                    React.createElement(Input, { value: studioRoot, onChange: e => setStudioRoot(e.target.value), placeholder: "M:\\...\\AccessRelayStudio-Source" })),
                React.createElement(Field, { label: "AccessRelayMarketplace-Source path" },
                    React.createElement(Input, { value: marketplaceRoot, onChange: e => setMarketplaceRoot(e.target.value), placeholder: "M:\\...\\AccessRelayMarketplace-Source" })),
                React.createElement(Field, { label: "Python executable (optional)" },
                    React.createElement(Input, { value: pythonExe, onChange: e => setPythonExe(e.target.value), placeholder: "python" })),
                React.createElement(Toggle, { label: "Auto-apply edits and commands within workspace", description: "When off, the agent pauses and shows a unified diff or command preview for approval before making changes.", checked: approvalMode === 'auto', onChange: checked => { void saveSettings(checked ? 'auto' : 'review'); } }),
                React.createElement(KeyValueList, { items: [
                        { label: 'Studio AGENTS.md', value: state.paths.studioAgentsLoaded ? 'Loaded' : 'Not found' },
                        { label: 'Marketplace AGENTS.md', value: state.paths.marketplaceAgentsLoaded ? 'Loaded' : 'Not found' },
                        { label: 'create-vision-plugin SKILL.md', value: state.paths.skillLoaded ? 'Loaded' : 'Not found' },
                    ] }),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { variant: "primary", busy: saving, onClick: () => void saveSettings() }, "Save workspace settings"),
                    React.createElement(Button, { disabled: saving, onClick: () => void load() }, "Reload state"))))));
}
