import { useState } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { GameAddonPage } from './TestHost';
import { moves } from '../../dist/ui/dribbleScripts.js';
import { comboIds, readCombo, writeCombo } from '../../dist/ui/DribbleMoves.js';

afterEach(cleanup);
const vision = { plugins: [{ id: 'nba2k27', name: 'NBA 2K27' }], selectedPluginId: 'nba2k27', profiles: [], settings: {}, sources: [], status: {} };
const move = (file: string) => moves.find(item => item.file === file)!;
const own = { id: 'own', name: 'My script', source: 'wait(5)', tuning: {} };
const binding = (control: string, luaScriptId: string | null = null) =>
  ({ control, label: control, script: luaScriptId ? 'lua' : 'passthrough', enabled: true, consume: !!luaScriptId, luaScriptId });

const names: Record<string, string> = { largeLeft: 'Lower left paddle', largeRight: 'Lower right paddle', smallLeft: 'Upper left paddle', a: 'A' };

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
      addon={{ gameId: 'nba2k27', pluginId: 'nba2k27', title: 'NBA 2K27' }} onBack={vi.fn()} />;
  }
  render(<Page />);
  fireEvent.click(screen.getByRole('tab', { name: 'Dribble moves' }));
  return { command, profile: () => profile, changes: () => command.mock.calls.filter(call => call[0] !== 'luaGet') };
}
const save = async () => {
  fireEvent.click(screen.getByRole('button', { name: 'Save moves' }));
  await waitFor(() => expect(screen.getByText('All changes saved')).toBeTruthy());
};
const loaded = () => waitFor(() => expect(screen.getByLabelText('Flick length (ms)')).toHaveProperty('disabled', false));
const palette = (label: string) => within(screen.getByRole('group', { name: 'Moves and combos' })).getByRole('button', { name: new RegExp('^' + label + '(?: |$)') });
const button = (control: string) => screen.getByRole('button', { name: new RegExp('^' + names[control] + ':') });
const builder = () => within(screen.getByRole('group', { name: 'Combo steps' }));
const steps = () => builder().queryAllByRole('button', { name: /^Step / }).map(item => item.getAttribute('aria-label'));
// jsdom has no layout, so say which element is under the pointer.
function drag(from: HTMLElement, to: HTMLElement | null, end: 'up' | 'escape' = 'up') {
  document.elementFromPoint = () => to;
  fireEvent.pointerDown(from, { button: 0, buttons: 1, clientX: 5, clientY: 5 });
  fireEvent.pointerMove(window, { buttons: 1, clientX: 60, clientY: 60 });
  if (end === 'escape') fireEvent.keyDown(window, { key: 'Escape' });
  fireEvent.pointerUp(window, { clientX: 60, clientY: 60 });
  fireEvent.click(document.body); // A browser ends a drag with a click.
}
const place = (label: string, control: string) => { fireEvent.click(palette(label)); fireEvent.click(button(control)); };
const bound = (profile: any, id: string) => profile.bindings.filter((item: any) => item.script === 'lua' && item.luaScriptId === id).map((item: any) => item.control);
const script = (file: string, more = {}) => ({ id: move(file).id, name: move(file).label, source: move(file).source, tuning: {}, ...more });

it('drags a move onto a button and saves it to the controller profile', async () => {
  const page = open({ bindings: [binding('a', 'own')] });
  expect(screen.getByText(/2K bans accounts/)).toBeTruthy();
  drag(palette('Crossover'), button('largeLeft'));
  expect(button('largeLeft').getAttribute('aria-label')).toBe('Lower left paddle: Crossover');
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

it('assigns with two clicks, for a keyboard or touch', async () => {
  const page = open();
  fireEvent.click(palette('Spin'));
  expect(screen.getByText('Spin is picked up. Now choose a button for it.')).toBeTruthy();
  fireEvent.click(button('smallLeft'));
  await save();
  expect(bound(page.profile(), move('spin').id)).toEqual(['smallLeft']);
});

it('leaves everything alone when a drag is cancelled or misses', () => {
  open();
  drag(palette('Crossover'), button('largeLeft'), 'escape');
  drag(palette('Crossover'), null);
  expect(button('largeLeft').getAttribute('aria-label')).toBe('Lower left paddle: Normal input');
  expect(screen.getByText('All changes saved')).toBeTruthy();
});

it('does not take a button from another script', () => {
  open({ bindings: [binding('a', 'own')] });
  expect(button('a').getAttribute('aria-label')).toBe('A: My script');
  expect(button('a')).toHaveProperty('disabled', true);
  drag(palette('Crossover'), button('a'));
  expect(screen.getByText('A already runs My script. Free it in Controller first.')).toBeTruthy();
  expect(screen.getByText('All changes saved')).toBeTruthy();
});

it('swaps two moves by dragging one button onto the other', async () => {
  const page = open({ scripts: [script('crossover'), script('spin')], bindings: [binding('largeLeft', move('crossover').id), binding('largeRight', move('spin').id)] });
  await loaded();
  drag(button('largeLeft'), button('largeRight'));
  await save();
  expect(bound(page.profile(), move('crossover').id)).toEqual(['largeRight']);
  expect(bound(page.profile(), move('spin').id)).toEqual(['largeLeft']);
});

it('manages moves that are already in the profile, with their saved settings', async () => {
  const saved = script('crossover', { tuning: { 'flick-ms': 45 }, origin: { packId: 'nba2k27-dribble-moves' } });
  const page = open({ scripts: [saved], bindings: [binding('largeLeft', saved.id)] });
  await waitFor(() => expect(screen.getByLabelText('Flick length (ms)')).toHaveProperty('value', '45'));
  drag(button('largeLeft'), button('smallLeft'));
  fireEvent.change(screen.getByLabelText('Flick length (ms)'), { target: { value: '90' } });
  await save();
  expect(page.profile().luaScripts[0]).toMatchObject({ ...saved, tuning: { 'flick-ms': 90 } });
  expect(bound(page.profile(), saved.id)).toEqual(['smallLeft']);
});

it('removes a move that is no longer used, but keeps a copy the player edited', async () => {
  const edited = script('spin', { source: 'wait(9)' });
  const page = open({ scripts: [script('crossover'), edited], bindings: [binding('largeLeft', move('crossover').id), binding('largeRight', edited.id)] });
  await loaded();
  fireEvent.click(screen.getByRole('button', { name: 'Remove Crossover from Lower left paddle' }));
  fireEvent.click(screen.getByRole('button', { name: 'Remove Spin from Lower right paddle' }));
  await save();
  expect(page.profile().luaScripts).toEqual([edited]);
  expect(page.profile().bindings.every((item: any) => item.script === 'passthrough')).toBe(true);
});

it('builds a combo by dragging moves, and puts it on a button', async () => {
  const page = open();
  fireEvent.click(screen.getByRole('button', { name: 'New combo' }));
  const track = () => screen.getByRole('group', { name: 'Combo steps' });
  drag(palette('Crossover'), track());
  drag(palette('Spin'), track());
  drag(palette('Hesitation'), builder().getByRole('button', { name: 'Step 1: Crossover' }));
  expect(steps()).toEqual(['Step 1: Hesitation', 'Step 2: Crossover', 'Step 3: Spin']);
  drag(builder().getByRole('button', { name: 'Step 1: Hesitation' }), track());
  expect(steps()).toEqual(['Step 1: Crossover', 'Step 2: Spin', 'Step 3: Hesitation']);
  fireEvent.change(screen.getByLabelText('Wait after step 1 (ms)'), { target: { value: '250' } });
  fireEvent.change(screen.getByLabelText('Combo name'), { target: { value: 'Ankle breaker' } });
  drag(palette('Ankle breaker'), button('largeLeft'));
  await save();
  const [added] = page.profile().luaScripts.filter((item: any) => item.id !== 'own');
  expect(added.name).toBe('Dribble Moves · Ankle breaker');
  expect(added.source).toContain('local steps = {\n    { "crossover", 250 },\n    { "spin", 120 },\n    { "hesitation", 120 },\n}\n');
  expect(bound(page.profile(), added.id)).toEqual(['largeLeft']);
});

it('reopens a saved combo, edits it without a mouse, and deletes it', async () => {
  const combo = { id: comboIds[0], name: 'Dribble Moves · Mine', source: writeCombo([{ move: 'crossover', wait: 90 }, { move: 'spin', wait: 70 }]), tuning: {} };
  const page = open({ scripts: [own, combo], bindings: [binding('largeLeft', combo.id)] });
  await loaded();
  expect(button('largeLeft').getAttribute('aria-label')).toBe('Lower left paddle: Mine');
  fireEvent.click(palette('Mine'));
  expect(steps()).toEqual(['Step 1: Crossover', 'Step 2: Spin']);
  fireEvent.click(screen.getByRole('button', { name: 'Move step 2 earlier' }));
  fireEvent.click(screen.getByRole('button', { name: 'Remove step 2' }));
  fireEvent.click(palette('Stepback'));
  fireEvent.click(screen.getByRole('button', { name: 'Add Stepback' }));
  await save();
  expect(readCombo(page.profile().luaScripts.find((item: any) => item.id === combo.id).source)).toEqual([{ move: 'spin', wait: 70 }, { move: 'stepback', wait: 120 }]);
  fireEvent.click(screen.getByRole('button', { name: 'Delete combo' }));
  await save();
  expect(page.profile().luaScripts).toEqual([own]);
  expect(bound(page.profile(), combo.id)).toEqual([]);
});

it('does not save an empty combo, and keeps held moves out of combos', () => {
  open();
  fireEvent.click(screen.getByRole('button', { name: 'New combo' }));
  drag(palette('Size up'), screen.getByRole('group', { name: 'Combo steps' }));
  expect(screen.getByText('Size up can’t be part of a combo.')).toBeTruthy();
  expect(steps()).toEqual([]);
  expect(screen.getByRole('button', { name: 'Save moves' })).toHaveProperty('disabled', true);
  expect(screen.getByText('Add a move to “Combo 1”, or delete it.')).toBeTruthy();
});

it('leaves a combo whose Lua was rewritten to the script editor', async () => {
  const combo = { id: comboIds[0], name: 'Dribble Moves · Mine', source: 'wait(1)', tuning: {} };
  open({ scripts: [combo] });
  await loaded();
  fireEvent.click(palette('Mine'));
  expect(screen.getByText(/Its Lua was changed in Controller/)).toBeTruthy();
  expect(screen.queryByRole('group', { name: 'Combo steps' })).toBeNull();
});

it('warns about the shot button and about a running Auto-assistance, and starts scripts from here', () => {
  const page = open({ live: { connected: true }, status: { output: { armed: true } }, settings: { pluginAssistance: { enabled: true, inputMode: 'rhythm', trigger: 'largeRight' } } });
  expect(screen.queryByText(/also your Auto-assistance shot button/)).toBeNull();
  place('Crossover', 'largeRight');
  expect(screen.getByText(/Lower right paddle is also your Auto-assistance shot button/)).toBeTruthy();
  expect(screen.getByText(/Saving turns Auto-assistance off/)).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Start controller and run scripts' }));
  expect(page.command).toHaveBeenCalledWith('scriptsSet', { enabled: true });
});

it('keeps the choices when Studio cannot save, and discards them on request', async () => {
  open({ fail: 'luaSave' });
  place('Crossover', 'largeLeft');
  fireEvent.click(screen.getByRole('button', { name: 'Save moves' }));
  await screen.findByText('Studio could not save that.');
  expect(screen.getByText('Unsaved changes')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Discard edits' }));
  expect(button('largeLeft').getAttribute('aria-label')).toBe('Lower left paddle: Normal input');
});
