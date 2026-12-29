import { React, type VisionWorkspaceProps } from './host.js';
import { QuickStop } from './QuickStop.js';
import { quickStopStyles } from './pluginStyles.js';

export function VisionWorkspace({ controller, status, state }: VisionWorkspaceProps) {
  return <div className="page-stack">
    <style>{quickStopStyles}</style>
    <QuickStop controller={controller} status={status ?? state?.status} settings={state?.settings} />
  </div>;
}
