// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { VisionPage } from './TestHost';
afterEach(cleanup);

it('keeps Capture independent of the selected training plugin', () => {
  const command = vi.fn();
  for (const plugins of [[], [{ id: 'nba2k27-auto-green', name: 'NBA 2K27' }]]) {
    const view = render(<VisionPage state={{ plugins, selectedPluginId: plugins[0]?.id }} status={{}} command={command} />);
    expect(screen.getByRole('heading', { name: 'Xbox stream statistics' })).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: 'Shot profile' })).toBeNull();
    view.unmount();
  }
  expect(command).not.toHaveBeenCalled();
});
