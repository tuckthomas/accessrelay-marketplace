// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import * as React from 'react';
import * as ui from '@studio/ui';
import { createPlugin } from '../../dist/ui/index.js';
import { readNativeStatus } from '../../dist/ui/nativeStatus.js';

afterEach(cleanup);
const { VisionWorkspace } = createPlugin({ apiVersion: 1, React, ui });
const id = 'nba2k27-autopilot';
// Same bytes as the native status fixture, including the action name padding.
const packet = 'APS1' + String.fromCharCode(2, 2, 9, 1, 12, 0, 125, 0, 8, 7, 10, 0) +
  'MoveToSpot' + String.fromCharCode(0).repeat(6);
const pluginStatus = btoa(packet);
const mid = () => screen.getByRole('meter', { name: 'Mid-range progress' });

it('reads the APS1 sample and ignores malformed fields and unknown versions', () => {
  expect(readNativeStatus(pluginStatus)).toMatchObject({
    phase: 'OurBall', action: 'MoveToSpot', points: 12, clock: 9,
    zone: 'MidRange', across: 1.25, outFt: 18,
  });
  for (const invalid of [null, '!', '!'.repeat(44), btoa(packet.slice(1)), btoa('APS2' + packet.slice(4)),
    btoa(packet.slice(0, 6) + String.fromCharCode(27) + packet.slice(7)),
    btoa(packet.slice(0, 31) + 'X')]) {
    expect(readNativeStatus(invalid)).toBeUndefined();
  }
});

it('preserves live and terminal goal counts and only shows supplied gameplay details', async () => {
  const command = vi.fn(async () => ({ state: { midRangeDone: 3, threePointDone: 0 } }));
  const view = (autopilot: unknown) => <VisionWorkspace command={command} status={{ autopilot }} />;
  const details = { pluginStatus, captureTicks: 700, progress: [11, 2, 12, 30] };
  const page = render(view({ id, active: true, message: 'Moving.', details }));
  await waitFor(() => expect(mid().getAttribute('aria-valuenow')).toBe('11'));
  expect(mid().getAttribute('aria-valuemax')).toBe('12');
  for (const text of ['OurBall', 'MoveToSpot', 'Player tracked', 'PTS 12', 'SC 9'])
    expect(screen.getByText(text)).toBeTruthy();
  expect(screen.getByText(/Install or update Dribble Moves/)).toBeTruthy();

  page.rerender(view({ id, active: true, details: { ...details, pluginStatus: undefined, midRangeDone: 10 } }));
  expect(mid().getAttribute('aria-valuenow')).toBe('10');
  expect(screen.queryByText('Unknown')).toBeNull();
  expect(screen.queryByText('Wait')).toBeNull();

  const terminal = { id, details: { captureTicks: 800, progress: [12, 2, 12, 30] } };
  page.rerender(view({ active: false, message: 'Selected shooting goals completed.', terminal }));
  await waitFor(() => expect((screen.getByRole('button', { name: 'Reset both' }) as HTMLButtonElement).disabled).toBe(false));
  await waitFor(() => expect(mid().getAttribute('aria-valuenow')).toBe('12'));
  expect(screen.getByRole('button', { name: 'Start Autopilot' })).toBeTruthy();
  expect(screen.queryByText('MoveToSpot')).toBeNull();
  page.rerender(view({ active: false }));
  expect(mid().getAttribute('aria-valuenow')).toBe('12');
});
