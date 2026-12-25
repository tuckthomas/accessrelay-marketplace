import { React, useEffect, useState, Badge, Button, Card } from './host.js';
const curveLabels = {
    linear: 'Linear',
    smoothstep: 'Smoothstep',
    cubicEaseInOut: 'Cubic ease in-out',
    cubicBezier: 'Cubic Bezier',
    smootherstep: 'Smootherstep',
};
function evalCubicBezier(t, p1x = 0.42, p2x = 0.22, p1y = 0, p2y = 1) {
    const c1x = Math.max(0.01, Math.min(0.99, p1x));
    const c2x = Math.max(0.01, Math.min(0.99, p2x));
    const c1y = Math.max(0, Math.min(1, p1y));
    const c2y = Math.max(0, Math.min(1, p2y));
    let lo = 0, hi = 1;
    for (let i = 0; i < 24; i++) {
        const u = (lo + hi) * 0.5;
        const m = 1 - u;
        const x = 3 * m * m * u * c1x + 3 * m * u * u * c2x + u * u * u;
        if (x < t)
            lo = u;
        else
            hi = u;
    }
    const s = (lo + hi) * 0.5;
    const r = 1 - s;
    return Math.max(0, Math.min(1, 3 * r * r * s * c1y + 3 * r * s * s * c2y + s * s * s));
}
function canonicalBezier(curve) {
    switch (curve) {
        case 'cubicBezier': return [0.42, 0.0, 0.22, 1.0];
        case 'smoothstep': return [0.33, 0.0, 0.67, 1.0];
        case 'cubicEaseInOut': return [0.65, 0.0, 0.35, 1.0];
        case 'smootherstep': return [0.45, 0.0, 0.55, 1.0];
        default: return [0.33, 0.33, 0.67, 0.67];
    }
}
function evaluateTemplate(tpl, u) {
    const samples = tpl.samples;
    if (!samples || samples.length === 0)
        return u;
    const t = Math.max(0, Math.min(1, u));
    if (t <= samples[0].t)
        return samples[0].y;
    if (t >= samples[samples.length - 1].t)
        return samples[samples.length - 1].y;
    for (let i = 1; i < samples.length; i++) {
        const b = samples[i];
        if (t <= b.t) {
            const a = samples[i - 1];
            const span = b.t - a.t;
            const f = span > 1e-9 ? (t - a.t) / span : 1;
            return a.y + (b.y - a.y) * f;
        }
    }
    return samples[samples.length - 1].y;
}
/** Matches VisionControllerAction.EvaluateCurve in AccessRelayStudio verbatim. */
export function evaluateStrokeCurve(curve, u, bezierP1X = 0.42, bezierP2X = 0.22, bezierP1Y = 0, bezierP2Y = 1) {
    const t = Math.max(0, Math.min(1, u));
    if (t <= 0)
        return 0;
    if (t >= 1)
        return 1;
    switch (curve) {
        case 'smoothstep': return t * t * (3 - 2 * t);
        case 'smootherstep': return t * t * t * (t * (t * 6 - 15) + 10);
        case 'cubicEaseInOut': return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
        case 'cubicBezier': return evalCubicBezier(t, bezierP1X, bezierP2X, bezierP1Y, bezierP2Y);
        default: return t;
    }
}
/** Matches VisionControllerAction.InvertCurve in AccessRelayStudio. */
export function invertStrokeCurve(curve, targetY, bezierP1X = 0.42, bezierP2X = 0.22) {
    const target = Math.max(0, Math.min(1, targetY));
    if (curve === 'linear' || target <= 0 || target >= 1)
        return target;
    let lo = 0, hi = 1;
    for (let i = 0; i < 28; i++) {
        const mid = (lo + hi) * 0.5;
        if (evaluateStrokeCurve(curve, mid, bezierP1X, bezierP2X) < target)
            lo = mid;
        else
            hi = mid;
    }
    return (lo + hi) * 0.5;
}
/** Normalized velocity dy/du where 1.0 equals constant linear speed. */
export function evaluateCurveVelocity(curve, u) {
    const t = Math.max(0, Math.min(1, u));
    switch (curve) {
        case 'smoothstep': return 6 * t * (1 - t);
        case 'smootherstep': return 30 * t * t * (1 - t) * (1 - t);
        case 'cubicEaseInOut': return t < 0.5 ? 12 * t * t : 12 * (1 - t) * (1 - t);
        case 'cubicBezier': {
            const eps = 0.001;
            const a = Math.max(0, Math.min(1, t - eps));
            const b = Math.max(0, Math.min(1, t + eps));
            return (evaluateStrokeCurve(curve, b) - evaluateStrokeCurve(curve, a)) / Math.max(1e-6, b - a);
        }
        default: return 1;
    }
}
/** Matches VisionControllerAction.EvaluateReturnDecay in AccessRelayStudio verbatim. */
export function evaluateReturnDecay(u) {
    const t = Math.max(0, Math.min(1, u));
    if (t <= 0)
        return 1;
    if (t >= 1)
        return 0;
    const k = 6.0;
    const e = Math.exp(-k * t);
    const end = (1 + k) * Math.exp(-k);
    return Math.max(0, Math.min(1, ((1 + k * t) * e - end) / (1 - end)));
}
const DEFAULT_DOWN_RAMP_MS = 20;
const DEFAULT_RETURN_DECAY_MS = 24;
const evalCurve = evaluateStrokeCurve;
const ms = (value) => Number(value.toFixed(3)).toString().replace('-', '−');
export function StickTrajectoryGraph({ stroke, correctionMs }) {
    const { durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, smooth, automaticDown, variation } = stroke;
    const activeCurve = stroke.curve || (smooth ? 'smoothstep' : 'linear');
    const curveLabel = curveLabels[activeCurve] ?? (smooth ? 'Smoothstep' : 'Linear');
    const hasHumanTransitions = activeCurve !== 'linear' || Boolean(variation);
    const downCurve = activeCurve === 'linear' ? 'smoothstep' : activeCurve;
    const downRampMs = hasHumanTransitions ? DEFAULT_DOWN_RAMP_MS : 0;
    const returnDecayMs = hasHumanTransitions ? DEFAULT_RETURN_DECAY_MS : 0;
    const start = correctionMs - anchorTimeFraction * durationMs;
    const up = start + durationMs, neutral = up + fullUpHoldMs;
    const settled = neutral + returnDecayMs;
    const jitterMs = variation ? Math.max(0, variation.timingJitterMs) : 0;
    const tempoJitterMs = variation ? Math.max(0, variation.tempoJitterMs) : 0;
    const driftMax = variation ? Math.max(0, variation.axisDriftMaxPercent) : 0;
    const driftMin = variation ? Math.max(0, Math.min(driftMax, variation.axisDriftMinPercent)) : 0;
    const previewDriftFrac = variation && driftMax > 0 ? ((driftMin + driftMax) * 0.5) / 100 : 0;
    // Use readable time ticks near the shot, even for a large signed correction.
    const visualStart = start - jitterMs - tempoJitterMs * 0.5;
    const visualEnd = settled + jitterMs + tempoJitterMs * 0.5;
    const roughTick = (visualEnd - visualStart) / 4;
    const magnitude = 10 ** Math.floor(Math.log10(Math.max(1, roughTick)));
    const tick = ([1, 2, 5, 10].find(step => step * magnitude >= roughTick) ?? 10) * magnitude;
    const first = Math.floor(visualStart / tick) * tick, last = Math.ceil(visualEnd / tick) * tick;
    const span = Math.max(1, last - first);
    const ticks = Array.from({ length: Math.round(span / tick) + 1 }, (_, i) => first + i * tick);
    const x = (time) => 100 * (time - first) / span;
    // Preserve exact cubic Bezier command for smoothstep. Sample 32 segments for other curves.
    const ramp = activeCurve === 'linear'
        ? `L ${x(up)} 0`
        : activeCurve === 'smoothstep'
            ? `C ${x(start + durationMs / 3)} 100 ${x(up - durationMs / 3)} 0 ${x(up)} 0`
            : Array.from({ length: 32 }, (_, i) => {
                const u = (i + 1) / 32;
                return `L ${x(start + u * durationMs).toFixed(2)} ${(100 * (1 - evalCurve(activeCurve, u))).toFixed(2)}`;
            }).join(' ');
    const returnTail = returnDecayMs > 0
        ? Array.from({ length: 20 }, (_, i) => {
            const u = (i + 1) / 20;
            return `L ${x(neutral + u * returnDecayMs).toFixed(2)} ${(50 * (1 - evaluateReturnDecay(u))).toFixed(2)}`;
        }).join(' ')
        : `V 50`;
    const down = automaticDown ? `M 0 100 H ${x(start)}` : `M ${x(start)} 100`;
    const path = `${down} ${ramp} H ${x(neutral)} ${returnTail} H 100`;
    const areaPath = `${path} V 100 H ${automaticDown ? 0 : x(start)} Z`;
    const leadDownPath = downRampMs > 0
        ? `M 0 50 H 12 ${Array.from({ length: 16 }, (_, i) => {
            const u = (i + 1) / 16;
            return `L ${(12 + u * 30).toFixed(2)} ${(50 + 50 * evalCurve(downCurve, u)).toFixed(2)}`;
        }).join(' ')} H 54`
        : 'M 0 50 H 24 V 100 H 54';
    // Envelope showing ±timing and ±tempo jitter bounds around the upstroke.
    const envelopePath = variation && (jitterMs > 0 || tempoJitterMs > 0)
        ? (() => {
            const fastStart = start - jitterMs - tempoJitterMs * anchorTimeFraction;
            const fastDur = Math.max(8, durationMs - tempoJitterMs);
            const slowStart = start + jitterMs + tempoJitterMs * anchorTimeFraction;
            const slowDur = durationMs + tempoJitterMs;
            const segs = 20;
            const leftPts = Array.from({ length: segs + 1 }, (_, i) => {
                const u = i / segs;
                return `${i === 0 ? 'M' : 'L'} ${x(fastStart + u * fastDur).toFixed(2)} ${(100 * (1 - evalCurve(activeCurve, u))).toFixed(2)}`;
            }).join(' ');
            const rightPts = Array.from({ length: segs + 1 }, (_, i) => {
                const u = 1 - i / segs;
                return `L ${x(slowStart + u * slowDur).toFixed(2)} ${(100 * (1 - evalCurve(activeCurve, u))).toFixed(2)}`;
            }).join(' ');
            return `${leftPts} ${rightPts} Z`;
        })()
        : '';
    const anchor = `${ms(correctionMs)} ms`;
    const variationSummary = variation
        ? ` Humanization is on (${variation.distribution === 'uniform' ? 'uniform' : 'Gaussian'}, ±${ms(jitterMs)} ms timing, ±${ms(tempoJitterMs)} ms tempo, ${ms(driftMin)}–${ms(driftMax)}% X wobble).`
        : ' Horizontal output stays centered during the assisted stroke.';
    const transitionSummary = hasHumanTransitions
        ? ` smoothly with a ${returnDecayMs} ms spring-back decay.`
        : '.';
    const description = `${automaticDown ? `The shot input sends the right stick down${downRampMs > 0 ? ` over a ${downRampMs} ms eased ramp` : ''}. The hold varies with the meter.` : 'The physical stick supplies the initial down hold.'} The ${curveLabel.toLowerCase()} upstroke takes ${ms(durationMs)} ms. The release point is ${anchor} relative to the delay-compensated meter target. The stick holds full up for ${ms(fullUpHoldMs)} ms and returns to center${transitionSummary}${variationSummary}`;
    const [playing, setPlaying] = useState(false);
    const [animTime, setAnimTime] = useState(null);
    const [scrubTime, setScrubTime] = useState(null);
    useEffect(() => {
        setPlaying(false);
        setAnimTime(null);
        setScrubTime(null);
    }, [durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, activeCurve, automaticDown, correctionMs]);
    useEffect(() => {
        if (!playing) {
            setAnimTime(null);
            return;
        }
        const leadWait = automaticDown ? 32 : 0;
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
        if (automaticDown && downRampMs > 0 && t < first) {
            const leadStart = first - 32;
            const u = Math.max(0, Math.min(1, (t - leadStart) / downRampMs));
            return -evalCurve(downCurve, u);
        }
        if (t < start)
            return -1;
        if (t <= up) {
            const u = Math.max(0, Math.min(1, (t - start) / durationMs));
            const s = evalCurve(activeCurve, u);
            return -1 + 2 * s;
        }
        if (t <= neutral)
            return 1;
        if (returnDecayMs > 0 && t <= settled) {
            return evaluateReturnDecay((t - neutral) / returnDecayMs);
        }
        return 0;
    }
    function evalStickX(t) {
        if (previewDriftFrac <= 0)
            return 0;
        if (automaticDown && downRampMs > 0 && t < first) {
            const leadStart = first - 32;
            const u = Math.max(0, Math.min(1, (t - leadStart) / downRampMs));
            return previewDriftFrac * 0.35 * evalCurve(downCurve, u);
        }
        if (t < start)
            return previewDriftFrac * 0.35;
        if (t <= up) {
            const u = Math.max(0, Math.min(1, (t - start) / durationMs));
            return previewDriftFrac * (0.35 * (1 - u) + 0.28 * u + Math.sin(Math.PI * u));
        }
        if (t <= neutral)
            return previewDriftFrac * 0.28;
        if (returnDecayMs > 0 && t <= settled) {
            return previewDriftFrac * 0.28 * evaluateReturnDecay((t - neutral) / returnDecayMs);
        }
        return 0;
    }
    function phaseLabel(t) {
        if (t < first && automaticDown) {
            if (downRampMs > 0 && t < first - 32 + downRampMs)
                return 'Downstroke ramp';
            return 'Waiting for meter';
        }
        if (t < start)
            return automaticDown ? 'Down hold' : 'Physical stick';
        if (t <= up)
            return Math.abs(t - correctionMs) <= 2.5 ? 'Release target' : 'Upstroke';
        if (t <= neutral)
            return 'Full-up hold';
        if (returnDecayMs > 0 && t <= settled)
            return 'Spring return';
        return 'Centered';
    }
    const activeTime = animTime ?? scrubTime ?? correctionMs;
    const activeY = evalStickY(activeTime);
    const activeX = evalStickX(activeTime);
    const activePctY = Math.round(activeY * 100);
    const activePctX = Math.round(activeX * 100);
    const activeText = previewDriftFrac > 0
        ? `X ${activePctX >= 0 ? '+' : ''}${activePctX}% · Y ${activePctY >= 0 ? '+' : ''}${activePctY}%`
        : activePctY === 0 ? 'Centered (0%)' : activePctY > 0 ? `+${activePctY}% Up` : `${activePctY}% Down`;
    const thumbPxY = -activeY * 28;
    const thumbPxX = activeX * 140; // Exaggerate subtly on the small dial so 2–8% wobble is clearly visible.
    const upstrokeWidth = Math.max(0, x(up) - x(start));
    const holdWidth = Math.max(0, x(neutral) - x(up));
    const cursorVisible = animTime !== null || scrubTime !== null;
    const cursorInTimed = activeTime >= first && activeTime <= last;
    const dialArcPath = previewDriftFrac > 0
        ? Array.from({ length: 21 }, (_, i) => {
            const u = i / 20;
            const t = start + u * durationMs;
            const cx = 46 + evalStickX(t) * 140;
            const cy = 46 - evalStickY(t) * 28;
            return `${i === 0 ? 'M' : 'L'} ${cx.toFixed(1)} ${cy.toFixed(1)}`;
        }).join(' ')
        : '';
    return React.createElement(Card, { title: "Auto-green stick trajectory" },
        React.createElement("figure", { className: "nba-stick-graph" },
            React.createElement("div", { className: "nba-stick-key" },
                React.createElement("div", { className: "nba-stick-meta" },
                    React.createElement(Badge, { tone: "neutral" },
                        curveLabel,
                        " \u00B7 ",
                        automaticDown ? 'Auto down' : 'Physical stick'),
                    variation && (React.createElement(Badge, { tone: "warning" },
                        variation.distribution === 'uniform' ? 'Uniform' : 'Gaussian',
                        " \u00B7 \u00B1",
                        ms(jitterMs),
                        " ms")),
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
                    variation && driftMax > 0 && (React.createElement("span", { className: "nba-stick-chip" },
                        "X wobble ",
                        React.createElement("strong", null,
                            ms(driftMin),
                            "\u2013",
                            ms(driftMax),
                            "%"))),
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
                                    React.createElement("path", { className: "nba-stick-curve", vectorEffect: "non-scaling-stroke", d: leadDownPath }),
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
                                    React.createElement("path", { className: "nba-stick-area", d: areaPath }),
                                    envelopePath && React.createElement("path", { className: "nba-stick-envelope", vectorEffect: "non-scaling-stroke", d: envelopePath })),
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
                        dialArcPath && (React.createElement("svg", { className: "nba-stick-dial-svg", viewBox: "0 0 92 92" },
                            React.createElement("path", { className: "nba-stick-dial-arc", d: dialArcPath }))),
                        React.createElement("span", { className: "nba-stick-pad-plus" }, "+"),
                        React.createElement("span", { className: "nba-stick-pad-minus" }, "\u2212"),
                        React.createElement("div", { className: "nba-stick-dial-trail", style: {
                                height: `${Math.abs(thumbPxY)}px`,
                                top: activeY >= 0 ? `${46 - Math.abs(thumbPxY)}px` : '46px',
                            } }),
                        React.createElement("div", { className: "nba-stick-dial-head", style: { transform: `translate(${thumbPxX}px, ${thumbPxY}px)` } })),
                    React.createElement("div", { className: "nba-stick-dial-readout" },
                        React.createElement("strong", null, phaseLabel(activeTime)),
                        React.createElement("span", null, activeText))))));
}
const INV_SQRT_2PI = 1 / Math.sqrt(2 * Math.PI);
function normalPdf(x, mean, sigma) {
    if (sigma <= 1e-9)
        return 0;
    const z = (x - mean) / sigma;
    return (INV_SQRT_2PI / sigma) * Math.exp(-0.5 * z * z);
}
/** Matches ControllerOutputArbiter.cs jitter sampling distribution verbatim. */
export function jitterPdf(x, distribution, timingJitterMs, fatTailProbability, contextScale = 1) {
    const j = Math.max(0, timingJitterMs);
    if (j <= 1e-9)
        return 0;
    if (distribution === 'uniform') {
        return Math.abs(x) <= j ? 1 / (2 * j) : 0;
    }
    const sigma = (j / 2) * Math.max(0.5, contextScale);
    const pTail = Math.max(0, Math.min(0.25, fatTailProbability));
    return (1 - pTail) * normalPdf(x, 0, sigma) + pTail * normalPdf(x, 0.35 * sigma, 1.85 * sigma);
}
function mulberry32(seed) {
    let a = seed >>> 0;
    return () => {
        a = (a + 0x6D2B79F5) >>> 0;
        let t = Math.imul(a ^ (a >>> 15), 1 | a);
        t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
        return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
}
export function simulateJitterHistogram(distribution, timingJitterMs, fatTailProbability, span, binCount = 25, samples = 240) {
    const rangeMin = -span;
    const rangeMax = span;
    const width = (rangeMax - rangeMin) / binCount;
    const bins = Array.from({ length: binCount }, (_, i) => {
        const lo = rangeMin + i * width;
        const hi = lo + width;
        const center = (lo + hi) * 0.5;
        return {
            lo,
            hi,
            center,
            count: 0,
            isOutlier: timingJitterMs > 0 && Math.abs(center) > timingJitterMs * 1.15,
        };
    });
    if (timingJitterMs <= 1e-9)
        return bins;
    const rng = mulberry32(distribution === 'uniform' ? 1337 : 4207);
    const nextNormal = () => {
        const u1 = Math.max(1e-9, rng());
        const u2 = rng();
        return Math.sqrt(-2 * Math.log(u1)) * Math.cos(2 * Math.PI * u2);
    };
    const pTail = Math.max(0, Math.min(0.25, fatTailProbability));
    const cap = Math.min(30, Math.max(timingJitterMs * 2.5, timingJitterMs + 4));
    for (let i = 0; i < samples; i++) {
        let val;
        if (distribution === 'uniform') {
            val = (rng() * 2 - 1) * timingJitterMs;
        }
        else {
            const z = nextNormal();
            let sigma = timingJitterMs / 2;
            const fatTail = pTail > 0 && rng() < pTail;
            if (fatTail)
                sigma *= 1.85;
            const bias = fatTail ? 0.35 * (timingJitterMs / 2) : 0;
            val = Math.max(-cap, Math.min(cap, z * sigma + bias));
        }
        const idx = Math.max(0, Math.min(binCount - 1, Math.floor((val - rangeMin) / width)));
        bins[idx].count++;
    }
    return bins;
}
const fmtMs = (value) => {
    if (!Number.isFinite(value))
        return '0';
    const rounded = Number(value.toFixed(1));
    return rounded === 0 ? '0' : String(rounded).replace('-', '−');
};
export function HumanizationPreview(props) {
    const curve = props.strokeCurve || 'linear';
    const curveLabel = curveLabels[curve] ?? 'Linear';
    const anchor = Number.isFinite(props.anchorFraction) ? Math.max(0, Math.min(1, props.anchorFraction)) : 0.85;
    const enabled = !!props.humanizationEnabled;
    const distribution = props.jitterDistribution === 'uniform' ? 'uniform' : 'gaussian';
    const jitter = Number.isFinite(props.timingJitterMs) ? Math.max(0, props.timingJitterMs) : 0;
    const fatTail = distribution === 'gaussian' && Number.isFinite(props.fatTailProbability)
        ? Math.max(0, Math.min(0.25, props.fatTailProbability))
        : 0;
    const tremor = enabled && Number.isFinite(props.microTremorPercent) ? Math.max(0, props.microTremorPercent) : 0;
    const contextDrift = enabled && Number.isFinite(props.contextualDrift) ? Math.max(0, Math.min(1, props.contextualDrift)) : 0;
    const cpJitter = enabled && Number.isFinite(props.controlPointJitter) ? Math.max(0, Math.min(0.35, props.controlPointJitter)) : 0;
    const holdMin = Number.isFinite(props.endHoldMinMs) ? Math.max(0, props.endHoldMinMs) : 0;
    const holdMax = Number.isFinite(props.endHoldMaxMs) ? Math.max(0, props.endHoldMaxMs) : 0;
    const hasHoldSpread = enabled && holdMax > holdMin && holdMax >= 2;
    const recorded = enabled && props.useRecordedFlicks && Array.isArray(props.recordedFlicks) ? props.recordedFlicks : [];
    // Shared SVG geometry (wide viewBox keeps 14px guardrail labels crisp and proportional)
    const W = 460, H = 240;
    const padL = 50, padR = 18, padT = 18, padB = 34;
    const plotW = W - padL - padR;
    const plotH = H - padT - padB;
    const plotBottom = padT + plotH;
    const cSteps = 60;
    const cx = (u) => padL + u * plotW;
    const cyPos = (y) => plotBottom - y * plotH;
    const maxVelScale = 3.2;
    const cyVel = (v) => plotBottom - Math.min(maxVelScale, Math.max(0, v)) / maxVelScale * plotH;
    const curvePts = [];
    const velPts = [];
    const tremorPts = [];
    let peakVel = 0;
    const tremorRng = mulberry32(9001);
    // Deterministic Ornstein-Uhlenbeck damped random walk matching Studio's runtime correlation.
    const phi = Math.exp(-1.5 / 10.0);
    const ouSigma = Math.sqrt(Math.max(0, 1 - phi * phi));
    let ouState = 0;
    for (let i = 0; i <= cSteps; i++) {
        const u = i / cSteps;
        const y = evaluateStrokeCurve(curve, u);
        const v = evaluateCurveVelocity(curve, u);
        if (v > peakVel)
            peakVel = v;
        const px = cx(u).toFixed(1);
        const py = cyPos(y).toFixed(1);
        curvePts.push(`${i === 0 ? 'M' : 'L'} ${px} ${py}`);
        velPts.push(`${i === 0 ? 'M' : 'L'} ${px} ${cyVel(v).toFixed(1)}`);
        if (tremor > 0) {
            const z = Math.sqrt(-2 * Math.log(Math.max(1e-9, tremorRng()))) * Math.cos(2 * Math.PI * tremorRng());
            ouState = Math.max(-1.25, Math.min(1.25, phi * ouState + ouSigma * z * 0.48));
            const env = Math.sin(Math.PI * u);
            const offset = (i === 0 || i === cSteps) ? 0 : ouState * (tremor / 100) * 1.8 * env;
            const ty = Math.max(0, Math.min(1, y + offset));
            tremorPts.push(`${i === 0 ? 'M' : 'L'} ${px} ${cyPos(ty).toFixed(1)}`);
        }
    }
    const curvePath = curvePts.join(' ');
    const velLinePath = velPts.join(' ');
    const velAreaPath = `${velLinePath} L ${cx(1).toFixed(1)} ${plotBottom} L ${cx(0).toFixed(1)} ${plotBottom} Z`;
    const anchorU = invertStrokeCurve(curve, anchor);
    const anchorX = cx(anchorU);
    const anchorY = cyPos(anchor);
    const tremorPath = tremorPts.join(' ');
    const envelopePaths = [];
    if (cpJitter > 0 && curve !== 'linear') {
        const [bp1x, bp1y, bp2x, bp2y] = canonicalBezier(curve);
        for (const shift of [-cpJitter * 0.65, cpJitter * 0.65]) {
            const p1x = Math.max(0.08, Math.min(0.85, bp1x + shift));
            const p2x = Math.max(0.10, Math.min(0.92, bp2x + shift));
            const p1y = Math.max(0, Math.min(0.35, bp1y + cpJitter * 0.14));
            const p2y = Math.max(0.65, Math.min(1, bp2y - cpJitter * 0.14));
            const pts = [];
            for (let i = 0; i <= 40; i++) {
                const u = i / 40;
                const y = evalCubicBezier(u, p1x, p2x, p1y, p2y);
                pts.push(`${i === 0 ? 'M' : 'L'} ${cx(u).toFixed(1)} ${cyPos(y).toFixed(1)}`);
            }
            envelopePaths.push(pts.join(' '));
        }
    }
    const templatePaths = recorded.slice(0, 8).map(tpl => {
        const pts = [];
        for (let i = 0; i <= 32; i++) {
            const u = i / 32;
            pts.push(`${i === 0 ? 'M' : 'L'} ${cx(u).toFixed(1)} ${cyPos(evaluateTemplate(tpl, u)).toFixed(1)}`);
        }
        return pts.join(' ');
    });
    const baseSpan = jitter > 0 ? Math.max(6, Math.ceil(jitter * 2.2)) : 6;
    const span = Math.min(30, baseSpan);
    const binCount = 25;
    const binW = (2 * span) / binCount;
    const jx = (val) => padL + ((val + span) / (2 * span)) * plotW;
    const isActive = enabled && jitter > 0;
    const bins = isActive ? simulateJitterHistogram(distribution, jitter, fatTail, span, binCount, 240) : [];
    const otherDist = distribution === 'gaussian' ? 'uniform' : 'gaussian';
    const pdfSteps = 120;
    const activePdfRaw = [];
    const ghostPdfRaw = [];
    const contextPdfRaw = [];
    let maxDensity = 0.05;
    const effectiveJ = jitter > 0 ? jitter : 3;
    for (let i = 0; i <= pdfSteps; i++) {
        const val = -span + (i / pdfSteps) * (2 * span);
        const dActive = jitterPdf(val, distribution, effectiveJ, fatTail, 1);
        const dGhost = jitterPdf(val, otherDist, effectiveJ, distribution === 'uniform' ? 0.05 : 0, 1);
        if (dActive > maxDensity)
            maxDensity = dActive;
        if (dGhost > maxDensity)
            maxDensity = dGhost;
        activePdfRaw.push({ x: val, d: dActive });
        ghostPdfRaw.push({ x: val, d: dGhost });
        if (isActive && distribution === 'gaussian' && contextDrift > 0) {
            const dCtx = jitterPdf(val, 'gaussian', effectiveJ, fatTail, 1 + 0.40 * contextDrift);
            if (dCtx > maxDensity)
                maxDensity = dCtx;
            contextPdfRaw.push({ x: val, d: dCtx });
        }
    }
    if (isActive) {
        for (const bin of bins) {
            const barDensity = bin.count / (240 * binW);
            if (barDensity > maxDensity)
                maxDensity = barDensity;
        }
    }
    const yScale = maxDensity * 1.15;
    const jy = (density) => plotBottom - (density / yScale) * plotH;
    const toStepPath = (pts) => pts.map((p, i) => `${i === 0 ? 'M' : 'L'} ${jx(p.x).toFixed(1)} ${jy(p.d).toFixed(1)}`).join(' ');
    const activePdfPath = toStepPath(activePdfRaw);
    const ghostPdfPath = toStepPath(ghostPdfRaw);
    const contextPdfPath = contextPdfRaw.length > 0 ? toStepPath(contextPdfRaw) : '';
    const jitterTicks = [-span, -span * 0.5, 0, span * 0.5, span];
    const curveAria = `${curveLabel} stroke easing curve, peak velocity ${peakVel.toFixed(2)} times linear speed${tremor > 0 ? `, micro-tremor ±${tremor.toFixed(1)}%` : ''}.`;
    const jitterAria = !isActive
        ? 'Humanization off or timing jitter 0 ms. Every shot uses identical 0 ms timing.'
        : `${distribution === 'uniform' ? 'Uniform flat' : 'Gaussian bell'} jitter distribution at ±${fmtMs(jitter)} ms${fatTail > 0 ? ` with ${Math.round(fatTail * 100)}% fat-tail outlier chance` : ''}.`;
    return (React.createElement("div", { className: "nba-humanization-preview", role: "group", "aria-label": "Live curve easing and jitter distribution preview" },
        React.createElement("div", { className: "nba-hprev-panel" },
            React.createElement("div", { className: "nba-hprev-head" },
                React.createElement("div", { className: "nba-hprev-title" },
                    React.createElement("span", null, "Stick curve & velocity"),
                    React.createElement(Badge, { tone: "neutral" }, recorded.length > 0 ? `Recorded replay · ${recorded.length} ${recorded.length === 1 ? 'flick' : 'flicks'}` : curveLabel)),
                React.createElement("span", { className: "nba-hprev-readout" },
                    "Peak ",
                    peakVel.toFixed(2),
                    "\u00D7",
                    tremor > 0 ? ` · ±${tremor.toFixed(1)}% tremor` : '',
                    hasHoldSpread ? ` · Hold ${Math.round(holdMin)}–${Math.round(holdMax)} ms` : '')),
            React.createElement("svg", { className: "nba-hprev-svg", viewBox: `0 0 ${W} ${H}`, role: "img", "aria-label": curveAria, "data-testid": "humanization-curve-svg", "data-curve": curve },
                [0, 0.25, 0.5, 0.75, 1].map(f => (React.createElement("line", { key: f, className: "nba-hprev-grid", x1: padL, x2: W - padR, y1: cyPos(f), y2: cyPos(f) }))),
                React.createElement("line", { className: "nba-hprev-axis", x1: padL, x2: W - padR, y1: plotBottom, y2: plotBottom }),
                React.createElement("line", { className: "nba-hprev-axis", x1: padL, x2: padL, y1: padT, y2: plotBottom }),
                curve !== 'linear' && (React.createElement("line", { className: "nba-hprev-ref", x1: cx(0), y1: cyPos(0), x2: cx(1), y2: cyPos(1) })),
                React.createElement("path", { className: "nba-hprev-vel-area", d: velAreaPath }),
                React.createElement("path", { className: "nba-hprev-vel-line", d: velLinePath }),
                envelopePaths.map((d, i) => (React.createElement("path", { key: `env-${i}`, className: "nba-hprev-envelope", d: d }))),
                templatePaths.map((d, i) => (React.createElement("path", { key: `tpl-${i}`, className: "nba-hprev-template", d: d }))),
                React.createElement("path", { className: "nba-hprev-curve", "data-testid": "humanization-curve-path", d: curvePath }),
                tremorPath && React.createElement("path", { className: "nba-hprev-tremor", d: tremorPath }),
                React.createElement("circle", { className: "nba-hprev-anchor", cx: anchorX, cy: anchorY, r: 4.5 }),
                React.createElement("text", { className: "nba-hprev-label", x: padL - 5, y: cyPos(1) + 4, textAnchor: "end" }, "+100"),
                React.createElement("text", { className: "nba-hprev-label", x: padL - 5, y: cyPos(0.5) + 4, textAnchor: "end" }, "0"),
                React.createElement("text", { className: "nba-hprev-label", x: padL - 5, y: cyPos(0) + 4, textAnchor: "end" }, "\u2212100"),
                React.createElement("text", { className: "nba-hprev-label", x: cx(0), y: H - 8, textAnchor: "start" }, "0%"),
                React.createElement("text", { className: "nba-hprev-label", x: cx(0.5), y: H - 8, textAnchor: "middle" }, "50%"),
                React.createElement("text", { className: "nba-hprev-label", x: cx(1), y: H - 8, textAnchor: "end" }, "100% time")),
            React.createElement("div", { className: "nba-hprev-legend" },
                React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-curve", "aria-hidden": "true" }),
                    "Position"),
                React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-vel", "aria-hidden": "true" }),
                    "Velocity (dy/dt)"),
                curve !== 'linear' && React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-ref", "aria-hidden": "true" }),
                    "Linear ref"),
                tremor > 0 && React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-tremor", "aria-hidden": "true" }),
                    "Tremor"))),
        React.createElement("div", { className: "nba-hprev-panel" },
            React.createElement("div", { className: "nba-hprev-head" },
                React.createElement("div", { className: "nba-hprev-title" },
                    React.createElement("span", null, "Jitter distribution"),
                    React.createElement(Badge, { tone: isActive ? (distribution === 'gaussian' ? 'neutral' : 'warning') : 'neutral' }, !isActive ? 'Off (0 ms)' : distribution === 'uniform' ? 'Uniform flat' : 'Gaussian bell')),
                React.createElement("span", { className: "nba-hprev-readout" }, !isActive
                    ? 'Identical 0 ms'
                    : `±${fmtMs(jitter)} ms${fatTail > 0 ? ` · +${Math.round(fatTail * 100)}% tail` : ''}`)),
            React.createElement("svg", { className: "nba-hprev-svg", viewBox: `0 0 ${W} ${H}`, role: "img", "aria-label": jitterAria, "data-testid": "humanization-jitter-svg", "data-distribution": isActive ? distribution : 'off' },
                [0.25, 0.5, 0.75, 1].map(f => (React.createElement("line", { key: f, className: "nba-hprev-grid", x1: padL, x2: W - padR, y1: plotBottom - f * plotH, y2: plotBottom - f * plotH }))),
                React.createElement("line", { className: "nba-hprev-axis", x1: padL, x2: W - padR, y1: plotBottom, y2: plotBottom }),
                jitter > 0 && (React.createElement(React.Fragment, null,
                    React.createElement("line", { className: "nba-hprev-ref", x1: jx(-jitter), x2: jx(-jitter), y1: padT, y2: plotBottom }),
                    React.createElement("line", { className: "nba-hprev-ref", x1: jx(jitter), x2: jx(jitter), y1: padT, y2: plotBottom }))),
                React.createElement("line", { className: "nba-hprev-zero", x1: jx(0), x2: jx(0), y1: padT, y2: plotBottom }),
                !isActive ? (React.createElement(React.Fragment, null,
                    React.createElement("path", { className: "nba-hprev-ghost", d: activePdfPath }),
                    React.createElement("rect", { className: "nba-hprev-bar-spike", x: jx(0) - 4, y: padT + 8, width: 8, height: plotBottom - (padT + 8), rx: 2 }),
                    React.createElement("text", { className: "nba-hprev-off-note", x: jx(0), y: padT + 22, textAnchor: "middle" }, "Turn on humanization to spread shots"))) : (React.createElement(React.Fragment, null,
                    React.createElement("path", { className: "nba-hprev-ghost", d: ghostPdfPath }),
                    bins.map((bin, i) => {
                        if (bin.count <= 0)
                            return null;
                        const x1 = jx(bin.lo) + 0.8;
                        const x2 = jx(bin.hi) - 0.8;
                        const density = bin.count / (240 * binW);
                        const top = jy(density);
                        return (React.createElement("rect", { key: i, className: bin.isOutlier ? 'nba-hprev-bar-tail' : 'nba-hprev-bar', x: x1, y: top, width: Math.max(1.5, x2 - x1), height: Math.max(1, plotBottom - top), rx: 1 }));
                    }),
                    contextPdfPath && React.createElement("path", { className: "nba-hprev-context", d: contextPdfPath }),
                    React.createElement("path", { className: "nba-hprev-pdf", "data-testid": "humanization-jitter-pdf", d: activePdfPath }))),
                jitterTicks.map((t, i) => (React.createElement("text", { key: i, className: "nba-hprev-label", x: jx(t), y: H - 8, textAnchor: i === 0 ? 'start' : i === jitterTicks.length - 1 ? 'end' : 'middle' },
                    t === 0 ? '0' : `${t > 0 ? '+' : ''}${fmtMs(t)}`,
                    i === jitterTicks.length - 1 ? ' ms' : '')))),
            React.createElement("div", { className: "nba-hprev-legend" }, !isActive ? (React.createElement(React.Fragment, null,
                React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-curve", "aria-hidden": "true" }),
                    "0 ms spike (off)"),
                React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-ref", "aria-hidden": "true" }),
                    distribution === 'uniform' ? 'Uniform preview' : 'Gaussian preview'))) : (React.createElement(React.Fragment, null,
                React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-curve", "aria-hidden": "true" }),
                    distribution === 'uniform' ? 'Uniform PDF' : 'Gaussian PDF'),
                React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-ref", "aria-hidden": "true" }),
                    distribution === 'uniform' ? 'Gaussian compare' : 'Uniform compare'),
                fatTail > 0 && React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-tail", "aria-hidden": "true" }),
                    "Outliers"),
                contextPdfPath && React.createElement("span", null,
                    React.createElement("i", { className: "nba-hprev-swatch-ctx", "aria-hidden": "true" }),
                    "High load")))))));
}
