import type { GameUiHost, GameUiModule } from '@accessrelay/plugin-ui';
import { bindHost } from './host.js';
import { Nba2k27LockdownDefenderWorkspace } from './VisionWorkspace.js';

export function createPlugin(host: GameUiHost): GameUiModule {
  bindHost(host);
  return { VisionWorkspace: Nba2k27LockdownDefenderWorkspace };
}
