import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { GameAddonPage } from './TestHost';

afterEach(cleanup);
const profile = { id: 'p', name: 'My shot', usesShotMeter: true };
const controller = { state: { activeProfile: { id: 'c', name: 'My guard', luaScripts: [], bindings: [] }, controls: [] }, status: {}, command: vi.fn() };
const running = { session: { running: true, modelReady: true, canArm: true }, output: { armed: true }, controllerConnection: { connected: true } };

function open(status: any, { meter = true, command = vi.fn().mockResolvedValue(null) } = {}) {
  const page = (next: any) => <GameAddonPage status={next} command={command} controller={controller} onBack={vi.fn()}
    state={{ plugins: [{ id: 'nba2k27-auto-green', name: 'NBA 2K27' }], selectedPluginId: 'nba2k27-auto-green', profiles: [profile], selectedProfile: profile,
      selectedSourceId: 'source', selectedModelId: 'model', models: [], sources: [], settings: { pluginAssistance: { enabled: meter } }, status: next }}
    addon={{ gameId: 'nba2k27-auto-green', pluginId: 'nba2k27-auto-green', title: 'NBA 2K27' }} />;
  const view = render(page(status));
  return { command, update: (next: any) => view.rerender(page(next)) };
}
const tab = (name: string) => screen.getByRole('tab', { name });
const selected = (name: string) => tab(name).getAttribute('aria-selected') === 'true';

it('opens every tab while Auto-assistance runs, without touching it', () => {
  const { command } = open(running);
  expect(screen.queryByRole('tab', { name: 'Dribble moves' })).toBeNull();
  for (const name of ['Animation model', 'Lua shot trainer', 'Shot meter']) {
    fireEvent.click(tab(name));
    expect(selected(name)).toBe(true);
  }
  expect(screen.getByRole('checkbox', { name: /^Auto-assistance/ })).toHaveProperty('checked', true);
  expect(command).not.toHaveBeenCalled();
});

it('looks at a tab without changing the shot method, running or not', () => {
  const { command } = open({});
  fireEvent.click(tab('Animation model'));
  fireEvent.click(tab('Shot meter'));
  expect(command).not.toHaveBeenCalled();
});

it('changes to the animation model only on request, and says why it waits', async () => {
  const { command, update } = open(running);
  fireEvent.click(tab('Animation model'));
  expect(screen.getByText(/Stop capture to change it/)).toBeTruthy();
  const change = () => screen.getByRole('button', { name: 'Use the animation model' }) as HTMLButtonElement;
  expect(change().disabled).toBe(true);
  expect(screen.getByRole('checkbox', { name: /^Automatic release/ })).toHaveProperty('disabled', true);
  update({});
  expect(screen.getByRole('button', { name: 'Start analysis' })).toHaveProperty('disabled', true);
  fireEvent.click(change());
  await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({ configuration: expect.objectContaining({ enabled: false }) })));
});

it('has nothing to change when the animation model is already in use', () => {
  open({}, { meter: false });
  expect(selected('Animation model')).toBe(true);
  expect(screen.queryByRole('button', { name: 'Use the animation model' })).toBeNull();
  expect(screen.getByRole('button', { name: 'Start analysis' })).toHaveProperty('disabled', false);
});

it('lets Auto-assistance finish starting before it opens another tab', async () => {
  let started!: () => void;
  const command = vi.fn((action: string) => action === 'start' ? new Promise<void>(resolve => { started = resolve; }) : Promise.resolve(null));
  open({ controllerConnection: { connected: true } }, { command: command as any });
  fireEvent.click(screen.getByRole('checkbox', { name: /^Auto-assistance/ }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('start', { loadModel: true, armed: true }));
  fireEvent.click(tab('Animation model'));
  expect(screen.getByText('Opening Animation model when Auto-assistance has started.')).toBeTruthy();
  started();
  await waitFor(() => expect(selected('Animation model')).toBe(true));
  expect(command.mock.calls.map(([action]) => action)).toEqual(['start']);
});
