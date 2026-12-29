import { React, type VisionWorkspaceProps } from './host.js';
import { DribbleMoves } from './DribbleMoves.js';
import { dribbleStyles } from './pluginStyles.js';

export function VisionWorkspace({ controller, status, state }: VisionWorkspaceProps) {
  return <div className="page-stack">
    <style>{dribbleStyles}</style>
    <DribbleMoves controller={controller} status={status ?? state?.status} settings={state?.settings} />
  </div>;
}
