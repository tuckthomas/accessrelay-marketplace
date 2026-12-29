import type { GameUiHost, GameUiModule } from '@accessrelay/plugin-ui';
import { bindHost } from './host.js';
import { DevelopmentWorkspace } from './DevelopmentWorkspace.js';

export function createPlugin(host: GameUiHost): GameUiModule {
  bindHost(host);
  return {
    SidebarPage: DevelopmentWorkspace,
  };
}
