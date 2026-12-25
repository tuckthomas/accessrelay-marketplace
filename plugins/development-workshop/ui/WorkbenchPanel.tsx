import {
  React, Button, Card, ConfirmDialog, Field, Input, Notice, Select, SelectOption, StatusText,
  useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';

export function WorkbenchPanel({ command }: { command: SidebarPageProps['command'] }) {
  const [repo, setRepo] = useState<'studio' | 'marketplace'>('studio');
  const [searchQuery, setSearchQuery] = useState('');
  const [filePath, setFilePath] = useState('');
  const [output, setOutput] = useState('');
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState('');
  const [confirmRevert, setConfirmRevert] = useState(false);

  async function run(name: string, action: string, args: Record<string, unknown>, format: (res: any) => string) {
    setBusy(name);
    setError('');
    setStatus(`Running ${name}…`);
    try {
      const res = await command(action, args);
      setOutput(format(res));
      setStatus(`${name} complete.`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
      setStatus('');
    } finally {
      setBusy('');
    }
  }

  return <div className="dw-stack">
    {error && <Notice tone="danger">{error}</Notice>}

    <Card title="Repository, Git & verification workbench"
      description="Inspect files, search source code, check git status/diff, run verification suites, or trigger a local Studio rebuild.">
      <div className="dw-stack">
        <Field label="Repository">
          <Select value={repo} onValueChange={v => setRepo(v as 'studio' | 'marketplace')}>
            <SelectOption value="studio">AccessRelayStudio-Source</SelectOption>
            <SelectOption value="marketplace">AccessRelayMarketplace-Source</SelectOption>
          </Select>
        </Field>
        <div className="dw-row">
          <Button disabled={!!busy} busy={busy === 'git status'} onClick={() => void run('git status', 'workbenchGitStatus', { repo }, r => r.result?.stdout || r.result?.stderr || 'Clean')}>Git status</Button>
          <Button disabled={!!busy} busy={busy === 'git diff'} onClick={() => void run('git diff', 'workbenchGitDiff', { repo }, r => r.result?.stdout || 'No uncommitted diff.')}>Git diff</Button>
          <Button variant="danger" disabled={!!busy} onClick={() => setConfirmRevert(true)}>Revert changes…</Button>
        </div>

        <div className="dw-grid-2">
          <div className="dw-stack">
            <Field label="Search source files">
              <Input value={searchQuery} onChange={e => setSearchQuery(e.target.value)} placeholder="Symbol or text" />
            </Field>
            <Button disabled={!!busy || searchQuery.trim().length < 2}
              onClick={() => void run('search', 'workbenchSearch', { repo, query: searchQuery.trim() },
                r => (r.hits ?? []).map((h: any) => `${h.path}:${h.line}: ${h.text}`).join('\n') || 'No matches.')}>Search</Button>
          </div>
          <div className="dw-stack">
            <Field label="Read file (relative path)">
              <Input value={filePath} onChange={e => setFilePath(e.target.value)} placeholder="AGENTS.md" />
            </Field>
            <Button disabled={!!busy || !filePath.trim()}
              onClick={() => void run('read file', 'workbenchRead', { repo, path: filePath.trim() }, r => r.content || '')}>Read file</Button>
          </div>
        </div>

        <div className="dw-row">
          <Button disabled={!!busy} onClick={() => void run('ownership check', 'workbenchVerify', { target: 'ownership' }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n'))}>Check ownership</Button>
          <Button disabled={!!busy} onClick={() => void run('Studio verification', 'workbenchVerify', { target: 'core' }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n'))}>Run Studio verification</Button>
          <Button disabled={!!busy} onClick={() => void run('DesktopUi tests', 'workbenchVerify', { target: 'ui' }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n'))}>Run DesktopUi tests</Button>
          <Button variant="primary" disabled={!!busy} onClick={() => void run('Local rebuild', 'workbenchPublishLocal', {}, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n'))}>Rebuild Studio (-Local)</Button>
        </div>

        {status && <StatusText live>{status}</StatusText>}
        {output && <pre className="dw-pre">{output}</pre>}
      </div>
    </Card>

    <ConfirmDialog
      open={confirmRevert}
      title={`Revert uncommitted changes in ${repo}?`}
      confirmLabel="Revert changes"
      description={filePath.trim() ? `Reverts ${filePath.trim()} to HEAD.` : 'Runs git checkout -- . across the entire selected repository.'}
      onClose={() => setConfirmRevert(false)}
      onConfirm={() => {
        setConfirmRevert(false);
        void run('revert', 'workbenchRevert', { repo, path: filePath.trim() }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n') || 'Reverted.');
      }}
    />
  </div>;
}
