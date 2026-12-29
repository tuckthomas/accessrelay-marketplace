import { React } from './host.js';
import { QuickStop } from './QuickStop.js';
import { quickStopStyles } from './pluginStyles.js';
export function VisionWorkspace({ controller, status, state }) {
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, quickStopStyles),
        React.createElement(QuickStop, { controller: controller, status: status ?? state?.status, settings: state?.settings }));
}
