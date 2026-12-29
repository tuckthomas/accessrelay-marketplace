import type { GameUiHost, GameUiModule } from '@accessrelay/plugin-ui';
import { bindHost } from './host.js';
import { Nba2K27VisionWorkspace } from './VisionWorkspace.js';

export function createPlugin(host: GameUiHost): GameUiModule {
  bindHost(host);
  return { VisionWorkspace: Nba2K27VisionWorkspace };
}
