import { bindHost } from './host.js';
import { DevelopmentWorkspace } from './DevelopmentWorkspace.js';
export function createPlugin(host) {
    bindHost(host);
    return {
        SidebarPage: DevelopmentWorkspace,
    };
}
