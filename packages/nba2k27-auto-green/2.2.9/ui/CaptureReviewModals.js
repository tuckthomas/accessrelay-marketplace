import { React, useRef, useState, Button, DiscardDialog, Disclosure, Field, Icon, Input, Modal, Notice, Select, SelectOption, SelectableCard, Toggle, useUnsavedChanges, } from './host.js';
import { AnchorOverlay, areas, categories, full, num } from './VisionShared.js';
export function AutomaticCaptureReview({ frozen, busy, error, save, close }) {
    const [layout, setLayout] = useState(frozen.layout);
    const [reviewed, setReviewed] = useState(false);
    return React.createElement(Modal, { open: true, wide: true, title: "Review detected capture areas", onClose: close, footer: React.createElement(React.Fragment, null,
            React.createElement(Button, { disabled: busy, onClick: close }, "Cancel"),
            React.createElement(Button, { variant: "primary", disabled: busy || !reviewed || !layout.gameBuild?.trim(), onClick: () => save(layout) }, "Use detected areas")) },
        React.createElement("div", { className: "stack" },
            error && React.createElement(Notice, { tone: "danger" }, error),
            React.createElement("p", null,
                "Player: ",
                React.createElement("strong", null, frozen.tracking?.identity?.expectedTag),
                ". Check the joints and body outline, meter, estimated court area, and shot feedback."),
            React.createElement("div", { className: "vision-mark-frame" },
                React.createElement("img", { src: frozen.url, alt: "Automatically detected NBA capture areas" }),
                React.createElement(AnchorOverlay, { tracking: frozen.tracking, width: frozen.sourceWidth, height: frozen.sourceHeight })),
            React.createElement("div", { className: "form-grid" },
                React.createElement(Field, { label: "Game build / patch" },
                    React.createElement(Input, { required: true, value: layout.gameBuild, maxLength: 120, onChange: event => setLayout({ ...layout, gameBuild: event.target.value }) })),
                React.createElement(Field, { label: "Shots in this clip" },
                    React.createElement(Select, { value: layout.shotCategory, onValueChange: value => setLayout({ ...layout, shotCategory: value }) }, categories.map(category => React.createElement(SelectOption, { key: category, value: category }, category))))),
            React.createElement(Toggle, { label: "The detected player and capture areas are correct.", checked: reviewed, onChange: setReviewed })));
}
export function LayoutEditor({ frozen, profile, busy, error, save, close }) {
    const original = frozen.layout ?? {};
    const confirmed = !!original.configured && original.sourceWidth === frozen.sourceWidth && original.sourceHeight === frozen.sourceHeight;
    const prior = original.pluginConfiguration ?? {};
    const [boxes, setBoxes] = useState([
        original.gameplayRegion ?? full,
        prior.player ?? frozen.player ?? null,
        prior.meter ?? original.meterRegion ?? null,
        original.feedbackRegion ?? null,
    ]);
    const [court, setCourt] = useState(prior.court ?? []);
    const [marked, setMarked] = useState([
        confirmed,
        confirmed && !!prior.player,
        confirmed && !!prior.meter,
        confirmed && !!original.feedbackRegion,
        confirmed && prior.court?.length === 4,
    ]);
    const [active, setActive] = useState(0);
    const [localError, setLocalError] = useState('');
    const [layout, setLayout] = useState({
        ...original,
        evidenceMode: 'anchored',
        hudName: original.hudName ?? 'My gameplay HUD',
        gameBuild: original.gameBuild ?? '',
        purpose: !confirmed && !profile?.usesShotMeter ? 'meterOffValidation' : original.purpose ?? 'meterSupervisedTraining',
        shotCategory: original.shotCategory ?? categories[0],
    });
    const originalDraft = useRef(JSON.stringify({ boxes, court, marked, layout }));
    const changed = JSON.stringify({ boxes, court, marked, layout }) !== originalDraft.current;
    const [closeRequested, setCloseRequested] = useState(false);
    useUnsavedChanges(changed);
    const requestClose = () => {
        if (!busy) {
            if (changed)
                setCloseRequested(true);
            else
                close();
        }
    };
    const drag = useRef(null);
    const needed = layout.purpose === 'meterOffValidation' ? [0, 1, 4, 3] : [0, 1, 2, 4, 3];
    const mismatch = layout.purpose === 'meterSupervisedTraining' ? !profile?.usesShotMeter : !!profile?.usesShotMeter;
    const point = (event) => {
        const rect = event.currentTarget.getBoundingClientRect();
        return {
            x: Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width)),
            y: Math.max(0, Math.min(1, (event.clientY - rect.top) / rect.height)),
        };
    };
    const update = (index, box, done) => {
        setBoxes(old => old.map((value, i) => i === index ? box : value));
        setMarked(old => old.map((value, i) => i === index ? done : value));
    };
    function move(event, finish) {
        if (!drag.current || drag.current.pointer !== event.pointerId)
            return;
        const end = point(event);
        const start = drag.current;
        const box = {
            left: Math.min(start.x, end.x),
            top: Math.min(start.y, end.y),
            width: Math.abs(start.x - end.x),
            height: Math.abs(start.y - end.y),
        };
        if (box.width >= 1 / frozen.sourceWidth && box.height >= 1 / frozen.sourceHeight)
            update(start.index, box, finish);
        else if (finish) {
            update(start.index, start.before, start.marked);
            setLocalError('That selection was too small. The previous area was kept.');
        }
        if (finish) {
            drag.current = null;
            event.currentTarget.releasePointerCapture(event.pointerId);
        }
    }
    function cancel(event) {
        if (drag.current) {
            const old = drag.current;
            drag.current = null;
            update(old.index, old.before, old.marked);
            if (event.currentTarget.hasPointerCapture?.(event.pointerId))
                event.currentTarget.releasePointerCapture(event.pointerId);
        }
    }
    return React.createElement(React.Fragment, null,
        React.createElement(Modal, { open: true, wide: true, title: "Choose what your clip keeps", description: "Choose an area, then draw its box on this paused frame.", onClose: requestClose, footer: React.createElement(React.Fragment, null,
                React.createElement("span", { className: "vision-layout-count" },
                    needed.filter(index => marked[index]).length,
                    " of ",
                    needed.length,
                    " areas marked"),
                React.createElement(Button, { disabled: busy, onClick: requestClose }, "Cancel"),
                React.createElement(Button, { variant: "primary", disabled: busy || mismatch || !layout.gameBuild.trim() || !needed.every(index => marked[index]), onClick: () => save({
                        ...layout,
                        configured: true,
                        sourceWidth: frozen.sourceWidth,
                        sourceHeight: frozen.sourceHeight,
                        gameplayRegion: boxes[0],
                        meterRegion: layout.purpose === 'meterSupervisedTraining' ? boxes[2] : null,
                        feedbackRegion: boxes[3],
                        pluginConfiguration: {
                            version: 1,
                            camera: profile.cameraView,
                            playerAnchor: 'torso-appearance-v1',
                            meterAnchor: 'player-relative-region-v1',
                            courtAnchor: 'floor-homography-v1',
                            player: boxes[1],
                            meter: layout.purpose === 'meterSupervisedTraining' ? boxes[2] : null,
                            court,
                        },
                    }, boxes[1]) }, "Save capture areas")) },
            React.createElement("div", { className: "stack" },
                (localError || error) && React.createElement(Notice, { tone: "danger" }, localError || error),
                React.createElement("div", { className: "form-grid" },
                    React.createElement(Field, { label: "HUD layout name" },
                        React.createElement(Input, { value: layout.hudName, maxLength: 80, onChange: e => setLayout({ ...layout, hudName: e.target.value }) })),
                    React.createElement(Field, { label: "Clip purpose" },
                        React.createElement(Select, { value: layout.purpose, onValueChange: selectionValue => {
                                setLayout({ ...layout, purpose: selectionValue });
                                if (active === 2 && selectionValue === 'meterOffValidation')
                                    setActive(3);
                            } },
                            React.createElement(SelectOption, { value: "meterSupervisedTraining" }, "Training \u00B7 meter on"),
                            React.createElement(SelectOption, { value: "meterOffValidation" }, "Validation \u00B7 meter off")))),
                mismatch && (React.createElement(Notice, { tone: "warning" },
                    "This shot profile has the meter ",
                    profile?.usesShotMeter ? 'on' : 'off',
                    ". Match this purpose to the actual game setting, or edit the shot profile first.")),
                React.createElement("div", { className: "vision-region-steps" }, needed.map(index => (React.createElement(SelectableCard, { key: index, selected: active === index, "aria-pressed": active === index, "aria-label": `Mark ${areas[index][0]} area`, className: "vision-region-step", onClick: () => { setActive(index); setLocalError(''); } },
                    React.createElement("span", { className: "vision-region-step-dot", style: { background: areas[index][1] } },
                        React.createElement(Icon, { name: marked[index] ? 'check' : 'circle', size: 14 })),
                    areas[index][0])))),
                React.createElement("p", { className: "vision-area-help" },
                    React.createElement("strong", null,
                        areas[active][0],
                        "."),
                    " ",
                    areas[active][2]),
                active === 4 && (React.createElement("div", { className: "row" },
                    React.createElement(Button, { onClick: () => { setCourt([]); setMarked(old => old.map((value, index) => index === 4 ? false : value)); } }, "Clear court corners"))),
                React.createElement("div", { className: "vision-mark-frame", onPointerDown: event => {
                        if (event.button !== 0 || drag.current)
                            return;
                        if (active === 4) {
                            const next = court.length === 4 ? [point(event)] : [...court, point(event)];
                            setCourt(next);
                            setMarked(old => old.map((value, index) => index === 4 ? next.length === 4 : value));
                            return;
                        }
                        drag.current = { ...point(event), before: boxes[active], marked: marked[active], pointer: event.pointerId, index: active };
                        event.currentTarget.setPointerCapture(event.pointerId);
                        setLocalError('');
                    }, onPointerMove: event => move(event, false), onPointerUp: event => move(event, true), onPointerCancel: cancel, onLostPointerCapture: event => { if (drag.current?.pointer === event.pointerId)
                        cancel(event); } },
                    React.createElement("img", { src: frozen.url, alt: "Paused gameplay for marking capture areas", draggable: false }),
                    React.createElement("svg", { className: "vision-anchor-overlay", viewBox: `0 0 ${frozen.sourceWidth} ${frozen.sourceHeight}`, role: "img", "aria-label": "Court anchor outline" },
                        React.createElement("polygon", { points: court.map(p => `${p.x * frozen.sourceWidth},${p.y * frozen.sourceHeight}`).join(' '), fill: "none", stroke: "var(--accent)", strokeWidth: 3, vectorEffect: "non-scaling-stroke" }),
                        court.map((p, i) => React.createElement("circle", { key: i, cx: p.x * frozen.sourceWidth, cy: p.y * frozen.sourceHeight, r: 6, fill: "var(--accent)" }))),
                    boxes.map((box, index) => box && needed.includes(index) && (React.createElement("div", { key: index, className: 'vision-region-box' + (index === active ? ' active' : ''), style: { left: box.left * 100 + '%', top: box.top * 100 + '%', width: box.width * 100 + '%', height: box.height * 100 + '%', borderColor: areas[index][1] } },
                        React.createElement("span", { style: { background: areas[index][1] } }, areas[index][0]))))),
                React.createElement("div", { className: "form-grid" },
                    React.createElement(Field, { label: "Shots in this clip" },
                        React.createElement(Select, { value: layout.shotCategory, onValueChange: v => setLayout({ ...layout, shotCategory: v }) }, categories.map(category => React.createElement(SelectOption, { key: category, value: category }, category)))),
                    React.createElement(Field, { label: "Game build / patch" },
                        React.createElement(Input, { required: true, value: layout.gameBuild, maxLength: 120, onChange: e => setLayout({ ...layout, gameBuild: e.target.value }) }))),
                active !== 4 ? (React.createElement(Disclosure, { title: "Keyboard / precise coordinates" },
                    React.createElement("div", { className: "vision-coordinates" }, ['left', 'top', 'width', 'height'].map(key => (React.createElement(Field, { key: key, label: `${key[0].toUpperCase() + key.slice(1)} (%)` },
                        React.createElement(Input, { type: "number", "aria-label": `${areas[active][0]} ${key} percent`, min: 0, max: 100, step: 0.1, value: num((boxes[active] ?? full)[key] * 100, 2), onChange: e => update(active, { ...(boxes[active] ?? full), [key]: +e.target.value / 100 }, false) }))))),
                    React.createElement("div", { className: "row" },
                        React.createElement(Button, { onClick: () => {
                                const box = boxes[active] ?? full;
                                if (![box.left, box.top, box.width, box.height].every(Number.isFinite) || box.left < 0 || box.top < 0 || box.width <= 0 || box.height <= 0 || box.left + box.width > 1.000000001 || box.top + box.height > 1.000000001) {
                                    setLocalError('Keep a nonempty area inside the picture.');
                                }
                                else {
                                    update(active, box, true);
                                    setLocalError('');
                                }
                            } }, "Use these coordinates")))) : (React.createElement(Disclosure, { title: "Keyboard / court coordinates" },
                    [0, 1, 2, 3].map(index => (React.createElement("div", { className: "form-grid", key: index }, ['x', 'y'].map(axis => (React.createElement(Field, { key: axis, label: `Corner ${index + 1} ${axis.toUpperCase()} (%)` },
                        React.createElement(Input, { type: "number", min: 0, max: 100, step: 0.1, value: (court[index]?.[axis] ?? 0) * 100, onChange: event => {
                                setCourt(old => {
                                    const next = Array.from({ length: 4 }, (_, i) => old[i] ?? { x: 0, y: 0 });
                                    next[index] = { ...next[index], [axis]: +event.target.value / 100 };
                                    return next;
                                });
                                setMarked(old => old.map((value, i) => i === 4 ? false : value));
                            } }))))))),
                    React.createElement("div", { className: "row" },
                        React.createElement(Button, { onClick: () => setMarked(old => old.map((value, i) => i === 4 ? court.length === 4 : value)) }, "Use court corners")))),
                React.createElement("p", { className: "subtle" },
                    frozen.sourceWidth,
                    " \u00D7 ",
                    frozen.sourceHeight,
                    " source. Areas scale with this picture."))),
        React.createElement(DiscardDialog, { open: closeRequested, onKeep: () => setCloseRequested(false), onDiscard: close }));
}
