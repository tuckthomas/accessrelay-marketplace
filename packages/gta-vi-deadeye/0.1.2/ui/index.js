import { bindHost } from './host.js';
import { GtaViDeadeyeWorkspace } from './VisionWorkspace.js';
export function createPlugin(host) {
    bindHost(host);
    return { VisionWorkspace: GtaViDeadeyeWorkspace };
}
