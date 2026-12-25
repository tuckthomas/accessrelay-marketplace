import {
  React, Badge, Button, Card, EmptyState, Field, Input, Notice, Select, SelectOption, StatusText,
  useEffect, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';

type Workflow = { plugin: string; name: string; path: string };

export function VisionTrainingPanel({
  command,
  subscribe,
}: {
  command: SidebarPageProps['command'];
  subscribe: SidebarPageProps['subscribe'];
}) {
  const [workflows, setWorkflows] = useState<Workflow[]>([]);
  const [selected, setSelected] = useState('');
  const [extraArgs, setExtraArgs] = useState('');
  const [running, setRunning] = useState(false);
  const [output, setOutput] = useState('');
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');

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

  useEffect(() => { void discover(); }, []);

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
    });
  }, [subscribe]);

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

  return <Card
    title="Vision model training"
    description="Discover and run offline vision dataset auditing, training, evaluation, and experiment scripts inside your Marketplace workspace."
    actions={<div className="dw-row">
      <Button disabled={running} onClick={() => void discover()}>Refresh scripts</Button>
      {running && <Button variant="danger" onClick={() => void command('jobCancel')}>Cancel job</Button>}
    </div>}>
    <div className="dw-stack">
      {error && <Notice tone="danger">{error}</Notice>}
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
    </div>
  </Card>;
}
