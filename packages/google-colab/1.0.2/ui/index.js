import { bindHost } from './host.js';
import { ColabWorkspace } from './ColabWorkspace.js';
export function createPlugin(host) {
    bindHost(host);
    return {
        SidebarPage: ColabWorkspace,
    };
}
