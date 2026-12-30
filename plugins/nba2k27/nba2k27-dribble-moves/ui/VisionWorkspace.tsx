import { React, useState, Tabs, type VisionWorkspaceProps } from './host.js';
import { DribbleMoves } from './DribbleMoves.js';
import { QuickStop } from './QuickStop.js';
import { dribbleStyles, quickStopStyles } from './pluginStyles.js';

const sections = [{ id: 'moves', label: 'Dribble Moves' }, { id: 'stops', label: 'Quick Stops' }];

export function VisionWorkspace({ controller, status, state }: VisionWorkspaceProps) {
  const [section, setSection] = useState('moves');
  const live = status ?? state?.status;
  // Both sections stay mounted, so an unsaved change survives a look at the other one.
  return <div className="page-stack">
    <style>{dribbleStyles + quickStopStyles}</style>
    <Tabs ariaLabel="Dribble Moves sections" value={section} onChange={setSection} items={sections} />
    <div role="tabpanel" aria-label="Dribble Moves" hidden={section !== 'moves'}>
      <DribbleMoves controller={controller} status={live} settings={state?.settings} />
    </div>
    <div role="tabpanel" aria-label="Quick Stops" hidden={section !== 'stops'}>
      <QuickStop controller={controller} status={live} />
    </div>
  </div>;
}
