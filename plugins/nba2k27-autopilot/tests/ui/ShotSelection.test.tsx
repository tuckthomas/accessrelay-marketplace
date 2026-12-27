// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import * as React from 'react';
import * as ui from '@studio/ui';
import { selectValue } from '@studio/select-test-helper';
import { createPlugin } from '../../dist/ui/index.js';

afterEach(cleanup);
const { VisionWorkspace } = createPlugin({ apiVersion: 1, React, ui });

it('preserves legacy goals, sends only the selected mode and locks it during play', async () => {
  let state = { midRangeDone: 42, threePointDone: 15 };
  const command = vi.fn(async (action, args) => {
    if (action === 'autopilotConfigure') state = { ...state, ...args.settings };
    return { state };
  });
  const id = 'nba2k27-autopilot';
  const page = render(<VisionWorkspace command={command} status={{}} />);
  const select = () => screen.getByRole('combobox', { name: /Shot selection/ }) as HTMLButtonElement;
  await waitFor(() => expect(select().textContent).toContain('Sequential goals'));
  for (const shotSelection of ['midRangeOnly', 'threePointOnly', 'sequential']) {
    selectValue(select(), shotSelection);
    await waitFor(() => expect(select().disabled).toBe(false));
    expect(command).toHaveBeenLastCalledWith('autopilotConfigure', { id, settings: { shotSelection } });
  }
  expect(state).toMatchObject({ midRangeDone: 42, threePointDone: 15 });
  page.rerender(<VisionWorkspace command={command} status={{ autopilot: { id, active: true } }} />);
  expect(select().disabled).toBe(true);
});
