import { readFileSync } from 'node:fs';
import { expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MarketplacePage } from '@studio/pages/MarketplacePage';

const catalog = JSON.parse(readFileSync('../../../catalog.json', 'utf8'));

it('offers Dribble Moves for installation alongside installed Auto-Green', async () => {
  const entries = catalog.entries.filter((item: any) => ['nba2k27-auto-green', 'nba2k27-dribble-moves'].includes(item.id))
    .map((item: any) => ({ ...item, installed: item.id === 'nba2k27-auto-green' }));
  const dribble = entries.find((item: any) => item.id === 'nba2k27-dribble-moves');
  const command = vi.fn().mockResolvedValue({ loaded: true, entries });
  render(<MarketplacePage state={{ loaded: true, entries }} command={command}
    installedPlugins={[{ id: 'nba2k27-auto-green', name: 'Auto-Green' }]} openGameAddon={vi.fn()} />);
  expect(screen.getByRole('heading', { name: 'NBA 2K27 — Dribble Moves' })).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Install' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('install', { id: dribble.id, version: dribble.version, manifestSha256: dribble.manifestSha256 }));
});

it('lists quick stops only as part of Dribble Moves', () => {
  expect(catalog.entries.some((item: any) => item.id === 'nba2k27-quick-stop')).toBe(false);
  expect(catalog.entries.flatMap((item: any) => item.prerequisites ?? []).map((item: any) => item.id ?? item)).not.toContain('nba2k27-quick-stop');
});
