import { useState } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { GameAddonPage } from './TestHost';
import { moves } from '../../dist/ui/quickStopScripts.js';

afterEach(cleanup);
const vision = {
  plugins: [{ id: 'nba2k27-quick-stop', name: 'Quick Stop' }],
  selectedPluginId: 'nba2k27-quick-stop',
  profiles: [],
  settings: {},
  sources: [],
  status: {},
};
const move = (file: string) => moves.find(item => item.file === file)!;
const binding = (control: string, luaScriptId: string | null = null) =>
  ({ control, label: control, script: luaScriptId ? 'lua' : 'passthrough', enabled: true, consume: !!luaScriptId, luaScriptId });

const names: Record<string, string> = {
  largeLeft: 'Lower left paddle',
  largeRight: 'Lower right paddle',
  smallLeft: 'Upper left paddle',
};

function open({ scripts = [], bindings = [], live = {}, status = {}, settings = {} }: { scripts?: any[]; bindings?: any[]; live?: any; status?: any; settings?: any } = {}) {
  const command = vi.fn(), visionCommand = vi.fn();
  let profile: any = {
    id: 'p1',
    name: 'My guard',
    gamePack: null,
    luaScripts: scripts,
    bindings: ['largeLeft', 'largeRight', 'smallLeft'].map(control => bindings.find(item => item.control === control) ?? binding(control)),
  };
  function Page() {
    const [active, setActive] = useState(profile);
    command.mockImplementation(async (action: string, args: any) => {
      const next = structuredClone(profile);
      if (action === 'luaGet') return next.luaScripts.find((item: any) => item.id === args.id);
      if (action === 'luaSave') next.luaScripts = [...next.luaScripts.filter((item: any) => item.id !== args.script.id), args.script];
      else throw new Error('Unexpected ' + action);
      profile = next;
      setActive(next);
      return { message: 'Saved' };
    });
    const state = {
      activeProfile: { ...active, luaScripts: active.luaScripts.map(({ id, name, addOnSteps }: any) => ({ id, name, addOnSteps })) },
      controls: active.bindings.map((item: any) => ({ id: item.control, label: names[item.control] })),
    };
    return <GameAddonPage state={{ ...vision, settings }} status={status} command={visionCommand} controller={{ state, status: live, command }}
      addon={{ gameId: 'nba2k27-quick-stop', pluginId: 'nba2k27-quick-stop', title: 'Quick Stop' }} onBack={vi.fn()} />;
  }
  render(<Page />);
  return { command, profile: () => profile };
}

const script = (file: string, more = {}) => ({ id: move(file).id, name: 'Quick Stop · ' + move(file).label, source: move(file).source, tuning: {}, ...more });

it('renders all four Quick Stop actions and directs assignment to Controller page', () => {
  open();
  expect(screen.getByText(/2K bans accounts/)).toBeTruthy();
  expect(screen.getByText('Auto Quick Stop')).toBeTruthy();
  expect(screen.getByText('L2 / LT Quick Stop')).toBeTruthy();
  expect(screen.queryByText('Insta-Stop & Shoot')).toBeNull();
  expect(screen.getByText(/Controller → Button mapping/)).toBeTruthy();
  expect(screen.getByText('Auto Quick Stop (Ball Right Hand)')).toBeTruthy();
  expect(screen.getByText('Auto Quick Stop (Ball Left Hand)')).toBeTruthy();
  expect(screen.getAllByText('Assign on Controller page')).toHaveLength(4);
  expect(screen.getByLabelText('Auto flick length (ms)')).toHaveProperty('disabled', true);
});

it('shows read-only Controller assignment badges and saves updated timings', async () => {
  const page = open({
    scripts: [script('auto-quick-stop'), script('l2-quick-stop')],
    bindings: [binding('largeLeft', move('auto-quick-stop').id), binding('smallLeft', move('l2-quick-stop').id)],
  });
  await waitFor(() => expect(screen.getByLabelText('Auto flick length (ms)')).toHaveProperty('disabled', false));
  expect(screen.getByText('Lower left paddle')).toBeTruthy();
  expect(screen.getByText('Upper left paddle')).toBeTruthy();

  fireEvent.change(screen.getByLabelText('Auto flick length (ms)'), { target: { value: '55' } });
  fireEvent.change(screen.getByLabelText('L2 / LT tap length (ms)'), { target: { value: '60' } });
  fireEvent.change(screen.getByLabelText('Feet settle pause (ms)'), { target: { value: '50' } });
  fireEvent.click(screen.getByRole('button', { name: 'Save timings' }));
  await waitFor(() => expect(screen.getByText('All changes saved')).toBeTruthy());

  const profile = page.profile();
  const auto = profile.luaScripts.find((item: any) => item.id === move('auto-quick-stop').id);
  const l2 = profile.luaScripts.find((item: any) => item.id === move('l2-quick-stop').id);
  expect(auto.tuning).toMatchObject({ 'flick-ms': 55, 'l2-tap-ms': 60, 'settle-ms': 50 });
  expect(l2.tuning).toMatchObject({ 'flick-ms': 55, 'l2-tap-ms': 60, 'settle-ms': 50 });
});

it('shows the mapped paddle for an action inside a saved chain', async () => {
  open({ scripts: [{ id: 'chain', name: 'Combined', tuning: {}, addOnSteps: [
    { pluginId: 'nba2k27-quick-stop', actionId: 'auto-quick-stop' },
  ] }], bindings: [binding('largeLeft', 'chain')] });
  expect(screen.getByText('Lower left paddle')).toBeTruthy();
  await waitFor(() => expect(screen.getByLabelText('Auto flick length (ms)')).toHaveProperty('disabled', false));
});
