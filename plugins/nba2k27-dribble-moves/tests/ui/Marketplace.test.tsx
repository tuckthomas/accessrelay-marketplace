import { readFileSync } from 'node:fs';
import { expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MarketplacePage } from '@studio/pages/MarketplacePage';

it('offers Dribble Moves for installation alongside installed Auto-Green', async () => {
  const catalog = JSON.parse(readFileSync('../../catalog.json', 'utf8'));
  const entries = catalog.entries.filter((item: any) => item.tags.includes('nba2k27'))
    .map((item: any) => ({ ...item, installed: item.id === 'nba2k27-auto-green' }));
  const dribble = entries.find((item: any) => item.id === 'nba2k27-dribble-moves');
  const command = vi.fn().mockResolvedValue({ loaded: true, entries });
  render(<MarketplacePage state={{ loaded: true, entries }} command={command}
    installedPlugins={[{ id: 'nba2k27-auto-green', name: 'NBA 2K27 Auto-Green' }]} openGameAddon={vi.fn()} />);
  expect(screen.getByRole('button', { name: 'Open NBA 2K27 Auto-Green' })).toBeTruthy();
  expect(screen.getByRole('heading', { name: 'NBA 2K27 Dribble Moves' })).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Install' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('install', { id: dribble.id, version: dribble.version, manifestSha256: dribble.manifestSha256 }));
});
