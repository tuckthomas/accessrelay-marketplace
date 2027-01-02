import {
  React, Badge, Button, Card, Field, Icon, Input, KeyValueList, Notice, Select, SelectOption,
  StatusText, Tabs, Toggle, useEffect, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';
import { pluginStyles } from './pluginStyles.js';
import { AgentChatPanel, type ApprovalItem, type ChatItem } from './AgentChatPanel.js';
import { ColabProviderPanel } from './ColabProviderPanel.js';
import { VisionTrainingPanel } from './VisionTrainingPanel.js';
import { DatasetStudioPanel } from './DatasetStudioPanel.js';
import { PluginBuilderPanel, type MarketplacePluginSummary } from './PluginBuilderPanel.js';
import { WorkbenchPanel } from './WorkbenchPanel.js';

type WorkshopTab = 'chat' | 'datasets' | 'vision' | 'plugins' | 'workbench' | 'setup';
type ProviderItem = {
  id: string;
  name: string;
  kind: string;
  model: string;
  localModelId: string;
  contextLength: number;
  isActive: boolean;
  available: boolean;
  statusMessage?: string | null;
};

type WorkshopState = {
  settings: { studioRoot: string; marketplaceRoot: string; pythonExecutable: string; approvalMode: string };
  paths: {
    studioValid: boolean;
    marketplaceValid: boolean;
    studioRoot: string;
    marketplaceRoot: string;
    pythonExecutable: string;
    skillLoaded: boolean;
    studioAgentsLoaded: boolean;
    marketplaceAgentsLoaded: boolean;
  };
  llm: {
    activeProviderId: string;
    providers: ProviderItem[];
    localModels: { id: string; name: string }[];
    loadedLocalModelId?: string | null;
    loadedLocalModelName?: string | null;
    serverState?: string | null;
    vramWarning?: string | null;
  };
  transcript: ChatItem[];
  pendingApproval: ApprovalItem | null;
  plugins: MarketplacePluginSummary[];
};

const tabs = [
  { id: 'chat', label: 'Agent Chat' },
  { id: 'datasets', label: 'Datasets' },
  { id: 'vision', label: 'Vision Training' },
  { id: 'plugins', label: 'Plugin Builder' },
  { id: 'workbench', label: 'Workbench' },
  { id: 'setup', label: 'Setup' },
];

export function DevelopmentWorkspace({
  command,
  subscribe,
  llmCommand,
  openMarketplaceCategory,
  openSettings,
}: SidebarPageProps) {
  const [tab, setTab] = useState<WorkshopTab>('chat');
  const [state, setState] = useState<WorkshopState | null>(null);
  const [providerId, setProviderId] = useState('');
  const [studioRoot, setStudioRoot] = useState('');
  const [marketplaceRoot, setMarketplaceRoot] = useState('');
  const [pythonExe, setPythonExe] = useState('');
  const [approvalMode, setApprovalMode] = useState<'review' | 'auto'>('review');
  const [plugins, setPlugins] = useState<MarketplacePluginSummary[]>([]);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [saving, setSaving] = useState(false);
  const [modelBusy, setModelBusy] = useState<'starting' | 'stopping' | null>(null);

  async function load() {
    setError('');
    try {
      const next = await command('getState') as WorkshopState;
      setState(next);
      setProviderId(next.llm?.activeProviderId || next.llm?.providers?.[0]?.id || '');
      setStudioRoot(next.settings?.studioRoot || '');
      setMarketplaceRoot(next.settings?.marketplaceRoot || '');
      setPythonExe(next.settings?.pythonExecutable || '');
      setApprovalMode(next.settings?.approvalMode === 'auto' ? 'auto' : 'review');
      setPlugins(next.plugins || []);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    }
  }

  useEffect(() => { void load(); }, []);

  async function selectProvider(id: string) {
    setProviderId(id);
    try {
      await llmCommand('setActive', { id });
      await load();
    } catch (reason) {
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
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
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
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setModelBusy(null);
    }
  }

  async function saveSettings(nextApproval?: 'review' | 'auto') {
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
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setSaving(false);
    }
  }

  const activeProvider = state?.llm?.providers?.find(p => p.id === providerId) ?? state?.llm?.providers?.[0];
  const isLocalProvider = activeProvider?.kind === 'localGguf';
  const localLoaded = Boolean(state?.llm?.loadedLocalModelName) || state?.llm?.serverState === 'running';

  return <div className="dw-root">
    <style>{pluginStyles}</style>

    <Card
      title="Development Workshop"
      description="Collaborate with a local GGUF LLM or cloud AI provider to build plugins, train vision models, and verify Studio."
      actions={<div className="dw-row">
        <Button onClick={() => openMarketplaceCategory('llm-models')}>
          <Icon name="download" size={16} />Language models
        </Button>
        <Button onClick={() => openSettings('ai')}>
          <Icon name="settings" size={16} />Provider settings
        </Button>
      </div>}
    >
      <div className="dw-stack">
        {error && <Notice tone="danger">{error}</Notice>}
        {message && <Notice tone="success">{message}</Notice>}

        {!state ? <p role="status">Loading Development Workshop…</p> : (
          <div className="dw-grid-2">
            <Field label="Active AI provider">
              <Select value={providerId} onValueChange={v => void selectProvider(v)}>
                {state.llm.providers.map(p => (
                  <SelectOption key={p.id} value={p.id}>
                    {`${p.name}${p.model ? ` (${p.model})` : ''}`}
                  </SelectOption>
                ))}
              </Select>
            </Field>
            <div className="dw-stack">
              <StatusText tone={activeProvider?.available ? 'success' : 'muted'}>
                {activeProvider?.statusMessage || (activeProvider ? `Context: ${activeProvider.contextLength.toLocaleString()} tokens` : 'No provider configured')}
              </StatusText>
              <div className="dw-row">
                <Badge tone={state.paths.studioValid ? 'success' : 'warning'}>
                  {state.paths.studioValid ? 'Studio repo ready' : 'Studio repo missing'}
                </Badge>
                <Badge tone={state.paths.marketplaceValid ? 'success' : 'warning'}>
                  {state.paths.marketplaceValid ? 'Marketplace repo ready' : 'Marketplace repo missing'}
                </Badge>
                {isLocalProvider && (
                  <Badge tone={localLoaded ? 'mint' : 'neutral'}>
                    {localLoaded ? `Loaded: ${state.llm.loadedLocalModelName || 'Local model'}` : 'Not loaded'}
                  </Badge>
                )}
                {isLocalProvider && (
                  <>
                    <Button variant="primary" busy={modelBusy === 'starting'}
                      disabled={!activeProvider?.available || localLoaded || modelBusy !== null}
                      onClick={() => void startLocalModel()}>Start</Button>
                    <Button variant="danger" busy={modelBusy === 'stopping'}
                      disabled={!localLoaded || modelBusy !== null}
                      onClick={() => void stopLocalModel()}>Stop</Button>
                  </>
                )}
              </div>
            </div>
          </div>
        )}
        {state && activeProvider?.kind === 'localGguf' && state.llm.vramWarning && (
          <Notice tone="warning">{state.llm.vramWarning}</Notice>
        )}
        {state && activeProvider?.id === 'google-colab' && (
          <ColabProviderPanel llmCommand={llmCommand} onStateChanged={load} />
        )}
      </div>
    </Card>

    <Tabs ariaLabel="Development Workshop sections" value={tab} onChange={v => setTab(v as WorkshopTab)} items={tabs} />

    {state && tab === 'chat' && (
      <AgentChatPanel
        command={command}
        subscribe={subscribe}
        activeProviderId={providerId}
        approvalMode={approvalMode}
        initialTranscript={state.transcript}
        initialApproval={state.pendingApproval}
      />
    )}
    {state && tab === 'datasets' && (
      <DatasetStudioPanel command={command} />
    )}
    {state && tab === 'vision' && (
      <VisionTrainingPanel
        command={command}
        subscribe={subscribe}
        colabInstalled={state.llm.providers.some(p => p.id === 'google-colab')}
        llmCommand={llmCommand}
      />
    )}
    {state && tab === 'plugins' && (
      <PluginBuilderPanel command={command} subscribe={subscribe} plugins={plugins} onPluginsChanged={setPlugins} />
    )}
    {state && tab === 'workbench' && (
      <WorkbenchPanel command={command} />
    )}
    {state && tab === 'setup' && (
      <Card title="Workspace paths & approval policy" description="All file reads, patches, and commands are restricted to these configured repositories.">
        <div className="dw-stack">
          <Field label="AccessRelayStudio-Source path">
            <Input value={studioRoot} onChange={e => setStudioRoot(e.target.value)} placeholder="M:\...\AccessRelayStudio-Source" />
          </Field>
          <Field label="AccessRelayMarketplace-Source path">
            <Input value={marketplaceRoot} onChange={e => setMarketplaceRoot(e.target.value)} placeholder="M:\...\AccessRelayMarketplace-Source" />
          </Field>
          <Field label="Python executable (optional)">
            <Input value={pythonExe} onChange={e => setPythonExe(e.target.value)} placeholder="python" />
          </Field>
          <Toggle
            label="Auto-apply edits and commands within workspace"
            description="When off, the agent pauses and shows a unified diff or command preview for approval before making changes."
            checked={approvalMode === 'auto'}
            onChange={checked => { void saveSettings(checked ? 'auto' : 'review'); }}
          />
          <KeyValueList items={[
            { label: 'Studio AGENTS.md', value: state.paths.studioAgentsLoaded ? 'Loaded' : 'Not found' },
            { label: 'Marketplace AGENTS.md', value: state.paths.marketplaceAgentsLoaded ? 'Loaded' : 'Not found' },
            { label: 'create-vision-plugin SKILL.md', value: state.paths.skillLoaded ? 'Loaded' : 'Not found' },
          ]} />
          <div className="dw-row">
            <Button variant="primary" busy={saving} onClick={() => void saveSettings()}>Save workspace settings</Button>
            <Button disabled={saving} onClick={() => void load()}>Reload state</Button>
          </div>
        </div>
      </Card>
    )}
  </div>;
}
