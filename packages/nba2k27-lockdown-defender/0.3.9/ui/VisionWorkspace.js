import { LiveControls } from './LiveControls.js';
import { React, Button, Card, Field, Input, Notice, Slider, useRef, useState } from './host.js';
import { pluginStyles } from './pluginStyles.js';
const labels = new Map(Object.entries({
    noPlayer: 'Player hidden', noHoop: 'Hoop hidden', off: 'Tracking off', choosing: 'Finding matchup',
    nobodyClose: 'Nobody in range', matchupHidden: 'Matchup hidden', guarding: 'Guarding',
    giveGround: 'Give ground', aroundScreen: 'Step around screen', set: 'Hold position', mirror: 'Mirror matchup'
}));
function validPoint(p) {
    return p && Number.isFinite(p.across) && Number.isFinite(p.out);
}
function readScans(text) {
    const data = JSON.parse(text);
    if (!Array.isArray(data) || !data.length || !data.every((row, i) => Number.isFinite(row?.seconds) && (!i || row.seconds >= data[i - 1].seconds) &&
        typeof row.view?.state === 'string' && (!row.view.me || validPoint(row.view.me.at)) &&
        (!row.view.matchup || validPoint(row.view.matchup.at)) &&
        (!row.view.wish || (validPoint(row.view.wish.target) && typeof row.view.wish.reason === 'string'))))
        throw new Error();
    return data;
}
function Court({ me, matchup, target }) {
    return React.createElement("div", { className: "lockdown-court" },
        React.createElement("svg", { viewBox: "-27 -7 54 51", role: "img", "aria-label": "Defensive half court with the basket at the top" },
            React.createElement("g", { fill: "none", stroke: "currentColor", strokeWidth: ".22", opacity: ".5" },
                React.createElement("rect", { x: "-25", y: "-5.25", width: "50", height: "47" }),
                React.createElement("path", { d: "M-8 -5.25 V13.75 H8 V-5.25 M-22 -5.25 V8.95 A23.75 23.75 0 0 0 22 8.95 V-5.25" }),
                React.createElement("circle", { cy: "13.75", r: "6" }),
                React.createElement("path", { d: "M-3 -1.25 H3 M-4 0 A4 4 0 0 0 4 0" }),
                React.createElement("circle", { r: ".75" })),
            me && target && React.createElement("line", { x1: me.across, y1: me.out, x2: target.across, y2: target.out, stroke: "currentColor", strokeDasharray: ".6 .45", strokeWidth: ".25" }),
            matchup && React.createElement("rect", { x: matchup.across - .85, y: matchup.out - .85, width: "1.7", height: "1.7", fill: "var(--danger)" }),
            me && React.createElement("circle", { cx: me.across, cy: me.out, r: ".85", fill: "var(--accent)" }),
            target && React.createElement("circle", { cx: target.across, cy: target.out, r: "1.2", fill: "none", stroke: "currentColor", strokeWidth: ".3" })),
        React.createElement("p", null, "\u25CF You\u3000\u25A0 Matchup\u3000\u25CB Suggested position"));
}
export function Nba2k27LockdownDefenderWorkspace(props) {
    const [rows, setRows] = useState([]);
    const [index, setIndex] = useState(0);
    const [error, setError] = useState('');
    const request = useRef(0);
    async function open(file) {
        const id = ++request.current;
        setRows([]);
        setError('');
        setIndex(0);
        if (!file)
            return;
        if (file.size > 64 * 1024 * 1024) {
            setError('Choose a report under 64 MB.');
            return;
        }
        try {
            const data = readScans(await file.text());
            if (id !== request.current)
                return;
            setIndex(Math.max(0, data.findIndex(row => row.view.wish)));
            setRows(data);
        }
        catch {
            if (id === request.current)
                setError('Choose the JSON report from --defense-replay. Raw scans and ghost files have a different format.');
        }
    }
    const current = rows[index];
    const view = current?.view;
    const me = view?.me?.at, matchup = view?.matchup?.at, target = view?.wish?.target;
    const distance = (a, b) => Math.hypot(a.across - b.across, a.out - b.out).toFixed(1) + ' ft';
    return React.createElement(React.Fragment, null,
        React.createElement(LiveControls, { ...props }),
        React.createElement(Card, { title: "Defensive replay", description: "Review a recorded matchup without starting capture or sending controller input." },
            React.createElement("style", null, pluginStyles),
            React.createElement("div", { className: "stack" },
                React.createElement(Field, { label: "Replay report", info: "Open a saved defense replay report to inspect tracking and movement decisions without controlling your player." },
                    React.createElement(Input, { type: "file", accept: ".json", onChange: event => void open(event.currentTarget.files?.[0]) })),
                error && React.createElement(Notice, { tone: "danger" }, error),
                !current && !error && React.createElement("p", null, "Choose the report.json file produced by --defense-replay. You can reuse saved pose scans without analyzing the video again."),
                current && React.createElement(React.Fragment, null,
                    React.createElement(Field, { label: "Scan", info: "Choose a recorded observation. The court diagram, matchup distance and movement recommendation update together.", valueText: current.seconds.toFixed(2) + ' s · ' + (index + 1) + ' / ' + rows.length },
                        React.createElement(Slider, { min: 0, max: rows.length - 1, step: 1, value: index, onChange: event => setIndex(Number(event.target.value)) })),
                    React.createElement("div", { className: "row" },
                        React.createElement(Button, { disabled: !index, onClick: () => setIndex(index - 1) }, "Previous scan"),
                        React.createElement(Button, { disabled: index === rows.length - 1, onClick: () => setIndex(index + 1) }, "Next scan")),
                    React.createElement("p", { role: "status" },
                        labels.get(view.state) ?? view.state,
                        view.wish && ' · ' + (labels.get(view.wish.reason) ?? view.wish.reason)),
                    (me || matchup) && React.createElement(Court, { me: me, matchup: matchup, target: target }),
                    me && matchup && React.createElement("p", null,
                        "Matchup distance \u00B7 ",
                        distance(me, matchup)),
                    me && target && React.createElement("p", null,
                        "Distance to suggested position \u00B7 ",
                        distance(me, target))))));
}
