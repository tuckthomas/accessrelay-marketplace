import { bindHost } from './host.js';
import { VisionWorkspace } from './VisionWorkspace.js';
export function createPlugin(host) {
    bindHost(host);
    return { VisionWorkspace };
}
