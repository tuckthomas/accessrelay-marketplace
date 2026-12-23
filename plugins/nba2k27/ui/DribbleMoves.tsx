import {
  React, useEffect, useState, Button, Card, DirtyFormFooter, Field, Notice, Select, SelectOption, Slider, StatusText,
  useUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { moves, settings, type DribbleMove } from './dribbleScripts.js';

type Controller = NonNullable<VisionWorkspaceProps['controller']>;
const defaults: Record<string, number> = Object.fromEntries(settings.map(item => [item.id, item.default]));

export function DribbleMoves({ controller }: { controller?: Controller }) {
  const profile = controller?.state?.activeProfile;
  if (!controller || !profile) return <Card title="Dribble moves"><p className="subtle">Choose a controller profile in Studio first.</p></Card>;
  return <MoveEditor key={profile.id} controller={controller} profile={profile} />;
}

/** Each move is an ordinary Lua script in the controller profile, under an ID that never changes. */
function MoveEditor({ controller, profile }: { controller: Controller; profile: any }) {
  const { state, status, command } = controller;
  const bindings: any[] = profile.bindings || [];
  const present = moves.filter(move => profile.luaScripts?.some((script: any) => script.id === move.id));
  const controlsOf = (move: DribbleMove): string[] => bindings.filter(item => item.script === 'lua' && item.luaScriptId === move.id).map(item => item.control);
  const [buttons, setButtons] = useState<Record<string, string>>({});
  const [changes, setChanges] = useState<Record<string, number>>({});
  const [saved, setSaved] = useState<Record<string, number> | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const buttonFor = (move: DribbleMove) => buttons[move.id] ?? controlsOf(move)[0] ?? '';
  const values = { ...defaults, ...saved, ...changes };
  const changed = moves.filter(move => buttonFor(move) !== (controlsOf(move)[0] ?? ''));
  const tuned = settings.some(item => values[item.id] !== (saved?.[item.id] ?? item.default));
  const dirty = changed.length > 0 || tuned;
  useUnsavedChanges(dirty);

  // All moves in a profile share their settings, so any one of them holds the saved values.
  const source = present[0]?.id;
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    if (!source) { setSaved(null); return; }
    let current = true;
    command('luaGet', { id: source }).then(script => { if (current) { setSaved(script?.tuning ?? {}); setError(''); } },
      e => { if (current) setError(e instanceof Error ? e.message : String(e)); });
    return () => { current = false; };
  }, [source, attempt]);

  const loading = !!source && !saved;
  const recording = status?.recording || {};
  const locked = busy || loading || !!status?.training || !!recording.isRecording || !!recording.pending;
  const inUse = moves.some(move => buttonFor(move));
  const available = (move: DribbleMove) => (state.controls || []).filter((control: any) => {
    const binding = bindings.find(item => item.control === control.id);
    const free = !binding || binding.script === 'passthrough' || moves.some(item => item.id === binding.luaScriptId);
    return free && !moves.some(item => item !== move && buttonFor(item) === control.id);
  });

  async function save() {
    setBusy(true); setError(''); setMessage('');
    try {
      const removed = new Set<string>();
      // Free every button that changes hands before giving it to another move.
      for (const move of changed.filter(item => present.includes(item))) {
        if (!buttonFor(move) && (await command('luaGet', { id: move.id }))?.source === move.source) {
          await command('luaDelete', { id: move.id });
          removed.add(move.id);
        } else for (const control of controlsOf(move)) {
          await command('bindingSave', { control, script: 'passthrough', enabled: true, consume: false, luaScriptId: null });
        }
      }
      if (tuned) for (const move of present.filter(item => !removed.has(item.id))) {
        const script = await command('luaGet', { id: move.id });
        await command('luaSave', { script: { ...script, tuning: { ...script.tuning, ...values } } });
      }
      for (const move of changed.filter(item => buttonFor(item))) {
        if (!present.includes(move)) await command('luaSave', { script: { id: move.id, name: 'Dribble Moves · ' + move.label, source: move.source, tuning: values } });
        await command('bindingSave', { control: buttonFor(move), script: 'lua', enabled: true, consume: true, luaScriptId: move.id });
      }
      setSaved(values); setButtons({}); setChanges({});
      setMessage('Moves saved to “' + profile.name + '”.');
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  }

  return <div className="page-stack">
    <Notice tone="warning" announce={false}>
      2K bans accounts for scripts that change your input, and names no exception for any mode. These moves are made for offline play. Their timings have not been tried in the game yet, so adjust them in Practice.
    </Notice>
    <Card title="Dribble moves" description={`One button plays one move. Choose the buttons for controller profile “${profile.name}”.`}>
      <div className="stack">
        <StatusText>Buttons that already do something else in this profile are not listed.</StatusText>
        <div className="dribble-moves">
          {moves.map(move => <Field key={move.id} label={move.label} hint={move.hint}>
            <Select aria-label={'Button for ' + move.label} value={buttonFor(move)} disabled={locked}
              onValueChange={control => { setMessage(''); setButtons({ ...buttons, [move.id]: control }); }}>
              <SelectOption value="">Not used</SelectOption>
              {available(move).map((control: any) => <SelectOption key={control.id} value={control.id}>{control.label}</SelectOption>)}
            </Select>
          </Field>)}
        </div>
        <StatusText>{status?.outputActive && status?.scriptsEnabled ? 'Scripts are on.' : 'To play the moves, start the controller and turn on Run scripts in Controller.'}</StatusText>
      </div>
    </Card>
    <Card title="Move settings" description="Every move in this profile shares these settings.">
      <div className="stack">
        {!inUse && <StatusText>Choose a button for a move first.</StatusText>}
        <div className="form-grid">
          {settings.map(item => <Field key={item.id} label={item.label} valueText={item.choices ? undefined : String(values[item.id])}>
            {item.choices
              ? <Select value={values[item.id]} disabled={locked || !inUse} onValueChange={value => { setMessage(''); setChanges({ ...changes, [item.id]: Number(value) }); }}>
                  {item.choices.map(choice => <SelectOption key={choice.value} value={choice.value}>{choice.label}</SelectOption>)}
                </Select>
              : <Slider min={item.minimum} max={item.maximum} step={item.step} value={values[item.id]} disabled={locked || !inUse}
                  onChange={event => { setMessage(''); setChanges({ ...changes, [item.id]: Number(event.target.value) }); }} />}
          </Field>)}
        </div>
        <DirtyFormFooter dirty={dirty} busy={busy} disabled={locked} saveLabel="Save moves" error={error} message={message}
          extraActions={loading && !!error && <Button onClick={() => { setError(''); setAttempt(attempt + 1); }}>Try again</Button>}
          onDiscard={() => { setButtons({}); setChanges({}); setError(''); setMessage(''); }} onSave={() => void save()} />
      </div>
    </Card>
  </div>;
}
