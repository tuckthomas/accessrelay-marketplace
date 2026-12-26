import { bindHost } from './host.js';
import { Nba2k27AutopilotWorkspace } from './VisionWorkspace.js';
export function createPlugin(host) {
    bindHost(host);
    return { VisionWorkspace: Nba2k27AutopilotWorkspace };
}
