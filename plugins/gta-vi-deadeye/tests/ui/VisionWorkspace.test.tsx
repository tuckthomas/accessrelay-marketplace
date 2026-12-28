import { expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { GameAddonPage } from './TestHost';

const id = 'gta-vi-deadeye';
const ready = { session: { running: true }, controllerConnection: { connected: true } };
function page(command: ReturnType<typeof vi.fn>, status: object) {
  return <GameAddonPage state={{ plugins: [{ id, name: 'Deadeye' }], selectedPluginId: id, sources: [] }}
    status={status} command={command} addon={{ gameId: id, pluginId: id, title: 'Deadeye' }} onBack={vi.fn()} />;
}

it('requires explicit activation, binds LT, and allows disable after output drops', async () => {
  const command = vi.fn().mockResolvedValue(null);
  const view = render(page(command, ready));
  const enable = await screen.findByRole('button', { name: 'Enable Deadeye' });
  expect(command).not.toHaveBeenCalled();
  fireEvent.click(enable);
  await waitFor(() => expect(command).toHaveBeenCalledWith('movementSet', { id, enabled: true, control: 'LeftTrigger',
    settings: { control: 'LeftTrigger', strength: 65, radius: 16 } }));
  view.rerender(page(command, { movement: { id, enabled: true, message: 'Head 1 of 2' } }));
  expect(screen.getByText('Head 1 of 2')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Disable Deadeye' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('movementSet', { id, enabled: false }));
});
it('requires a session, connected output and exclusive movement control', async () => {
  const command = vi.fn();
  const view = render(page(command, {}));
  const check = async () => expect((await screen.findByRole('button', { name: 'Enable Deadeye' }) as HTMLButtonElement).disabled).toBe(true);
  await check();
  view.rerender(page(command, { ...ready, movement: { enabled: true, id: 'other' } }));
  await check();
  expect(command).not.toHaveBeenCalled();
});
it('shows activation errors without enabling output', async () => {
  const command = vi.fn().mockRejectedValue(new Error('Pose model unavailable'));
  render(page(command, ready));
  fireEvent.click(await screen.findByRole('button', { name: 'Enable Deadeye' }));
  expect(await screen.findByText('Pose model unavailable')).toBeTruthy();
  expect(command).toHaveBeenCalledTimes(1);
});
