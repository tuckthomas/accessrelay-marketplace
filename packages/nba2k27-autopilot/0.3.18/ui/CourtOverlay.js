import { React, Card, Toggle } from './host.js';
function Diagram({ value }) {
    // Geometry preview in feet. The baseline is 5.25 ft behind the rim.
    const join = 5.25 + Math.sqrt(23.75 ** 2 - 22 ** 2);
    const arc = `M-22 0 V${join} A23.75 23.75 0 0 0 22 ${join} V0`;
    return React.createElement("svg", { role: "img", "aria-label": "Court diagram", viewBox: "-27 -2 54 34" },
        React.createElement("g", { fill: "none", stroke: "currentColor", opacity: ".4", strokeWidth: ".2" },
            React.createElement("path", { d: "M-25 31 V0 H25 V31 M-3 4 H3 M0 4 V4.5" }),
            React.createElement("circle", { cx: "0", cy: "5.25", r: ".75" })),
        value.showMidRange && React.createElement("path", { d: arc + ' H8 V19 H-8 V0 Z', className: "accent court-area" }),
        value.showPaint && React.createElement("rect", { x: "-8", y: "0", width: "16", height: "19", className: "secondary court-line" }),
        value.showThreePoint && React.createElement("path", { d: arc, className: "primary court-line" }));
}
function LiveGuides({ guides, preview, value }) {
    const { width, height, paths } = guides;
    const visible = { primary: value.showThreePoint, secondary: value.showPaint, accent: value.showMidRange };
    return React.createElement("svg", { role: "img", "aria-label": "Live court overlay", viewBox: `0 0 ${width} ${height}` },
        preview && React.createElement("image", { href: preview, width: width, height: height, opacity: ".65" }),
        paths.map(({ ink, points, fill, estimated }, i) => {
            if (!visible[ink])
                return null;
            const coordinates = points.map(p => `${p.x * width},${p.y * height}`).join(' ');
            return fill ? React.createElement("polygon", { key: i, className: ink + ' court-area', points: coordinates }) :
                React.createElement("polyline", { key: i, className: ink + ' court-line' + (estimated ? ' estimated' : ''), points: coordinates });
        }));
}
export function CourtOverlay({ value, disabled, save, running, guides, preview }) {
    const enabled = value.showPaint || value.showThreePoint || value.showMidRange;
    const live = enabled && running && guides?.paths?.length;
    return React.createElement(Card, { title: "Court overlay", description: "Show guides in the player during capture. Change them here or in the player\u2019s Autopilot menu." },
        React.createElement("div", { className: "autopilot-court" },
            React.createElement("div", { className: "stack" },
                React.createElement(Toggle, { label: "Paint boundary", checked: value.showPaint, disabled: disabled, info: "Outline the lane up to the free-throw line.", onChange: showPaint => save({ showPaint }) }),
                React.createElement(Toggle, { label: "Three-point line", checked: value.showThreePoint, disabled: disabled, info: "Trace the arc and both straight corner lines.", onChange: showThreePoint => save({ showThreePoint }) }),
                React.createElement(Toggle, { label: "Mid-range area", checked: value.showMidRange, disabled: disabled, info: "Highlight the space between the lane and the three-point line.", onChange: showMidRange => save({ showMidRange }) }),
                React.createElement("p", null, "Solid lines show detected markings. Dashed lines show estimates.")),
            React.createElement("figure", null,
                live && guides ? React.createElement(LiveGuides, { guides: guides, preview: preview, value: value }) : React.createElement(Diagram, { value: value }),
                React.createElement("figcaption", null, live ? 'Live court overlay' : enabled && running ? 'Court diagram · Waiting for a clear view of the basket' :
                    enabled ? 'Court diagram · Start capture for live guides' : 'Court diagram · Guides off'))));
}
