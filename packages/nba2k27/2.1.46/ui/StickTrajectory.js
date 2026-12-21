import { React, useEffect, useState, Badge, Button, Card } from './host.js';
const ms = (value) => Number(value.toFixed(3)).toString().replace('-', '−');
export function StickTrajectoryGraph({ stroke, correctionMs }) {
    const { durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, smooth, automaticDown } = stroke;
    const start = correctionMs - anchorTimeFraction * durationMs;
    const up = start + durationMs, neutral = up + fullUpHoldMs;
    // Use readable time ticks near the shot, even for a large signed correction.
    const roughTick = (neutral - start) / 4;
    const magnitude = 10 ** Math.floor(Math.log10(roughTick));
    const tick = ([1, 2, 5, 10].find(step => step * magnitude >= roughTick) ?? 10) * magnitude;
    const first = Math.floor(start / tick) * tick, last = Math.ceil(neutral / tick) * tick;
    const span = Math.max(1, last - first);
    const ticks = Array.from({ length: Math.round(span / tick) + 1 }, (_, i) => first + i * tick);
    const x = (time) => 100 * (time - first) / span;
    // Cubic control points one third apart in time give the engine's 3t² − 2t³ smoothstep.
    const ramp = smooth
        ? `C ${x(start + durationMs / 3)} 100 ${x(up - durationMs / 3)} 0 ${x(up)} 0`
        : `L ${x(up)} 0`;
    const down = automaticDown ? `M 0 100 H ${x(start)}` : `M ${x(start)} 100`;
    const path = `${down} ${ramp} H ${x(neutral)} V 50 H 100`;
    const areaPath = `${path} V 100 H ${automaticDown ? 0 : x(start)} Z`;
    const anchor = `${ms(correctionMs)} ms`;
    const description = `${automaticDown ? 'The shot input sends the right stick down. The hold varies with the meter.' : 'The physical stick supplies the initial down hold.'} The ${smooth ? 'smooth' : 'linear'} upstroke takes ${ms(durationMs)} ms. The release point is ${anchor} relative to the delay-compensated meter target. The stick holds full up for ${ms(fullUpHoldMs)} ms and returns to center. Horizontal output stays centered during the assisted stroke.`;
    const [playing, setPlaying] = useState(false);
    const [animTime, setAnimTime] = useState(null);
    const [scrubTime, setScrubTime] = useState(null);
    useEffect(() => {
        setPlaying(false);
        setAnimTime(null);
        setScrubTime(null);
    }, [durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, smooth, automaticDown, correctionMs]);
    useEffect(() => {
        if (!playing) {
            setAnimTime(null);
            return;
        }
        const leadWait = automaticDown ? 28 : 0;
        const total = leadWait + span + 20;
        const started = performance.now();
        let frame = 0;
        const step = (now) => {
            const elapsed = ((now - started) * 0.2) % total;
            setAnimTime(first - leadWait + elapsed);
            frame = requestAnimationFrame(step);
        };
        frame = requestAnimationFrame(step);
        return () => cancelAnimationFrame(frame);
    }, [playing, automaticDown, first, span]);
    function evalStickY(t) {
        if (t < start)
            return automaticDown ? -1 : -1;
        if (t <= up) {
            const u = Math.max(0, Math.min(1, (t - start) / durationMs));
            const s = smooth ? (3 * u * u - 2 * u * u * u) : u;
            return -1 + 2 * s;
        }
        if (t <= neutral)
            return 1;
        return 0;
    }
    function phaseLabel(t) {
        if (t < first && automaticDown)
            return 'Waiting for meter';
        if (t < start)
            return automaticDown ? 'Down hold' : 'Physical stick';
        if (t <= up)
            return Math.abs(t - correctionMs) <= 2.5 ? 'Release target' : 'Upstroke';
        if (t <= neutral)
            return 'Full-up hold';
        return 'Centered';
    }
    const activeTime = animTime ?? scrubTime ?? correctionMs;
    const activeY = evalStickY(activeTime);
    const activePct = Math.round(activeY * 100);
    const activeText = activePct === 0 ? 'Centered (0%)' : activePct > 0 ? `+${activePct}% Up` : `${activePct}% Down`;
    const thumbPx = -activeY * 28;
    const upstrokeWidth = Math.max(0, x(up) - x(start));
    const holdWidth = Math.max(0, x(neutral) - x(up));
    const cursorVisible = animTime !== null || scrubTime !== null;
    const cursorInTimed = activeTime >= first && activeTime <= last;
    return React.createElement(Card, { title: "Auto-green stick trajectory" },
        React.createElement("figure", { className: "nba-stick-graph" },
            React.createElement("div", { className: "nba-stick-key" },
                React.createElement("div", { className: "nba-stick-meta" },
                    React.createElement(Badge, { tone: "neutral" },
                        smooth ? 'Smoothstep' : 'Linear',
                        " \u00B7 ",
                        automaticDown ? 'Auto down' : 'Physical stick'),
                    React.createElement(Button, { active: playing, onClick: () => setPlaying(value => !value) }, playing ? 'Pause' : 'Preview 0.2×')),
                React.createElement("div", { className: "nba-stick-kpis" },
                    React.createElement("span", { className: "nba-stick-chip" },
                        "Upstroke ",
                        React.createElement("strong", null,
                            ms(durationMs),
                            " ms")),
                    React.createElement("span", { className: "nba-stick-chip" },
                        "Hold ",
                        React.createElement("strong", null,
                            ms(fullUpHoldMs),
                            " ms")),
                    React.createElement("span", { className: "nba-stick-pill" },
                        React.createElement("i", { "aria-hidden": "true" }),
                        "Release point ",
                        anchor))),
            React.createElement("div", { className: "nba-stick-stage" },
                React.createElement("div", { className: "nba-stick-surface" },
                    React.createElement("div", { className: "nba-stick-surface-head" },
                        React.createElement("span", null, cursorVisible ? `${activeTime < first ? 'Wait' : `${ms(activeTime)} ms`} · ${phaseLabel(activeTime)}` : 'Hover or scrub timeline'),
                        React.createElement("span", { className: "nba-stick-axis-hint" }, "Y +100% \u2194 \u2212100%")),
                    React.createElement("div", { className: "nba-stick-chart", role: "img", "aria-label": description },
                        React.createElement("div", { className: "nba-stick-levels", "aria-hidden": "true" },
                            React.createElement("span", null, "Up"),
                            React.createElement("span", null, "0"),
                            React.createElement("span", null, "Down")),
                        React.createElement("div", { className: "nba-stick-grid", "aria-hidden": "true" },
                            automaticDown && React.createElement("div", { className: "nba-stick-lead" },
                                React.createElement("svg", { viewBox: "0 0 100 100", preserveAspectRatio: "none" },
                                    React.createElement("path", { className: "nba-stick-curve", vectorEffect: "non-scaling-stroke", d: "M 0 50 H 24 V 100 H 54" }),
                                    React.createElement("path", { className: "nba-stick-wait", vectorEffect: "non-scaling-stroke", d: "M 56 100 H 98" })),
                                React.createElement("span", { className: "nba-stick-onset" }, "Input")),
                            React.createElement("div", { className: "nba-stick-timed", onPointerMove: e => {
                                    if (playing)
                                        return;
                                    const rect = e.currentTarget.getBoundingClientRect();
                                    const ratio = Math.max(0, Math.min(1, (e.clientX - rect.left) / Math.max(1, rect.width)));
                                    setScrubTime(first + ratio * span);
                                }, onPointerLeave: () => { if (!playing)
                                    setScrubTime(null); } },
                                React.createElement("div", { className: "nba-stick-band nba-stick-band-upstroke", style: { left: `${x(start)}%`, width: `${upstrokeWidth}%` } }, upstrokeWidth >= 12 && React.createElement("span", null, "Upstroke")),
                                React.createElement("div", { className: "nba-stick-band nba-stick-band-hold", style: { left: `${x(up)}%`, width: `${holdWidth}%` } }, holdWidth >= 12 && React.createElement("span", null, "Hold")),
                                ticks.map((time, i) => React.createElement("div", { className: "nba-stick-tick", style: { left: `${x(time)}%` }, key: i },
                                    React.createElement("span", null, ms(time)))),
                                React.createElement("div", { className: "nba-stick-target-line", style: { left: `${x(correctionMs)}%` } }),
                                React.createElement("svg", { viewBox: "0 0 100 100", preserveAspectRatio: "none" },
                                    React.createElement("defs", null,
                                        React.createElement("linearGradient", { id: "nbaStickArea", x1: "0", y1: "0", x2: "0", y2: "1" },
                                            React.createElement("stop", { offset: "0%", stopColor: "var(--accent)", stopOpacity: 0.22 }),
                                            React.createElement("stop", { offset: "100%", stopColor: "var(--accent)", stopOpacity: 0.02 }))),
                                    React.createElement("path", { className: "nba-stick-curve", vectorEffect: "non-scaling-stroke", d: path }),
                                    React.createElement("path", { className: "nba-stick-area", d: areaPath })),
                                React.createElement("i", { className: "nba-stick-anchor", style: { left: `${x(correctionMs)}%`, top: `${100 * (1 - anchorFraction)}%` } }),
                                cursorVisible && cursorInTimed && (React.createElement(React.Fragment, null,
                                    React.createElement("div", { className: "nba-stick-cursor-line", style: { left: `${x(activeTime)}%` } }),
                                    React.createElement("i", { className: "nba-stick-cursor-dot", style: { left: `${x(activeTime)}%`, top: `${50 * (1 - activeY)}%` } })))))),
                    React.createElement("div", { className: "nba-stick-axis" }, "Time from release target (ms)")),
                React.createElement("div", { className: "nba-stick-dial-card", "aria-hidden": "true" },
                    React.createElement("span", { className: "nba-stick-dial-title" }, "Right stick"),
                    React.createElement("div", { className: "nba-stick-pad" },
                        React.createElement("div", { className: "nba-stick-pad-h" }),
                        React.createElement("div", { className: "nba-stick-pad-v" }),
                        React.createElement("span", { className: "nba-stick-pad-plus" }, "+"),
                        React.createElement("span", { className: "nba-stick-pad-minus" }, "\u2212"),
                        React.createElement("div", { className: "nba-stick-dial-trail", style: {
                                height: `${Math.abs(thumbPx)}px`,
                                top: activeY >= 0 ? `${46 - Math.abs(thumbPx)}px` : '46px',
                            } }),
                        React.createElement("div", { className: "nba-stick-dial-head", style: { transform: `translateY(${thumbPx}px)` } })),
                    React.createElement("div", { className: "nba-stick-dial-readout" },
                        React.createElement("strong", null, phaseLabel(activeTime)),
                        React.createElement("span", null, activeText))))));
}
