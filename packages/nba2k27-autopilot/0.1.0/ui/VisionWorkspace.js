import { React, Badge, Card, Checkbox, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, useState, } from './host.js';
import { pluginStyles } from './pluginStyles.js';
export function Nba2k27AutopilotWorkspace(_props) {
    const [midRangeTarget, setMidRangeTarget] = useState(600);
    const [threePointTarget, setThreePointTarget] = useState(600);
    const [defenseMode, setDefenseMode] = useState('sagZone');
    const [autoRematch, setAutoRematch] = useState(true);
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, pluginStyles),
        React.createElement(Card, { title: "Autopilot shooting goals", description: "Offline Street Kings planner for sequential shooting goals. Uses no jersey colors and no defensive matchup arrow." },
            React.createElement("div", { className: "stack" },
                React.createElement(Notice, { tone: "info" }, "Offline planner and goal engine are ready. Hands-free live controller output waits for the Studio autopilot host contract and kill-switch."),
                React.createElement(MetricGrid, { columns: 2 },
                    React.createElement(MetricTile, { label: "Goal 1 \u00B7 Mid-Range", value: 0, unit: '/ ' + midRangeTarget, detail: "Safe band: 12\u201320 ft" },
                        React.createElement(Meter, { value: 0, max: Math.max(1, midRangeTarget), label: "Mid-range progress" })),
                    React.createElement(MetricTile, { label: "Goal 2 \u00B7 3-Point", value: 0, unit: '/ ' + threePointTarget, detail: "Safe band: 24.5\u201327.5 ft" },
                        React.createElement(Meter, { value: 0, max: Math.max(1, threePointTarget), label: "Three-point progress" }))),
                React.createElement(Field, { label: "Mid-range target makes" },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, value: midRangeTarget, onChange: event => setMidRangeTarget(Math.max(1, Number(event.target.value) || 600)) })),
                React.createElement(Field, { label: "Three-point target makes" },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, value: threePointTarget, onChange: event => setThreePointTarget(Math.max(1, Number(event.target.value) || 600)) })),
                React.createElement(Field, { label: "Street Kings defense strategy", hint: "Both options avoid jersey color detection and the defensive matchup arrow." },
                    React.createElement(Select, { value: defenseMode, onValueChange: setDefenseMode },
                        React.createElement(SelectOption, { value: "sagZone" }, "Sag / paint zone (fastest possessions)"),
                        React.createElement(SelectOption, { value: "ballHandler" }, "Shade opponent ball-handler"))),
                React.createElement("label", { className: "check-row" },
                    React.createElement(Checkbox, { checked: autoRematch, onChange: event => setAutoRematch(event.target.checked) }),
                    "Advance post-game rematch prompts automatically"),
                React.createElement(StatusText, null, "Required add-ons installed automatically via Marketplace prerequisites:"),
                React.createElement("div", { className: "autopilot-prerequisites" },
                    React.createElement(Badge, { tone: "neutral" }, "Auto-Green"),
                    React.createElement(Badge, { tone: "neutral" }, "Lockdown Defender"),
                    React.createElement(Badge, { tone: "neutral" }, "Quick Stop")))));
}
