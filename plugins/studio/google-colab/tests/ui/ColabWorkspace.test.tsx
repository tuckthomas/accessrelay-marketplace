import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createTestHost } from './TestHost';

afterEach(cleanup);

function makeState(overrides: Partial<any> = {}) {
  return {
    nativeWindows: true,
    requiresWsl: false,
    cliPin: '0.8.1',
    cli: null,
    signIn: {
      signedIn: Boolean(overrides.settings?.subscriberEmailLabel),
      pending: false,
      message: null,
      ...(overrides.signIn ?? {}),
    },
    settings: {
      localOnly: true,
      subscriberEmailLabel: '',
      venvDirectory: 'C:\\data\\venv',
      marketplaceRoot: 'C:\\Marketplace',
      pythonExecutable: '',
      includedAllowanceConfirmed: false,
      includedUnitsAllowance: 0,
      sessionUnitCeiling: 5,
      reserveUnits: 10,
      maxDurationMinutes: 30,
      reuseIdleMinutes: 0,
      accelerator: 'T4',
      enabledWorkloads: [],
      ...(overrides.settings ?? {}),
    },
    status: {
      state: 'Disconnected',
      sessionId: null,
      activeJobId: null,
      cleanup: 'None',
      failure: 'NotEnabled',
      accountUsage: null,
      estimatedAccountHours: null,
      cleanupInstructions: null,
      lastRefreshedAt: null,
      phase: 'Idle',
      phaseMessage: '',
      lastError: null,
      ...(overrides.status ?? {}),
    },
    recipes: overrides.recipes ?? [
      {
        recipeId: 'policy-imitation-v1',
        pluginId: 'nba2k27-autopilot',
        title: 'Autopilot ML imitation policy training',
        workload: 'PolicyTraining',
        description: 'Behavioral cloning recipe.',
        maxEpochs: 200,
        minimumFreeMiB: 2048,
        available: true,
      },
    ],
    candidateDirectory: 'C:\\data\\candidates',
  };
}

it('loads saved state without starting a GPU and displays native Windows cost boundaries', async () => {
  const host = createTestHost();
  const { createPlugin } = await import('../../dist/ui/index.js');
  const mod = createPlugin(host);
  const command = vi.fn(async () => makeState());
  const Page = mod.SidebarPage!;
  render(
    <Page
      pluginId="google-colab"
      packageId="google-colab"
      name="Google Colab ML Training"
      version="1.0.0"
      command={command}
      subscribe={() => () => {}}
      llmCommand={vi.fn(async () => ({}))}
      modelCommand={vi.fn(async () => ({}))}
      openMarketplaceCategory={vi.fn()}
      openSettings={vi.fn()}
    />
  );

  await screen.findByRole('heading', { name: 'Google Colab ML Training' });
  expect(command).toHaveBeenCalledTimes(1);
  expect(command).toHaveBeenCalledWith('getState', undefined);
  expect(command).not.toHaveBeenCalledWith('start', expect.anything());
  expect(screen.getByText(/Uses existing Colab units only/i)).toBeTruthy();
  expect(screen.getByText(/No automatic purchases/i)).toBeTruthy();
  expect(screen.getByText(/No WSL or Linux required/i)).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Sign in with Google' })).toBeTruthy();
  expect(screen.queryByText(/PowerShell/i)).toBeNull();
  expect(document.body.textContent).not.toMatch(/ya29\.|AIza|sk-|Bearer\s|refresh_token|access_token|billing|upgrade/i);
});

it('handles one-button Sign in with Google, code submission, and Sign out without PowerShell', async () => {
  const host = createTestHost();
  const { createPlugin } = await import('../../dist/ui/index.js');
  const mod = createPlugin(host);
  const command = vi.fn(async (action: string) => {
    if (action === 'beginSignIn') {
      return makeState({ signIn: { signedIn: false, pending: true, message: 'Browser opened for Google sign-in.' } });
    }
    if (action === 'completeSignIn') {
      return makeState({
        signIn: { signedIn: true, pending: false, message: null },
        settings: { localOnly: false, subscriberEmailLabel: 'me@example.invalid', includedAllowanceConfirmed: false },
      });
    }
    if (action === 'signOut') {
      return makeState({ signIn: { signedIn: false, pending: false, message: null } });
    }
    return makeState();
  });

  const Page = mod.SidebarPage!;
  render(
    <Page
      pluginId="google-colab"
      packageId="google-colab"
      name="Google Colab ML Training"
      version="1.0.0"
      command={command}
      subscribe={() => () => {}}
      llmCommand={vi.fn(async () => ({}))}
      modelCommand={vi.fn(async () => ({}))}
      openMarketplaceCategory={vi.fn()}
      openSettings={vi.fn()}
    />
  );

  fireEvent.click(await screen.findByRole('button', { name: 'Sign in with Google' }));
  const codeInput = await screen.findByPlaceholderText('Paste Google authorization code') as HTMLInputElement;
  fireEvent.change(codeInput, { target: { value: '4/0A-TEST-CODE' } });
  fireEvent.click(screen.getByRole('button', { name: 'Complete sign-in' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('completeSignIn', { code: '4/0A-TEST-CODE' }));
  expect(codeInput.value).toBe('');

  fireEvent.click(await screen.findByRole('button', { name: 'Sign out' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('signOut', undefined));
});

it('shows cleanup reconciliation and handles upload preview consent and cancellation', async () => {
  const host = createTestHost();
  const { createPlugin } = await import('../../dist/ui/index.js');
  const mod = createPlugin(host);
  const command = vi.fn(async (action: string) => {
    if (action === 'previewUpload') {
      return {
        recipeId: 'policy-imitation-v1',
        workload: 'PolicyTraining',
        auditPassed: true,
        auditSummary: 'Policy dataset passed local audit.',
        fileCount: 3,
        totalBytes: 2048,
        categories: ['Reviewed script', 'Dataset metadata/table'],
        destinationAccount: 'user@example.invalid',
        manifestSha256: 'a'.repeat(64),
        epochs: 2,
        maxDurationMinutes: 10,
        maxComputeUnits: 1.5,
        note: 'Candidates never activate automatically.',
      };
    }
    if (action === 'submitJob') {
      return { sessionId: '00000000-0000-4000-8000-000000000010', jobId: '00000000-0000-4000-8000-000000000099', state: 'Running', percent: 5 };
    }
    if (action === 'cancelJob') return { state: 'Cancelled' };
    return makeState({
      settings: { localOnly: false, subscriberEmailLabel: 'user@example.invalid', includedAllowanceConfirmed: true },
      status: {
        state: 'Running',
        cleanup: 'Pending',
        failure: 'None',
        accountUsage: { balance: 20, unitsPerHour: 2, activeAssignments: 1, observedAt: '2026-12-28T12:00:00Z' },
        estimatedAccountHours: 10,
      },
    });
  });

  const Page = mod.SidebarPage!;
  render(
    <Page
      pluginId="google-colab"
      packageId="google-colab"
      name="Google Colab ML Training"
      version="1.0.0"
      command={command}
      subscribe={() => () => {}}
      llmCommand={vi.fn(async () => ({}))}
      modelCommand={vi.fn(async () => ({}))}
      openMarketplaceCategory={vi.fn()}
      openSettings={vi.fn()}
    />
  );

  expect(await screen.findByText('10.0 hr (estimate)')).toBeTruthy();
  fireEvent.change(screen.getByPlaceholderText('plugins/nba2k27-autopilot/...'), {
    target: { value: 'plugins/nba2k27-autopilot/sample/dataset-manifest.json' },
  });
  fireEvent.click(screen.getByRole('button', { name: 'Audit and preview upload' }));
  await screen.findByRole('heading', { name: 'Upload preview' });

  const submitBtn = screen.getByRole('button', { name: 'Submit Colab training job' }) as HTMLButtonElement;
  expect(submitBtn.disabled).toBe(true);
  fireEvent.click(screen.getByRole('checkbox', { name: /I approve uploading only this audited dataset/i }));
  expect(submitBtn.disabled).toBe(false);
  fireEvent.click(submitBtn);

  await screen.findByRole('button', { name: 'Cancel job' });
  fireEvent.click(screen.getByRole('button', { name: 'Cancel job' }));
  await waitFor(() => expect(command).toHaveBeenCalledWith('cancelJob', {
    sessionId: '00000000-0000-4000-8000-000000000010',
    jobId: '00000000-0000-4000-8000-000000000099',
  }));
});

it('polls observeJob to completion and evaluates the isolated candidate locally without auto-promotion', async () => {
  const host = createTestHost();
  const { createPlugin } = await import('../../dist/ui/index.js');
  const mod = createPlugin(host);
  let phaseListener: ((evt: { type: string; payload: any }) => void) | null = null;
  const candidateDir = 'C:\\data\\candidates\\candidate-00000000000040008000000000000099';
  const command = vi.fn(async (action: string) => {
    if (action === 'previewUpload') {
      return {
        recipeId: 'policy-imitation-v1',
        workload: 'PolicyTraining',
        auditPassed: true,
        auditSummary: 'Policy dataset passed local audit.',
        fileCount: 4,
        totalBytes: 4096,
        categories: ['Reviewed script', 'Dataset metadata/table'],
        destinationAccount: 'user@example.invalid',
        manifestSha256: 'b'.repeat(64),
        epochs: 2,
        maxDurationMinutes: 10,
        maxComputeUnits: 1.5,
        note: 'Candidates never activate automatically.',
      };
    }
    if (action === 'submitJob') {
      return {
        sessionId: '00000000-0000-4000-8000-000000000010',
        jobId: '00000000-0000-4000-8000-000000000099',
        state: 'Running',
        percent: 10,
      };
    }
    if (action === 'observeJob') {
      return {
        sessionId: '00000000-0000-4000-8000-000000000010',
        jobId: '00000000-0000-4000-8000-000000000099',
        state: 'Completed',
        percent: 100,
        failure: 'None',
        publishedDirectory: candidateDir,
      };
    }
    if (action === 'evaluateCandidate') {
      return {
        passed: true,
        backend: 'onnxruntime',
        split: 'test',
        top1Accuracy: 0.85,
        baselineTop1Accuracy: 0.5,
        top1AccuracyDelta: 0.35,
        outOfZoneRequests: 0,
        illegalMaskedRequests: 0,
        promotionApproved: false,
        reportPath: `${candidateDir}\\eval-test\\evaluation-report.json`,
      };
    }
    return makeState({
      settings: { localOnly: false, subscriberEmailLabel: 'user@example.invalid', includedAllowanceConfirmed: true },
      status: {
        state: 'Running',
        cleanup: 'Pending',
        failure: 'None',
        accountUsage: { balance: 20, unitsPerHour: 2, activeAssignments: 1, observedAt: '2026-12-28T12:00:00Z' },
        estimatedAccountHours: 10,
      },
    });
  });

  const Page = mod.SidebarPage!;
  render(
    <Page
      pluginId="google-colab"
      packageId="google-colab"
      name="Google Colab ML Training"
      version="1.0.2"
      command={command}
      subscribe={cb => {
        phaseListener = cb;
        return () => { phaseListener = null; };
      }}
      llmCommand={vi.fn(async () => ({}))}
      modelCommand={vi.fn(async () => ({}))}
      openMarketplaceCategory={vi.fn()}
      openSettings={vi.fn()}
    />
  );

  fireEvent.change(await screen.findByPlaceholderText('plugins/nba2k27-autopilot/...'), {
    target: { value: 'plugins/nba2k27-autopilot/sample/dataset-manifest.json' },
  });
  fireEvent.click(screen.getByRole('button', { name: 'Audit and preview upload' }));
  await screen.findByRole('heading', { name: 'Upload preview' });
  fireEvent.click(screen.getByRole('checkbox', { name: /I approve uploading only this audited dataset/i }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit Colab training job' }));

  await screen.findByRole('button', { name: 'Cancel job' });
  phaseListener?.({ type: 'colab.phase', payload: { phase: 'Completed', percent: 100, message: 'Done.' } });

  const evalBtn = await screen.findByRole('button', { name: 'Evaluate candidate locally' });
  expect(command).toHaveBeenCalledWith('observeJob', {
    sessionId: '00000000-0000-4000-8000-000000000010',
    jobId: '00000000-0000-4000-8000-000000000099',
  });
  expect(screen.getByText(candidateDir)).toBeTruthy();

  fireEvent.click(evalBtn);
  await waitFor(() => expect(command).toHaveBeenCalledWith('evaluateCandidate', {
    candidateDirectory: candidateDir,
    datasetPath: 'plugins/nba2k27-autopilot/sample/dataset-manifest.json',
    split: 'test',
  }));
  expect(await screen.findByText('No — explicit promotion required')).toBeTruthy();
  expect(screen.getByText('85.0%')).toBeTruthy();
  expect(screen.getByText('50.0%')).toBeTruthy();
});
