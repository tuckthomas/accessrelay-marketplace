import { React } from './host.js';
import { DribbleMoves } from './DribbleMoves.js';
import { dribbleStyles } from './pluginStyles.js';
export function VisionWorkspace({ controller, status, state }) {
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, dribbleStyles),
        React.createElement(DribbleMoves, { controller: controller, status: status ?? state?.status, settings: state?.settings }));
}
