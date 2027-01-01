import { bindHost } from './host.js';
import { GtaViLegworkWorkspace } from './VisionWorkspace.js';
export function createPlugin(host) {
    bindHost(host);
    return { VisionWorkspace: GtaViLegworkWorkspace };
}
