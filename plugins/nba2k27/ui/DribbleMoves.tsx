import {
  React, useEffect, useRef, useState, Button, Card, DirtyFormFooter, Field, Icon, Input, Notice, Select, SelectOption, SelectableCard, Slider, StatusText,
  useUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { comboSource, moves, settings, type DribbleMove } from './dribbleScripts.js';
import { useMoveDrag } from './useMoveDrag.js';

export type ComboStep = { move: string; wait: number };
export const maximumSteps = 12;

/** A combo is recognized by its script ID, so it can be renamed. Never change these. */
export const comboIds = Array.from({ length: 8 }, (_, index) => '5d1c0b00-27aa-4c0b-8b1d-00000000000' + (index + 1));

const list = /^local steps = \{\n([\s\S]*?)\n\}$/m;

export function writeCombo(steps: ComboStep[]) {
  return comboSource.replace(list, () => 'local steps = {\n' + steps.map(step => `    { "${step.move}", ${step.wait} },`).join('\n') + '\n}');
}

/** Returns nothing when the Lua was changed by hand, so the page never overwrites that work. */
export function readCombo(source: string): ComboStep[] | null {
  const steps = [...(list.exec(source)?.[1] ?? '').matchAll(/^    \{ "([a-z-]+)", (\d+) \},$/gm)].map(match => ({ move: match[1], wait: Number(match[2]) }));
  return steps.length && writeCombo(steps) === source ? steps : null;
}

type Controller = NonNullable<VisionWorkspaceProps['controller']>;
type Page = { controller: Controller; status?: any; settings?: any };
/** No steps means its Lua was changed by hand. */
type Combo = { name: string; steps: ComboStep[] | null };
/** What is being dragged or was picked up with a click: a script, from a button when it is already on one, or a combo step. */
type Item = { id: string; from?: string } | { step: number };
const defaults: Record<string, number> = Object.fromEntries(settings.map(item => [item.id, item.default]));
const prefix = 'Dribble Moves · ';
const normalWait = defaults['gap-ms'];
const groups = [
  { title: 'Paddles', controls: ['smallLeft', 'smallRight', 'largeLeft', 'largeRight'] },
  { title: 'Buttons & bumpers', controls: ['a', 'b', 'x', 'y', 'leftBumper', 'rightBumper', 'leftTrigger', 'rightTrigger'] },
  { title: 'Sticks & navigation', controls: ['leftStick', 'rightStick', 'dPadUp', 'dPadDown', 'dPadLeft', 'dPadRight', 'menu', 'view'] },
];
const moveLabel = (file: string) => moves.find(move => move.file === file)?.label ?? file;
const text = (e: unknown) => e instanceof Error ? e.message : String(e);

/** Keeps what is being typed, and passes on only waits that a combo can use. */
function WaitField({ label, value, disabled, onChange }: { label: string; value: number; disabled: boolean; onChange: (value: number) => void }) {
  const [typed, setTyped] = useState<string | null>(null);
  return <Field label={label}><Input type="number" min={20} max={1000} step={5} value={typed ?? String(value)} disabled={disabled} onBlur={() => setTyped(null)}
    onChange={event => {
      setTyped(event.target.value);
      const wait = Math.round(event.target.valueAsNumber);
      if (wait >= 20 && wait <= 1000) onChange(wait);
    }} /></Field>;
}

export function DribbleMoves({ controller, ...page }: Partial<Page>) {
  const profile = controller?.state?.activeProfile;
  if (!controller || !profile) return <Card title="Dribble moves"><p className="subtle">Choose a controller profile in Studio first.</p></Card>;
  return <MoveEditor key={profile.id} controller={controller} profile={profile} {...page} />;
}

/** Each move or combo is an ordinary Lua script in the controller profile, under an ID that never changes. */
function MoveEditor({ controller, profile, status: vision, settings: visionSettings }: Page & { profile: any }) {
  const { state, status, command } = controller;
  const bindings: any[] = profile.bindings || [];
  const scripts: any[] = profile.luaScripts || [];
  const saved = (id: string) => scripts.some(script => script.id === id);
  const managed = (id: string) => comboIds.includes(id) || moves.some(move => move.id === id);
  const [loaded, setLoaded] = useState<{ tuning: Record<string, number>; combos: Record<string, Combo> } | null>(null);
  const [assign, setAssign] = useState<Record<string, string>>({});
  const [drafts, setDrafts] = useState<Record<string, Combo | null>>({});
  const [changes, setChanges] = useState<Record<string, number>>({});
  const [picked, setPicked] = useState<{ id: string; from?: string } | null>(null);
  const [openId, setOpenId] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');

  // All scripts of this page share their settings, so any one of them holds the saved values.
  const present = scripts.map(script => script.id).filter(managed);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    const read = present.filter((id, index) => index === 0 || comboIds.includes(id));
    Promise.all(read.map(id => command('luaGet', { id }))).then(found => {
      if (!current) return;
      setLoaded({ tuning: found[0]?.tuning ?? {}, combos: Object.fromEntries(found.filter(script => comboIds.includes(script.id))
        .map(script => [script.id, { name: script.name.replace(prefix, ''), steps: readCombo(script.source) }])) });
    }, e => { if (current) setError(text(e)); });
    return () => { current = false; };
  }, [present.join(), attempt]);

  const savedOn = (control: string): string => {
    const binding = bindings.find(item => item.control === control);
    return binding?.script === 'lua' && managed(binding.luaScriptId) ? binding.luaScriptId : '';
  };
  const on = (control: string) => assign[control] ?? savedOn(control);
  const other = (control: string) => {
    const binding = bindings.find(item => item.control === control);
    return !binding || binding.script === 'passthrough' || managed(binding.luaScriptId) ? ''
      : [...scripts, ...(state.builtInScripts || [])].find(script => script.id === binding.luaScriptId)?.name || 'another script';
  };
  const combo = (id: string) => id in drafts ? drafts[id] : loaded?.combos[id] ?? null;
  const combos = comboIds.filter(combo);
  const labelOf = (id: string) => combo(id)?.name.trim() || moves.find(move => move.id === id)?.label
    || scripts.find(script => script.id === id)?.name.replace(prefix, '') || 'Combo';
  const controls: any[] = state.controls || [];
  const controlLabel = (id: string): string => controls.find(control => control.id === id)?.label ?? id;
  const used = (id: string) => controls.some(control => on(control.id) === id);
  // The first version had one combo with four fixed places. It stays only where it is already in use.
  const shown = moves.filter(move => move.file !== 'combo' || saved(move.id));
  const has = (file: string) => moves.some(move => move.file === file && used(move.id));
  const shownSettings = settings.filter(item => item.id === 'escape-move' ? has('escape') : item.id.startsWith('combo-') ? has('combo')
    : item.id === 'gap-ms' ? has('size-up') || has('combo') : true);

  const values = { ...defaults, ...loaded?.tuning, ...changes };
  const tuned = settings.some(item => values[item.id] !== (loaded?.tuning[item.id] ?? item.default));
  const moved = controls.filter(control => on(control.id) !== savedOn(control.id)).map(control => control.id as string);
  const dirty = moved.length > 0 || tuned || Object.keys(drafts).length > 0;
  useUnsavedChanges(dirty);

  const recording = status?.recording || {};
  const loading = !loaded;
  const locked = busy || loading && present.length > 0 || !!status?.training || !!recording.isRecording || !!recording.pending;
  const inUse = controls.some(control => on(control.id)) || combos.length > 0;
  const empty = combos.find(id => combo(id)?.steps?.length === 0);
  const edit = combo(openId);
  const steps = edit?.steps;
  // Shows the opened combo with the moves right below it.
  const builder = useRef<HTMLDivElement | null>(null);
  useEffect(() => { if (openId) builder.current?.scrollIntoView({ block: 'start' }); }, [openId]);
  const assistance = visionSettings?.pluginAssistance;
  const shot = !assistance?.enabled ? '' : (assistance.inputMode ?? 'rhythm') !== 'rhythm' ? visionSettings.shootButton ?? 'x' : assistance.trigger ?? 'largeRight';

  const say = (value: string) => { setNote(value); setMessage(''); setError(''); };
  const change = (id: string, next: Combo | null) => { setDrafts(old => {
    const result = { ...old, [id]: next };
    if (!next && !saved(id)) delete result[id];
    return result;
  }); setMessage(''); };
  const setSteps = (next: ComboStep[]) => { if (edit) change(openId, { ...edit, steps: next }); };

  function put(item: { id: string; from?: string }, control: string) {
    setPicked(null);
    if (other(control)) { say(`${controlLabel(control)} already runs ${other(control)}. Free it in Controller first.`); return; }
    if (item.from === control) { say(''); return; }
    setAssign(old => ({ ...old, [control]: item.id, ...(item.from ? { [item.from]: on(control) } : {}) }));
    say(`${labelOf(item.id)} is on ${controlLabel(control)}. Save moves to keep it.`);
  }
  function insert(id: string, at = steps?.length ?? 0) {
    const move = moves.find(item => item.id === id);
    if (!steps) return;
    if (!move?.combo) say(`${labelOf(id)} can’t be part of a combo.`);
    else if (steps.length >= maximumSteps) say(`A combo has up to ${maximumSteps} moves.`);
    else { setSteps([...steps.slice(0, at), { move: move.file, wait: normalWait }, ...steps.slice(at)]); say(''); }
  }
  function shift(from: number, to: number) {
    if (!steps) return;
    const next = [...steps], [step] = next.splice(from, 1);
    next.splice(to, 0, step); setSteps(next);
  }
  const { grab, over, dragging, ghost } = useMoveDrag<Item>((item, target) => {
    if (locked) return;
    const [kind, value] = target.split(':');
    if (kind === 'button') { if ('id' in item) put(item, value); return; }
    const at = kind === 'step' ? Number(value) : steps?.length ?? 0;
    if ('id' in item) insert(item.id, at); else shift(item.step, at > item.step ? at - 1 : at);
  });
  function chooseButton(control: string) {
    if (picked) put(picked, control);
    else if (on(control)) { setPicked({ id: on(control), from: control }); say(`${labelOf(on(control))} is picked up. Now choose another button for it.`); }
    else say('Choose a move first.');
  }
  function create() {
    const id = comboIds.find(item => !combo(item) && !(item in drafts));
    if (!id) return;
    const names = combos.map(labelOf);
    let number = 1;
    while (names.includes('Combo ' + number)) number++;
    change(id, { name: 'Combo ' + number, steps: [] }); setOpenId(id); setPicked(null); say('');
  }
  function remove(id: string) {
    change(id, null); setPicked(null); setOpenId('');
    setAssign(old => ({ ...old, ...Object.fromEntries(controls.filter(control => on(control.id) === id).map(control => [control.id, ''])) }));
  }

  async function save() {
    setBusy(true); setError(''); setMessage(''); setNote(''); setPicked(null);
    try {
      const gone = new Set<string>();
      for (const id of present) {
        const freed = moved.some(control => savedOn(control) === id) && !used(id);
        const unedited = async () => (await command('luaGet', { id }))?.source === moves.find(move => move.id === id)?.source;
        if (comboIds.includes(id) ? id in drafts && !drafts[id] : freed && await unedited()) { await command('luaDelete', { id }); gone.add(id); }
      }
      for (const id of [...moves.map(move => move.id), ...comboIds]) {
        const exists = present.includes(id), draft = drafts[id], move = moves.find(item => item.id === id);
        if (gone.has(id) || (exists ? !tuned && !draft : move ? !used(id) : !draft)) continue;
        const script = exists ? await command('luaGet', { id }) : { id, name: prefix + labelOf(id), source: move?.source, tuning: {} };
        if (draft) script.name = prefix + (draft.name.trim() || 'Combo');
        if (draft?.steps) script.source = writeCombo(draft.steps);
        await command('luaSave', { script: { ...script, tuning: { ...script.tuning, ...values } } });
      }
      // Studio has already freed the buttons of deleted scripts.
      for (const control of moved.filter(item => on(item) || !gone.has(savedOn(item)))) {
        await command('bindingSave', on(control)
          ? { control, script: 'lua', enabled: true, consume: true, luaScriptId: on(control) }
          : { control, script: 'passthrough', enabled: true, consume: false, luaScriptId: null });
      }
      setLoaded({ tuning: values, combos: Object.fromEntries(combos.map(id => [id, combo(id)!])) });
      setAssign({}); setDrafts({}); setChanges({});
      setMessage('Moves saved to “' + profile.name + '”.');
    } catch (e) { setError(text(e)); }
    finally { setBusy(false); }
  }

  const card = (id: string, label: string, hint: string) => <SelectableCard key={id} className="binding-item dribble-card" disabled={locked}
    selected={picked?.id === id && !picked.from} aria-pressed={picked?.id === id && !picked.from} aria-label={label + ' ' + hint}
    onPointerDown={grab({ id }, label)}
    onClick={() => {
      if (combo(id)) setOpenId(id);
      if (picked?.id === id && !picked.from) { setPicked(null); say(''); } else { setPicked({ id }); say(label + ' is picked up. Now choose a button for it.'); }
    }}>
    <span className="binding-copy"><strong>{label}</strong><small>{hint}</small></span>
  </SelectableCard>;

  const scriptsOn = !!status?.outputActive && !!status?.scriptsEnabled;
  return <div className={'page-stack dribble-page' + (dragging ? ' dragging' : '')}>
    <Notice tone="warning" announce={false}>
      2K bans accounts for scripts that change your input, and names no exception for any mode. These moves are made for offline play. Their timings have not been tried in the game yet, so adjust them in Practice.
    </Notice>
    {edit && <div ref={builder}><Card title="Combo builder" description="Drag moves from below into the order you want. Drag a step to change its place."
      actions={<Button onClick={() => setOpenId('')}>Close builder</Button>}>
      <div className="stack">
        <div className="meter-profile-row">
          <Field label="Combo name"><Input value={edit.name} maxLength={40} disabled={locked} onChange={event => change(openId, { ...edit, name: event.target.value })} /></Field>
          <Button variant="danger" disabled={locked} onClick={() => remove(openId)}><Icon name="trash" size={16} />Delete combo</Button>
        </div>
        {!steps ? <Notice>Its Lua was changed in Controller, so edit it there under Scripts. You can still put it on a button.</Notice> : <>
          <div role="group" aria-label="Combo steps" data-drop="combo" className={'dribble-track' + (over === 'combo' ? ' over' : '')}>
            {steps.length === 0 && <p className="subtle">Drop the first move here.</p>}
            {steps.map((step, index) => <div key={index} data-drop={'step:' + index} className={'dribble-step' + (over === 'step:' + index ? ' over' : '')}>
              <SelectableCard className="binding-item dribble-card" disabled={locked} aria-label={`Step ${index + 1}: ${moveLabel(step.move)}`}
                onPointerDown={grab({ step: index }, moveLabel(step.move))}>
                <span className="binding-copy"><strong>{index + 1}. {moveLabel(step.move)}</strong></span>
              </SelectableCard>
              <div className="row">
                <Button variant="ghost" className="icon-button" disabled={locked || index === 0} aria-label={`Move step ${index + 1} earlier`} title="Earlier" onClick={() => shift(index, index - 1)}><Icon name="arrowLeft" size={16} /></Button>
                <Button variant="ghost" className="icon-button" disabled={locked || index === steps.length - 1} aria-label={`Move step ${index + 1} later`} title="Later" onClick={() => shift(index, index + 1)}><Icon name="arrowRight" size={16} /></Button>
                <Button variant="ghost" className="icon-button" disabled={locked} aria-label={`Remove step ${index + 1}`} title="Remove" onClick={() => setSteps(steps.filter((_, at) => at !== index))}><Icon name="x" size={16} /></Button>
              </div>
              {index < steps.length - 1 && <WaitField label={`Wait after step ${index + 1} (ms)`} value={step.wait} disabled={locked}
                onChange={wait => setSteps(steps.map((item, at) => at === index ? { ...item, wait } : item))} />}
            </div>)}
          </div>
          {picked && moves.some(move => move.id === picked.id && move.combo) && <div><Button disabled={locked} onClick={() => { insert(picked.id); setPicked(null); }}>
            <Icon name="plus" size={16} />Add {labelOf(picked.id)}
          </Button></div>}
        </>}
      </div>
    </Card></div>}
    <Card title="Put moves on buttons" description={`Drag a move onto a button. Or click the move, then click the button. This changes controller profile “${profile.name}”.`}
      actions={<Button disabled={locked || combos.length >= comboIds.length} onClick={create}><Icon name="plus" size={16} />New combo</Button>}>
      <div className="stack">
        <div className="dribble-board">
          <div role="group" aria-label="Moves and combos" className="binding-groups">
            <div>
              <p className="binding-group-label">Moves</p>
              <div className="binding-grid">{shown.map((move: DribbleMove) => card(move.id, move.label, move.hint))}</div>
            </div>
            <div>
              <p className="binding-group-label">Your combos</p>
              {combos.length === 0 && <p className="subtle">Choose New combo to play several moves with one button.</p>}
              <div className="binding-grid">{combos.map(id => card(id, labelOf(id), combo(id)?.steps ? combo(id)!.steps!.length + ' moves' : 'Custom Lua'))}</div>
            </div>
          </div>
          <div role="group" aria-label="Controller buttons" className="binding-groups">
            {groups.map(group => ({ ...group, items: group.controls.filter(id => controls.some(control => control.id === id)) })).filter(group => group.items.length).map(group => <div key={group.title}>
              <p className="binding-group-label">{group.title}</p>
              <div className="binding-grid">
                {group.items.map(control => {
                  const id = on(control), label = controlLabel(control), content = other(control) || (id ? labelOf(id) : 'Normal input');
                  return <div key={control} data-drop={'button:' + control} className={'dribble-button' + (over === 'button:' + control ? ' over' : '')}>
                    <SelectableCard className="binding-item dribble-card" disabled={locked || !!other(control)} selected={!!id || picked?.from === control}
                      aria-pressed={picked?.from === control} aria-label={label + ': ' + content}
                      onPointerDown={id ? grab({ id, from: control }, labelOf(id)) : undefined} onClick={() => chooseButton(control)}>
                      <span className="binding-copy"><strong>{label}</strong><small>{content}</small></span>
                    </SelectableCard>
                    {id && <Button variant="ghost" className="icon-button" disabled={locked} aria-label={`Remove ${labelOf(id)} from ${label}`} title="Remove"
                      onClick={() => { setAssign({ ...assign, [control]: '' }); setPicked(null); say(''); }}><Icon name="x" size={16} /></Button>}
                  </div>;
                })}
              </div>
            </div>)}
          </div>
        </div>
        {note && <StatusText live>{note}</StatusText>}
        {shot && on(shot) && <Notice tone="warning">{controlLabel(shot)} is also your Auto-assistance shot button, so one press would do both. Put {labelOf(on(shot))} on another button.</Notice>}
        {scriptsOn ? <StatusText>Scripts are on. Press a button to play its move.</StatusText> : <div className="row">
          <StatusText>{status?.connected ? 'Moves play only while the controller is started and scripts run.' : 'Connect your controller to play the moves.'}</StatusText>
          <Button disabled={locked || !status?.connected} onClick={() => { setError(''); command('scriptsSet', { enabled: true }).catch(e => setError(text(e))); }}>
            <Icon name="power" size={16} />Start controller and run scripts
          </Button>
        </div>}
      </div>
    </Card>
    <Card title="Move settings" description="Every move and combo in this profile shares these settings.">
      <div className="stack">
        {!inUse && <StatusText>Put a move on a button first.</StatusText>}
        <div className="form-grid">
          {shownSettings.map(item => <Field key={item.id} label={item.label} valueText={item.choices ? undefined : String(values[item.id])}>
            {item.choices
              ? <Select value={values[item.id]} disabled={locked || !inUse} onValueChange={value => { setMessage(''); setChanges({ ...changes, [item.id]: Number(value) }); }}>
                  {item.choices.map(choice => <SelectOption key={choice.value} value={choice.value}>{choice.label}</SelectOption>)}
                </Select>
              : <Slider min={item.minimum} max={item.maximum} step={item.step} value={values[item.id]} disabled={locked || !inUse}
                  onChange={event => { setMessage(''); setChanges({ ...changes, [item.id]: Number(event.target.value) }); }} />}
          </Field>)}
        </div>
        {empty && <StatusText tone="warning">Add a move to “{labelOf(empty)}”, or delete it.</StatusText>}
        {dirty && vision?.output?.armed && <StatusText tone="warning">Saving turns Auto-assistance off. Turn it back on in Shot meter.</StatusText>}
        <DirtyFormFooter dirty={dirty} busy={busy} disabled={locked || !!empty} saveLabel="Save moves" error={error} message={message}
          extraActions={loading && !!error && <Button onClick={() => { setError(''); setAttempt(attempt + 1); }}>Try again</Button>}
          onDiscard={() => { setAssign({}); setDrafts({}); setChanges({}); setPicked(null); say(''); }} onSave={() => void save()} />
      </div>
    </Card>
    {ghost}
  </div>;
}
