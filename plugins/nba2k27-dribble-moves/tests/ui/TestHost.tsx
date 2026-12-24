import type { ComponentProps } from 'react';
import { GameAddonPage as HostGameAddonPage } from '@studio/pages/GameAddonPage';
import { GamePluginProvider, loadGameUiHost } from '@studio/game-plugins/registry';
// Test the same emitted module that is installed, with the real host shared controls.
import { createPlugin } from '../../dist/ui/index.js';
const initial = { 'nba2k27-dribble-moves': createPlugin(await loadGameUiHost()) };
export function GameAddonPage(props: ComponentProps<typeof HostGameAddonPage>) {
  return <GamePluginProvider initial={initial}><HostGameAddonPage {...props} /></GamePluginProvider>;
}
