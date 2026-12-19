import { React, useState, Button, Card, Disclosure, Field, Icon, Notice, Select, SelectOption, humanize, type PageProps } from './host.js';

type Props = { command: PageProps['command']; variant?: string; id?: string; disabled?: boolean; onApplied?: () => Promise<void> };

export function Nba2K27SequenceTuning(props: Props) {
  return props.id
    ? <Disclosure title="NBA 2K27 feedback tuning"><FeedbackTuning {...props} /></Disclosure>
    : <Card title="Fine-tune from shot feedback" description="Optional manual tuning for NBA 2K27."><FeedbackTuning {...props} /></Card>;
}

function FeedbackTuning({ command, variant, id, disabled, onApplied }: Props) {
  const [timing, setTiming] = useState('none');
  const [tempo, setTempo] = useState('none');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');

  return <div className="stack">
    <div className="form-grid">
      <Field label="Timing feedback">
        <Select value={timing} onValueChange={setTiming}>
          {['none', 'early', 'slightlyEarly', 'excellent', 'slightlyLate', 'late'].map(value => (
            <SelectOption value={value} key={value}>{value === 'none' ? 'No adjustment' : humanize(value)}</SelectOption>
          ))}
        </Select>
      </Field>
      <Field label="Tempo feedback">
        <Select value={tempo} onValueChange={setTempo}>
          {['none', 'fast', 'slightlyFast', 'excellent', 'slightlySlow', 'slow'].map(value => (
            <SelectOption value={value} key={value}>{value === 'none' ? 'No adjustment' : humanize(value)}</SelectOption>
          ))}
        </Select>
      </Field>
    </div>
    <p className="subtle">Applies a small timing adjustment to this saved script. Feedback is a tuning hint, not a measured latency correction.</p>
    <div className="row">
      <Button busy={busy} disabled={disabled || (timing === 'none' && tempo === 'none')} onClick={async () => {
        setBusy(true); setMessage(''); setError('');
        try {
          await command('packAction', { action: 'feedback', id, variant, timingFeedback: timing, tempoFeedback: tempo });
          await onApplied?.();
          setMessage('Feedback adjustment applied to the saved script.');
        } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
        finally { setBusy(false); }
      }}>
        <Icon name="sliders" size={16} />Apply feedback adjustment
      </Button>
    </div>
    {error && <Notice tone="danger">{error}</Notice>}
    {message && <Notice tone="success">{message}</Notice>}
  </div>;
}
