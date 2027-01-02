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

it('keeps all court switches available during play and renders only enabled layers', async () => {
  let state = { midRangeDone: 31 };
  const command = vi.fn(async (action, args) => {
    if (action === 'autopilotConfigure') state = { ...state, ...args.settings };
    return { state };
  });
  const points = [{ x: .1, y: .3 }, { x: .5, y: .6 }, { x: .9, y: .3 }];
  const status = { session: { running: true }, autopilot: { id, active: true },
    guides: { width: 1280, height: 720, paths: [
      { ink: 'secondary', points }, { ink: 'primary', estimated: true, points }, { ink: 'accent', fill: true, points },
    ] } };
  const page = render(<VisionWorkspace command={command} status={status} />);
  const switches = [['Paint boundary', 'showPaint'], ['Three-point line', 'showThreePoint'], ['Mid-range area', 'showMidRange']];
  expect(screen.getByRole('img', { name: 'Court diagram' })).toBeTruthy();
  for (const [name, key] of switches) {
    await waitFor(() => expect(control(name).disabled).toBe(false));
    expect(control(name).checked).toBe(false);
    fireEvent.click(control(name));
    await waitFor(() => expect(control(name).disabled).toBe(false));
    expect(command).toHaveBeenLastCalledWith('autopilotConfigure', { id, settings: { [key]: true } });
  }
  const live = screen.getByRole('img', { name: 'Live court overlay' });
  expect(live.querySelector('polyline.estimated')?.getAttribute('points')).toBe('128,216 640,432 1152,216');
  expect(live.querySelector('polygon.accent')).toBeTruthy();
  expect(live.querySelector('polyline.secondary')).toBeTruthy();
  page.rerender(<VisionWorkspace command={command} status={{ ...status,
    guideControls: switches.map(([, key]) => ({ id: key, boolValue: key === 'showMidRange' })) }} />);
  await waitFor(() => expect(control('Three-point line').checked).toBe(false));
  expect(live.querySelectorAll('polyline')).toHaveLength(0);
  expect(live.querySelector('polygon')).toBeTruthy();
  expect(state.midRangeDone).toBe(31);
  expect(command).toHaveBeenCalledTimes(4);
});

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
    ['Street Kings – King of Court', 'autoStartKingOfCourt', false],
    ['Open Court Athletics – Play again', 'autoStartOpenRun', false]] as const) {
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
  expect(control('Open Court Athletics – Play again').disabled).toBe(true);
});

it('restores the previous setting if saving fails', async () => {
  const command = vi.fn().mockResolvedValueOnce({ state: { dontPass: false } }).mockRejectedValueOnce(new Error('Save failed'));
  render(<VisionWorkspace command={command} status={{}} />);
  await waitFor(() => expect(control("Don't pass").checked).toBe(false));
  fireEvent.click(control("Don't pass"));
  expect(await screen.findByText('Save failed')).toBeTruthy();
  expect(control("Don't pass").checked).toBe(false);
});

it('saves a corner preference once per drag, supports keyboard changes and locks during play', async () => {
  let state = { creation: { maxMoves: 2 } };
  const command = vi.fn(async (action, args) => {
    if (action === 'autopilotConfigure') state = { ...state, ...args.settings };
    return { state };
  });
  const page = render(<VisionWorkspace command={command} status={{}} />);
  const corner = screen.getByRole('slider', { name: /Corner three preference/ }) as HTMLInputElement;
  await waitFor(() => expect(corner.disabled).toBe(false));
  expect([corner.value, corner.min, corner.max]).toEqual(['25', '0', '100']);
  const calls = command.mock.calls.length;
  fireEvent.pointerDown(corner);
  fireEvent.change(corner, { target: { value: '50' } });
  fireEvent.change(corner, { target: { value: '100' } });
  expect(command).toHaveBeenCalledTimes(calls);
  fireEvent.pointerUp(corner);
  await waitFor(() => expect(corner.disabled).toBe(false));
  expect(command).toHaveBeenCalledTimes(calls + 1);
  expect(state.creation).toMatchObject({ cornerThreePreference: 100, maxMoves: 2 });
  fireEvent.change(corner, { target: { value: '0' } });
  await waitFor(() => expect(corner.disabled).toBe(false));
  expect(state.creation).toMatchObject({ cornerThreePreference: 0 });
  page.rerender(<VisionWorkspace command={command} status={{ autopilot: { id, active: true } }} />);
  expect(corner.disabled).toBe(true);
});

it('persists shot creation separately from gameplay and locks controls during play', async () => {
  let state = { dontPass: false, creation: { maxMoves: 2 } };
  const command = vi.fn(async (action, args) => {
    if (action === 'autopilotConfigure') state = { ...state, ...args.settings };
    return { state };
  });
  const page = render(<VisionWorkspace command={command} status={{}} />);
  await waitFor(() => expect(control('Create space').disabled).toBe(false));
  for (const name of ['Create space', 'Call for a pick', 'Use dribble moves', 'Allow counters', 'Allow stepbacks',
    'Allow hesitations', 'Quick Stop', 'Shoot when open', 'Avoid contested shots', 'Vary shot locations']) {
    expect(control(name).checked).toBe(true);
    fireEvent.click(control(name));
    await waitFor(() => expect(control(name).disabled).toBe(false));
    expect(control(name).checked).toBe(false);
  }
  const gap = screen.getByRole('spinbutton', { name: /Desired separation/ }) as HTMLInputElement;
  const three = screen.getByRole('spinbutton', { name: /Maximum three-point distance/ }) as HTMLInputElement;
  const mid = screen.getByRole('spinbutton', { name: /Maximum mid-range distance/ }) as HTMLInputElement;
  expect([three.value, mid.value]).toEqual(['27.5', '23.75']);
  for (const [input, value] of [[three, '24.75'], [mid, '19.25']] as const) {
    fireEvent.change(input, { target: { value } });
    fireEvent.blur(input);
    await waitFor(() => expect(input.disabled).toBe(false));
  }
  expect(gap.value).toBe('4.5');
  fireEvent.change(gap, { target: { value: '5.25' } });
  fireEvent.blur(gap);
  await waitFor(() => expect(gap.disabled).toBe(false));
  expect(state.creation).toMatchObject({ maxMoves: 2, separationFt: 5.25, quickStop: false, useScreens: false,
    maxThreePointShotFt: 24.75, maxMidRangeShotFt: 19.25, cornerThreePreference: 25 });
  expect(control("Don't pass").checked).toBe(false);
  page.rerender(<VisionWorkspace command={command} status={{ autopilot: { id, active: true } }} />);
  expect(control('Quick Stop').disabled && control('Call for a pick').disabled &&
    gap.disabled && three.disabled && mid.disabled).toBe(true);
});

it('toggles ignoreControllerInput, updates card description, and locks during play', async () => {
  let state: Record<string, unknown> = { midRangeDone: 12 };
  const command = vi.fn(async (action, args) => {
    if (action === 'autopilotConfigure') state = { ...state, ...args.settings };
    return { state };
  });
  const page = render(<VisionWorkspace command={command} status={{}} />);
  const toggle = control('Ignore controller input during Autopilot');
  await waitFor(() => expect(toggle.disabled).toBe(false));
  expect(toggle.checked).toBe(false);
  expect(screen.getByText(/Use the controller or press F9 to stop\./)).toBeTruthy();
  fireEvent.click(toggle);
  await waitFor(() => expect(toggle.disabled).toBe(false));
  expect(toggle.checked).toBe(true);
  expect(command).toHaveBeenLastCalledWith('autopilotConfigure', { id, settings: { ignoreControllerInput: true } });
  expect(screen.getByText(/Use the player overlay to toggle Autopilot or press F9 to stop\./)).toBeTruthy();
  expect(state.midRangeDone).toBe(12);
  page.rerender(<VisionWorkspace command={command} status={{ autopilot: { id, active: true } }} />);
  expect(toggle.disabled).toBe(true);
});
