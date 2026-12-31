import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createTestHost } from './TestHost';

afterEach(cleanup);

async function setup(running: boolean) {
  const { createPlugin } = await import('../../dist/ui/index.js');
  createPlugin(createTestHost());
  const { VisionTrainingPanel } = await import('../../dist/ui/VisionTrainingPanel.js');
  const status: Record<string, unknown> = { state: 'Running', sessionId: 'session-1' };
  if (running) Object.assign(status, {
    jobState: 'Running', activeJobId: 'job-1', jobSessionId: 'session-1', jobRecipeId: 'detector',
    checkpointEpoch: 5, percent: 33, phaseMessage: 'Validating pictures',
  });
  const llmCommand = vi.fn(async (_: string, args: any) => {
    if (args.action === 'getState') return { status: { ...status }, recipes: [
      { recipeId: 'other', title: 'Other', available: true },
      { recipeId: 'detector', title: 'Detector', available: true },
    ] };
    if (args.action === 'previewUpload') return {
      ...args.payload, auditPassed: true, categories: ['Reviewed dataset'], manifestSha256: 'a'.repeat(64),
      resumeEpoch: 5, checkpointBytes: 2048, fileCount: 10, totalBytes: 3000,
    };
    if (args.action === 'cancelJob') {
      Object.assign(status, { jobState: 'Cancelled', state: 'Stopped', sessionId: null, activeJobId: null, jobId: 'job-1' });
      return { state: 'Cancelled' };
    }
    return { state: 'Running', jobId: 'new', sessionId: 'session-1' };
  });
  render(<VisionTrainingPanel command={async () => ({ workflows: [] })} subscribe={() => () => {}}
    colabInstalled llmCommand={llmCommand} />);
  return { status, llmCommand };
}

it('reattaches on mount, displays the saved epoch and cancels only the attached job', async () => {
  const { llmCommand } = await setup(true);
  expect(await screen.findByText('Running (33%)')).toBeTruthy();
  expect(screen.getByText('Epoch 5')).toBeTruthy();
  expect(screen.getByText('Validating pictures')).toBeTruthy();
  expect((screen.getByRole('combobox', { name: 'Typed ML recipe' }) as HTMLSelectElement).value).toBe('detector');
  fireEvent.click(screen.getByRole('button', { name: 'Cancel job' }));
  await screen.findByText('Cancelled (33%)');
  expect(llmCommand).toHaveBeenCalledWith('providerAction', {
    id: 'google-colab', action: 'cancelJob', payload: { sessionId: 'session-1', jobId: 'job-1' },
  });
  expect(screen.queryByText('Validating pictures')).toBeNull();
  expect(llmCommand.mock.calls.every(([, a]) => ['cancelJob', 'getState'].includes(a.action))).toBe(true);
});

it('keeps the completed detector folder visible after the GPU session disappears', async () => {
  const { status } = await setup(true);
  await screen.findByText('Running (33%)');
  Object.assign(status, { state: 'Stopped', sessionId: null, activeJobId: null,
    jobId: 'job-1', jobState: 'Completed', percent: 100, publishedDirectory: 'C:/candidates/job-1' });
  fireEvent.click(screen.getByRole('button', { name: 'Refresh Colab recipes' }));
  await screen.findByText('Completed (100%)');
  expect(screen.getByText('C:/candidates/job-1')).toBeTruthy();
  expect(screen.queryByText('Running (33%)')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Cancel job' })).toBeNull();
});

it('invalidates consent on edits and binds submission to the checkpoint preview with Drive off by default', async () => {
  const { llmCommand } = await setup(false);
  fireEvent.change(screen.getByRole('combobox', { name: 'Execution target' }), { target: { value: 'colab' } });
  fireEvent.change(await screen.findByRole('combobox', { name: 'Typed ML recipe' }), { target: { value: 'detector' } });
  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'C:/reviewed' } });
  const preview = screen.getByRole('button', { name: 'Audit and preview upload' });
  fireEvent.click(preview);
  await screen.findByText('Epoch 5 of 10');
  const consent = () => screen.getByRole('checkbox', { name: /matching checkpoint/ });
  fireEvent.click(consent());
  fireEvent.change(screen.getByRole('spinbutton', { name: 'Epochs' }), { target: { value: '60' } });
  expect(screen.queryByText('Epoch 5 of 10')).toBeNull();
  fireEvent.click(preview);
  await screen.findByText('Epoch 5 of 60');
  expect((consent() as HTMLInputElement).checked).toBe(false);
  fireEvent.click(consent());
  fireEvent.click(screen.getByRole('button', { name: 'Resume Colab training' }));
  await waitFor(() => expect(llmCommand).toHaveBeenCalledWith('providerAction', expect.objectContaining({
    action: 'submitJob', payload: expect.objectContaining({
      uploadConsent: true, manifestSha256: 'a'.repeat(64), epochs: 60, cacheInDrive: false,
    }),
  })));
});
