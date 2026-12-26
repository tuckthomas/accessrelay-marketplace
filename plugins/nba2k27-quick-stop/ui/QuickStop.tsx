import {
  React, useEffect, useState, Badge, Button, Card, DirtyFormFooter, Field,
  Notice, Select, SelectOption, Slider, StatusText, useUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { moves, settings, type QuickStopMove } from './quickStopScripts.js';

type Controller = NonNullable<VisionWorkspaceProps['controller']>;
type Page = { controller: Controller; status?: any; settings?: any };
const defaults: Record<string, number> = Object.fromEntries(settings.map(item => [item.id, item.default]));
const text = (e: unknown) => e instanceof Error ? e.message : String(e);

function describeSequence(move: QuickStopMove, values: Record<string, number>): { summary: string; totalMs: number } {
  const flickMs = values['flick-ms'];
  const l2TapMs = values['l2-tap-ms'];
  const settleMs = values['settle-ms'];
  const settlePart = settleMs > 0 ? ` → Settle ${settleMs} ms` : '';
  if (move.mode === 'auto') {
    return {
      summary: `Kill RT & LS → RS flick ${flickMs} ms${settlePart}`,
      totalMs: flickMs + settleMs,
    };
  }
  return {
    summary: `Kill RT & LS → L2 tap ${l2TapMs} ms${settlePart}`,
    totalMs: l2TapMs + settleMs,
  };
}

export function QuickStop({ controller, ...page }: Partial<Page>) {
  const profile = controller?.state?.activeProfile;
  if (!controller || !profile) {
    return <Card title="Quick Stop"><p className="subtle">Choose a controller profile in Studio first.</p></Card>;
  }
  return <QuickStopEditor key={profile.id} controller={controller} profile={profile} {...page} />;
}

/** Quick-stop scripts are assigned on Studio's Controller -> Button mapping page. This page tunes their timings. */
function QuickStopEditor({ controller, profile, status: vision }: Page & { profile: any }) {
  const { state, status, command } = controller;
  const bindings: any[] = profile.bindings || [];
  const scripts: any[] = profile.luaScripts || [];
  const managed = (id: string) => moves.some(move => move.id === id);
  const [loaded, setLoaded] = useState<{ tuning: Record<string, number> } | null>(null);
  const [changes, setChanges] = useState<Record<string, number>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');

  const usesMove = (script: any, move: QuickStopMove) => script?.id === move.id ||
    script?.addOnSteps?.some((step: any) => step.pluginId === 'nba2k27-quick-stop' && step.actionId === move.file);
  const present = [...scripts.filter(script => managed(script.id)),
    ...scripts.filter(script => !managed(script.id) && moves.some(move => usesMove(script, move)))].map(script => script.id);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    const first = present[0];
    if (!first) { setLoaded({ tuning: {} }); return () => { current = false; }; }
    command('luaGet', { id: first }).then(found => {
      if (!current) return;
      setLoaded({ tuning: found?.tuning ?? {} });
    }, e => { if (current) setError(text(e)); });
    return () => { current = false; };
  }, [present.join(), attempt]);

  const controls: any[] = state.controls || [];
  const controlLabel = (id: string): string => controls.find(control => control.id === id)?.label ?? id;
  const buttonsFor = (id: string) => bindings
    .filter(item => item.enabled !== false && item.script === 'lua' && moves.some(move => move.id === id && usesMove(scripts.find(script => script.id === item.luaScriptId), move)))
    .map(item => controlLabel(item.control));

  const values = { ...defaults, ...loaded?.tuning, ...changes };
  const dirty = settings.some(item => values[item.id] !== (loaded?.tuning[item.id] ?? item.default));
  useUnsavedChanges(dirty);

  const recording = status?.recording || {};
  const loading = !loaded;
  const locked = busy || loading && present.length > 0 || !!status?.training || !!recording.isRecording || !!recording.pending;
  const inUse = present.length > 0;

  async function save() {
    setBusy(true); setError(''); setMessage('');
    try {
      for (const id of present) {
        const script = await command('luaGet', { id });
        await command('luaSave', { script: { ...script, tuning: { ...script.tuning, ...values } } });
      }
      setLoaded({ tuning: values });
      setChanges({});
      setMessage('Quick stop timings saved to “' + profile.name + '”.');
    } catch (e) { setError(text(e)); }
    finally { setBusy(false); }
  }

  return <div className="page-stack quick-stop-page">
    <Notice tone="warning" announce={false}>
      2K bans accounts for scripts that change your input, and names no exception for any mode. Quick Stop is made for offline play. Tune the micro-timings in Practice before relying on them.
    </Notice>

    <Notice tone="info" announce={false}>
      Assign Auto Quick Stop or L2 / LT Quick Stop to any button or paddle on Studio’s Controller → Button mapping page.
    </Notice>

    <Card title="Quick stops" description={`Current Controller assignments in profile “${profile.name}”.`}>
      <div className="quick-stop-mode-grid">
        {moves.map(move => {
          const assigned = buttonsFor(move.id);
          const { summary, totalMs } = describeSequence(move, values);
          return <div key={move.id} className="quick-stop-mode-card">
            <div className="quick-stop-mode-head">
              <strong>{move.label}</strong>
              <div className="quick-stop-mode-badges">
                {assigned.length > 0
                  ? assigned.map(name => <Badge key={name} tone="success">{name}</Badge>)
                  : <Badge tone="neutral">Assign on Controller page</Badge>}
              </div>
            </div>
            <p className="quick-stop-mode-desc">{move.hint}</p>
            <p className="quick-stop-sequence">{summary}</p>
            <p className="quick-stop-duration">{`~${totalMs} ms total`}</p>
          </div>;
        })}
      </div>
    </Card>

    <Card title="Timing settings" description="Shared micro-timings for the quick-stop scripts in this controller profile.">
      <div className="stack">
        {!inUse && <StatusText>Assign a Quick Stop action in Controller or save a macro with it in Script Builder to tune timings.</StatusText>}
        <div className="form-grid">
          {settings.map(item => <Field key={item.id} label={item.label} valueText={item.choices ? undefined : `${values[item.id]} ms`}>
            {item.choices
              ? <Select value={values[item.id]} disabled={locked || !inUse} onValueChange={value => { setMessage(''); setChanges({ ...changes, [item.id]: Number(value) }); }}>
                  {item.choices.map(choice => <SelectOption key={choice.value} value={choice.value}>{choice.label}</SelectOption>)}
                </Select>
              : <Slider min={item.minimum} max={item.maximum} step={item.step} value={values[item.id]} disabled={locked || !inUse}
                  onChange={event => { setMessage(''); setChanges({ ...changes, [item.id]: Number(event.target.value) }); }} />}
          </Field>)}
        </div>
        {dirty && vision?.output?.armed && <StatusText tone="warning">Saving turns Auto-assistance off. Turn it back on in Shot meter.</StatusText>}
        <DirtyFormFooter dirty={dirty} busy={busy} disabled={locked || !inUse} saveLabel="Save timings" error={error} message={message}
          extraActions={loading && !!error && <Button onClick={() => { setError(''); setAttempt(attempt + 1); }}>Try again</Button>}
          onDiscard={() => { setChanges({}); setMessage(''); setError(''); }} onSave={() => void save()} />
      </div>
    </Card>
  </div>;
}
