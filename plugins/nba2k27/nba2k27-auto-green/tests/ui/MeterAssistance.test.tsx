// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { hasUnsavedChanges } from '@studio/ui';
import { selectValue } from '@studio/select-test-helper';
import { loadGameUiHost } from '@studio/game-plugins/registry';
import { createPlugin } from '../../dist/ui/index.js';
import { VisionPage as CapturePage } from '@studio/pages/VisionPage';
const go = (name: string) => fireEvent.click(screen.getByRole('tab', { name }));

const Workspace = createPlugin(await loadGameUiHost()).VisionWorkspace!;
afterEach(cleanup);
function renderMeter(element: Parameters<typeof render>[0]) {
  const view = render(element);
  go('Shot Stick');
  return view;
}
it('places the Studio pose model picker with Auto Green controls without editing the shot profile', async () => {
  const host = await loadGameUiHost();
  const picker = vi.fn(({ label }: { label: string }) => <span>{label}</span>);
  const command = vi.fn();
  const state = fixture();
  try {
    const Plugin = createPlugin({ ...host, PoseModelPicker: picker }).VisionWorkspace!;
    render(<Plugin mode="live" state={state} status={state.status} command={command} />);
    const settings = screen.getByRole('heading', { name: 'Plugin settings' }).closest('section')!;
    expect(within(settings).getByText('Auto Green pose model')).toBeTruthy();
    expect(within(settings).getByRole('checkbox', { name: 'Pose detection' })).toBeTruthy();
    expect(command).not.toHaveBeenCalled();
  } finally { createPlugin(host); }
});

it('saves the camera on the selected profile without changing meter settings', async () => {
  const state = fixture({ selectedFingerprint: 'saved', cameraViews: ['2K', '2K Low', '2K Legacy'] });
  const command = vi.fn().mockResolvedValue(null);
  render(<Workspace mode="live" state={state} status={state.status} command={command} />);
  await selectValue(screen.getByRole('combobox', { name: 'Camera view' }), '2K Low');
  const card = screen.getByRole('heading', { name: 'Game settings' }).closest('section')!;
  fireEvent.click(within(card).getByRole('button', { name: 'Apply settings' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('profileSave', {
    profile: { ...state.selectedProfile, cameraView: '2K Low' }, expectedFingerprint: 'saved',
  }));
  expect(command).toHaveBeenCalledTimes(1);
});

it('inspects saved, zero and estimated mode timings without switching gameplay', () => {
  const modes = [{ id: 'theater', correction: -21.1875 }, { id: 'street-kings', correction: 0 }, { id: 'rec', start: -21.1875 }];
  const state = fixture({ assistance: { gameSettings: { gameMode: 'theater', modeProfiles: [{ id: 'shot-profile', modes }] } } });
  const command = vi.fn();
  render(<Workspace mode="live" state={state} status={state.status} command={command} />);
  go('Game Modes');
  expect(screen.getByText('2 of 17')).toBeTruthy();
  expect(screen.getByRole('heading', { name: 'The Theater 1v1 shot profiles' })).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'The Park 1v1' })).toBeNull();
  for (const venue of ['The Theater', 'Proving Grounds', 'The Park']) for (const size of (venue === 'The Park' ? ['2v2', '3v3'] : ['1v1', '2v2', '3v3'])) {
    fireEvent.click(screen.getByRole('button', { name: venue + ' ' + size }));
    expect(screen.getByRole('heading', { name: venue + ' ' + size + ' shot profiles' })).toBeTruthy();
  }
  fireEvent.click(screen.getByRole('button', { name: 'Street Kings' }));
  expect(screen.getByRole('heading', { name: 'Street Kings shot profiles' })).toBeTruthy();
  expect(screen.getAllByText('0 ms').length).toBeGreaterThan(1);
  fireEvent.click(screen.getByRole('button', { name: 'The REC' }));
  expect(screen.getAllByText('Uncalibrated').length).toBeGreaterThan(1);
  expect(command).not.toHaveBeenCalled();
});

it('previews and confirms a copy for the selected profile without changing modes', async () => {
  const modes = [{ id: 'theater', correction: -21.1875, tempo: 6 }, { id: 'proving-grounds', start: -48, tempo: 0 }];
  const state = fixture({ assistance: { gameSettings: { gameMode: 'theater', modeProfiles: [{ id: 'shot-profile', modes }] } } });
  const command = vi.fn().mockResolvedValue(null);
  render(<Workspace mode="live" state={state} status={state.status} command={command} />);
  go('Game Modes');
  await selectValue(screen.getByRole('combobox', { name: 'Copy to mode' }), 'proving-grounds');
  expect(screen.getByText('-48 ms → -21.1875 ms')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Copy calibration' }));
  expect(command).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'Confirm copy' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', {
    profileId: 'shot-profile', controlsOnly: true, restart: true, shootButton: 'x',
    configuration: { copyCalibration: { from: 'theater', to: 'proving-grounds', timing: true, tempo: true } },
  }));
});

function fixture(overrides: any = {}) {
  const profile = { id: 'shot-profile', name: 'Stretch Big', cameraView: '2K', meterReleaseType: 'Push', usesShotMeter: true };
  return { selectedProfile: profile, profiles: [profile], selectedSourceId: 'remote-play', assistance: { key: 'current-setup', successfulTrials: 0, currentResults: [] },
    settings: { shootButton: 'x', pluginAssistance: { enabled: true, calibrationTrial: true, gameBuild: '2.0.0.12' }, trainingCapture: {} },
    status: { session: { running: true, canArm: true }, controllerConnection: { connected: true, inputConnected: true }, output: { armed: false } }, ...overrides };
}

const liveResult = (id = 1, timing = 'excellent') => ({
  lastAction: { id, runId: 'run', configurationKey: 'current-setup', eligibleForFeedback: true },
  ocrFeedback: { receiptId: id, runId: 'run', timing, tempo: 'excellent', shotType: 'rhythm', feedbackEligible: true }
});

describe('live meter assistance', () => {
  const assistanceToggle = () => screen.getByRole('checkbox', { name: 'Auto-assistance' }) as HTMLInputElement;
  const tuningToggle = () => screen.getByRole('checkbox', { name: 'Auto-tune shot timing' }) as HTMLInputElement;

  it('groups both shot controls on the meter page and lets assistance run and pause with auto-tuning off', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture({ supportsFeedbackTuning: true });
    Object.assign(state.settings.pluginAssistance, { autoOcrTiming: false });
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    const card = screen.getByRole('heading', { name: 'Meter assistance' }).closest('section')!;
    expect(screen.queryByRole('heading', { name: 'Game settings' })).toBeNull();
    const group = within(card).getByRole('group', { name: 'Shot controls' });
    expect(within(group).getAllByRole('checkbox')).toEqual([assistanceToggle(), tuningToggle()]);
    expect(assistanceToggle().checked).toBe(false);
    expect(assistanceToggle().disabled).toBe(false);
    expect(tuningToggle().checked).toBe(false);
    expect(tuningToggle().disabled).toBe(true);

    fireEvent.click(assistanceToggle());
    await waitFor(() => expect(command).toHaveBeenCalledWith('armedSet', { armed: true }));
    const active = { ...state.status, output: { armed: true }, session: { ...state.status.session, sourceStale: true } };
    view.rerender(<Workspace mode="live" state={state} status={active} command={command} />);
    expect(assistanceToggle().checked).toBe(true);
    expect(assistanceToggle().disabled).toBe(false);
    expect(tuningToggle().checked).toBe(false);
    fireEvent.click(assistanceToggle());
    await waitFor(() => expect(command.mock.calls).toEqual([['armedSet', { armed: true }], ['armedSet', { armed: false }]]));
    view.rerender(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(assistanceToggle().checked).toBe(false);
    expect(tuningToggle().checked).toBe(false);
  });

  it.each(['no profile', 'meter off'])('keeps both shot controls visible and disabled with %s', unavailable => {
    const command = vi.fn(), state = fixture({ supportsFeedbackTuning: true });
    const selectedProfile = unavailable === 'no profile' ? null : { ...state.selectedProfile, usesShotMeter: false };
    renderMeter(<Workspace mode="live" state={{ ...state, selectedProfile, profiles: selectedProfile ? [selectedProfile] : [] }}
      status={state.status} command={command} />);
    for (const control of [assistanceToggle(), tuningToggle()]) {
      expect(control.checked).toBe(false);
      expect(control.disabled).toBe(true);
    }
    expect(command).not.toHaveBeenCalled();
  });

  it('saves tuning separately during a live recording and leaves assistance and feedback on', async () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({ supportsFeedbackTuning: true, assistance: { key: 'current-setup' } });
    const status = { ...state.status, session: { running: true, modelReady: true }, output: { armed: true, sessionGeneration: 3 },
      diagnosticRecording: { isRecording: true }, ocrEffectiveTimingMs: 12.625 };
    const view = renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    expect(tuningToggle().checked).toBe(true);
    fireEvent.click(tuningToggle());
    await waitFor(() => expect(tuningToggle().checked).toBe(false));
    expect(command.mock.calls).toEqual([['feedbackTuningSet',
      { profileId: 'shot-profile', configurationKey: 'current-setup', enabled: false }]]);
    const saved = { ...state, settings: { ...state.settings, pluginAssistance: { ...state.settings.pluginAssistance,
      autoOcrTiming: false, timingPresets: { 'current-setup': { minimalGreen: -3.375 } } } } };
    view.rerender(<Workspace mode="live" state={saved} status={{ ...status, ocrFeedback: {
      message: 'Early. Auto-tuning is off.', autoTuneEnabled: false } }} command={command} />);
    expect(screen.getByText('Early. Auto-tuning is off.')).toBeTruthy();
    expect(screen.getByText('12.625')).toBeTruthy();
    expect(screen.queryByText('-3.375')).toBeNull();
    expect(assistanceToggle().checked).toBe(true);
    fireEvent.click(tuningToggle());
    await waitFor(() => expect(tuningToggle().checked).toBe(true));
    expect(command.mock.calls[1]).toEqual(['feedbackTuningSet',
      { profileId: 'shot-profile', configurationKey: 'current-setup', enabled: true }]);
    expect(command).toHaveBeenCalledTimes(2);
  });

  it('turns auto-tuning off with assistance and brings the saved choice back with it', () => {
    const command = vi.fn(), state = fixture({ supportsFeedbackTuning: true });
    const show = (armed: boolean) => <Workspace mode="live" state={state} status={{ ...state.status, output: { armed } }} command={command} />;
    const view = renderMeter(show(true));
    expect(tuningToggle().checked).toBe(true);
    view.rerender(show(false));
    expect(tuningToggle().checked).toBe(false);
    expect(tuningToggle().disabled).toBe(true);
    expect(screen.getByText('Off until auto-assistance is on. Your timings stay as they are.')).toBeTruthy();
    view.rerender(show(true));
    expect(tuningToggle().checked).toBe(true);
    expect(tuningToggle().disabled).toBe(false);
    expect(command).not.toHaveBeenCalled();
  });

  it('keeps the saved tuning choice after a failed write and switches it with the profile', async () => {
    const command = vi.fn().mockRejectedValue(new Error('Could not save timing'));
    const state = fixture({ supportsFeedbackTuning: true });
    const off = { ...state, settings: { ...state.settings, pluginAssistance: { enabled: true, autoOcrTiming: false } } };
    const view = renderMeter(<Workspace mode="live" state={off} status={{ ...off.status, output: { armed: true } }} command={command} />);
    expect(tuningToggle().checked).toBe(false);
    fireEvent.click(tuningToggle());
    expect(await screen.findByText('Could not save timing')).toBeTruthy();
    expect(tuningToggle().checked).toBe(false);
    view.rerender(<Workspace mode="live" state={{ ...state, selectedProfile: { ...state.selectedProfile, id: 'other' } }}
      status={{ ...state.status, output: { armed: true } }} command={command} />);
    expect(tuningToggle().checked).toBe(true);
    expect(command).toHaveBeenCalledTimes(1);
  });

  it('groups Plugin settings with Game settings and accepts one eligible miss for immediate tuning', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    const status = { ...state.status, session: null };
    renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    go('Game Settings');
    const card = screen.getByRole('heading', { name: 'Plugin settings' }).closest('section')!;
    expect(card.previousElementSibling).toBe(screen.getByRole('heading', { name: 'Game settings' }).closest('section'));
    const input = within(card).getByRole('spinbutton', { name: 'Consecutive misses required' }) as HTMLInputElement;
    expect(input.min).toBe('1');
    expect(input.step).toBe('1');
    expect(input.value).toBe('2');
    expect(within(card).getByText(/first eligible miss/)).toBeTruthy();
    for (const value of ['', '0', '1.5', '2147483648']) {
      fireEvent.change(input, { target: { value } });
      expect(input.getAttribute('aria-invalid')).toBe('true');
      expect((within(card).getByRole('button', { name: 'Apply settings' }) as HTMLButtonElement).disabled).toBe(true);
    }
    expect(command).not.toHaveBeenCalled();
    fireEvent.change(input, { target: { value: '1' } });
    fireEvent.click(within(card).getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      restart: false, stopDetection: true, configuration: expect.objectContaining({ consecutiveMissesRequired: 1, autoOcrTiming: true }),
    })));
  });

  it('applies only the count while assistance and recording stay on, without enabling auto-tuning', async () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({ supportsFeedbackPreferences: true, supportsFeedbackTuning: true });
    Object.assign(state.settings.pluginAssistance, { autoOcrTiming: false });
    const status = { ...state.status, output: { armed: true }, diagnosticRecording: { isRecording: true } };
    renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    go('Game Settings');
    const card = within(screen.getByRole('heading', { name: 'Plugin settings' }).closest('section')!);
    const input = card.getByRole('spinbutton', { name: 'Consecutive misses required' }) as HTMLInputElement;
    expect(input.disabled).toBe(false);
    fireEvent.change(input, { target: { value: '0' } });
    expect((card.getByRole('button', { name: 'Apply settings' }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(input, { target: { value: '1' } });
    fireEvent.click(card.getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(card.queryByRole('button', { name: 'Apply settings' })).toBeNull());
    expect(command.mock.calls).toEqual([['feedbackTuningSet', {
      profileId: 'shot-profile', configurationKey: 'current-setup', preferences: { consecutiveMissesRequired: 1 },
    }]]);
    expect(input.value).toBe('1');
    go('Shot Stick');
    expect(assistanceToggle().checked).toBe(true);
    expect(tuningToggle().checked).toBe(false);
  });

  it('saves each shot notification on its own, during play, and shows the saved choices after a reload', async () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({ supportsFeedbackPreferences: true });
    const status = { ...state.status, output: { armed: true } };
    const view = renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    go('Game Settings');
    const names = ['Show shot notifications', 'Missed shot, timing or tempo changed', 'Missed shot, timing kept',
      'Excellent shot, timing or tempo changed', 'Excellent shot, timing kept', 'Cancelled shots', 'Shots without a confirmed grade'];
    const switches = () => {
      const group = within(screen.getByRole('group', { name: 'Shot notifications' }));
      return names.map(name => group.getByRole('checkbox', { name }) as HTMLInputElement);
    };
    const controls = switches();
    const [master, , held, , , cancelled, ungraded] = controls;
    const change = async (control: HTMLInputElement, on: boolean) => {
      fireEvent.click(control);
      await waitFor(() => expect(control.checked).toBe(on));
    };
    expect(controls.map(c => c.checked)).toEqual([true, true, true, true, false, true, false]);
    await change(held, false);
    await change(cancelled, false);
    await change(ungraded, true);
    await change(master, false);
    expect(controls.slice(1).every(c => c.disabled && !c.checked)).toBe(true);
    await change(master, true);
    expect(controls.map(c => c.checked)).toEqual([true, true, false, true, false, false, true]);
    expect(command.mock.calls).toEqual([{ missHeld: false }, { cancelled: false }, { ungraded: true },
      { enabled: false }, { enabled: true }].map(shotNotices => ['feedbackTuningSet', {
      profileId: 'shot-profile', configurationKey: 'current-setup', preferences: { shotNotices } }]));
    go('Shot Stick');
    expect(assistanceToggle().checked).toBe(true);

    view.unmount();
    const shotNotices = { enabled: true, missAdjusted: false, excellentAdjusted: true, missHeld: false, excellentHeld: true };
    const reopened = { ...state, assistance: { ...state.assistance, gameSettings: { shotNotices } } };
    renderMeter(<Workspace mode="live" state={reopened} status={status} command={command} />);
    go('Game Settings');
    expect(switches().map(c => c.checked)).toEqual([true, false, false, true, true, true, false]);
  });

  it('keeps the saved choice on failure and allows notification setup before enabling assistance', async () => {
    const command = vi.fn().mockRejectedValue(new Error('Could not save.'));
    const state = fixture({ supportsFeedbackPreferences: true });
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Game Settings');
    const master = () => screen.getByRole('checkbox', { name: 'Show shot notifications' }) as HTMLInputElement;
    fireEvent.click(master());
    await screen.findByText('Could not save.');
    expect(master().checked).toBe(true);
    const fresh = { ...state, settings: { ...state.settings, pluginAssistance: null } };
    view.rerender(<Workspace mode="live" state={fresh} status={state.status} command={command} />);
    expect(master().disabled).toBe(false);
    const unavailable = { ...fresh, supportsFeedbackPreferences: false };
    view.rerender(<Workspace mode="live" state={unavailable} status={state.status} command={command} />);
    expect(master().disabled).toBe(true);
  });

  it('lets a live profile use pose for diagnostics only without touching assistance or auto-tuning', async () => {
    const state = fixture({ supportsFeedbackPreferences: true, supportsFeedbackTuning: true });
    const command = vi.fn().mockResolvedValue(null);
    const active = { ...state.status, output: { armed: true }, diagnosticRecording: { isRecording: true } };
    renderMeter(<Workspace mode="live" state={state} status={active} command={command} />);
    go('Game Settings');
    const card = within(screen.getByRole('heading', { name: 'Plugin settings' }).closest('section')!);
    const toggle = (name: string) => card.getByRole('checkbox', { name }) as HTMLInputElement;
    const pose = toggle('Pose detection');
    const search = toggle('Use pose to find the meter');
    const grouping = toggle('Identify shot type from pose');
    expect([pose.checked, search.checked, grouping.checked]).toEqual([true, true, true]);
    fireEvent.click(grouping);
    fireEvent.click(pose);
    expect(search.disabled && grouping.disabled).toBe(true);
    expect(search.checked || grouping.checked).toBe(false);
    fireEvent.click(pose);
    expect([search.checked, grouping.checked]).toEqual([true, false]);
    fireEvent.click(search);
    expect(card.getByText(/Diagnostics only/)).toBeTruthy();
    fireEvent.change(card.getByRole('spinbutton', { name: 'Consecutive misses required' }), { target: { value: '1' } });
    fireEvent.click(card.getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(card.queryByRole('button', { name: 'Apply settings' })).toBeNull());
    expect(command.mock.calls).toEqual([['feedbackTuningSet', {
      profileId: 'shot-profile', configurationKey: 'current-setup',
      preferences: { poseMeterSearch: false, poseShotGrouping: false, consecutiveMissesRequired: 1 },
    }]]);
    expect(pose.checked).toBe(true);
    fireEvent.click(pose);
    fireEvent.click(card.getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(card.queryByRole('button', { name: 'Apply settings' })).toBeNull());
    expect(command.mock.calls[1]).toEqual(['feedbackTuningSet', {
      profileId: 'shot-profile', configurationKey: 'current-setup', preferences: { poseDetection: false },
    }]);
    expect(pose.checked).toBe(false);
    expect(search.disabled && grouping.disabled).toBe(true);
    await waitFor(() => expect(hasUnsavedChanges()).toBe(false));
    go('Shot Stick');
    expect(assistanceToggle().checked && tuningToggle().checked).toBe(true);
  });

  it('restores profile pose choices on discard and saves canonical flags when stopped', async () => {
    const state = fixture(), command = vi.fn().mockResolvedValue(null);
    Object.assign(state.settings.pluginAssistance, { poseDetection: false, poseMeterSearch: false, poseShotGrouping: true });
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: null }} command={command} />);
    go('Game Settings');
    const card = within(screen.getByRole('heading', { name: 'Plugin settings' }).closest('section')!);
    const pose = card.getByRole('checkbox', { name: 'Pose detection' }) as HTMLInputElement;
    expect(pose.checked).toBe(false);
    fireEvent.click(pose);
    expect((card.getByRole('checkbox', { name: 'Use pose to find the meter' }) as HTMLInputElement).checked).toBe(false);
    expect((card.getByRole('checkbox', { name: 'Identify shot type from pose' }) as HTMLInputElement).checked).toBe(true);
    fireEvent.click(card.getByRole('button', { name: 'Discard changes' }));
    expect(pose.checked).toBe(false);
    fireEvent.click(pose);
    fireEvent.click(card.getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledTimes(1));
    const [action, { configuration }] = command.mock.calls[0];
    expect(action).toBe('signalConfigure');
    expect(configuration).toMatchObject({ poseDetection: true, poseMeterSearch: false, poseShotGrouping: true });
  });

  it('keeps game edits and the live count separate across a failed save and retry', async () => {
    const state = fixture({ supportsFeedbackPreferences: true });
    const command = vi.fn().mockRejectedValueOnce(new Error('Count not saved')).mockResolvedValue(null);
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: null }} command={command} />);
    go('Game Settings');
    const plugin = within(screen.getByRole('heading', { name: 'Plugin settings' }).closest('section')!);
    const game = within(screen.getByRole('heading', { name: 'Game settings' }).closest('section')!);
    const count = plugin.getByRole('spinbutton', { name: 'Consecutive misses required' }) as HTMLInputElement;
    const gamertag = game.getByRole('textbox', { name: 'Gamertag' }) as HTMLInputElement;
    fireEvent.change(gamertag, { target: { value: 'Pending edit' } });
    fireEvent.change(count, { target: { value: '7' } });
    fireEvent.click(plugin.getByRole('button', { name: 'Apply settings' }));
    expect(await screen.findByText('Count not saved')).toBeTruthy();
    expect(count.value).toBe('7');
    fireEvent.click(plugin.getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(plugin.queryByRole('button', { name: 'Apply settings' })).toBeNull());
    expect(gamertag.value).toBe('Pending edit');
    expect(command.mock.calls.map(([action]) => action)).toEqual(['feedbackTuningSet', 'feedbackTuningSet']);
    fireEvent.click(game.getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      configuration: expect.objectContaining({ gamertag: 'Pending edit', consecutiveMissesRequired: 7 }),
    })));
  });

  it('restores the saved miss count on discard and reloads it with each shot profile', async () => {
    const state = fixture(), command = vi.fn().mockResolvedValue(null);
    Object.assign(state.settings.pluginAssistance, { consecutiveMissesRequired: 5 });
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Game Settings');
    const card = screen.getByRole('heading', { name: 'Plugin settings' }).closest('section')!;
    const input = within(card).getByRole('spinbutton', { name: 'Consecutive misses required' }) as HTMLInputElement;
    expect(input.value).toBe('5');
    fireEvent.change(input, { target: { value: '20' } });
    fireEvent.click(within(card).getByRole('button', { name: 'Discard changes' }));
    expect(input.value).toBe('5');
    const other = { ...state, selectedProfile: { ...state.selectedProfile, id: 'other' },
      settings: { ...state.settings, pluginAssistance: { enabled: true, consecutiveMissesRequired: 1 } } };
    view.rerender(<Workspace mode="live" state={other} status={state.status} command={command} />);
    expect(input.value).toBe('1');
    fireEvent.change(input, { target: { value: '20' } });
    fireEvent.click(within(card).getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledTimes(1));
    const configuration = command.mock.calls[0][1].configuration;
    expect(configuration.consecutiveMissesRequired).toBe(20);
  });

  it('supports Curve with Large and To The Side and hides Arrow 2 and button shooting', async () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({ settings: { shootButton: 'x', pluginAssistance: { enabled: true, shotMeterGraphic: 'Curve', gameBuild: '2.0.0.12' }, trainingCapture: {} } });
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: null }} command={command} />);
    go('Game Settings');
    expect(screen.getByRole('heading', { name: 'Game settings' })).toBeTruthy();
    const gameCard = screen.getByRole('heading', { name: 'Game settings' }).closest('section')!;
    const gameLabels = Array.from(gameCard.querySelectorAll('label')).map(l => l.textContent);
    expect(gameLabels[0]).toContain('Gamertag');
    const graphicPicker = screen.getByRole('combobox', { name: 'Shot Meter Graphic' });
    expect(graphicPicker.textContent).toContain('Curve');
    fireEvent.click(graphicPicker);
    expect(screen.queryByRole('option', { name: 'Arrow 2' })).toBeNull();
    fireEvent.keyDown(graphicPicker, { key: 'Escape' });
    expect(screen.getByRole('combobox', { name: 'Shot Meter Size' }).textContent).toContain('Large');
    expect(screen.getByRole('combobox', { name: 'Shot Meter Placement' }).textContent).toContain('To The Side');
    expect(screen.queryByRole('combobox', { name: 'Shot trigger' })).toBeNull();
    expect(screen.queryByRole('combobox', { name: 'Shot activation' })).toBeNull();
    fireEvent.change(screen.getByRole('textbox', { name: 'Gamertag' }), { target: { value: 'DrakulaVlad2' } });
    fireEvent.click(within(gameCard).getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      configuration: expect.objectContaining({ gamertag: 'DrakulaVlad2', shotMeterGraphic: 'Curve', shotMeterSize: 'Large', shotMeterPlacement: 'To The Side' }),
    })));
    const sentConfig = command.mock.calls.find(([action]) => action === 'signalConfigure')![1].configuration;
    expect('style' in sentConfig).toBe(false);
    await waitFor(() => expect(within(gameCard).queryByRole('button', { name: 'Apply settings' })).toBeNull());
    go('Shot Stick');
    expect(screen.queryByRole('heading', { name: 'Profile presets' })).toBeNull();
    const meterSettings = screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!;
    const shootingInputPicker = within(meterSettings).getByRole('combobox', { name: 'Shooting input' });
    expect(shootingInputPicker.textContent).toContain('Rhythm');
    fireEvent.click(shootingInputPicker);
    expect(screen.queryByRole('option', { name: 'Shoot button' })).toBeNull();
    fireEvent.keyDown(shootingInputPicker, { key: 'Escape' });
    go('Shot Profile');
    const editModal = screen.getByRole('region', { name: 'Edit shot profile' });
    fireEvent.click(within(editModal).getByText('Player & jump shot details (optional)'));
    expect(within(editModal).queryByRole('textbox', { name: 'Gamertag' })).toBeNull();
    expect(within(editModal).queryByRole('combobox', { name: 'Camera' })).toBeNull();
    expect(within(editModal).queryByRole('checkbox', { name: /Visibility for Shots/ })).toBeNull();
    expect(within(editModal).queryByRole('combobox', { name: 'Shooting input' })).toBeNull();
    expect(within(editModal).queryByRole('combobox', { name: 'Shot activation' })).toBeNull();
    expect(within(editModal).queryByRole('textbox', { name: 'Shot Timing Visual Cue' })).toBeNull();
    expect(within(editModal).queryByText('Input humanization & curve easing')).toBeNull();
  });

  it('infers the build name from Build Type, Position, Height, and Wingspan without a manual name field', () => {
    const state = fixture();
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={vi.fn()} />);
    go('Shot Profile');
    const dialog = screen.getByRole('region', { name: 'Edit shot profile' });
    expect(within(dialog).queryByRole('textbox', { name: 'Shot profile name' })).toBeNull();
    expect(within(dialog).getByRole('combobox', { name: 'Position' })).toBeTruthy();
  });
  it('uses the Xbox player as the sole playback surface and shows detection results across the page', () => {
    const state = fixture();
    const status = { ...state.status, xbox: { direct: true, connected: true }, preview: { url: 'unused', sourceWidth: 1280, sourceHeight: 720 } };
    const command = vi.fn();
    renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    expect(screen.queryByText('Gameplay capture')).toBeNull();
    expect(screen.queryByRole('img', { name: 'Live gameplay capture' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Start detection|Stop detection|Start preview|Stop preview/ })).toBeNull();
    go('Diagnostics');
    expect(screen.getByText('Detection details').closest('.meter-layout')).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });
  it('keeps live assistance active for legacy profiles with five Excellent shots and no build number', async () => {
    const state = fixture(), command = vi.fn().mockResolvedValue(null);
    Object.assign(state.settings.pluginAssistance, { calibrationTrial: true, confirmed: false, gameBuild: '',
      results: Array.from({ length: 5 }, (_, i) => ({ receiptId: i + 1, timing: 'excellent', tempo: 'none', shotType: 'rhythm' })) });
    state.assistance.successfulTrials = 5;
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(command).not.toHaveBeenCalled();
    expect(screen.queryByText(/of 3|Calibrate your shot|Save calibration/)).toBeNull();
    await act(async () => fireEvent.click(assistanceToggle()));
    for (const [id, timing] of ['late', 'late', 'none', 'excellent', 'excellent', 'excellent'].entries()) {
      const result = liveResult(id + 6, timing);
      const status = { ...state.status, ...result, output: { armed: true }, ocrFeedback: {
        ...result.ocrFeedback, tempo: 'none', feedbackEligible: timing !== 'none' } };
      await act(async () => view.rerender(<Workspace mode="live" state={state} status={status} command={command} />));
      expect(assistanceToggle().checked).toBe(true);
      expect(screen.queryByRole('button', { name: /Save result|Save calibration|trial/i })).toBeNull();
      expect(screen.queryByRole('combobox', { name: 'Shot timing' })).toBeNull();
    }
    expect(command.mock.calls).toEqual([['armedSet', { armed: true }]]);
  });
  it('keeps the copy open for a retry if a live profile change fails', async () => {
    const state = fixture();
    const command = vi.fn(async (action: string) => { if (action === 'profileDuplicate') throw Error('Cannot copy'); });
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true } }} command={command} />);
    go('Shot Profile');
    fireEvent.click(screen.getByRole('button', { name: 'Duplicate' }));
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Save copy' })));
    expect(command.mock.calls.map(([action]) => action)).toEqual(['profileDuplicate']);
    expect(screen.getByText(/Cannot copy/)).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Save copy' })).toBeTruthy();
  });
  it('graphs the applied auto-green stroke offline and moves the release point when tuning changes', () => {
    const state = fixture(), command = vi.fn();
    const stroke = { durationMs: 54, fullUpHoldMs: 48, anchorFraction: .85, anchorTimeFraction: .85, smooth: false, automaticDown: true };
    Object.assign(state.assistance, { stickTrajectory: stroke });
    Object.assign(state.settings, { correctionMs: 2, feedbackTimingCorrections: { 'current-setup': -4 } });
    Object.assign(state.settings.pluginAssistance, { confirmed: true, calibrationTrial: false });
    const view = renderMeter(<Workspace mode="live" state={state} status={{}} command={command} />);
    go('Diagnostics');
    const graph = () => screen.getByRole('img', { name: /upstroke takes 54 ms/ });
    const curve = () => graph().querySelector('.nba-stick-timed path')!.getAttribute('d');
    expect(graph().getAttribute('aria-label')).toContain('release point is −4 ms');
    expect(graph().getAttribute('aria-label')).toContain('full up for 48 ms and returns to center');
    const savedCurve = curve();
    const status = { session: { running: true, modelReady: true }, ocrEffectiveTimingMs: -8 };
    view.rerender(<Workspace mode="live" state={state} status={status} command={command} />);
    expect(graph().getAttribute('aria-label')).toContain('release point is −8 ms');
    expect(curve()).not.toBe(savedCurve);
    const trial = { ...state, settings: { ...state.settings, feedbackTimingCorrections: {} },
      assistance: { ...state.assistance, stickTrajectory: { ...stroke, smooth: true, anchorTimeFraction: .7556, automaticDown: false } } };
    view.rerender(<Workspace mode="live" state={trial} status={{}} command={command} />);
    expect(graph().getAttribute('aria-label')).toContain('physical stick');
    expect(graph().getAttribute('aria-label')).toContain('release point is 2 ms');
    expect(curve()).toContain('C ');
    expect(graph().querySelector('.nba-stick-lead')).toBeNull();
    view.rerender(<Workspace mode="live" state={{ ...trial, assistance: { ...trial.assistance, stickTrajectory: null } }} status={{}} command={command} />);
    expect(screen.queryByRole('heading', { name: 'Auto-green stick trajectory' })).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });
  it.each([['largeRight', 'Tap once'], ['rightDown', 'Push once'], ['a', 'Tap once']])('saves and restores activation for %s inside Shot stick settings', async (trigger, label) => {
    const state = fixture(), command = vi.fn().mockResolvedValue(null);
    Object.assign(state.settings.pluginAssistance, { trigger, confirmed: true });
    const stoppedStatus = { ...state.status, session: { running: false, canArm: true } };
    const view = renderMeter(<Workspace mode="live" state={state} status={stoppedStatus} command={command} />);
    const meterSettings = screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!;
    const picker = () => within(meterSettings).getByRole('combobox', { name: 'Shot activation' });
    expect(picker().textContent).toContain('Hold through shot');
    await selectValue(picker(), 'tap');
    fireEvent.click(within(meterSettings).getByRole('button', { name: 'Save shot stick settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      configuration: expect.objectContaining({ trigger, activation: 'tap', confirmed: true }), restart: true })));
    const persisted = command.mock.calls.find(([name]) => name === 'signalConfigure')![1].configuration;
    view.unmount();
    const saved = { ...state, settings: { ...state.settings, pluginAssistance: persisted } };
    renderMeter(<Workspace mode="live" state={saved} status={{ ...saved.status, session: { running: false, canArm: true } }} command={command} />);
    const reopened = screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!;
    expect(within(reopened).getByRole('combobox', { name: 'Shot activation' }).textContent).toContain(label);
    await selectValue(within(reopened).getByRole('combobox', { name: 'Shot activation' }), 'hold');
    fireEvent.click(within(reopened).getByRole('button', { name: 'Save shot stick settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      configuration: expect.objectContaining({ trigger, activation: 'hold', confirmed: true }) })));
    expect(command.mock.calls.some(([action]) => action === 'profileSave')).toBe(false);
  });

  it('saves meter profile and control edits together on supported hosts and keeps the draft after rejection', async () => {
    const state = fixture({ supportsProfileControls: true });
    const command = vi.fn().mockRejectedValueOnce(new Error('Edited settings rejected')).mockResolvedValue(null);
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: null }} command={command} />);
    const meterSettings = screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!;
    fireEvent.change(within(meterSettings).getByRole('textbox', { name: 'Shot Timing Visual Cue' }), { target: { value: 'Release' } });
    await selectValue(within(meterSettings).getByRole('combobox', { name: 'Shot activation' }), 'tap');
    const save = within(meterSettings).getByRole('button', { name: 'Save shot stick settings' });
    fireEvent.click(save);
    await within(meterSettings).findByText('Edited settings rejected');
    expect(command).toHaveBeenCalledTimes(1);
    expect(command).toHaveBeenCalledWith('profileSave', expect.objectContaining({
      profile: expect.objectContaining({ id: 'shot-profile', usesShotMeter: true, meterReleaseType: 'Release' }),
      controls: expect.objectContaining({ configuration: expect.objectContaining({ activation: 'tap', enabled: true }) }),
    }));
    fireEvent.click(save);
    await waitFor(() => expect(command).toHaveBeenCalledTimes(2));
    expect(command.mock.calls[1]).toEqual(command.mock.calls[0]);
  });

  it('saves the shared game mode in Game settings', async () => {
    const state = fixture({
      assistance: {
        key: 'current-setup',
        gameSettings: {
          gamertag: 'DrakulaVlad2',
          gameMode: 'theater',
          modeTimingOffsets: { theater: 64.5, 'crew-hq': -0.5 },
        },
      },
    });
    const command = vi.fn().mockResolvedValue(null);
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: null }} command={command} />);
    go('Game Settings');
    const gameCard = screen.getByRole('heading', { name: 'Game settings' }).closest('section')!;
    const modeSelect = within(gameCard).getByRole('combobox', { name: 'Game mode' });
    expect(modeSelect.textContent).toContain('Theater');
    await selectValue(modeSelect, 'rec');
    fireEvent.click(within(gameCard).getByRole('button', { name: 'Apply settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      configuration: expect.objectContaining({ gameMode: 'rec' }),
    })));
  });

  it('creates a profile without transferring the previous player’s timing, trigger or meter history', async () => {
    const gameSettings = { gamertag: 'Player one', shotMeterGraphic: 'Arrow 2' };
    const state = fixture({ supportsProfileControls: true, assistance: { gameSettings } });
    Object.assign(state.settings, { correctionMs: 34, tempoCorrectionMs: 21, shootButton: 'y' });
    Object.assign(state.settings.pluginAssistance, { trigger: 'leftTrigger', confirmed: true, results: [{ receiptId: 9 }] });
    const command = vi.fn().mockResolvedValue(null);
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: null }} command={command} />);
    go('Shot Profile');
    fireEvent.click(screen.getByRole('button', { name: 'Create shot profile' }));
    const dialog = screen.getByRole('region', { name: 'Create a shot profile' });
    await selectValue(within(dialog).getByRole('combobox', { name: 'Position' }), 'PG');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save shot profile' }));
    await waitFor(() => expect(command).toHaveBeenCalledTimes(1));
    const [action, args] = command.mock.calls[0];
    expect(action).toBe('profileSave');
    expect(args.controls).toMatchObject({ correctionMs: 0, tempoCorrectionMs: 0, shootButton: 'x', initialize: true,
      configuration: { trigger: 'largeRight', enabled: true, ...gameSettings } });
    expect(args.controls.configuration.results).toBeUndefined();
  });

  it('keeps the older host busy through both saves and retries only the failed controls', async () => {
    const state = fixture();
    let reject!: (error: Error) => void;
    const waiting = new Promise<void>((_, fail) => { reject = fail; });
    const command = vi.fn().mockResolvedValueOnce(state.selectedProfile).mockReturnValueOnce(waiting).mockResolvedValue(null);
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: null }} command={command} />);
    const meterSettings = screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!;
    fireEvent.change(within(meterSettings).getByRole('textbox', { name: 'Shot Timing Visual Cue' }), { target: { value: 'Set Point' } });
    await selectValue(within(meterSettings).getByRole('combobox', { name: 'Shot activation' }), 'tap');
    const save = within(meterSettings).getByRole('button', { name: 'Save shot stick settings' }) as HTMLButtonElement;
    fireEvent.click(save);
    await waitFor(() => expect(command).toHaveBeenCalledTimes(2));
    expect(save.disabled).toBe(true);
    await act(async () => reject(new Error('Controls rejected')));
    expect(within(meterSettings).getByText(/retry the shooting controls/)).toBeTruthy();
    fireEvent.click(save);
    await waitFor(() => expect(command).toHaveBeenCalledTimes(3));
    expect(command.mock.calls.map(([action]) => action)).toEqual(['profileSave', 'signalConfigure', 'signalConfigure']);
    expect(command.mock.calls[2][1]).toMatchObject({ controlsOnly: true, restart: true });
    expect(command.mock.calls[2][1]).not.toHaveProperty('stopDetection');
  });

  it('allows saving inside the profile editor while detection is active (Studio resumes it afterwards) and only blocks during an active recording', async () => {
    const state = fixture();
    const command = vi.fn().mockResolvedValue(null);
    const view = renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: true, canArm: true } }} command={command} />);
    go('Shot Profile');
    fireEvent.click(screen.getByRole('button', { name: 'Create shot profile' }));
    const dialog = screen.getByRole('region', { name: 'Create a shot profile' });
    const saveButton = within(dialog).getByRole('button', { name: 'Save shot profile' }) as HTMLButtonElement;
    expect(saveButton.disabled).toBe(false);

    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: true, canArm: true }, diagnosticRecording: { isRecording: true, isFinalized: false } }} command={command} />);
    expect(within(dialog).getByText(/Wait for any active recording/)).toBeTruthy();
    expect(saveButton.disabled).toBe(true);

    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: true, canArm: true } }} command={command} />);
    expect(saveButton.disabled).toBe(false);
    await selectValue(within(dialog).getByRole('combobox', { name: 'Position' }), 'C');
    fireEvent.click(saveButton);
    await waitFor(() => expect(command).toHaveBeenCalledWith('profileSave', expect.anything()));
    // Asking Studio to stop would leave detection and assistance off.
    expect(command.mock.calls.find(([action]) => action === 'profileSave')![1]).not.toHaveProperty('stopDetection');
  });
  it('shows feedback from the shot HUD without asking for a distance or configuring output', () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    Object.assign(state.settings.pluginAssistance, { practiceDistanceFeet: 20 });
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status,
      ocrFeedback: { message: 'Timing held.', distance: "26'7" },
      ocrReaderStatus: 'Shot feedback reader unavailable. Capture model integrity check failed: text-det.onnx' }} command={command} />);
    expect(screen.getByText(/26'7/)).toBeTruthy();
    go('Game Settings');
    expect(screen.getByText(/integrity check failed: text-det.onnx/)).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: 'Feedback context' })).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });
  it('shows actual stream readings without configuring or arming output, and marks missing measurements unavailable', () => {
    const command = vi.fn(), state = fixture();
    const view = render(<CapturePage state={state} status={{ ...state.status, streamTelemetry: { state: 'stable', message: 'Stream stable.',
      latest: { pingMs: 12, jitterMs: 1.5, decodeMs: 2, fps: 60 } } }} command={command} />);
    expect(screen.getByText('12.0 ms')).toBeTruthy();
    expect(screen.getByText('1.5 ms')).toBeTruthy();
    expect(screen.getByText('60.0 FPS')).toBeTruthy();
    expect(command).not.toHaveBeenCalled();
    view.rerender(<CapturePage state={state} status={{ ...state.status, streamTelemetry: { state: 'unavailable', message: 'No fresh statistics.' } }} command={command} />);
    expect(screen.getByText('No fresh statistics.')).toBeTruthy();
    expect(screen.queryByText('0.0 ms')).toBeNull();
    expect(screen.queryByText('12.0 ms')).toBeNull();
  });
  it('does not save a previous completed receipt when the latest attempt was cancelled', () => {
    const command = vi.fn(), state = fixture();
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status,
      lastAction: { id: 2, runId: 'run', configurationKey: 'current-setup', eligibleForFeedback: true },
      lastAttempt: { id: 3, runId: 'run', outcome: 'cancelled', cancellationReason: 'Tracking lost' },
      output: { armed: true, holdingCancelledTriggerShot: true } }} command={command} />);
    expect(screen.getByText(/Release the shot control to return the stick to neutral/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save result' })).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });
  it('shows an unvalidated shot as diagnostic information only', () => {
    const state = fixture(), command = vi.fn();
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, ...liveResult(),
      lastAction: { ...liveResult().lastAction, eligibleForFeedback: false } }} command={command} />);
    expect(screen.getByText(/Local output timing was not validated/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save result' })).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });
  it('distinguishes backup and gap timing and clears stale messages on the next press', () => {
    const state = fixture(), command = vi.fn();
    const lastAction = { ...liveResult().lastAction, eligibleForFeedback: false, usedTimingBackup: true,
      actualAnchorTimestamp: 9000, anchorLatenessMs: 1.4 };
    const status = { ...state.status, lastAction, lastAttempt: lastAction,
      ocrFeedback: { receiptId: lastAction.id, runId: lastAction.runId, backupOutputValidated: true, message: 'Previous timing held.' } };
    const view = renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    expect(screen.getByText('Backup timing was used. Live timing unchanged.')).toBeTruthy();
    expect(screen.queryByText(/not validated/)).toBeNull();
    const backupReason = 'Live uncertainty 15.6 ms exceeded the 12 ms limit.';
    const message = `Backup timing used. ${backupReason} Live timing unchanged.`;
    const graded = { ...status, ocrFeedback: { ...status.ocrFeedback, backupReason, message } };
    view.rerender(<Workspace mode="live" state={state} status={graded} command={command} />);
    expect(screen.getByText(message)).toBeTruthy();
    expect(screen.queryByText('Backup timing was used. Live timing unchanged.')).toBeNull();
    view.rerender(<Workspace mode="live" state={state} status={{ ...graded,
      lastAttempt: { ...lastAction, runId: 'different-run' } }} command={command} />);
    expect(screen.queryByText(/Live uncertainty/)).toBeNull();
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      output: { armed: true, shotToken: 9 } }} command={command} />);
    expect(screen.queryByText(/Backup timing was used|Previous timing held/)).toBeNull();
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      lastAttempt: { ...lastAction, id: 9, usedCaptureGapTiming: true } }} command={command} />);
    expect(screen.getByText(/Video paused during this shot/)).toBeTruthy();
    expect(screen.queryByText(/Backup timing was used|Previous timing held/)).toBeNull();
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      lastAttempt: { ...lastAction, id: 10 } }} command={command} />);
    expect(screen.getByText('Backup timing was used. Waiting for shot feedback.')).toBeTruthy();
    expect(screen.queryByText(/not validated/)).toBeNull();
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      lastAttempt: { ...lastAction, id: 10, actualStartedTimestamp: 9100 },
      ocrFeedback: { ...status.ocrFeedback, receiptId: 10, backupOutputValidated: false } }} command={command} />);
    expect(screen.getByText(/Local output timing was not validated/)).toBeTruthy();
    expect(screen.queryByText(/Backup timing was used/)).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });
  it('renders before settings arrive and adopts the first settings snapshot without configuring output', () => {
    const command = vi.fn(), state = fixture({ settings: undefined });
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(screen.getByRole('heading', { name: 'Meter assistance' })).toBeTruthy();
    view.rerender(<Workspace mode="live" state={{ ...state, settings: { pluginAssistance: { enabled: true, strokeDurationMs: 64 }, correctionMs: -24 } }}
      status={state.status} command={command} />);
    go('Game Settings');
    fireEvent.click(screen.getByText('Advanced settings'));
    expect((screen.getByRole('spinbutton', { name: 'Timing correction · ms' }) as HTMLInputElement).value).toBe('-24');
    expect((screen.getByRole('spinbutton', { name: 'Stroke duration · ms' }) as HTMLInputElement).value).toBe('64');
    expect(command).not.toHaveBeenCalled();
  });
  it('distinguishes committed completion and cancelled tracking from a live forecast', () => {
    const command = vi.fn(), state = fixture();
    const view = renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true },
      signal: { continueCommittedAction: true, timeToTargetMs: null, message: 'Meter is no longer visible after the timing anchor; finishing the committed stroke.' } }} command={command} />);
    go('Diagnostics');
    expect(screen.getByText('Finishing anchored stroke')).toBeTruthy();
    expect(screen.queryByText('Live forecast')).toBeNull();
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status,
      signal: { invalidateAttempt: true, message: 'Meter changed identity or progression. Return to neutral.' } }} command={command} />);
    expect(screen.getByText('Attempt cancelled')).toBeTruthy();
    expect(command).not.toHaveBeenCalled();
  });
  it.each(['A complete stroke could not be scheduled.', 'A complete stroke could not be scheduled'])(
    'ends a cancellation reason once for "%s"', (cancellationReason) => {
      const state = fixture(), command = vi.fn();
      renderMeter(<Workspace mode="live" state={state} status={{ ...state.status,
        lastAttempt: { outcome: 'cancelled', cancellationReason } }} command={command} />);
      expect(screen.getByText('Attempt cancelled: A complete stroke could not be scheduled. No successful release was recorded.')).toBeTruthy();
      expect(command).not.toHaveBeenCalled();
    });
  it('records shot-clip diagnostics separately from assistance and counts shared frames once', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(command).not.toHaveBeenCalled();
    go('Diagnostics');
    expect(screen.getByText(/Each press of the assigned shooting control saves a video/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Record diagnostics' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStart', undefined));
    expect(command.mock.calls.map(([action]) => action)).toEqual(['diagnosticStart']);
    const diagnostic = { isRecording: true, isFinalized: false, savedClips: 2, storedFrames: 80, droppedFrames: 3, message: 'Recording diagnostics.' };
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, diagnosticShotClips: true, diagnosticRecording: diagnostic }} command={command} />);
    expect(screen.getByText('2 clips saved · 80 unique frames saved · 3 frames skipped')).toBeTruthy();
    expect(screen.queryByText(/images saved/)).toBeNull();
    expect(screen.getByRole('button', { name: 'Stop diagnostic recording' }).getAttribute('data-state')).toBe('on');
    go('Shot Stick');
    expect(assistanceToggle().disabled).toBe(false);
    go('Diagnostics');
    fireEvent.click(screen.getByRole('button', { name: 'Stop diagnostic recording' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStop', undefined));
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, diagnosticShotClips: true, diagnosticRecording: { ...diagnostic, isRecording: false } }} command={command} />);
    expect((screen.getByRole('button', { name: 'Record diagnostics' }) as HTMLButtonElement).disabled).toBe(false);
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, diagnosticShotClips: true, diagnosticRecording: { ...diagnostic, isRecording: false, isFinalized: true } }} command={command} />);
    expect(screen.getByText('2 clips saved · 80 unique frames saved · 3 frames skipped')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Open diagnostic folder' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('openDiagnosticFolder', undefined));
    expect(command.mock.calls.some(([action]) => action === 'armedSet')).toBe(false);
  });
  it.each([
    ['the picture is still', { session: { running: true, modelReady: true, sourceStale: true } }],
    ['another action is running', { busy: true }],
    ['detection is only previewing', { session: { running: true, modelReady: false } }],
    ['the last recording is saving', { diagnosticRecording: { isRecording: false, isFinalized: false } }],
  ])('records diagnostics without interrupting live assistance while %s', async (_, change) => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true }, ...change }} command={command} />);
    go('Diagnostics');
    fireEvent.click(screen.getByRole('button', { name: 'Record diagnostics' }));
    await waitFor(() => expect(command).toHaveBeenCalled());
    await act(async () => {});
    expect(command.mock.calls).toEqual([['diagnosticStart', undefined]]);
  });
  it('guards unsaved settings before opening diagnostics', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture({
      status: { session: { running: false }, controllerConnection: { connected: true, inputConnected: true }, output: { armed: false } }
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Game Settings');
    fireEvent.change(screen.getByRole('spinbutton', { name: 'Consecutive misses required' }), { target: { value: '1' } });
    expect(screen.getAllByRole('button', { name: 'Apply settings' })).not.toHaveLength(0);
    go('Diagnostics');
    fireEvent.click(screen.getByRole('button', { name: 'Keep editing' }));
    expect(screen.getByRole('spinbutton', { name: 'Consecutive misses required' })).toBeTruthy();
    go('Diagnostics');
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Discard changes' }));
    fireEvent.click(screen.getByRole('button', { name: 'Record diagnostics' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStart', undefined));
    expect(command.mock.calls).toEqual([['start', { loadModel: true, armed: false }], ['diagnosticStart', undefined]]);
  });
  it('records the whole game with diagnostics, and keeps Stop available after the shot clips end', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    const status = { ...state.status, gameRecording: { available: true, current: null } };
    const view = renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    go('Diagnostics');
    fireEvent.click(screen.getByRole('button', { name: 'Record diagnostics' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStart', expect.objectContaining({ wholeGame: true, context: expect.anything() })));
    view.rerender(<Workspace mode="live" state={state} command={command} status={{ ...status, diagnosticRecording: { isRecording: false, isFinalized: true, message: 'Saved.' },
      gameRecording: { available: true, forDiagnostics: true, current: { isRecording: true, isFinished: false, message: 'Recording.', seconds: 130, bytes: 4e8 } } }} />);
    expect(screen.getByText('Whole game: Recording. 2 min · 0.4 GB')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Stop diagnostic recording' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStop', undefined));
  });
  it('records shot clips only when the whole game is turned off', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, gameRecording: { available: true, current: null } }} command={command} />);
    go('Diagnostics');
    fireEvent.click(screen.getByLabelText('Also record the whole game'));
    fireEvent.click(screen.getByRole('button', { name: 'Record diagnostics' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStart', undefined));
  });
  it('says why diagnostics could not start next to the button, and lets you try again', async () => {
    const command = vi.fn().mockRejectedValue(new Error('Connect to the Xbox first.')), state = fixture({ selectedSourceId: '' });
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: false } }} command={command} />);
    go('Diagnostics');
    const record = screen.getByRole('button', { name: 'Record diagnostics' }) as HTMLButtonElement;
    fireEvent.click(record);
    const reason = await screen.findByText('Connect to the Xbox first.');
    expect(record.closest('details')!.contains(reason)).toBe(true);
    expect(record.disabled).toBe(false);
  });
  it('auto-starts detection with assistance off when Record diagnostics is pressed while stopped', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture({
      status: { session: { running: false, canArm: false }, controllerConnection: { connected: true, inputConnected: true }, output: { armed: false } }
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Diagnostics');
    const record = screen.getByRole('button', { name: 'Record diagnostics' }) as HTMLButtonElement;
    expect(record.disabled).toBe(false);
    fireEvent.click(record);
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStart', undefined));
    expect(command.mock.calls).toEqual([['start', { loadModel: true, armed: false }], ['diagnosticStart', undefined]]);
  });
  it('shows a ready controller without starting output, with advanced tuning collapsed', () => {
    const state = fixture(), command = vi.fn();
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(screen.getByText('Connected')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Connect controller' })).toBeNull();
    expect(document.querySelector('.meter-advanced')).toBeNull();
    expect(assistanceToggle().checked).toBe(false);
    expect(command).not.toHaveBeenCalled();
  });
  it('surfaces connection failure and does not arm or start capture while opening the page', async () => {
    const command = vi.fn().mockRejectedValue(new Error('The virtual controller could not connect.'));
    const state = fixture({ status: { session: { running: true, canArm: true }, controllerConnection: { connected: false, inputConnected: true }, output: { armed: false } } });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(command).not.toHaveBeenCalled();
    expect(assistanceToggle().disabled).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Connect controller' }));
    await screen.findByText('The virtual controller could not connect.');
    expect(command.mock.calls.map(([action]) => action)).toEqual(['connectOutput']);
  });

  it('makes the recorded observation-only failure explicit without treating an old receipt as a new action', () => {
    const command = vi.fn(), state = fixture();
    const status = { ...state.status, lastAction: { id: 1, runId: 'recorded-run', configurationKey: 'current-setup' },
      output: { armed: false, message: 'Observation only. Automatic release is off.' },
      signal: { acquired: true, progress: .367, timeToTargetMs: 381, uncertaintyMs: 6.89, samples: 8 } };
    renderMeter(<Workspace mode="live" state={state} status={status} command={command} />);
    expect(screen.queryByText('Automatic reversal')).toBeNull();
    expect(screen.queryByText('Off')).toBeNull();
    expect(assistanceToggle().checked).toBe(false);
    go('Diagnostics');
    expect(screen.getByText('Observation only — assistance off')).toBeTruthy();
    expect(screen.queryByText('Live forecast')).toBeNull();
    expect(screen.getByRole('button', { name: 'Record diagnostics' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Record assisted trial' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Record assisted shots' })).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });

  it('keeps accepted assistance on across completed shots even while diagnostic recording is active', async () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture({
      assistance: { key: 'current-setup', accepted: true, successfulTrials: 3, currentResults: [] }
    });
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    fireEvent.click(assistanceToggle());
    await waitFor(() => expect(command).toHaveBeenCalledWith('armedSet', { armed: true }));
    go('Diagnostics');
    fireEvent.click(screen.getByRole('button', { name: 'Record diagnostics' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('diagnosticStart', undefined));
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true },
      diagnosticRecording: { isRecording: true, isFinalized: false },
      lastAction: { id: 5, runId: 'native-run', configurationKey: 'current-setup' } }} command={command} />);
    go('Shot Stick');
    expect(assistanceToggle().checked).toBe(true);
    expect(command.mock.calls.map(([action]) => action)).toEqual(['armedSet', 'diagnosticStart']);
  });

  it('disarms a startup that finishes after navigation, including accepted assistance', async () => {
    let finishArm!: () => void;
    const command = vi.fn((action: string, args: any) => action === 'armedSet' && args.armed
      ? new Promise<void>(resolve => { finishArm = resolve; }) : Promise.resolve());
    const state = fixture({ assistance: { key: 'current-setup', accepted: true, successfulTrials: 3, currentResults: [] } });
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    fireEvent.click(assistanceToggle());
    view.unmount();
    command.mockClear();
    finishArm();
    await waitFor(() => expect(command).toHaveBeenCalledWith('armedSet', { armed: false }));
  });

  it('uses the stop fallback when a manual pause fails', async () => {
    const command = vi.fn((action: string, args: any) => action === 'armedSet' && !args.armed
      ? Promise.reject(new Error('Manual pause failed.')) : Promise.resolve());
    const state = fixture();
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    fireEvent.click(assistanceToggle());
    await waitFor(() => expect(command).toHaveBeenCalledWith('armedSet', { armed: true }));
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true } }} command={command} />);
    fireEvent.click(assistanceToggle());
    await waitFor(() => expect(command.mock.calls.some(([action]) => action === 'stop')).toBe(true));
    expect(screen.getByText(/Manual pause failed\./)).toBeTruthy();
  });

  it('keeps shot trigger picker out of Shot Stick and Shot Profile and updates armed status from Controller page', () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    const unassignedController = {
      state: { activeProfile: { id: 'cp1', name: 'Guard', bindings: [] }, controls: [{ id: 'largeLeft', label: 'Lower left paddle' }] },
      status: {}, command: vi.fn(),
    };
    const view = renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: false },
      session: { running: false, canArm: true } }} controller={unassignedController} command={command} />);
    expect(screen.getAllByText(/Assign Auto-Green Shot to a button or paddle/).length).toBeGreaterThan(0);
    expect(assistanceToggle().disabled).toBe(true);
    expect(screen.queryByRole('combobox', { name: 'Shot trigger' })).toBeNull();

    go('Shot Profile');
    const dialog = screen.getByRole('region', { name: 'Edit shot profile' });
    expect(within(dialog).queryByRole('combobox', { name: 'Shot trigger' })).toBeNull();
    go('Shot Stick');

    const assignedController = {
      state: {
        activeProfile: {
          id: 'cp1', name: 'Guard',
          bindings: [{ control: 'largeLeft', enabled: true, script: 'pluginAction', pluginId: 'nba2k27-auto-green', pluginActionId: 'auto-green-shot' }],
        },
        controls: [{ id: 'largeLeft', label: 'Lower left paddle' }],
      },
      status: {}, command: vi.fn(),
    };
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true },
      session: { running: true, canArm: true } }} controller={assignedController} command={command} />);
    expect(screen.getByText('On. Releases your shot using the current timing.')).toBeTruthy();

    const chainedController = {
      state: {
        activeProfile: {
          id: 'cp1', name: 'Guard',
          luaScripts: [{
            id: 'chain-1', name: 'Auto Quick Stop + Auto-Green',
            referencedPluginActions: [{ pluginId: 'nba2k27-auto-green', actionId: 'auto-green-shot' }],
          }],
          bindings: [{ control: 'largeLeft', enabled: true, script: 'lua', luaScriptId: 'chain-1' }],
        },
        controls: [{ id: 'largeLeft', label: 'Lower left paddle' }],
      },
      status: {}, command: vi.fn(),
    };
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true },
      session: { running: true, canArm: true } }} controller={chainedController} command={command} />);
    expect(screen.getByText('On. Releases your shot using the current timing.')).toBeTruthy();
  });

  it('duplicates a calibrated shot profile from Profile presets while preview is running and leaves assistance to Studio', async () => {
    const p2 = { id: 'shot-copy', name: 'Stretch Big copy', cameraView: '2K', meterReleaseType: 'Push', usesShotMeter: true };
    const command = vi.fn((action: string) => action === 'profileDuplicate' ? Promise.resolve(p2) : Promise.resolve(null));
    const state = fixture({
      assistance: { key: 'current-setup', accepted: true, successfulTrials: 3, currentResults: [] },
      settings: { correctionMs: -15, shootButton: 'x', pluginAssistance: { enabled: true, confirmed: true, calibrationTrial: false, gameBuild: '2.0.0.12' }, trainingCapture: {} }
    });
    const view = renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true } }} command={command} />);
    go('Shot Profile');
    fireEvent.click(screen.getByRole('button', { name: 'Duplicate' }));
    expect(screen.getByText((_, element) => element?.tagName === 'P' && element.textContent === 'Duplicate Stretch Big?')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save copy' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('profileDuplicate', { id: 'shot-profile', name: 'Stretch Big', restart: true }));
    view.rerender(<Workspace mode="live" state={{ ...state, selectedProfile: p2, profiles: [state.selectedProfile, p2] }}
      status={{ ...state.status, output: { armed: false } }} command={command} />);
    expect(command.mock.calls.map(([a]) => a)).toEqual(['profileDuplicate']);
  });

  it('switches shot profiles live without stopping capture and updates displayed timing correction', async () => {
    const p1 = { id: 'offline', name: 'Offline', cameraView: '2K', meterReleaseType: 'Push', usesShotMeter: true };
    const p2 = { id: 'online', name: 'Online', cameraView: '2K', meterReleaseType: 'Push', usesShotMeter: true };
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({
      selectedProfile: p1, profiles: [p1, p2],
      assistance: { key: 'current-setup', accepted: true, successfulTrials: 3, currentResults: [] },
      settings: { correctionMs: -15, shootButton: 'x', pluginAssistance: { enabled: true, confirmed: true, calibrationTrial: false, gameBuild: '2.0.0.12' }, trainingCapture: {} }
    });
    const view = renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, output: { armed: true } }} command={command} />);
    go('Shot Profile');
    await selectValue(screen.getByRole('combobox', { name: 'Shot profile' }), 'online');
    await waitFor(() => expect(command).toHaveBeenCalledWith('profileSelect', { id: 'online', restart: true }));
    view.rerender(<Workspace mode="live" state={{ ...state, selectedProfile: p2,
      settings: { correctionMs: 22, shootButton: 'x', pluginAssistance: { enabled: true, confirmed: true, calibrationTrial: false, gameBuild: '2.0.0.12' }, trainingCapture: {} } }}
      status={{ ...state.status, output: { armed: false } }} command={command} />);
    // Pausing first would hide from Studio that assistance was on.
    expect(command.mock.calls.map(([a]) => a)).toEqual(['profileSelect']);
    go('Game Settings');
    fireEvent.click(screen.getByText('Advanced settings'));
    expect((screen.getByRole('spinbutton', { name: 'Timing correction · ms' }) as HTMLInputElement).value).toBe('22');
  });

  it('starts capture and assistance in one click without requiring Start preview first', async () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({
      assistance: { key: 'current-setup', accepted: true, successfulTrials: 3, currentResults: [] },
      status: { session: { running: false, canArm: false }, controllerConnection: { connected: true, inputConnected: true }, output: { armed: false } }
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(assistanceToggle().disabled).toBe(false);
    fireEvent.click(assistanceToggle());
    await waitFor(() => expect(command).toHaveBeenCalledWith('start', { loadModel: true, armed: true }));
    expect(command.mock.calls.map(([a]) => a)).toEqual(['start']);
  });

  it('shows plain-English explanations on hover for advanced timing and detection settings', () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture();
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Game Settings');
    fireEvent.click(screen.getByText('Advanced settings'));
    const infoButton = screen.getByRole('button', { name: 'About Timing correction · ms' });
    fireEvent.mouseEnter(infoButton);
    expect(screen.getByRole('tooltip').textContent).toContain('Negative values');
    fireEvent.mouseLeave(infoButton);
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('preserves eighth-millisecond mode corrections in the timing tile and visible and spoken release point', () => {
    const state = fixture();
    Object.assign(state.assistance, { stickTrajectory: {
      durationMs: 54, fullUpHoldMs: 48, anchorFraction: .85, anchorTimeFraction: .85, smooth: false, automaticDown: true,
    } });
    const status = { ...state.status, session: { running: true, modelReady: true }, ocrEffectiveTimingMs: 12.125 };
    renderMeter(<Workspace mode="live" state={state} status={status} command={vi.fn()} />);
    expect(screen.getByText('Mode timing').closest('.ui-metric-tile')!.textContent).toContain('12.125 ms');
    go('Diagnostics');
    expect(screen.getByText('Release point 12.125 ms')).toBeTruthy();
    expect(screen.getByRole('img', { name: /release point is 12\.125 ms/ })).toBeTruthy();
  });

  it('shares one correction and pending count across shot types and filters history to the active session', () => {
    const state = fixture(), command = vi.fn();
    const active = { ...state.status, session: { running: true, modelReady: true },
      output: { sessionGeneration: 7, armed: true, shotToken: 14 }, ocrEffectiveTimingMs: -1.5 };
    const view = renderMeter(<Workspace mode="live" state={state} status={active} command={command} />);
    const tile = (label: string) => screen.getByText(label).closest('.ui-metric-tile')!.textContent!;
    expect(tile('Mode timing')).toContain('-1.5 ms');
    expect(screen.queryByText('Minimal-green timing')).toBeNull();
    const change = { receiptId: 11, shotToken: 11, runId: 'run', profileId: 'shot-profile', sessionGeneration: 7,
      configurationKey: 'current-setup', timingGroup: 'stationary', effectiveTiming: 'early', adjustedTiming: true,
      effectiveCorrectionMs: -3.5, nextCorrectionMs: -1.5 };
    const deep = { ...change, receiptId: 12, shotToken: 12, timingGroup: 'minimalGreen', effectiveTiming: 'late',
      effectiveCorrectionMs: -1.5, nextCorrectionMs: -6.5 };
    const pending = { pendingCount: 1, requiredCount: 2 };
    const latest = { ...change, receiptId: 13, shotToken: 13, adjustedTiming: false, message: 'Previous timing held.',
      normalTiming: { ...pending, correctionMs: -6.5, pendingDirection: 'early' } };
    const status = { ...active, ocrEffectiveTimingMs: -6.5, ocrFeedback: latest, ocrHistory: [
      { ...deep, sessionGeneration: 6 }, { ...deep, profileId: 'other' }, { ...deep, runId: 'other' },
      { ...deep, configurationKey: 'other' }, { ...deep, timingGroup: 'moving', nextCorrectionMs: -1.5 }, change, deep, latest,
    ] };
    view.rerender(<Workspace mode="live" state={state} status={status} command={command} />);
    expect(screen.queryByText('Previous timing held.')).toBeNull();
    expect(tile('Mode timing')).toContain('Early · 1 of 2 confirmations');
    expect(tile('Mode timing')).toContain('-6.5 ms');
    fireEvent.click(screen.getByText('Timing adjustments (2)'));
    const table = screen.getByRole('table', { name: /Timing changes this session/ });
    const rows = table.querySelectorAll('tbody tr');
    expect(rows).toHaveLength(2);
    expect(rows[0].textContent).toContain('#12Minimal greenLate-1.5 → -6.5 ms');
    expect(rows[1].textContent).toContain('#11NormalEarly-3.5 → -1.5 ms');
    const fine = { ...pending, correctionMs: -14.625, pendingDirection: 'late', pendingCount: 2, requiredCount: 5 };
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      ocrHistory: [{ ...deep, effectiveCorrectionMs: -14.75, nextCorrectionMs: -14.625,
        poseGroup: 'minimalGreen.pullUp.contest' }, { ...change, timingGroup: 'pose', poseGroup: 'fadeaway.catch',
        nextCorrectionMs: -2.5 }],
      ocrEffectiveTimingMs: fine.correctionMs, ocrFeedback: { ...latest, normalTiming: fine } }} command={command} />);
    expect(tile('Mode timing')).toContain('-14.625 ms');
    expect(tile('Mode timing')).toContain('Late · 2 of 5 confirmations');
    expect(screen.getByRole('table', { name: /Timing changes this session/ }).textContent).toContain('-14.75 → -14.625 ms');
    expect(screen.getByText('Minimal green · Pull-up · Possible contest')).toBeTruthy();
    expect(screen.getByText('Fadeaway · Catch').closest('tr')!.textContent).toContain('-3.5 → -2.5 ms');
    const quick = { ...change, timingGroup: 'moving', movement: { quickStop: true }, nextCorrectionMs: 1.5 };
    const sprint = { ...quick, receiptId: 12, shotToken: 12, movement: { sprintReleaseMs: 100 } };
    view.rerender(<Workspace mode="live" state={state} status={{ ...status, ocrHistory: [quick, sprint] }} command={command} />);
    expect(screen.getByText('Quick stop').closest('tr')!.textContent).toContain('-3.5 → 1.5 ms');
    expect(screen.getByText('Sprint release').closest('tr')!.textContent).toContain('-3.5 → 1.5 ms');
    const running = { ...pending, correctionMs: -14.5, pendingCount: 0, consecutiveMisses: 4, missDirection: 'late' };
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      ocrEffectiveTimingMs: running.correctionMs, ocrFeedback: { ...latest, normalTiming: running } }} command={command} />);
    expect(tile('Mode timing')).toContain('-14.5 ms');
    expect(tile('Mode timing')).toContain('4 consecutive Late grades');
    expect(tile('Mode timing')).not.toContain('Limit reached');
    const continued = { ...running, correctionMs: -120.125, consecutiveMisses: 26 };
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      ocrEffectiveTimingMs: continued.correctionMs, ocrFeedback: { ...latest, normalTiming: continued } }} command={command} />);
    expect(tile('Mode timing')).toContain('-120.125 ms');
    expect(tile('Mode timing')).toContain('26 consecutive Late grades');
    expect(tile('Mode timing')).not.toContain('Limit reached');
    view.rerender(<Workspace mode="live" state={state} status={{ ...status,
      output: { ...active.output, sessionGeneration: 8 } }} command={command} />);
    expect(tile('Mode timing')).toContain('-6.5 ms');
    expect(screen.queryByText(/Timing adjustments/)).toBeNull();
    expect(screen.queryByText(/of 2 confirmations/)).toBeNull();
    expect(command).not.toHaveBeenCalled();
  });

  it('displays live tempo correction and groups OCR shot feedback log by distance', () => {
    const command = vi.fn().mockResolvedValue(null), state = fixture({
      settings: { correctionMs: -10, tempoCorrectionMs: 4, shootButton: 'x', pluginAssistance: { enabled: true }, trainingCapture: {} },
      status: {
        ...fixture().status,
        ocrFeedback: { message: 'OCR fast late: timing -10 → -12.5 ms; tempo 0 → +4 ms.', distance: '24 ft', coverage: 'Open', rawText: 'RHYTHM | 24 FT | OPEN | FAST | LATE' },
        ocrHistory: [
          { distance: '24 ft', timing: 'excellent', tempo: 'excellent' },
          { distance: '24 ft', timing: 'late', tempo: 'fast' }
        ],
        ocrHistoryPath: 'C:/data/ShotFeedbackHistory.jsonl'
      }
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    expect(screen.getByText(/\[24 ft · Open\]/).textContent).toContain('24 ft · Open');
    go('Analytics');
    fireEvent.click(screen.getByText('Shot feedback log (2)'));
    expect(screen.getByText(/24 ft: 2 shots · 1 excellent · 0 early · 1 late · 1 fast · 0 slow/)).toBeTruthy();
    go('Game Settings');
    fireEvent.click(screen.getByText('Advanced settings'));
    expect((screen.getByRole('spinbutton', { name: 'Tempo correction · ms' }) as HTMLInputElement).value).toBe('4');
  });

  it('configures curve easing and humanization settings inside Shot stick settings and rejects inverted X-axis drift bounds', async () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({
      settings: { shootButton: 'x', pluginAssistance: { enabled: true }, trainingCapture: {} },
      status: { ...fixture().status, output: { armed: false } },
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    const dialog = within(screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!);
    expect(dialog.getByText('Input humanization & curve easing')).toBeTruthy();
    await selectValue(dialog.getByRole('combobox', { name: 'Stroke curve easing' }), 'smootherstep');
    fireEvent.click(dialog.getByRole('checkbox', { name: 'Enable input humanization' }));
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'Timing jitter · ±ms' }), { target: { value: '3.5' } });
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'X-axis drift min · %' }), { target: { value: '8' } });
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'X-axis drift max · %' }), { target: { value: '4' } });
    expect((dialog.getByRole('button', { name: 'Save shot stick settings' }) as HTMLButtonElement).disabled).toBe(true);
    expect(dialog.getByText('Max must be between Min and 20%.')).toBeTruthy();

    fireEvent.change(dialog.getByRole('spinbutton', { name: 'X-axis drift max · %' }), { target: { value: '9' } });
    expect((dialog.getByRole('button', { name: 'Save shot stick settings' }) as HTMLButtonElement).disabled).toBe(false);
    fireEvent.click(dialog.getByRole('button', { name: 'Save shot stick settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      controlsOnly: true,
      configuration: expect.objectContaining({
        strokeCurve: 'smootherstep',
        smoothStroke: true,
        humanizationEnabled: true,
        jitterDistribution: 'gaussian',
        timingJitterMs: 3.5,
        axisDriftMinPercent: 8,
        axisDriftMaxPercent: 9,
      }),
    })));
  });

  it('renders variation envelope and X-axis wobble readout on StickTrajectoryGraph', () => {
    const state = fixture();
    Object.assign(state.assistance, {
      stickTrajectory: {
        durationMs: 56,
        fullUpHoldMs: 48,
        anchorFraction: 0.85,
        anchorTimeFraction: 0.78,
        smooth: true,
        automaticDown: true,
        curve: 'cubicBezier',
        variation: {
          distribution: 'gaussian',
          timingJitterMs: 3,
          tempoJitterMs: 2.5,
          fatTailProbability: 0.05,
          axisDriftMinPercent: 2,
          axisDriftMaxPercent: 6,
          microTremorPercent: 0.8,
          contextualDrift: 0.5,
        },
      },
    });
    renderMeter(<Workspace mode="live" state={state} status={{}} command={vi.fn()} />);
    go('Diagnostics');
    const graph = screen.getByRole('img', { name: /cubic bezier upstroke takes 56 ms/i });
    expect(graph.getAttribute('aria-label')).toContain('20 ms eased ramp');
    expect(graph.getAttribute('aria-label')).toContain('24 ms spring-back decay');
    expect(graph.getAttribute('aria-label')).toContain('Humanization is on (Gaussian, ±3 ms timing');
    const paths = Array.from(graph.querySelectorAll('.nba-stick-curve')).map(el => el.getAttribute('d') ?? '');
    expect(paths.length).toBe(2);
    expect(paths[0]).not.toContain('V 100');
    expect(paths[1]).not.toContain('V 50');
    expect(graph.querySelector('.nba-stick-envelope')).toBeTruthy();
    expect(screen.getByText(/Gaussian · ±3 ms/)).toBeTruthy();
    expect(screen.getByText(/2–6%/)).toBeTruthy();
  });

  it('queries saved grades separately from the live controller histogram without reading the old log tail', async () => {
    const uniformEntries = Array.from({ length: 24 }, (_, i) => ({
      runId: 'stored',
      receiptId: i + 1,
      profileId: 'shot-profile',
      timing: 'excellent',
      appliedTimingJitterMs: -4 + (i / 23) * 8,
      anchorLatenessMs: 0,
      strokeDurationMs: 56,
      appliedAxisDrift: 0.04,
      outcome: 'Completed',
    }));
    const command = vi.fn(async (action: string) => action === 'historyAggregate'
      ? {state:'ready',buckets:[]} : {state:'ready',items:[],total:0});
    const state = fixture({
      supportsFeedbackHistory: true,
      status: {
        ...fixture().status,
        history: {state:'ready'},
        ocrHistory: uniformEntries,
      },
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Analytics');
    await waitFor(() => expect(command).toHaveBeenCalledWith('historyAggregate',expect.objectContaining({
      table:'ShotAttempts', group:'totals'
    })));
    expect(command).not.toHaveBeenCalledWith('feedbackHistoryRead',expect.anything());
    fireEvent.click(screen.getByText('Live controller measurements'));
    const histCard = within(screen.getByRole('heading', { name: 'Shot distribution histogram' }).closest('section')!);
    expect(await histCard.findByText('Flat / Uniform-like')).toBeTruthy();
    expect(histCard.getByRole('img', { name: /Histogram of 24 shots/ })).toBeTruthy();
    expect(histCard.getByText(/Distribution looks flat \/ uniform-like/i)).toBeTruthy();
  });

  it('updates live curve easing and jitter distribution graphs inside Shot stick settings immediately as settings change', async () => {
    const state = fixture();
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={vi.fn()} />);
    const dialog = within(screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!);
    const curveSvg = dialog.getByTestId('humanization-curve-svg');
    const curvePathEl = () => dialog.getByTestId('humanization-curve-path').getAttribute('d');
    const jitterSvg = dialog.getByTestId('humanization-jitter-svg');

    // Default state: human-like Cubic Bezier (no linear default) and humanization off (0 ms).
    expect(curveSvg.getAttribute('data-curve')).toBe('cubicBezier');
    expect(dialog.getByText(/Peak 2\.68×/)).toBeTruthy();
    expect(jitterSvg.getAttribute('data-distribution')).toBe('off');
    const bezierPath = curvePathEl();

    // Switch Stroke curve easing to Cubic ease in-out.
    await selectValue(dialog.getByRole('combobox', { name: 'Stroke curve easing' }), 'cubicEaseInOut');
    expect(curveSvg.getAttribute('data-curve')).toBe('cubicEaseInOut');
    expect(dialog.getByText(/Peak 3\.00×/)).toBeTruthy();
    const cubicPath = curvePathEl();
    expect(cubicPath).not.toBe(bezierPath);

    // Switch Stroke curve easing to Smootherstep.
    await selectValue(dialog.getByRole('combobox', { name: 'Stroke curve easing' }), 'smootherstep');
    expect(curveSvg.getAttribute('data-curve')).toBe('smootherstep');
    expect(curvePathEl()).not.toBe(cubicPath);

    // Enable input humanization -> Gaussian bell curve PDF renders.
    fireEvent.click(dialog.getByRole('checkbox', { name: 'Enable input humanization' }));
    expect(jitterSvg.getAttribute('data-distribution')).toBe('gaussian');
    const gaussianPdf = dialog.getByTestId('humanization-jitter-pdf').getAttribute('d');
    expect(gaussianPdf).toBeTruthy();

    // Switch Jitter distribution to Uniform flat -> PDF path updates immediately.
    await selectValue(dialog.getByRole('combobox', { name: 'Jitter distribution' }), 'uniform');
    expect(jitterSvg.getAttribute('data-distribution')).toBe('uniform');
    const uniformPdf = dialog.getByTestId('humanization-jitter-pdf').getAttribute('d');
    expect(uniformPdf).not.toBe(gaussianPdf);
    expect(dialog.getByText('Uniform flat')).toBeTruthy();
  });

  it('configures control-point spread, hold variance bounds, and OCR-gated recorded flicks inside Shot stick settings', async () => {
    const flick = {
      id: 'f1',
      durationMs: 56,
      endHoldMs: 42,
      samples: [{ t: 0, x: 0, y: 0 }, { t: 0.4, x: 0.03, y: 0.35 }, { t: 0.8, x: 0.02, y: 0.82 }, { t: 1, x: 0.01, y: 1 }],
    };
    const command = vi.fn().mockImplementation((action: string) =>
      action === 'strokeCaptureStart'
        ? Promise.resolve({ active: true, phase: 'Countdown', countdownSeconds: 3, profileId: 'shot-profile', count: 0, totalKept: 0, targetCount: 15, discardedCount: 0, completed: false, message: 'Starting in 3...', templates: [] })
        : action === 'strokeCaptureStop'
          ? Promise.resolve({ active: false, phase: 'Idle', countdownSeconds: 0, profileId: 'shot-profile', count: 1, totalKept: 1, targetCount: 15, discardedCount: 0, completed: false, message: 'Stopped.', templates: [flick] })
          : Promise.resolve(null),
    );
    const state = fixture({
      settings: { shootButton: 'x', pluginAssistance: { enabled: true, humanizationEnabled: true }, trainingCapture: {} },
      status: { ...fixture().status, session: { running: false }, output: { armed: false } },
    });
    const view = renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    const dialog = within(screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!);

    // Inverted hold bounds block saving.
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'Hold spread min · ms' }), { target: { value: '100' } });
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'Hold spread max · ms' }), { target: { value: '40' } });
    expect((dialog.getByRole('button', { name: 'Save shot stick settings' }) as HTMLButtonElement).disabled).toBe(true);
    expect(dialog.getByText('Max must be between Min and 300 ms (or 0 to disable).')).toBeTruthy();

    fireEvent.change(dialog.getByRole('spinbutton', { name: 'Hold spread min · ms' }), { target: { value: '30' } });
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'Hold spread max · ms' }), { target: { value: '95' } });
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'Curve shape spread · %' }), { target: { value: '20' } });
    expect((dialog.getByRole('checkbox', { name: /Replay recorded physical flicks/ }) as HTMLInputElement).disabled).toBe(true);

    // Requires live capture running (and assistance off) before recording can start.
    expect((dialog.getByRole('button', { name: 'Record physical flicks' }) as HTMLButtonElement).disabled).toBe(true);
    expect(dialog.getByText(/Start live gameplay capture \(with Auto-assistance off\)/)).toBeTruthy();

    // Templates belonging to another shot profile are ignored.
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: true }, output: { armed: false },
      strokeCapture: { active: true, phase: 'Listening', countdownSeconds: 0, profileId: 'other-profile', count: 1, totalKept: 1, targetCount: 15, discardedCount: 0, completed: true, message: 'Other.', templates: [flick] } }} command={command} />);
    expect(dialog.getByText('0 / 15 flicks')).toBeTruthy();

    // Start recording for this profile passes profileId, targetCount, existingCount, and 3s countdown.
    fireEvent.change(dialog.getByRole('spinbutton', { name: 'Target flicks' }), { target: { value: '10' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Record physical flicks' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('strokeCaptureStart', {
      profileId: 'shot-profile', targetCount: 10, existingCount: 0, countdownSeconds: 3,
    }));

    // Countdown renders while active.
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: true }, output: { armed: false },
      strokeCapture: { active: true, phase: 'Countdown', countdownSeconds: 2, profileId: 'shot-profile', count: 0, totalKept: 0, targetCount: 10, discardedCount: 1, completed: false, message: 'Starting in 2...', templates: [] } }} command={command} />);
    expect(dialog.getByText('Starting in 2…')).toBeTruthy();

    // Completing capture merges templates, shows completion Notice, and auto-enables replay.
    view.rerender(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: true }, output: { armed: false },
      strokeCapture: { active: false, phase: 'Completed', countdownSeconds: 0, profileId: 'shot-profile', count: 1, totalKept: 1, targetCount: 10, discardedCount: 1, completed: true, message: 'Capture complete!', templates: [flick] } }} command={command} />);
    await waitFor(() => expect(dialog.getByText('1 / 10 flicks')).toBeTruthy());
    expect(dialog.getByText(/Capture complete! 1 Excellent Tempo flicks captured for this shot profile/)).toBeTruthy();
    expect((dialog.getByRole('checkbox', { name: /Replay recorded physical flicks/ }) as HTMLInputElement).checked).toBe(true);

    fireEvent.click(dialog.getByRole('button', { name: 'Save shot stick settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('signalConfigure', expect.objectContaining({
      controlsOnly: true,
      configuration: expect.objectContaining({
        controlPointJitter: 0.2,
        endHoldMinMs: 30,
        endHoldMaxMs: 95,
        useRecordedFlicks: true,
        recordedFlicks: [flick],
      }),
    })));
  });

  it('re-enables pluginAssistance.enabled when turning Visibility for Shots back on in Shot stick settings', async () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({
      selectedProfile: { id: 'shot-profile', name: 'Stretch Big', cameraView: '2K', meterReleaseType: '', usesShotMeter: false },
      supportsProfileControls: true,
      settings: { shootButton: 'x', pluginAssistance: { enabled: false }, trainingCapture: {} },
    });
    renderMeter(<Workspace mode="live" state={state} status={{ ...state.status, session: { running: false }, output: { armed: false } }} command={command} />);
    go('Shot Stick');
    const section = within(screen.getByRole('heading', { name: 'Shot stick settings' }).closest('section')!);
    fireEvent.click(section.getByRole('checkbox', { name: /Visibility for Shots/ }));
    fireEvent.click(section.getByRole('button', { name: 'Save shot stick settings' }));
    await waitFor(() => expect(command).toHaveBeenCalledWith('profileSave', expect.objectContaining({
      profile: expect.objectContaining({ id: 'shot-profile', usesShotMeter: true }),
      controls: expect.objectContaining({
        configuration: expect.objectContaining({ enabled: true }),
      }),
    })));
  });

  it('lists all missing requirements in a warning notice when Auto-assistance cannot start', () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({
      selectedProfile: { id: 'shot-profile', name: 'Small Forward', cameraView: '2K', meterReleaseType: '', usesShotMeter: false },
      status: {
        session: { running: false },
        controllerConnection: { connected: false, inputConnected: true },
        output: { armed: false },
        selectedSourceId: 'source-1',
      },
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Shot Stick');
    expect(screen.getByText(/Auto-assistance cannot start yet — missing:/)).toBeTruthy();
    expect(screen.getByText(/Turn on "Visibility for Shots \(shot meter on\)"/)).toBeTruthy();
    expect(screen.getByText(/Connect controller output below/)).toBeTruthy();
  });

  it('allows starting Auto-assistance without a Shot Timing Visual Cue when Visibility for Shots is on', () => {
    const command = vi.fn().mockResolvedValue(null);
    const state = fixture({
      selectedProfile: { id: 'shot-profile', name: 'Small Forward', cameraView: '2K', meterReleaseType: '', usesShotMeter: true },
      status: {
        session: { running: true, modelReady: true, canArm: true, sourceStale: false },
        controllerConnection: { connected: true, inputConnected: true },
        output: { armed: false },
        selectedSourceId: 'source-1',
      },
    });
    renderMeter(<Workspace mode="live" state={state} status={state.status} command={command} />);
    go('Shot Stick');
    expect(assistanceToggle().disabled).toBe(false);
    expect(screen.queryByText(/Auto-assistance cannot start yet/)).toBeNull();
  });
});
