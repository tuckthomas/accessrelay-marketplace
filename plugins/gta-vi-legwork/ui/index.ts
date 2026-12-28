import type { GameUiHost, GameUiModule } from '@accessrelay/plugin-ui';
import { bindHost } from './host.js';
import { GtaViLegworkWorkspace } from './VisionWorkspace.js';

export function createPlugin(host: GameUiHost): GameUiModule {
  bindHost(host);
  return { VisionWorkspace: GtaViLegworkWorkspace };
}
