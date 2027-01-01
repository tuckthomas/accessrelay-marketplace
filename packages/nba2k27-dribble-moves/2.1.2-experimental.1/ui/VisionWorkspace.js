import { React, useState, Tabs } from './host.js';
import { DribbleMoves } from './DribbleMoves.js';
import { QuickStop } from './QuickStop.js';
import { dribbleStyles, quickStopStyles } from './pluginStyles.js';
const sections = [{ id: 'moves', label: 'Dribble Moves' }, { id: 'stops', label: 'Quick Stops' }];
export function VisionWorkspace({ controller, status, state }) {
    const [section, setSection] = useState('moves');
    const live = status ?? state?.status;
    // Both sections stay mounted, so an unsaved change survives a look at the other one.
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, dribbleStyles + quickStopStyles),
        React.createElement(Tabs, { ariaLabel: "Dribble Moves sections", value: section, onChange: setSection, items: sections }),
        React.createElement("div", { role: "tabpanel", "aria-label": "Dribble Moves", hidden: section !== 'moves' },
            React.createElement(DribbleMoves, { controller: controller, status: live, settings: state?.settings })),
        React.createElement("div", { role: "tabpanel", "aria-label": "Quick Stops", hidden: section !== 'stops' },
            React.createElement(QuickStop, { controller: controller, status: live })));
}
