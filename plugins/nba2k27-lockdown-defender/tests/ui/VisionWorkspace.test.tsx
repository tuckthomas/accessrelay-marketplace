import { expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { GameAddonPage } from './TestHost';

it('reviews a defensive plan without starting capture or invoking controller commands', async () => {
  const command = vi.fn();
  const id = 'nba2k27-lockdown-defender';
  render(<GameAddonPage state={{ plugins: [{ id, name: 'Lockdown Defender' }], selectedPluginId: id, sources: [] }}
    status={{}} command={command} addon={{ gameId: id, pluginId: id, title: 'Lockdown Defender' }} onBack={vi.fn()} />);
  const input = await screen.findByLabelText('Replay report');
  const rows = [{ seconds: 0, view: { state: 'off' } }, { seconds: 1, view: { state: 'guarding',
    me: { at: { across: 0, out: 12 } }, matchup: { at: { across: 3, out: 16 } },
    wish: { target: { across: 1, out: 12 }, reason: 'mirror' } } }];
  const choose = (value: unknown) => fireEvent.change(input, { target: { files: [{ text: async () => JSON.stringify(value) }] } });
  choose(rows);
  expect(await screen.findByText('Matchup distance · 5.0 ft')).toBeTruthy();
  expect(screen.getByRole('img', { name: /Defensive half court/ })).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Previous scan' }));
  expect(screen.getByText('Tracking off')).toBeTruthy();
  choose([]);
  expect(await screen.findByText(/Raw scans/)).toBeTruthy();
  expect(command).not.toHaveBeenCalled();
});

it.skipIf(!process.env.DEFENSE_REPORT)('opens a local recording report in the installed UI format', async () => {
  const { readFileSync } = await import('node:fs');
  const report = readFileSync(process.env.DEFENSE_REPORT!, 'utf8');
  const id = 'nba2k27-lockdown-defender';
  const command = vi.fn();
  render(<GameAddonPage state={{ plugins: [{ id, name: 'Lockdown Defender' }], selectedPluginId: id, sources: [] }}
    status={{}} command={command} addon={{ gameId: id, pluginId: id, title: 'Lockdown Defender' }} onBack={vi.fn()} />);
  fireEvent.change(await screen.findByLabelText('Replay report'), { target: { files: [{ text: async () => report }] } });
  expect(await screen.findByText(/Matchup distance/)).toBeTruthy();
  expect(command).not.toHaveBeenCalled();
});

it('arms only on request and permits master off even when output drops', async () => {
  const command = vi.fn().mockResolvedValue(null);
  const id = 'nba2k27-lockdown-defender';
  const props = { state: { plugins: [{ id, name: 'Lockdown Defender' }], sources: [] },
    command, addon: { gameId: id, pluginId: id, title: 'Lockdown Defender' }, onBack: vi.fn() };
  const view = render(<GameAddonPage {...props} status={{ session: { running: true }, controllerConnection: { connected: true } }} />);
  expect(command).not.toHaveBeenCalled();
  fireEvent.click(await screen.findByRole('button', { name: 'Enable Lockdown Defender' }));
  expect(command).toHaveBeenCalledWith('movementSet', expect.objectContaining({ id, enabled: true, control: 'SmallLeft' }));
  view.rerender(<GameAddonPage {...props} status={{ movement: { id, enabled: true, message: 'Guarding' } }} />);
  for (const label of ['Hold to guard', 'Defensive distance', 'Aggression', 'Prediction', 'Movement smoothing']) {
    const help = await screen.findByRole('button', { name: 'About ' + label });
    fireEvent.focus(help);
    expect(screen.getByRole('tooltip').id).toBe(help.getAttribute('aria-describedby'));
    fireEvent.keyDown(help, { key: 'Escape' });
    expect(screen.queryByRole('tooltip')).toBeNull();
  }
  expect(command).toHaveBeenCalledTimes(1);
  fireEvent.click(await screen.findByRole('button', { name: 'Disable Lockdown Defender' }));
  expect(command).toHaveBeenLastCalledWith('movementSet', { id, enabled: false });
});

it('saves the last adjustment for the overlay even when leaving immediately, without enabling movement', async () => {
  const command = vi.fn().mockResolvedValue(null);
  const id = 'nba2k27-lockdown-defender';
  const view = render(<GameAddonPage state={{ plugins: [{ id, name: 'Lockdown Defender' }], sources: [] }}
    status={{}} command={command} addon={{ gameId: id, pluginId: id, title: 'Lockdown Defender' }} onBack={vi.fn()} />);
  const distance = await screen.findByRole('slider', { name: /Defensive distance/ });
  fireEvent.change(distance, { target: { value: '6' } });
  fireEvent.change(distance, { target: { value: '7.5' } });
  view.unmount();
  localStorage.removeItem(id + '.preferences');
  expect(command).toHaveBeenCalledTimes(1);
  expect(command).toHaveBeenCalledWith('movementConfigure', {
    id, settings: { control: 'SmallLeft', distance: 7.5, aggression: 85, prediction: 200, smoothing: 30,
      defenseMode: 'sagZone', sitPaint: false, smartLt: true, handsUp: true, rebound: true, attemptSteals: false }
  });
});

it('saves stance and assignment options together for Autopilot without arming output', async () => {
  const command = vi.fn().mockResolvedValue(null);
  const id = 'nba2k27-lockdown-defender';
  const view = render(<GameAddonPage state={{ plugins: [{ id, name: 'Lockdown Defender' }], sources: [] }}
    status={{}} command={command} addon={{ gameId: id, pluginId: id, title: 'Lockdown Defender' }} onBack={vi.fn()} />);
  const paint = await screen.findByRole('checkbox', { name: 'Sit Paint' }) as HTMLInputElement;
  expect(paint.checked).toBe(false);
  fireEvent.click(paint);
  expect(paint.checked).toBe(true);
  expect((screen.getAllByRole('slider')[0] as HTMLInputElement).disabled).toBe(true);
  for (const name of ['Smart LT feathering', 'Auto hands-up contest', 'Rebound', 'Attempt steals'])
    fireEvent.click(await screen.findByRole('checkbox', { name }));
  view.unmount();
  localStorage.removeItem(id + '.preferences');
  expect(command).toHaveBeenLastCalledWith('movementConfigure', {
    id, settings: expect.objectContaining({ sitPaint: true, smartLt: false, handsUp: false, rebound: false, attemptSteals: true })
  });
});
