import { useState } from 'react';
import { selectValue } from '@studio/select-test-helper';
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { GameAddonPage } from './TestHost';
import { moves } from '../../dist/ui/dribbleScripts.js';

afterEach(cleanup);
const vision = { plugins: [{ id: 'nba2k27', name: 'NBA 2K27' }], selectedPluginId: 'nba2k27', profiles: [], settings: {}, sources: [], status: {} };
const move = (file: string) => moves.find(item => item.file === file)!;
const own = { id: 'own', name: 'My script', source: 'wait(5)', tuning: {} };
const binding = (control: string, luaScriptId: string | null = null) =>
  ({ control, label: control, script: luaScriptId ? 'lua' : 'passthrough', enabled: true, consume: !!luaScriptId, luaScriptId });

// Answers the same commands as Studio's controller service, on one profile.
function open({ scripts = [own], bindings = [], fail }: { scripts?: any[]; bindings?: any[]; fail?: string } = {}) {
  const command = vi.fn();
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
      else throw new Error('Unexpected ' + action);
      profile = next; setActive(next); return { message: 'Saved' };
    });
    // Studio lists scripts without their source.
    const state = { activeProfile: { ...active, luaScripts: active.luaScripts.map(({ id, name }: any) => ({ id, name })) },
      controls: active.bindings.map((item: any) => ({ id: item.control, label: 'Button ' + item.control })) };
    return <GameAddonPage state={vision} status={{}} command={vi.fn()} controller={{ state, status: {}, command }}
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
const offered = (label: string) => {
  fireEvent.keyDown(screen.getByRole('combobox', { name: 'Button for ' + label }), { key: 'ArrowDown' });
  const labels = screen.getAllByRole('option').map(item => item.textContent);
  fireEvent.keyDown(screen.getByRole('listbox'), { key: 'Escape' });
  return labels;
};
const bound = (profile: any, id: string) => profile.bindings.filter((item: any) => item.script === 'lua' && item.luaScriptId === id).map((item: any) => item.control);

it('adds a chosen move to the current controller profile and leaves the rest alone', async () => {
  const page = open({ bindings: [binding('a', 'own')] });
  expect(screen.getAllByRole('combobox', { name: /^Button for / })).toHaveLength(12);
  expect(screen.getByText(/2K bans accounts/)).toBeTruthy();
  expect(offered('Crossover')).toEqual(['Not used', 'Button largeLeft', 'Button largeRight', 'Button smallLeft']);
  selectValue(screen.getByRole('combobox', { name: 'Button for Crossover' }), 'largeLeft');
  expect(offered('Spin')).toEqual(['Not used', 'Button largeRight', 'Button smallLeft']);
  fireEvent.change(screen.getByLabelText('Flick length (ms)'), { target: { value: '80' } });
  await save();
  const profile = page.profile(), added = profile.luaScripts.find((item: any) => item.id === move('crossover').id);
  expect(added).toMatchObject({ name: 'Dribble Moves · Crossover', source: move('crossover').source });
  expect(added.tuning).toMatchObject({ 'flick-ms': 80, 'gap-ms': 120, 'combo-2': 3 });
  expect(profile.bindings.find((item: any) => item.control === 'largeLeft')).toMatchObject({ script: 'lua', enabled: true, consume: true, luaScriptId: added.id });
  expect(profile.luaScripts).toHaveLength(2);
  expect(bound(profile, 'own')).toEqual(['a']);
  expect(page.changes()).toHaveLength(2);
});

it('manages moves that are already in the profile, with their saved settings', async () => {
  const saved = { id: move('crossover').id, name: 'Dribble Moves · Crossover', source: move('crossover').source, tuning: { 'flick-ms': 45 }, origin: { packId: 'nba2k27-dribble-moves' } };
  const page = open({ scripts: [saved], bindings: [binding('largeLeft', saved.id)] });
  await waitFor(() => expect(screen.getByLabelText('Flick length (ms)')).toHaveProperty('value', '45'));
  expect(screen.getByRole('combobox', { name: 'Button for Crossover' }).textContent).toContain('Button largeLeft');
  expect(screen.getByText('All changes saved')).toBeTruthy();
  selectValue(screen.getByRole('combobox', { name: 'Button for Crossover' }), 'smallLeft');
  fireEvent.change(screen.getByLabelText('Flick length (ms)'), { target: { value: '90' } });
  await save();
  expect(page.profile().luaScripts[0]).toMatchObject({ ...saved, tuning: { 'flick-ms': 90 } });
  expect(bound(page.profile(), saved.id)).toEqual(['smallLeft']);
});

it('swaps the buttons of two moves', async () => {
  const [cross, spin] = ['crossover', 'spin'].map(file => ({ id: move(file).id, name: file, source: move(file).source, tuning: {} }));
  const page = open({ scripts: [cross, spin], bindings: [binding('largeLeft', cross.id), binding('largeRight', spin.id)] });
  await waitFor(() => expect(screen.getByLabelText('Flick length (ms)')).toHaveProperty('disabled', false));
  selectValue(screen.getByRole('combobox', { name: 'Button for Crossover' }), 'smallLeft');
  selectValue(screen.getByRole('combobox', { name: 'Button for Spin' }), 'largeLeft');
  selectValue(screen.getByRole('combobox', { name: 'Button for Crossover' }), 'largeRight');
  await save();
  expect(bound(page.profile(), cross.id)).toEqual(['largeRight']);
  expect(bound(page.profile(), spin.id)).toEqual(['largeLeft']);
});

it('removes a move that is no longer used, but keeps a copy the player edited', async () => {
  const cross = { id: move('crossover').id, name: 'Crossover', source: move('crossover').source, tuning: {} };
  const edited = { id: move('spin').id, name: 'Spin', source: 'wait(9)', tuning: {} };
  const page = open({ scripts: [cross, edited], bindings: [binding('largeLeft', cross.id), binding('largeRight', edited.id)] });
  await waitFor(() => expect(screen.getByLabelText('Flick length (ms)')).toHaveProperty('disabled', false));
  selectValue(screen.getByRole('combobox', { name: 'Button for Crossover' }), '');
  selectValue(screen.getByRole('combobox', { name: 'Button for Spin' }), '');
  await save();
  expect(page.profile().luaScripts).toEqual([edited]);
  expect(page.profile().bindings.every((item: any) => item.script === 'passthrough')).toBe(true);
});

it('keeps the choices when Studio cannot save, and discards them on request', async () => {
  open({ fail: 'luaSave' });
  selectValue(screen.getByRole('combobox', { name: 'Button for Crossover' }), 'largeLeft');
  fireEvent.click(screen.getByRole('button', { name: 'Save moves' }));
  await screen.findByText('Studio could not save that.');
  expect(screen.getByText('Unsaved changes')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Discard edits' }));
  expect(screen.getByRole('combobox', { name: 'Button for Crossover' }).textContent).toContain('Not used');
});
