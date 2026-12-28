import { bindHost } from './host.js';
import { Nba2k27LockdownDefenderWorkspace } from './VisionWorkspace.js';
export function createPlugin(host) {
    bindHost(host);
    return { VisionWorkspace: Nba2k27LockdownDefenderWorkspace };
}
