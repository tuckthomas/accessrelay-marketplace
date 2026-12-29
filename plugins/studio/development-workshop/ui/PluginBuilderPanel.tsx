import {
  React, Badge, Button, Card, Field, Input, Notice, Select, SelectOption, StatusText,
  useEffect, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';

export type MarketplacePluginSummary = { id: string; name: string; kind: string; hasUi: boolean };

export function PluginBuilderPanel({
  command,
  subscribe,
  plugins,
  onPluginsChanged,
}: {
  command: SidebarPageProps['command'];
  subscribe: SidebarPageProps['subscribe'];
  plugins: MarketplacePluginSummary[];
  onPluginsChanged: (next: MarketplacePluginSummary[]) => void;
}) {
  const [selectedId, setSelectedId] = useState(plugins[0]?.id ?? '');
  const [newId, setNewId] = useState('');
  const [newName, setNewName] = useState('');
  const [newGameTag, setNewGameTag] = useState('');
  const [running, setRunning] = useState(false);
  const [output, setOutput] = useState('');
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');

  useEffect(() => {
    if (!selectedId && plugins.length > 0) setSelectedId(plugins[0].id);
  }, [plugins, selectedId]);

  useEffect(() => {
    return subscribe(evt => {
      if (evt.type === 'job.output') {
        const data = evt.payload as { line?: string };
        if (data?.line) setOutput(prev => (prev ? prev + '\n' : '') + data.line);
      }
    });
  }, [subscribe]);

  async function runAction(label: string, action: string, args?: Record<string, unknown>) {
    setError('');
    setOutput('');
    setStatus(`Running ${label}…`);
    setRunning(true);
    try {
      const res = await command(action, args);
      if (Array.isArray(res?.plugins)) onPluginsChanged(res.plugins);
      if (res?.result) {
        setOutput(prev => prev || [res.result.stdout, res.result.stderr].filter(Boolean).join('\n'));
        setStatus(res.result.exitCode === 0 ? `${label} succeeded.` : `${label} exited with code ${res.result.exitCode}.`);
      } else if (res?.ui || res?.core || res?.vitest) {
        const summary = [
          res.ui ? `UI: exit ${res.ui.exitCode}` : '',
          res.core ? `Core tests: exit ${res.core.exitCode}` : '',
          res.vitest ? `Vitest: exit ${res.vitest.exitCode}` : '',
        ].filter(Boolean).join(' · ');
        setStatus(summary);
      } else {
        setStatus(`${label} complete.`);
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
      setStatus('');
    } finally {
      setRunning(false);
    }
  }

  return <div className="dw-stack">
    {error && <Notice tone="danger">{error}</Notice>}

    <Card title="Build, verify, package & install plugin"
      description="Runs build-ui.mjs, PluginVerification, Vitest, package_plugin.py, validate.py, and update-local-plugins.py sequentially."
      actions={running ? <Button variant="danger" onClick={() => void command('jobCancel')}>Cancel job</Button> : undefined}>
      <div className="dw-stack">
        <Field label="Target plugin">
          <Select value={selectedId} onValueChange={setSelectedId}>
            {plugins.map(p => <SelectOption key={p.id} value={p.id}>{`${p.name} (${p.id})`}</SelectOption>)}
          </Select>
        </Field>
        <div className="dw-row">
          <Button variant="primary" disabled={!selectedId || running} busy={running}
            onClick={() => void runAction('Build & verify', 'pluginBuildVerify', { id: selectedId })}>Build & verify</Button>
          <Button disabled={!selectedId || running}
            onClick={() => void runAction('Package plugin', 'pluginPackage', { id: selectedId, artifactsOnly: true })}>Package (artifacts)</Button>
          <Button disabled={running}
            onClick={() => void runAction('Validate catalog', 'pluginValidate')}>Validate catalog</Button>
          <Button disabled={!selectedId || running}
            onClick={() => void runAction('Install locally', 'pluginInstallLocal', { id: selectedId })}>Install locally</Button>
          {status && <Badge tone={running ? 'warning' : 'neutral'}>{status}</Badge>}
        </div>
        {status && <StatusText live>{status}</StatusText>}
        {output && <pre className="dw-pre">{output}</pre>}
      </div>
    </Card>

    <Card title="Scaffold new vision plugin" description="Creates a new plugin from templates/vision-plugin/ via tools/new_plugin.py.">
      <div className="dw-stack">
        <div className="dw-grid-3">
          <Field label="Plugin ID"><Input value={newId} onChange={e => setNewId(e.target.value)} placeholder="my-game-helper" /></Field>
          <Field label="Display name"><Input value={newName} onChange={e => setNewName(e.target.value)} placeholder="My Game Helper" /></Field>
          <Field label="Game tag"><Input value={newGameTag} onChange={e => setNewGameTag(e.target.value)} placeholder="my-game" /></Field>
        </div>
        <div className="dw-row">
          <Button variant="primary" disabled={running || !newId.trim() || !newName.trim() || !newGameTag.trim()}
            onClick={() => void runAction('Scaffold plugin', 'pluginScaffold', { id: newId.trim(), name: newName.trim(), gameTag: newGameTag.trim() })}>
            Scaffold plugin
          </Button>
        </div>
      </div>
    </Card>
  </div>;
}
