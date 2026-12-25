import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createTestHost } from './TestHost';

afterEach(cleanup);

it('renders the compiled Development Workshop SidebarPage and switches tabs', async () => {
  const host = createTestHost();
  const { createPlugin } = await import('../../dist/ui/index.js');
  const mod = createPlugin(host);
  expect(typeof mod.SidebarPage).toBe('function');

  const command = vi.fn(async (action: string) => {
    if (action === 'getState') {
      return {
        settings: { studioRoot: 'C:\\Studio', marketplaceRoot: 'C:\\Marketplace', pythonExecutable: '', approvalMode: 'review' },
        paths: {
          studioValid: true, marketplaceValid: true, studioRoot: 'C:\\Studio', marketplaceRoot: 'C:\\Marketplace',
          pythonExecutable: 'python', skillLoaded: true, studioAgentsLoaded: true, marketplaceAgentsLoaded: true,
        },
        llm: {
          activeProviderId: 'local-gguf',
          providers: [{ id: 'local-gguf', name: 'Local GGUF', kind: 'localGguf', model: '', localModelId: '', contextLength: 8192, isActive: true, available: true, statusMessage: 'Ready' }],
          localModels: [],
          vramWarning: 'This model needs about 6 GB of VRAM, but only 4 GB is currently free.',
        },
        transcript: [],
        pendingApproval: null,
        plugins: [{ id: 'development-workshop', name: 'Development Workshop', kind: 'plugin', hasUi: true }],
      };
    }
    if (action === 'visionDiscover') return { workflows: [] };
    return {};
  });

  const openMarketplaceCategory = vi.fn();
  const openSettings = vi.fn();
  const Page = mod.SidebarPage!;
  render(
    <Page
      pluginId="development-workshop"
      packageId="development-workshop"
      name="Development Workshop"
      version="1.0.0"
      command={command}
      subscribe={() => () => {}}
      llmCommand={vi.fn(async () => ({}))}
      modelCommand={vi.fn(async () => ({}))}
      openMarketplaceCategory={openMarketplaceCategory}
      openSettings={openSettings}
    />
  );

  await screen.findByRole('heading', { name: 'Development Workshop' });
  await screen.findByText('Studio repo ready');
  expect(screen.getByText('This model needs about 6 GB of VRAM, but only 4 GB is currently free.')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Language models' }));
  expect(openMarketplaceCategory).toHaveBeenCalledWith('llm-models');
  fireEvent.click(screen.getByRole('button', { name: 'Provider settings' }));
  expect(openSettings).toHaveBeenCalledWith('ai');
  fireEvent.click(screen.getByRole('tab', { name: 'Plugin builder' }));
  await waitFor(() => expect(screen.getByRole('heading', { name: 'Scaffold new vision plugin' })).toBeTruthy());
  fireEvent.click(screen.getByRole('tab', { name: 'Setup' }));
  await waitFor(() => expect(screen.getByText('create-vision-plugin SKILL.md')).toBeTruthy());
});
