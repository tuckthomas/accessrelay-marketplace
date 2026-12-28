// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import * as React from 'react';
import * as ui from '@studio/ui';
import { createPlugin } from '../../dist/ui/index.js';

afterEach(cleanup);
const { VisionWorkspace } = createPlugin({ apiVersion: 1, React, ui });
const id = 'nba2k27-autopilot';
const control = (name: string) => screen.getByRole('checkbox', { name }) as HTMLInputElement;

it('saves each gameplay switch independently and preserves goal counts', async () => {
  let state = { midRangeDone: 45 };
  const command = vi.fn(async (action, args) => {
    if (action === 'autopilotConfigure') state = { ...state, ...args.settings };
    return { state };
  });
  const page = render(<VisionWorkspace command={command} status={{}} />);
  expect(screen.queryByRole('checkbox', { name: 'Rebound' })).toBeNull();
  expect(screen.queryByRole('checkbox', { name: 'Attempt steals' })).toBeNull();
  expect(screen.getByText('Dribble Moves')).toBeTruthy();
  await waitFor(() => expect(control("Don't pass").disabled).toBe(false));
  for (const [name, key, initial] of [["Don't pass", 'dontPass', true],
    ['Street Kings – King of Court', 'autoStartKingOfCourt', false]] as const) {
    expect(control(name).checked).toBe(initial);
    fireEvent.click(control(name));
    await waitFor(() => expect(control(name).disabled).toBe(false));
    expect(control(name).checked).toBe(!initial);
    expect(command).toHaveBeenLastCalledWith('autopilotConfigure', { id, settings: { [key]: !initial } });
  }
  expect(state.midRangeDone).toBe(45);
  page.rerender(<VisionWorkspace command={command} status={{ autopilot: { id, active: true } }} />);
  expect(control("Don't pass").disabled).toBe(true);
  expect(control('Street Kings – King of Court').disabled).toBe(true);
});

it('restores the previous setting if saving fails', async () => {
  const command = vi.fn().mockResolvedValueOnce({ state: { dontPass: false } }).mockRejectedValueOnce(new Error('Save failed'));
  render(<VisionWorkspace command={command} status={{}} />);
  await waitFor(() => expect(control("Don't pass").checked).toBe(false));
  fireEvent.click(control("Don't pass"));
  expect(await screen.findByText('Save failed')).toBeTruthy();
  expect(control("Don't pass").checked).toBe(false);
});

it('persists shot creation separately from gameplay and locks controls during play', async () => {
  let state = { dontPass: false, creation: { maxMoves: 2 } };
  const command = vi.fn(async (action, args) => {
    if (action === 'autopilotConfigure') state = { ...state, ...args.settings };
    return { state };
  });
  const page = render(<VisionWorkspace command={command} status={{}} />);
  await waitFor(() => expect(control('Create space').disabled).toBe(false));
  for (const name of ['Create space', 'Use dribble moves', 'Allow counters', 'Allow stepbacks',
    'Allow hesitations', 'Quick Stop', 'Shoot when open', 'Avoid contested shots', 'Vary shot locations']) {
    expect(control(name).checked).toBe(true);
    fireEvent.click(control(name));
    await waitFor(() => expect(control(name).disabled).toBe(false));
    expect(control(name).checked).toBe(false);
  }
  const gap = screen.getByRole('spinbutton', { name: /Desired separation/ }) as HTMLInputElement;
  expect(gap.value).toBe('4.5');
  fireEvent.change(gap, { target: { value: '5.25' } });
  fireEvent.blur(gap);
  await waitFor(() => expect(gap.disabled).toBe(false));
  expect(state.creation).toMatchObject({ maxMoves: 2, separationFt: 5.25, quickStop: false });
  expect(control("Don't pass").checked).toBe(false);
  page.rerender(<VisionWorkspace command={command} status={{ autopilot: { id, active: true } }} />);
  expect(control('Quick Stop').disabled && gap.disabled).toBe(true);
});
