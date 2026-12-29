import type { GameUiHost, GameUiModule } from '@accessrelay/plugin-ui';
import { bindHost } from './host.js';
import { ColabWorkspace } from './ColabWorkspace.js';

export function createPlugin(host: GameUiHost): GameUiModule {
  bindHost(host);
  return {
    SidebarPage: ColabWorkspace,
  };
}
