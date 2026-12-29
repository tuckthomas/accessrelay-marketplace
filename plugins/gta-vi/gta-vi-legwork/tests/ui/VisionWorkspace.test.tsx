import { beforeEach, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { GameAddonPage } from './TestHost';

const id = 'gta-vi-legwork';
const ready = { session: { running: true }, controllerConnection: { connected: true } };
beforeEach(() => localStorage.clear());
function page(command: ReturnType<typeof vi.fn>, status: object) {
  return <GameAddonPage state={{ plugins: [{ id, name: 'Legwork' }], selectedPluginId: id, sources: [] }}
    status={status} command={command} addon={{ gameId: id, pluginId: id, title: 'Legwork' }} onBack={vi.fn()} />;
}

it('requires explicit activation, binds LT, and allows disable after output drops', async () => {
  const command = vi.fn().mockResolvedValue(null);
  const view = render(page(command, ready));
  const enable = await screen.findByRole('button', { name: 'Enable Legwork' });
  expect(command).not.toHaveBeenCalled();
  fireEvent.click(enable);
  await waitFor(() => expect(command).toHaveBeenCalledWith('movementSet', { id, enabled: true, control: 'LeftTrigger',
    settings: { control: 'LeftTrigger', shotsPerTarget: 2, strength: 65, radius: 16 } }));
  view.rerender(page(command, { movement: { id, enabled: true, message: 'Target 1 · 1/2 rounds' } }));
  expect(screen.getByText('Target 1 · 1/2 rounds')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Disable Legwork' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('movementSet', { id, enabled: false }));
});
it('requires a session, connected output and exclusive movement control', async () => {
  const command = vi.fn();
  const view = render(page(command, {}));
  const check = async () => expect((await screen.findByRole('button', { name: 'Enable Legwork' }) as HTMLButtonElement).disabled).toBe(true);
  await check();
  view.rerender(page(command, { ...ready, movement: { enabled: true, id: 'other' } }));
  await check();
  expect(command).not.toHaveBeenCalled();
});
it('shows activation errors without enabling output', async () => {
  const command = vi.fn().mockRejectedValue(new Error('Pose model unavailable'));
  render(page(command, ready));
  fireEvent.click(await screen.findByRole('button', { name: 'Enable Legwork' }));
  expect(await screen.findByText('Pose model unavailable')).toBeTruthy();
  expect(command).toHaveBeenCalledTimes(1);
});

it('saves the selected count, locks it during a hold and restores it on reopening', async () => {
  const command = vi.fn().mockResolvedValue(null);
  const view = render(page(command, ready));
  const count = () => screen.getByRole('slider', { name: 'Shots per target' }) as HTMLInputElement;
  await screen.findByRole('button', { name: 'Enable Legwork' });
  expect(count().value).toBe('2');
  expect([count().min, count().max, count().step]).toEqual(['1', '10', '1']);
  fireEvent.change(count(), { target: { value: '7' } });
  fireEvent.click(screen.getByRole('button', { name: 'Enable Legwork' }));
  const settings = { control: 'LeftTrigger', shotsPerTarget: 7, strength: 65, radius: 16 };
  await waitFor(() => expect(command).toHaveBeenCalledWith('movementSet',
    { id, enabled: true, control: 'LeftTrigger', settings }));
  expect(command).toHaveBeenCalledWith('movementConfigure', { id, settings });
  view.rerender(page(command, { ...ready, movement: { id, enabled: true, message: 'Aiming' } }));
  expect(count().disabled).toBe(true);
  view.unmount();
  render(page(command, ready));
  await screen.findByRole('button', { name: 'Enable Legwork' });
  expect(count().value).toBe('7');
});

it('discards invalid saved counts', async () => {
  localStorage.setItem(id + '.settings', JSON.stringify({ shotsPerTarget: 1.5, strength: 65, radius: 16 }));
  render(page(vi.fn(), ready));
  const count = await screen.findByRole('slider', { name: 'Shots per target' }) as HTMLInputElement;
  expect(count.value).toBe('2');
});
