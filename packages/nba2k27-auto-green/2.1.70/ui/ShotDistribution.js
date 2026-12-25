import { React, useEffect, useState, Button, Card, EmptyState, Field, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, } from './host.js';
const metricLabels = {
    releaseOffset: { label: 'Release timing variance', unit: 'ms' },
    timingJitter: { label: 'Applied timing jitter', unit: 'ms' },
    tempoDuration: { label: 'Upstroke duration (tempo)', unit: 'ms' },
    axisDrift: { label: 'X-axis wobble', unit: '%' },
    holdTime: { label: 'Press-to-stroke hold', unit: 'ms' },
    fillError: { label: 'Meter finish error', unit: 'ms' },
};
const fmt = (value, digits = 2) => typeof value === 'number' && Number.isFinite(value) ? value.toFixed(digits) : '—';
export function extractMetricValue(entry, metric) {
    if (!entry || typeof entry !== 'object')
        return null;
    switch (metric) {
        case 'releaseOffset': {
            const hasJitter = typeof entry.appliedTimingJitterMs === 'number' && Number.isFinite(entry.appliedTimingJitterMs);
            const hasLateness = typeof entry.anchorLatenessMs === 'number' && Number.isFinite(entry.anchorLatenessMs);
            if (!hasJitter && !hasLateness)
                return null;
            return (hasJitter ? entry.appliedTimingJitterMs : 0) + (hasLateness ? entry.anchorLatenessMs : 0);
        }
        case 'timingJitter':
            return typeof entry.appliedTimingJitterMs === 'number' && Number.isFinite(entry.appliedTimingJitterMs)
                ? entry.appliedTimingJitterMs : null;
        case 'tempoDuration':
            return typeof entry.strokeDurationMs === 'number' && Number.isFinite(entry.strokeDurationMs) && entry.strokeDurationMs > 0
                ? entry.strokeDurationMs : null;
        case 'axisDrift':
            return typeof entry.appliedAxisDrift === 'number' && Number.isFinite(entry.appliedAxisDrift)
                ? entry.appliedAxisDrift * 100 : null;
        case 'holdTime':
            return typeof entry.triggerToStrokeStartMs === 'number' && Number.isFinite(entry.triggerToStrokeStartMs) && entry.triggerToStrokeStartMs >= 0
                ? entry.triggerToStrokeStartMs : null;
        case 'fillError':
            return typeof entry.fillTravelMs === 'number' && Number.isFinite(entry.fillTravelMs)
                ? entry.fillTravelMs : null;
    }
}
function outcomeBucket(entry) {
    const t = entry?.timing;
    if (t === 'excellent')
        return 'excellent';
    if (t === 'early' || t === 'slightlyEarly')
        return 'early';
    if (t === 'late' || t === 'slightlyLate')
        return 'late';
    return 'other';
}
function percentile(sorted, p) {
    if (sorted.length === 0)
        return 0;
    const idx = (sorted.length - 1) * p;
    const lo = Math.floor(idx), hi = Math.ceil(idx);
    return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
}
function pearson(xs, ys) {
    if (xs.length < 5 || xs.length !== ys.length)
        return null;
    const n = xs.length;
    const mx = xs.reduce((a, b) => a + b, 0) / n;
    const my = ys.reduce((a, b) => a + b, 0) / n;
    let num = 0, dx2 = 0, dy2 = 0;
    for (let i = 0; i < n; i++) {
        const dx = xs[i] - mx, dy = ys[i] - my;
        num += dx * dy;
        dx2 += dx * dx;
        dy2 += dy * dy;
    }
    const denom = Math.sqrt(dx2 * dy2);
    return denom > 1e-9 ? num / denom : null;
}
export function analyzeShotDistribution(entries, metric) {
    const valid = [];
    const pairX = [], pairY = [];
    for (const entry of entries) {
        if (!entry || entry.manualReview === true || entry.outcome === 'cancelled' || entry.Outcome === 'Cancelled' || entry.Outcome === 1)
            continue;
        const value = extractMetricValue(entry, metric);
        if (value === null)
            continue;
        valid.push({ value, entry, outcome: outcomeBucket(entry) });
        const timingVal = extractMetricValue(entry, 'releaseOffset');
        const tempoVal = extractMetricValue(entry, 'tempoDuration');
        if (timingVal !== null && tempoVal !== null) {
            pairX.push(timingVal);
            pairY.push(tempoVal);
        }
    }
    const count = valid.length;
    const outcomeCounts = { excellent: 0, early: 0, late: 0, other: 0 };
    for (const item of valid)
        outcomeCounts[item.outcome]++;
    if (count === 0) {
        return {
            count: 0, mean: 0, stdDev: 0, min: 0, max: 0, excessKurtosis: 0,
            shapeLabel: 'No data', outlierCount: 0, outlierPct: 0,
            timingTempoCorr: null, lag1AutoCorr: null, outcomeCounts,
            bins: [], binWidth: 1, rangeMin: -1, rangeMax: 1, maxBinCount: 1, gaussianPoints: [],
        };
    }
    const values = valid.map(v => v.value);
    const sorted = [...values].sort((a, b) => a - b);
    const mean = values.reduce((a, b) => a + b, 0) / count;
    const m2 = values.reduce((a, x) => a + (x - mean) ** 2, 0) / count;
    const stdDev = Math.sqrt(m2);
    const m4 = values.reduce((a, x) => a + (x - mean) ** 4, 0) / count;
    const excessKurtosis = count >= 4 && m2 > 1e-12 ? (m4 / (m2 * m2)) - 3 : 0;
    const shapeLabel = count < 8 ? 'Need more shots'
        : excessKurtosis < -0.6 ? 'Flat / Uniform-like'
            : excessKurtosis > 0.5 ? 'Heavy-tailed biological'
                : 'Gaussian bell';
    const outlierCount = stdDev > 1e-9 ? values.filter(x => Math.abs(x - mean) > 2 * stdDev).length : 0;
    const outlierPct = (outlierCount / count) * 100;
    const timingTempoCorr = pearson(pairX, pairY);
    const lag1AutoCorr = count >= 6 ? pearson(values.slice(0, -1), values.slice(1)) : null;
    const min = sorted[0], max = sorted[count - 1];
    let binCount;
    let rangeMin = min, rangeMax = max;
    if (max - min < 1e-6) {
        rangeMin = min - 0.5;
        rangeMax = max + 0.5;
        binCount = 5;
    }
    else {
        const iqr = percentile(sorted, 0.75) - percentile(sorted, 0.25);
        const fdWidth = iqr > 1e-9 ? (2 * iqr) / Math.cbrt(count) : 0;
        const rawBins = fdWidth > 0 ? Math.ceil((max - min) / fdWidth) : Math.ceil(Math.log2(count) + 1);
        const clamped = Math.max(9, Math.min(23, rawBins));
        binCount = clamped % 2 === 0 ? Math.min(23, clamped + 1) : clamped;
        const pad = (max - min) * 0.04;
        rangeMin = min - pad;
        rangeMax = max + pad;
    }
    const binWidth = Math.max(1e-6, (rangeMax - rangeMin) / binCount);
    const bins = Array.from({ length: binCount }, (_, index) => {
        const lo = rangeMin + index * binWidth;
        const hi = lo + binWidth;
        const center = (lo + hi) * 0.5;
        return {
            index, lo, hi, center, count: 0, pct: 0,
            excellent: 0, early: 0, late: 0, other: 0,
            isTail: stdDev > 1e-9 && Math.abs(center - mean) > 2 * stdDev,
        };
    });
    for (const item of valid) {
        const rawIdx = Math.floor((item.value - rangeMin) / binWidth);
        const idx = Math.max(0, Math.min(binCount - 1, rawIdx));
        bins[idx].count++;
        bins[idx][item.outcome]++;
    }
    let maxBinCount = 1;
    for (const bin of bins) {
        bin.pct = (bin.count / count) * 100;
        if (bin.count > maxBinCount)
            maxBinCount = bin.count;
    }
    const gaussianPoints = [];
    if (stdDev > 1e-9) {
        const steps = 48;
        const scale = count * binWidth / (stdDev * Math.sqrt(2 * Math.PI));
        for (let i = 0; i <= steps; i++) {
            const x = rangeMin + (i / steps) * (rangeMax - rangeMin);
            const z = (x - mean) / stdDev;
            gaussianPoints.push({ x, expected: scale * Math.exp(-0.5 * z * z) });
        }
    }
    return {
        count, mean, stdDev, min, max, excessKurtosis, shapeLabel,
        outlierCount, outlierPct, timingTempoCorr, lag1AutoCorr, outcomeCounts,
        bins, binWidth, rangeMin, rangeMax, maxBinCount, gaussianPoints,
    };
}
function mergeEntries(primary, secondary) {
    const seen = new Set();
    const merged = [];
    const push = (entry) => {
        if (!entry || typeof entry !== 'object')
            return;
        const key = entry.runId != null && entry.receiptId != null
            ? `${entry.runId}:${entry.receiptId}`
            : JSON.stringify([entry.timestampUtc, entry.shotToken, entry.strokeDurationMs, entry.anchorLatenessMs]);
        if (seen.has(key))
            return;
        seen.add(key);
        merged.push(entry);
    };
    for (const e of primary)
        push(e);
    for (const e of secondary)
        push(e);
    return merged;
}
export function ShotDistribution({ history = [], historyPath, profileId, command, supportsHistoryRead }) {
    const [metric, setMetric] = useState('releaseOffset');
    const [scope, setScope] = useState('all');
    const [persisted, setPersisted] = useState([]);
    const [totalStored, setTotalStored] = useState(null);
    const [loading, setLoading] = useState(false);
    const [loadError, setLoadError] = useState('');
    const [hoveredIndex, setHoveredIndex] = useState(null);
    async function refresh() {
        if (!supportsHistoryRead)
            return;
        setLoading(true);
        setLoadError('');
        try {
            const result = await command('feedbackHistoryRead', { limit: 1500 });
            const entries = Array.isArray(result?.entries) ? result.entries : [];
            setPersisted(entries);
            setTotalStored(typeof result?.total === 'number' ? result.total : entries.length);
        }
        catch (e) {
            setLoadError(e instanceof Error ? e.message : String(e));
        }
        finally {
            setLoading(false);
        }
    }
    useEffect(() => {
        if (supportsHistoryRead)
            void refresh();
    }, [supportsHistoryRead, history?.length]);
    const liveList = Array.isArray(history) ? history : [];
    const combined = mergeEntries(persisted, liveList);
    const filtered = scope === 'session' ? liveList
        : scope === 'profile' && profileId ? combined.filter(e => !e.profileId || e.profileId === profileId)
            : combined;
    const stats = analyzeShotDistribution(filtered, metric);
    const meta = metricLabels[metric];
    const hoveredBin = hoveredIndex !== null ? stats.bins[hoveredIndex] : undefined;
    const chartW = 640, chartH = 220;
    const padL = 44, padR = 16, padT = 18, padB = 34;
    const plotW = chartW - padL - padR;
    const plotH = chartH - padT - padB;
    const span = Math.max(1e-6, stats.rangeMax - stats.rangeMin);
    const maxGauss = stats.gaussianPoints.reduce((m, p) => Math.max(m, p.expected), 0);
    const yMax = Math.max(1, stats.maxBinCount, maxGauss * 1.05);
    const xPos = (v) => padL + ((v - stats.rangeMin) / span) * plotW;
    const yPos = (c) => padT + plotH - (c / yMax) * plotH;
    const gaussPath = stats.gaussianPoints.length > 1
        ? stats.gaussianPoints.map((p, i) => `${i === 0 ? 'M' : 'L'} ${xPos(p.x).toFixed(1)} ${yPos(p.expected).toFixed(1)}`).join(' ')
        : '';
    const showUniformWarning = stats.count >= 15 && stats.excessKurtosis < -0.6;
    const showCompressedWarning = (metric === 'releaseOffset' || metric === 'timingJitter') && stats.count >= 20 && stats.stdDev < 1.0;
    const showNoOutlierWarning = stats.count >= 30 && (stats.outlierCount === 0 || stats.outcomeCounts.excellent === stats.count);
    const showUncorrelatedWarning = stats.count >= 20 && stats.timingTempoCorr !== null && Math.abs(stats.timingTempoCorr) < 0.08;
    const description = stats.count === 0
        ? 'No shot timing samples available yet.'
        : `Histogram of ${stats.count} shots for ${meta.label}. Mean ${fmt(stats.mean)} ${meta.unit}, standard deviation ${fmt(stats.stdDev)} ${meta.unit}, shape ${stats.shapeLabel}.`;
    return React.createElement(Card, { title: "Shot distribution histogram", description: "Inspect biological bell curve shape, fat-tail outliers, variance floor, and timing\u2013tempo correlation from shot logs.", actions: supportsHistoryRead ? (React.createElement(Button, { disabled: loading, busy: loading, onClick: () => void refresh() }, "Refresh logs")) : undefined },
        React.createElement("div", { className: "stack" },
            React.createElement("div", { className: "nba-hist-controls" },
                React.createElement(Field, { label: "Metric" },
                    React.createElement(Select, { value: metric, onValueChange: v => { setMetric(v); setHoveredIndex(null); } },
                        React.createElement(SelectOption, { value: "releaseOffset" }, "Release timing variance (ms)"),
                        React.createElement(SelectOption, { value: "timingJitter" }, "Applied timing jitter (ms)"),
                        React.createElement(SelectOption, { value: "tempoDuration" }, "Upstroke duration / tempo (ms)"),
                        React.createElement(SelectOption, { value: "axisDrift" }, "X-axis wobble (%)"),
                        React.createElement(SelectOption, { value: "holdTime" }, "Press-to-stroke hold (ms)"),
                        React.createElement(SelectOption, { value: "fillError" }, "Meter finish error (ms)"))),
                React.createElement(Field, { label: "Log scope" },
                    React.createElement(Select, { value: scope, onValueChange: v => { setScope(v); setHoveredIndex(null); } },
                        React.createElement(SelectOption, { value: "all" }, "All profiles"),
                        React.createElement(SelectOption, { value: "profile" }, "Current profile"),
                        React.createElement(SelectOption, { value: "session" }, "Current session")))),
            loadError && React.createElement(Notice, { tone: "danger" }, loadError),
            stats.count === 0 ? (React.createElement(EmptyState, { icon: "activity", title: "No samples for this metric yet", description: "Complete a few shots with assistance or observation active. Completed records saved to ShotFeedbackHistory.jsonl appear here automatically." })) : (React.createElement(React.Fragment, null,
                React.createElement("div", { className: "nba-hist-stage" },
                    React.createElement("div", { className: "nba-hist-head" },
                        React.createElement("span", null, hoveredBin
                            ? `${fmt(hoveredBin.lo, 1)} to ${fmt(hoveredBin.hi, 1)} ${meta.unit} · ${hoveredBin.count} shots (${fmt(hoveredBin.pct, 1)}%) · ${hoveredBin.excellent} exc / ${hoveredBin.early} early / ${hoveredBin.late} late`
                            : `Hover bars to inspect bins · Range ${fmt(stats.min, 1)} to ${fmt(stats.max, 1)} ${meta.unit}`),
                        React.createElement("span", { className: "nba-hist-legend" }, "Dashed curve: fitted Gaussian bell")),
                    React.createElement("svg", { className: "nba-hist-svg", viewBox: `0 0 ${chartW} ${chartH}`, role: "img", "aria-label": description },
                        React.createElement("line", { className: "nba-hist-gridline", x1: padL, y1: padT, x2: chartW - padR, y2: padT }),
                        React.createElement("line", { className: "nba-hist-gridline", x1: padL, y1: padT + plotH * 0.5, x2: chartW - padR, y2: padT + plotH * 0.5 }),
                        React.createElement("line", { className: "nba-hist-axisline", x1: padL, y1: padT + plotH, x2: chartW - padR, y2: padT + plotH }),
                        React.createElement("text", { className: "nba-hist-label", x: padL - 8, y: padT + 5, textAnchor: "end" }, Math.round(yMax)),
                        React.createElement("text", { className: "nba-hist-label", x: padL - 8, y: padT + plotH * 0.5 + 5, textAnchor: "end" }, Math.round(yMax * 0.5)),
                        React.createElement("text", { className: "nba-hist-label", x: padL - 8, y: padT + plotH + 5, textAnchor: "end" }, "0"),
                        stats.stdDev > 1e-9 && (React.createElement(React.Fragment, null,
                            React.createElement("line", { className: "nba-hist-sigma", x1: xPos(stats.mean - stats.stdDev), y1: padT, x2: xPos(stats.mean - stats.stdDev), y2: padT + plotH }),
                            React.createElement("line", { className: "nba-hist-sigma", x1: xPos(stats.mean + stats.stdDev), y1: padT, x2: xPos(stats.mean + stats.stdDev), y2: padT + plotH }),
                            React.createElement("line", { className: "nba-hist-mean", x1: xPos(stats.mean), y1: padT, x2: xPos(stats.mean), y2: padT + plotH }))),
                        stats.bins.map(bin => {
                            const bx = xPos(bin.lo) + 1;
                            const bw = Math.max(2, (plotW / stats.bins.length) - 2);
                            const by = yPos(bin.count);
                            const bh = Math.max(0, padT + plotH - by);
                            const active = hoveredIndex === bin.index;
                            const barClass = bin.isTail
                                ? (active ? 'nba-hist-bar nba-hist-bar-tail nba-hist-bar-active' : 'nba-hist-bar nba-hist-bar-tail')
                                : (active ? 'nba-hist-bar nba-hist-bar-active' : 'nba-hist-bar');
                            return React.createElement("g", { key: bin.index },
                                React.createElement("rect", { className: barClass, x: bx, y: by, width: bw, height: bh, rx: 2 }),
                                React.createElement("rect", { className: "nba-hist-hit", x: xPos(bin.lo), y: padT, width: plotW / stats.bins.length, height: plotH, onPointerEnter: () => setHoveredIndex(bin.index), onPointerLeave: () => setHoveredIndex(null) }));
                        }),
                        gaussPath && React.createElement("path", { className: "nba-hist-gaussian", d: gaussPath }),
                        React.createElement("text", { className: "nba-hist-label", x: padL, y: chartH - 10, textAnchor: "start" },
                            fmt(stats.rangeMin, 1),
                            " ",
                            meta.unit),
                        React.createElement("text", { className: "nba-hist-label", x: padL + plotW * 0.5, y: chartH - 10, textAnchor: "middle" },
                            "Mean ",
                            fmt(stats.mean, 1),
                            " ",
                            meta.unit),
                        React.createElement("text", { className: "nba-hist-label", x: chartW - padR, y: chartH - 10, textAnchor: "end" },
                            fmt(stats.rangeMax, 1),
                            " ",
                            meta.unit))),
                React.createElement(MetricGrid, { columns: 4 },
                    React.createElement(MetricTile, { label: "Samples", value: String(stats.count), detail: `${stats.outcomeCounts.excellent} exc · ${stats.outcomeCounts.early} early · ${stats.outcomeCounts.late} late` }),
                    React.createElement(MetricTile, { label: "Mean / Std dev", value: `${fmt(stats.mean)} ± ${fmt(stats.stdDev)}`, unit: meta.unit, detail: `Range ${fmt(stats.min, 1)} to ${fmt(stats.max, 1)}` }),
                    React.createElement(MetricTile, { label: "Distribution shape", value: stats.shapeLabel, detail: `Excess kurtosis ${stats.count >= 4 ? fmt(stats.excessKurtosis) : '—'}` }),
                    React.createElement(MetricTile, { label: "Fat-tail rate (|z|>2)", value: `${fmt(stats.outlierPct, 1)}%`, detail: `${stats.outlierCount} outliers · r=${fmt(stats.timingTempoCorr)} · lag1=${fmt(stats.lag1AutoCorr)}` })),
                showUniformWarning && (React.createElement(Notice, null,
                    "Distribution looks flat / uniform-like (excess kurtosis ",
                    fmt(stats.excessKurtosis),
                    "). Switch Jitter distribution to Gaussian bell curve to avoid hard boundary cliffs.")),
                showCompressedWarning && (React.createElement(Notice, null,
                    "Timing variance is tightly compressed (\u03C3 = ",
                    fmt(stats.stdDev),
                    " ms across ",
                    stats.count,
                    " shots). Increasing Timing jitter or Contextual drift produces a wider organic spread.")),
                showNoOutlierWarning && (React.createElement(Notice, null,
                    "No fat-tail outliers or misses observed across ",
                    stats.count,
                    " shots. Enable a small fat-tail probability for natural late spikes.")),
                showUncorrelatedWarning && (React.createElement(Notice, null,
                    "Timing and tempo appear uncorrelated (r = ",
                    fmt(stats.timingTempoCorr),
                    " across ",
                    stats.count,
                    " shots). Contextual drift couples hold timing and flick speed together with game load.")))),
            historyPath && (React.createElement(StatusText, null,
                "Log file: ",
                historyPath,
                totalStored !== null ? ` · ${totalStored} stored entries` : ''))));
}
