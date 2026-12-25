import type { ComponentProps } from 'react';
import { GameAddonPage as HostGameAddonPage } from '@studio/pages/GameAddonPage';
import { VisionPage as HostVisionPage } from '@studio/pages/VisionPage';
import { GamePluginProvider, loadGameUiHost } from '@studio/game-plugins/registry';
// Test the exact built UI module that Studio loads, against real shared host controls.
import { createPlugin } from '../../dist/ui/index.js';

const initial = { 'nba2k27-lockdown-defender': createPlugin(await loadGameUiHost()) };

export function GameAddonPage(props: ComponentProps<typeof HostGameAddonPage>) {
  return <GamePluginProvider initial={initial}><HostGameAddonPage {...props} /></GamePluginProvider>;
}

export function VisionPage(props: ComponentProps<typeof HostVisionPage>) {
  return <GamePluginProvider initial={initial}><HostVisionPage {...props} /></GamePluginProvider>;
}
