import { React, Button } from './host.js';
// Ids and icons match the game modes in Auto-Green.
export const gameModes = [
    { id: 'street-kings', label: 'Street Kings',
        icon: 'M6,8.5 L7.5,3.5 L12,6.5 L16.5,3.5 L18,8.5 Z M12,9 A6.5,6.5 0 1 1 11.99,9 Z M6,15.5 H18 M12,9 V22' },
    { id: 'open-court-athletics', label: 'Open Court Athletics',
        icon: 'M3,20 L12,4 L21,20 Z M8,14 H16' },
];
export const modePanelId = 'autopilot-mode-panel';
export const modeTabId = (id) => 'autopilot-mode-' + id;
// Studio's shared Tabs has no custom icons or locked state, so this uses its
// tab styles, roles and keys with the shared Button.
export function GameModeTabs({ value, locked, onChange }) {
    return React.createElement("div", { className: "tabs autopilot-modes", role: "tablist", "aria-label": "Game mode" }, gameModes.map(({ id, label, icon }, index) => React.createElement(Button, { key: id, id: modeTabId(id), role: "tab", "aria-selected": value === id, "aria-controls": modePanelId, tabIndex: value === id ? 0 : -1, className: value === id ? 'active' : '', disabled: locked, onClick: () => { if (value !== id)
            onChange(id); }, onKeyDown: event => {
            const last = gameModes.length - 1;
            const next = event.key === 'Home' ? 0 : event.key === 'End' ? last :
                event.key === 'ArrowRight' ? (index === last ? 0 : index + 1) :
                    event.key === 'ArrowLeft' ? (index === 0 ? last : index - 1) : -1;
            if (next < 0)
                return;
            event.preventDefault();
            event.currentTarget.parentElement?.children[next]?.focus();
            if (gameModes[next].id !== value)
                onChange(gameModes[next].id);
        } },
        React.createElement("svg", { viewBox: "0 0 24 24", "aria-hidden": "true" },
            React.createElement("path", { d: icon })),
        React.createElement("span", { "data-tab-label": label }, label))));
}
