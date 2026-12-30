import {
  React, useEffect, useState, Badge, Button, Card, DirtyFormFooter, Disclosure, EmptyState, Field, Icon, Input,
  ListRow, Notice, Select, SelectGroup, SelectOption, Slider, StatusText, useUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { comboSource, moves, settings, type DribbleMove } from './dribbleScripts.js';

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
const defaults: Record<string, number> = Object.fromEntries(settings.map(item => [item.id, item.default]));
const prefix = 'Dribble Moves · ';
const normalWait = defaults['gap-ms'];
const groups = [
  { title: 'Paddles', controls: ['smallRight', 'largeRight', 'smallLeft', 'largeLeft'] },
  { title: 'Buttons & bumpers', controls: ['a', 'b', 'x', 'y', 'leftBumper', 'rightBumper', 'leftTrigger', 'rightTrigger'] },
  { title: 'Sticks & navigation', controls: ['leftStick', 'rightStick', 'dPadUp', 'dPadDown', 'dPadLeft', 'dPadRight', 'menu', 'view'] },
];
const controlGlyph = (control: string) => ({
  a: 'A', b: 'B', x: 'X', y: 'Y', leftBumper: 'LB', rightBumper: 'RB',
  leftTrigger: 'LT', rightTrigger: 'RT', leftStick: 'LS', rightStick: 'RS',
  // As printed on the Elite: P1 and P2 are under the right hand.
  smallRight: 'P1', largeRight: 'P2', smallLeft: 'P3', largeLeft: 'P4',
  dPadUp: '↑', dPadDown: '↓', dPadLeft: '←', dPadRight: '→', menu: 'M', view: 'V',
} as Record<string, string>)[control] || control.slice(0, 2).toUpperCase();
const moveLabel = (file: string) => moves.find(move => move.file === file)?.label ?? file;
const text = (e: unknown) => e instanceof Error ? e.message : String(e);
const estimateComboMs = (steps: ComboStep[], flickMs: number) =>
  steps.reduce((sum, step, index) => sum + flickMs + (index < steps.length - 1 ? step.wait : 0), 0);

/** Keeps what is being typed, resets when reordered or replaced, and passes on only valid combo waits. */
function WaitField({ label, value, disabled, onChange }: { label: string; value: number; disabled: boolean; onChange: (value: number) => void }) {
  const [typed, setTyped] = useState<string | null>(null);
  useEffect(() => { setTyped(null); }, [value]);
  return <Field label={label} className="dribble-step-wait">
    <Input type="number" min={20} max={1000} step={5} value={typed ?? String(value)} disabled={disabled} onBlur={() => setTyped(null)}
      onChange={event => {
        setTyped(event.target.value);
        const wait = Math.round(event.target.valueAsNumber);
        if (wait >= 20 && wait <= 1000) onChange(wait);
      }} />
  </Field>;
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
  const buttonsFor = (id: string) => controls.filter(control => on(control.id) === id).map(control => controlLabel(control.id));
  // The first version had one combo with four fixed places. It stays only where it is already in use.
  const shown = moves.filter(move => move.file !== 'combo' || saved(move.id));
  const comboMoves = moves.filter(move => move.combo);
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
  const activeId = combos.includes(openId) ? openId : combos[0] ?? '';
  const edit = activeId ? combo(activeId) : null;
  const steps = edit?.steps ?? null;
  const assistance = visionSettings?.pluginAssistance;
  const shot = !assistance?.enabled ? '' : (assistance.inputMode ?? 'rhythm') !== 'rhythm' ? visionSettings.shootButton ?? 'x' : assistance.trigger ?? 'largeRight';
  const scriptsOn = !!status?.outputActive && !!status?.scriptsEnabled;
  const visibleGroups = groups.map(group => ({
    ...group,
    items: group.controls.filter(id => controls.some(control => control.id === id)),
  })).filter(group => group.items.length > 0);
  const hasPaddles = visibleGroups.some(group => group.title === 'Paddles');

  const say = (value: string) => { setNote(value); setMessage(''); setError(''); };
  const change = (id: string, next: Combo | null) => {
    setDrafts(old => {
      const result = { ...old, [id]: next };
      if (!next && !saved(id)) delete result[id];
      return result;
    });
    setMessage('');
  };
  const setSteps = (next: ComboStep[]) => { if (activeId && edit) change(activeId, { ...edit, steps: next }); };

  function nextComboId() {
    return comboIds.find(item => !combo(item) && !(item in drafts));
  }
  function nextComboName(base = 'Combo ') {
    const names = combos.map(labelOf);
    let number = 1;
    while (names.includes(base + number)) number++;
    return base + number;
  }
  function create() {
    const id = nextComboId();
    if (!id) return;
    const name = nextComboName();
    change(id, { name, steps: [] });
    setOpenId(id);
    say(`Created ${name}. Add moves below to build it.`);
  }
  function duplicateCombo(sourceId: string) {
    const source = combo(sourceId);
    const id = nextComboId();
    if (!source?.steps || !id) return;
    const copyBase = (source.name.trim() || 'Combo') + ' copy';
    const names = combos.map(labelOf);
    let copyName = copyBase;
    let suffix = 2;
    while (names.includes(copyName)) { copyName = `${copyBase} ${suffix}`; suffix++; }
    change(id, { name: copyName.slice(0, 40), steps: source.steps.map(step => ({ ...step })) });
    setOpenId(id);
    say(`Duplicated ${labelOf(sourceId)} as ${copyName.slice(0, 40)}.`);
  }
  function remove(id: string) {
    const removedName = labelOf(id);
    change(id, null);
    setOpenId(combos.find(item => item !== id) ?? '');
    setAssign(old => ({ ...old, ...Object.fromEntries(controls.filter(control => on(control.id) === id).map(control => [control.id, ''])) }));
    say(`Deleted ${removedName}. Save moves to finish removing it.`);
  }
  function appendStep(file: string) {
    if (!steps) return;
    if (steps.length >= maximumSteps) { say(`A combo has up to ${maximumSteps} moves.`); return; }
    setSteps([...steps, { move: file, wait: normalWait }]);
    say(`Added ${moveLabel(file)} as step ${steps.length + 1}.`);
  }
  function replaceStepMove(index: number, file: string) {
    if (!steps) return;
    setSteps(steps.map((item, at) => at === index ? { ...item, move: file } : item));
    say(`Changed step ${index + 1} to ${moveLabel(file)}.`);
  }
  function updateStepWait(index: number, wait: number) {
    if (!steps) return;
    setSteps(steps.map((item, at) => at === index ? { ...item, wait } : item));
  }
  function duplicateStep(index: number) {
    if (!steps) return;
    if (steps.length >= maximumSteps) { say(`A combo has up to ${maximumSteps} moves.`); return; }
    const copy = { ...steps[index] };
    setSteps([...steps.slice(0, index + 1), copy, ...steps.slice(index + 1)]);
    say(`Duplicated step ${index + 1} (${moveLabel(copy.move)}).`);
  }
  function removeStep(index: number) {
    if (!steps) return;
    const removedLabel = moveLabel(steps[index].move);
    setSteps(steps.filter((_, at) => at !== index));
    say(`Removed step ${index + 1} (${removedLabel}).`);
  }
  function shift(from: number, to: number) {
    if (!steps || from === to || to < 0 || to >= steps.length) return;
    const next = [...steps], [step] = next.splice(from, 1);
    next.splice(to, 0, step);
    setSteps(next);
    say(`Moved ${moveLabel(step.move)} to step ${to + 1}.`);
  }
  function assignControl(control: string, id: string) {
    if (other(control)) { say(`${controlLabel(control)} already runs ${other(control)}. Free it in Controller first.`); return; }
    setAssign(old => ({ ...old, [control]: id }));
    if (id) say(`${labelOf(id)} is assigned to ${controlLabel(control)}. Save moves to keep it.`);
    else say(`${controlLabel(control)} returned to normal input. Save moves to keep it.`);
  }

  async function save() {
    setBusy(true); setError(''); setMessage(''); setNote('');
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

  function renderBindingRow(control: string) {
    const id = on(control);
    const label = controlLabel(control);
    const external = other(control);
    return <div key={control} role="group" aria-label={label} className="dribble-binding-row">
      <div className="dribble-binding-label">
        <span className="control-glyph" aria-hidden="true">{controlGlyph(control)}</span>
        <strong>{label}</strong>
        {shot === control && <Badge tone="warning">Shot button</Badge>}
      </div>
      <div className="dribble-binding-control">
        {external ? <>
          <Select aria-label={`${label} assignment`} value="__other__" disabled>
            <SelectOption value="__other__">{external} (managed in Controller)</SelectOption>
          </Select>
          <span className="subtle">Free this button in Controller first.</span>
        </> : (
          <Select aria-label={`${label} assignment`} value={id} disabled={locked} onValueChange={next => assignControl(control, next)}>
            <SelectOption value="">Normal input</SelectOption>
            {combos.length > 0 && (
              <SelectGroup label="Your combos">
                {combos.map(cid => {
                  const item = combo(cid);
                  const summary = item?.steps ? `${item.steps.length} ${item.steps.length === 1 ? 'step' : 'steps'}` : 'Custom Lua';
                  return <SelectOption key={cid} value={cid}>{`${labelOf(cid)} (${summary})`}</SelectOption>;
                })}
              </SelectGroup>
            )}
            <SelectGroup label="Single moves">
              {shown.map((move: DribbleMove) => <SelectOption key={move.id} value={move.id}>{move.label}</SelectOption>)}
            </SelectGroup>
          </Select>
        )}
      </div>
      <div className="dribble-binding-actions">
        {id && combo(id) && (
          <Button variant="ghost" disabled={locked} aria-label={`Edit ${labelOf(id)}`} onClick={() => setOpenId(id)}>Edit</Button>
        )}
        {id && (
          <Button variant="ghost" disabled={locked} aria-label={`Remove ${labelOf(id)} from ${label}`} onClick={() => assignControl(control, '')}>
            <Icon name="x" size={16} />Clear
          </Button>
        )}
      </div>
    </div>;
  }

  const assignedToActive = activeId ? buttonsFor(activeId) : [];

  return <div className="page-stack dribble-page">
    <Notice tone="warning" announce={false}>
      2K bans accounts for scripts that change your input, and names no exception for any mode. These moves are made for offline play. Their timings have not been tried in the game yet, so adjust them in Practice.
    </Notice>

    <Card title="Combo builder" description="Chain up to 12 dribble moves onto one button. Every action works by click, keyboard, switch scanner, or voice."
      actions={<Button variant="primary" disabled={locked || combos.length >= comboIds.length} onClick={create}><Icon name="plus" size={16} />New combo</Button>}>
      <div className="stack">
        {combos.length === 0 ? (
          <EmptyState icon="list" title="No combos yet"
            description="Create a combo to play a sequence of dribble moves with one button press, with custom delays between steps."
            action={<Button variant="primary" disabled={locked} onClick={create}><Icon name="plus" size={16} />New combo</Button>} />
        ) : (
          <div className="dribble-builder-layout">
            <div role="group" aria-label="Your combos" className="dribble-combo-list">
              {combos.map(id => {
                const item = combo(id);
                const itemButtons = buttonsFor(id);
                const stepCount = item?.steps?.length ?? 0;
                const timingSummary = item?.steps
                  ? `${stepCount} ${stepCount === 1 ? 'step' : 'steps'} · ~${estimateComboMs(item.steps, values['flick-ms'])} ms`
                  : 'Custom Lua';
                const subtitle = itemButtons.length ? `${timingSummary} · ${itemButtons.join(', ')}` : timingSummary;
                return <ListRow key={id} selected={id === activeId} className="dribble-combo-item" onClick={() => setOpenId(id)}>
                  <span className="dribble-combo-meta">
                    <strong>{labelOf(id)}</strong>
                    <small>{subtitle}</small>
                  </span>
                </ListRow>;
              })}
              <p className="dribble-combo-count">{combos.length} of {comboIds.length} combos used</p>
            </div>

            {edit && (
              <div className="dribble-editor-panel">
                <div className="dribble-editor-head">
                  <Field label="Combo name">
                    <Input value={edit.name} maxLength={40} disabled={locked} onChange={event => change(activeId, { ...edit, name: event.target.value })} />
                  </Field>
                  <div className="dribble-editor-actions">
                    <Button disabled={locked || !steps || combos.length >= comboIds.length} onClick={() => duplicateCombo(activeId)}>
                      <Icon name="copy" size={16} />Duplicate
                    </Button>
                    <Button variant="danger" disabled={locked} onClick={() => remove(activeId)}>
                      <Icon name="trash" size={16} />Delete combo
                    </Button>
                  </div>
                </div>

                <div className="row">
                  {assignedToActive.length > 0
                    ? assignedToActive.map(name => <Badge key={name} tone="success">{`Assigned to ${name}`}</Badge>)
                    : <Badge tone="neutral">Not assigned to a button yet</Badge>}
                </div>

                {!steps ? (
                  <Notice>Its Lua was changed in Controller, so edit it there under Scripts. You can still assign it to a button below.</Notice>
                ) : <>
                  {steps.length > 0 && (
                    <div className="dribble-timeline" aria-label="Combo sequence preview">
                      <div className="dribble-timeline-track">
                        {steps.map((step, index) => (
                          <React.Fragment key={index}>
                            <span className="dribble-timeline-item">{index + 1}. {moveLabel(step.move)}</span>
                            {index < steps.length - 1 && <span className="dribble-timeline-wait" aria-hidden="true">→ {step.wait} ms →</span>}
                          </React.Fragment>
                        ))}
                      </div>
                      <span className="dribble-timeline-meta">{`${steps.length} / ${maximumSteps} steps · ~${estimateComboMs(steps, values['flick-ms'])} ms`}</span>
                    </div>
                  )}

                  <div className="dribble-add-panel">
                    <p className="dribble-add-label">Add a move</p>
                    <div role="group" aria-label="Add a move to combo" className="dribble-quick-add">
                      {comboMoves.map(move => (
                        <Button key={move.id} variant="secondary" aria-label={`Add ${move.label} to combo`} title={move.hint}
                          disabled={locked || steps.length >= maximumSteps} onClick={() => appendStep(move.file)}>
                          <Icon name="plus" size={15} />{move.label}
                        </Button>
                      ))}
                    </div>
                    <p className="field-hint">
                      {steps.length >= maximumSteps
                        ? 'Maximum 12 steps reached.'
                        : 'Click or press Enter on any move to append it. Escape, Breakdown, and Size up are standalone moves and can be assigned directly below.'}
                    </p>
                  </div>

                  {steps.length === 0 ? (
                    <p className="subtle">No steps yet. Choose any move above to add step 1.</p>
                  ) : (
                    <ol aria-label="Combo steps" className="dribble-step-list">
                      {steps.map((step, index) => (
                        <li key={index} className="dribble-step-row">
                          <span className="dribble-step-num" aria-hidden="true">{index + 1}</span>
                          <Field label={`Step ${index + 1} move`} className="dribble-step-move">
                            <Select aria-label={`Step ${index + 1} move`} value={step.move} disabled={locked}
                              onValueChange={next => replaceStepMove(index, next)}>
                              {comboMoves.map(move => <SelectOption key={move.file} value={move.file}>{move.label}</SelectOption>)}
                            </Select>
                          </Field>
                          {index < steps.length - 1 ? (
                            <WaitField label={`Wait after step ${index + 1} (ms)`} value={step.wait} disabled={locked}
                              onChange={wait => updateStepWait(index, wait)} />
                          ) : (
                            <span className="dribble-step-end subtle">Last step</span>
                          )}
                          <div className="dribble-step-actions">
                            <Button variant="secondary" disabled={locked || index === 0} aria-label={`Move step ${index + 1} up`}
                              onClick={() => shift(index, index - 1)}>Up</Button>
                            <Button variant="secondary" disabled={locked || index === steps.length - 1} aria-label={`Move step ${index + 1} down`}
                              onClick={() => shift(index, index + 1)}>Down</Button>
                            <Button variant="secondary" disabled={locked || steps.length >= maximumSteps} aria-label={`Duplicate step ${index + 1}`}
                              onClick={() => duplicateStep(index)}><Icon name="copy" size={15} />Duplicate</Button>
                            <Button variant="ghost" className="icon-button" disabled={locked} aria-label={`Remove step ${index + 1}`} title="Remove step"
                              onClick={() => removeStep(index)}><Icon name="x" size={16} /></Button>
                          </div>
                        </li>
                      ))}
                    </ol>
                  )}
                </>}
              </div>
            )}
          </div>
        )}
        {note && <StatusText live>{note}</StatusText>}
      </div>
    </Card>

    <Card title="Button assignments" description={`Choose which move or combo plays when you press a button in controller profile “${profile.name}”.`}
      actions={<Badge tone={scriptsOn ? 'success' : 'neutral'}>{scriptsOn ? 'Scripts running' : 'Scripts off'}</Badge>}>
      <div className="stack">
        {!scriptsOn && (
          <div className="row">
            <StatusText>{status?.connected ? 'Moves play only while the controller is started and scripts run.' : 'Connect your controller to play the moves.'}</StatusText>
            <Button disabled={locked || !status?.connected} onClick={() => { setError(''); command('scriptsSet', { enabled: true }).catch(e => setError(text(e))); }}>
              <Icon name="power" size={16} />Start controller and run scripts
            </Button>
          </div>
        )}

        {visibleGroups.map(group => {
          const assignedCount = group.items.filter(control => on(control) || other(control)).length;
          if (group.title === 'Paddles') {
            return <div key={group.title}>
              <p className="dribble-binding-group-title">{group.title}</p>
              <div className="dribble-binding-list">{group.items.map(renderBindingRow)}</div>
            </div>;
          }
          return <Disclosure key={group.title} title={group.title}
            meta={assignedCount > 0 ? `${assignedCount} assigned` : 'Normal input'}
            defaultOpen={assignedCount > 0 || !hasPaddles}>
            <div className="dribble-binding-list">{group.items.map(renderBindingRow)}</div>
          </Disclosure>;
        })}

        {shot && on(shot) && (
          <Notice tone="warning">{controlLabel(shot)} is also your Auto-assistance shot button, so one press would do both. Put {labelOf(on(shot))} on another button.</Notice>
        )}

        <Disclosure title="Single move reference" meta={`${shown.length} moves`}>
          <div className="dribble-ref-grid">
            {shown.map((move: DribbleMove) => (
              <div key={move.id} className="dribble-ref-item">
                <div className="dribble-ref-head">
                  <strong>{move.label}</strong>
                  <Badge tone={move.combo ? 'mint' : 'neutral'}>{move.combo ? 'Combo-ready' : 'Standalone'}</Badge>
                </div>
                <p>{move.hint}</p>
              </div>
            ))}
          </div>
        </Disclosure>
      </div>
    </Card>

    <Card title="Move settings" description="Every move and combo in this profile shares these settings.">
      <div className="stack">
        {!inUse && <StatusText>Put a move or combo on a button first.</StatusText>}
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
          onDiscard={() => { setAssign({}); setDrafts({}); setChanges({}); say(''); }} onSave={() => void save()} />
      </div>
    </Card>
  </div>;
}
