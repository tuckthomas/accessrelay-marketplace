import { useState } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { GameAddonPage } from './TestHost';
import { moves } from '../../dist/ui/dribbleScripts.js';
import { comboIds, readCombo, writeCombo } from '../../dist/ui/DribbleMoves.js';

afterEach(cleanup);
const vision = { plugins: [{ id: 'nba2k27-dribble-moves', name: 'NBA 2K27' }], selectedPluginId: 'nba2k27-dribble-moves', profiles: [], settings: {}, sources: [], status: {} };
const move = (file: string) => moves.find(item => item.file === file)!;
const own = { id: 'own', name: 'My script', source: 'wait(5)', tuning: {} };
const binding = (control: string, luaScriptId: string | null = null) =>
  ({ control, label: control, script: luaScriptId ? 'lua' : 'passthrough', enabled: true, consume: !!luaScriptId, luaScriptId });

const names: Record<string, string> = { largeLeft: 'Lower left paddle', largeRight: 'Lower right paddle', smallLeft: 'Upper left paddle', a: 'A' };

function selectValue(control: HTMLElement, value: string) {
  fireEvent.keyDown(control, { key: 'ArrowDown' });
  const option = screen.getAllByRole('option').find(item => item.getAttribute('data-value') === value);
  if (!option) throw new Error('Missing select option: ' + value);
  fireEvent.click(option);
}

// Answers the same commands as Studio's controller service, on one profile.
function open({ scripts = [own], bindings = [], fail, live = {}, status = {}, settings = {} }: { scripts?: any[]; bindings?: any[]; fail?: string; live?: any; status?: any; settings?: any } = {}) {
  const command = vi.fn(), visionCommand = vi.fn();
  let profile: any = { id: 'p1', name: 'My guard', gamePack: null, luaScripts: scripts,
    bindings: ['largeLeft', 'largeRight', 'smallLeft', 'a'].map(control => bindings.find(item => item.control === control) ?? binding(control)) };
  function Page() {
    const [active, setActive] = useState(profile);
    command.mockImplementation(async (action: string, args: any) => {
      if (action === fail) throw new Error('Studio could not save that.');
      const next = structuredClone(profile);
      if (action === 'luaGet') return next.luaScripts.find((item: any) => item.id === args.id);
      if (action === 'luaSave') next.luaScripts = [...next.luaScripts.filter((item: any) => item.id !== args.script.id), args.script];
      else if (action === 'luaDelete') {
        next.luaScripts = next.luaScripts.filter((item: any) => item.id !== args.id);
        next.bindings = next.bindings.map((item: any) => item.luaScriptId === args.id ? binding(item.control) : item);
      } else if (action === 'bindingSave') next.bindings = next.bindings.map((item: any) => item.control === args.control ? { ...item, ...args } : item);
      else if (action !== 'scriptsSet') throw new Error('Unexpected ' + action);
      profile = next; setActive(next); return { message: 'Saved' };
    });
    // Studio lists scripts without their source.
    const state = { activeProfile: { ...active, luaScripts: active.luaScripts.map(({ id, name }: any) => ({ id, name })) },
      controls: active.bindings.map((item: any) => ({ id: item.control, label: names[item.control] })) };
    return <GameAddonPage state={{ ...vision, settings }} status={status} command={visionCommand} controller={{ state, status: live, command }}
      addon={{ gameId: 'nba2k27-dribble-moves', pluginId: 'nba2k27-dribble-moves', title: 'NBA 2K27' }} onBack={vi.fn()} />;
  }
  render(<Page />);
  return { command, profile: () => profile, changes: () => command.mock.calls.filter(call => call[0] !== 'luaGet') };
}

// The Quick Stops section stays on the page behind its tab.
const panel = () => within(screen.getByRole('tabpanel', { name: 'Dribble Moves' }));
const save = async () => {
  fireEvent.click(screen.getByRole('button', { name: 'Save moves' }));
  await waitFor(() => expect(panel().getByText('All changes saved')).toBeTruthy());
};
const loaded = () => waitFor(() => expect(screen.getByLabelText('Flick length (ms)')).toHaveProperty('disabled', false));
const assignmentSelect = (control: string) => screen.getByRole('combobox', { name: `${names[control]} assignment` });
const quickAdd = (label: string) => within(screen.getByRole('group', { name: 'Add a move to combo' })).getByRole('button', { name: `Add ${label} to combo` });
const stepList = () => within(screen.getByRole('list', { name: 'Combo steps' }));
const stepMoveSelect = (index: number) => stepList().getByRole('combobox', { name: `Step ${index + 1} move` });
const stepMoves = () => stepList().queryAllByRole('combobox', { name: /^Step \d+ move$/ }).map(item => item.textContent?.trim());
const bound = (profile: any, id: string) => profile.bindings.filter((item: any) => item.script === 'lua' && item.luaScriptId === id).map((item: any) => item.control);
const script = (file: string, more = {}) => ({ id: move(file).id, name: move(file).label, source: move(file).source, tuning: {}, ...more });

it('has no drag-and-drop drop zones anywhere on the page', () => {
  open();
  expect(document.querySelectorAll('[data-drop]')).toHaveLength(0);
});

it('assigns a single move from its dropdown and saves it to the controller profile', async () => {
  const page = open({ bindings: [binding('a', 'own')] });
  expect(screen.getByText(/2K bans accounts/)).toBeTruthy();
  selectValue(assignmentSelect('largeLeft'), move('crossover').id);
  expect(page.changes()).toHaveLength(0);
  fireEvent.change(screen.getByLabelText('Flick length (ms)'), { target: { value: '80' } });
  await save();
  const profile = page.profile(), added = profile.luaScripts.find((item: any) => item.id === move('crossover').id);
  expect(added).toMatchObject({ name: 'Dribble Moves · Crossover', source: move('crossover').source });
  expect(added.tuning).toMatchObject({ 'flick-ms': 80, 'gap-ms': 120, 'combo-2': 3 });
  expect(profile.bindings.find((item: any) => item.control === 'largeLeft')).toMatchObject({ script: 'lua', enabled: true, consume: true, luaScriptId: added.id });
  expect(bound(profile, 'own')).toEqual(['a']);
  expect(page.changes()).toHaveLength(2);
});

it('does not take a button from another script', () => {
  open({ bindings: [binding('a', 'own')] });
  expect(assignmentSelect('a')).toHaveProperty('disabled', true);
  expect(screen.getByText('Free this button in Controller first.')).toBeTruthy();
  expect(panel().getByText('All changes saved')).toBeTruthy();
});

it('loads saved tuning and moves an assignment to another paddle', async () => {
  const saved = script('crossover', { tuning: { 'flick-ms': 45 }, origin: { packId: 'nba2k27-dribble-moves' } });
  const page = open({ scripts: [saved], bindings: [binding('largeLeft', saved.id)] });
  await waitFor(() => expect(screen.getByLabelText('Flick length (ms)')).toHaveProperty('value', '45'));
  selectValue(assignmentSelect('largeLeft'), '');
  selectValue(assignmentSelect('smallLeft'), saved.id);
  fireEvent.change(screen.getByLabelText('Flick length (ms)'), { target: { value: '90' } });
  await save();
  expect(page.profile().luaScripts[0]).toMatchObject({ ...saved, tuning: { 'flick-ms': 90 } });
  expect(bound(page.profile(), saved.id)).toEqual(['smallLeft']);
});

it('removes an unedited move when cleared, but keeps a copy the player edited', async () => {
  const edited = script('spin', { source: 'wait(9)' });
  const page = open({ scripts: [script('crossover'), edited], bindings: [binding('largeLeft', move('crossover').id), binding('largeRight', edited.id)] });
  await loaded();
  fireEvent.click(screen.getByRole('button', { name: 'Remove Crossover from Lower left paddle' }));
  fireEvent.click(screen.getByRole('button', { name: 'Remove Spin from Lower right paddle' }));
  await save();
  expect(page.profile().luaScripts).toEqual([edited]);
  expect(page.profile().bindings.every((item: any) => item.script === 'passthrough')).toBe(true);
});

it('builds, reorders, duplicates, swaps, and assigns a combo without drag and drop', async () => {
  const page = open();
  fireEvent.click(screen.getAllByRole('button', { name: 'New combo' })[0]);
  expect(document.querySelectorAll('[data-drop]')).toHaveLength(0);
  fireEvent.click(quickAdd('Crossover'));
  fireEvent.click(quickAdd('Spin'));
  fireEvent.click(quickAdd('Hesitation'));
  expect(stepMoves()).toEqual(['Crossover', 'Spin', 'Hesitation']);

  // Swap step 2's move inline using the accessible select.
  selectValue(stepMoveSelect(1), 'behind-back');
  expect(stepMoves()).toEqual(['Crossover', 'Behind the back', 'Hesitation']);

  // Reorder with Up and Down buttons.
  fireEvent.click(stepList().getByRole('button', { name: 'Move step 3 up' }));
  expect(stepMoves()).toEqual(['Crossover', 'Hesitation', 'Behind the back']);
  fireEvent.click(stepList().getByRole('button', { name: 'Move step 1 down' }));
  expect(stepMoves()).toEqual(['Hesitation', 'Crossover', 'Behind the back']);

  // Duplicate and remove steps.
  fireEvent.click(stepList().getByRole('button', { name: 'Duplicate step 2' }));
  expect(stepMoves()).toEqual(['Hesitation', 'Crossover', 'Crossover', 'Behind the back']);
  fireEvent.click(stepList().getByRole('button', { name: 'Remove step 3' }));
  expect(stepMoves()).toEqual(['Hesitation', 'Crossover', 'Behind the back']);

  fireEvent.change(screen.getByLabelText('Wait after step 1 (ms)'), { target: { value: '250' } });
  fireEvent.change(screen.getByLabelText('Combo name'), { target: { value: 'Ankle breaker' } });
  selectValue(assignmentSelect('largeLeft'), comboIds[0]);
  await save();

  const [added] = page.profile().luaScripts.filter((item: any) => item.id !== 'own');
  expect(added.name).toBe('Dribble Moves · Ankle breaker');
  expect(added.source).toContain('local steps = {\n    { "hesitation", 250 },\n    { "crossover", 120 },\n    { "behind-back", 120 },\n}\n');
  expect(bound(page.profile(), added.id)).toEqual(['largeLeft']);
});

it('reopens a saved combo, duplicates it, edits it, and deletes both', async () => {
  const combo = { id: comboIds[0], name: 'Dribble Moves · Mine', source: writeCombo([{ move: 'crossover', wait: 90 }, { move: 'spin', wait: 70 }]), tuning: {} };
  const page = open({ scripts: [own, combo], bindings: [binding('largeLeft', combo.id)] });
  await loaded();
  expect(stepMoves()).toEqual(['Crossover', 'Spin']);
  fireEvent.click(screen.getByRole('button', { name: 'Move step 2 up' }));
  expect(stepMoves()).toEqual(['Spin', 'Crossover']);
  // WaitField should stay synced after reordering.
  expect(screen.getByLabelText('Wait after step 1 (ms)')).toHaveProperty('value', '70');

  fireEvent.click(screen.getByRole('button', { name: 'Duplicate' }));
  expect(screen.getByLabelText('Combo name')).toHaveProperty('value', 'Mine copy');
  await save();
  expect(page.profile().luaScripts.filter((item: any) => item.id !== 'own')).toHaveLength(2);

  const savedCombo = page.profile().luaScripts.find((item: any) => item.id === combo.id);
  expect(readCombo(savedCombo.source)).toEqual([{ move: 'spin', wait: 70 }, { move: 'crossover', wait: 90 }]);

  fireEvent.click(screen.getByRole('button', { name: 'Delete combo' }));
  await waitFor(() => expect(screen.getByLabelText('Combo name')).toHaveProperty('value', 'Mine'));
  fireEvent.click(screen.getByRole('button', { name: 'Delete combo' }));
  await save();
  expect(page.profile().luaScripts).toEqual([own]);
  expect(bound(page.profile(), combo.id)).toEqual([]);
});

it('blocks saving an empty combo and keeps standalone moves out of combo quick-add', () => {
  open();
  fireEvent.click(screen.getAllByRole('button', { name: 'New combo' })[0]);
  const addGroup = within(screen.getByRole('group', { name: 'Add a move to combo' }));
  expect(addGroup.queryByRole('button', { name: 'Add Size up to combo' })).toBeNull();
  expect(addGroup.queryByRole('button', { name: 'Add Escape to combo' })).toBeNull();
  expect(addGroup.queryByRole('button', { name: 'Add Breakdown to combo' })).toBeNull();
  expect(screen.getByRole('button', { name: 'Save moves' })).toHaveProperty('disabled', true);
  expect(screen.getByText('Add a move to “Combo 1”, or delete it.')).toBeTruthy();
});

it('leaves a combo whose Lua was rewritten to the script editor while still allowing assignment', async () => {
  const combo = { id: comboIds[0], name: 'Dribble Moves · Mine', source: 'wait(1)', tuning: {} };
  const page = open({ scripts: [combo] });
  await loaded();
  expect(screen.getByText(/Its Lua was changed in Controller/)).toBeTruthy();
  expect(screen.queryByRole('list', { name: 'Combo steps' })).toBeNull();
  selectValue(assignmentSelect('largeLeft'), combo.id);
  await save();
  expect(bound(page.profile(), combo.id)).toEqual(['largeLeft']);
});

it('warns about the shot button and about a running Auto-assistance, and starts scripts from here', () => {
  const page = open({ live: { connected: true }, status: { output: { armed: true } }, settings: { pluginAssistance: { enabled: true, inputMode: 'rhythm', trigger: 'largeRight' } } });
  expect(screen.queryByText(/also your Auto-assistance shot button/)).toBeNull();
  selectValue(assignmentSelect('largeRight'), move('crossover').id);
  expect(screen.getByText(/Lower right paddle is also your Auto-assistance shot button/)).toBeTruthy();
  expect(screen.getByText(/Saving turns Auto-assistance off/)).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Start controller and run scripts' }));
  expect(page.command).toHaveBeenCalledWith('scriptsSet', { enabled: true });
});

it('keeps the choices when Studio cannot save, and discards them on request', async () => {
  open({ fail: 'luaSave' });
  selectValue(assignmentSelect('largeLeft'), move('crossover').id);
  fireEvent.click(screen.getByRole('button', { name: 'Save moves' }));
  await screen.findByText('Studio could not save that.');
  expect(panel().getByText('Unsaved changes')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Discard edits' }));
  expect(assignmentSelect('largeLeft').textContent).toContain('Normal input');
});
