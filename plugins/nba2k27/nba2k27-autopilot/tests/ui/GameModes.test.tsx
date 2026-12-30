// @vitest-environment jsdom
import { readFileSync } from 'node:fs';
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import * as React from 'react';
import * as ui from '@studio/ui';
import { selectValue } from '@studio/select-test-helper';
import { createPlugin } from '../../dist/ui/index.js';

afterEach(cleanup);
const { VisionWorkspace } = createPlugin({ apiVersion: 1, React, ui });
const id = 'nba2k27-autopilot';
const own = ['creation', 'shotSelection', 'dontPass', 'callForPassIntervalSeconds'];

// Keeps the mode settings apart as the add-on does.
function backend(saved: Record<string, any> = {}) {
  const start = { shotSelection: 'threePointOnly', dontPass: false, callForPassIntervalSeconds: 3.5, creation: { maxMoves: 2 } };
  const shared: Record<string, any> = { gameMode: 'street-kings', midRangeDone: 212, threePointDone: 31, ...saved };
  const modes: Record<string, any> = { 'street-kings': { ...start }, 'open-court-athletics': { ...start } };
  const command = vi.fn(async (action: string, args: any) => {
    if (action === 'autopilotConfigure') {
      if (args.settings.gameMode) shared.gameMode = args.settings.gameMode;
      for (const [key, value] of Object.entries(args.settings)) (own.includes(key) ? modes[shared.gameMode] : shared)[key] = value;
    }
    return { state: { ...shared, ...modes[shared.gameMode] } };
  });
  return { command, shared, modes };
}
const tab = (name: string) => screen.getByRole('tab', { name }) as HTMLButtonElement;
const panel = () => screen.getByRole('tabpanel');
const box = (name: string) => screen.getByRole('checkbox', { name }) as HTMLInputElement;
const ready = () => waitFor(() => expect(box("Don't pass").disabled).toBe(false));

it('puts auto-restart first, then each media player logo above its game mode name, then that mode', async () => {
  const { command } = backend();
  const page = render(<VisionWorkspace command={command} status={{}} />);
  await ready();
  const order = [...page.container.querySelectorAll('h2,h3,[role="tablist"]')]
    .map(node => node.getAttribute('role') === 'tablist' ? 'tabs' : node.textContent);
  expect(order).toEqual(['Auto-restart', 'tabs', 'Live Autopilot (offline only)', 'Gameplay', 'Shot creation', 'Shooting goals', 'Court overlay']);
  const first = page.container.querySelector('.card') as HTMLElement;
  for (const name of ['Advance post-game rematch prompts automatically', 'Street Kings – King of Court', 'Open Court Athletics – Play again'])
    expect(first.contains(box(name))).toBe(true);

  const tabs = within(screen.getByRole('tablist', { name: 'Game mode' })).getAllByRole('tab');
  expect(tabs.map(item => item.textContent)).toEqual(['Street Kings', 'Open Court Athletics']);
  const ids = ['street-kings', 'open-court-athletics'];
  tabs.forEach((item, index) => {
    const logo = item.firstElementChild;
    const png = readFileSync(`../nba2k27-auto-green/icons/${ids[index]}.png`);
    expect(logo?.tagName).toBe('IMG');
    expect(logo?.getAttribute('src')).toBe('data:image/png;base64,' + png.toString('base64'));
    expect(logo?.getAttribute('alt')).toBe('');
    expect(item.lastElementChild?.textContent).toBe(item.textContent);
  });
  expect(tab('Street Kings').getAttribute('aria-selected')).toBe('true');
  expect(panel().getAttribute('aria-labelledby')).toBe(tab('Street Kings').id);
  expect(tab('Street Kings').getAttribute('aria-controls')).toBe(panel().id);
});

it('shows and saves each mode’s own settings and leaves goals and restarts shared', async () => {
  const { command, shared, modes } = backend({ autoStartOpenRun: true });
  render(<VisionWorkspace command={command} status={{}} />);
  await waitFor(() => expect(box("Don't pass").checked).toBe(false));
  await ready();
  fireEvent.click(box("Don't pass"));
  await ready();
  const moves = () => screen.getByRole('spinbutton', { name: /Maximum consecutive moves/ }) as HTMLInputElement;
  fireEvent.change(moves(), { target: { value: '5' } });
  // Leaving the field by clicking the other tab keeps both the edit and the click.
  fireEvent.blur(moves());
  fireEvent.click(tab('Open Court Athletics'));
  await waitFor(() => expect(moves().value).toBe('2'));
  await ready();
  expect(command).toHaveBeenLastCalledWith('autopilotConfigure', { id, settings: { gameMode: 'open-court-athletics' } });
  expect(tab('Open Court Athletics').getAttribute('aria-selected')).toBe('true');
  expect(panel().getAttribute('aria-labelledby')).toBe(tab('Open Court Athletics').id);
  expect(within(panel()).getByText(/Plays Open Court Athletics with the settings in this tab/)).toBeTruthy();
  expect(box("Don't pass").checked).toBe(false);
  expect(box('Open Court Athletics – Play again').checked).toBe(true);
  expect(screen.getByText('212')).toBeTruthy();
  selectValue(within(panel()).getByRole('combobox', { name: /Shot selection/ }), 'sequential');
  await ready();
  expect(modes).toMatchObject({
    'street-kings': { dontPass: true, shotSelection: 'threePointOnly', creation: { maxMoves: 5 } },
    'open-court-athletics': { dontPass: false, shotSelection: 'sequential', creation: { maxMoves: 2 } },
  });
  fireEvent.click(tab('Street Kings'));
  await waitFor(() => expect(moves().value).toBe('5'));
  expect(box("Don't pass").checked).toBe(true);
  expect(shared).toMatchObject({ midRangeDone: 212, threePointDone: 31, autoStartOpenRun: true });
});

it('opens on the saved mode, moves with the arrow keys and stays put during play', async () => {
  const { command } = backend({ gameMode: 'open-court-athletics' });
  const page = render(<VisionWorkspace command={command} status={{}} />);
  await waitFor(() => expect(tab('Open Court Athletics').getAttribute('aria-selected')).toBe('true'));
  await ready();
  expect([tab('Street Kings').tabIndex, tab('Open Court Athletics').tabIndex]).toEqual([-1, 0]);
  for (const [key, from, to] of [['ArrowRight', 'Open Court Athletics', 'Street Kings'], ['End', 'Street Kings', 'Open Court Athletics'],
    ['ArrowLeft', 'Open Court Athletics', 'Street Kings']]) {
    fireEvent.keyDown(tab(from), { key });
    expect(document.activeElement).toBe(tab(to));
    await waitFor(() => expect(tab(to).getAttribute('aria-selected')).toBe('true'));
    await ready();
    expect(document.activeElement).toBe(tab(to));
  }
  const calls = command.mock.calls.length;
  fireEvent.click(tab('Street Kings'));
  expect(command).toHaveBeenCalledTimes(calls);
  page.rerender(<VisionWorkspace command={command} status={{ autopilot: { id, active: true } }} />);
  expect(tab('Street Kings').disabled && tab('Open Court Athletics').disabled).toBe(true);
  expect(screen.getByRole('button', { name: 'Stop Autopilot' })).toBeTruthy();
});

it('returns to the previous mode when the switch cannot be saved', async () => {
  const command = vi.fn().mockResolvedValueOnce({ state: { dontPass: false } }).mockRejectedValueOnce(new Error('Save failed'));
  render(<VisionWorkspace command={command} status={{}} />);
  await ready();
  fireEvent.click(tab('Open Court Athletics'));
  expect(await screen.findByText('Save failed')).toBeTruthy();
  expect(tab('Street Kings').getAttribute('aria-selected')).toBe('true');
});
