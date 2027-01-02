import { React, useState, useEffect, Button, Card, Disclosure, Field, Input, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText } from './host.js';
import { ShotDistribution } from './ShotDistribution.js';
import { HistoryAnalytics } from './HistoryAnalytics.js';
import { graded, green, clean, historyEnabled, identity, reportedFields, attempts, useRead, verify, eq, combine, percentage, counts } from './History.js';
import { initialConfig, initialTiming, meterArguments, findGameMode } from './ShotProfile.js';
export const finite = (n) => typeof n === 'number' && Number.isFinite(n);
export const ms = (n) => finite(n) ? n.toFixed(2) + ' ms' : '—';
export const stamp = (s) => Date.parse(s.timestampUtc) || 0;
export const date = (s) => stamp(s) ? new Date(stamp(s)).toLocaleString() : 'Unknown date';
export const session = (s) => s.sessionId ?? (s.runId ? String(s.runId) + '/' + (s.sessionGeneration ?? '') : 'Unknown session');
export const modeName = (s) => findGameMode(s.gameMode)?.label || 'Unclassified';
export const ping = (s) => s.pingMs ?? s.streamTelemetry?.latest?.pingMs ?? s.streamTelemetry?.direct?.rttMs;
export { graded, green, clean } from './History.js';
export function rate(shots) {
    const valid = shots.filter(graded);
    return valid.length ? Math.round(valid.filter(green).length * 100 / valid.length) + '%' : '—';
}
export function group(shots, key) {
    const grouped = new Map();
    for (const shot of shots) {
        const k = key(shot) || 'Unknown';
        if (!grouped.has(k))
            grouped.set(k, []);
        grouped.get(k).push(shot);
    }
    return [...grouped.entries()];
}
export function unify(entries) {
    const ids = new Set();
    return entries.filter(s => {
        if (!s || s.manualReview || (!s.timing && !s.cancellationReason && !s.message))
            return false;
        const key = identity(s);
        if (ids.has(key))
            return false;
        ids.add(key);
        return true;
    }).sort((a, b) => stamp(b) - stamp(a) || (b.sequence ?? Number.MAX_SAFE_INTEGER) - (a.sequence ?? Number.MAX_SAFE_INTEGER));
}
export function useShots(props, where, limit = 50) {
    const s = props.status ?? props.state?.status ?? {};
    const query = { table: attempts, where, fields: reportedFields, limit };
    const read = useRead(props, JSON.stringify(query), async (command) => verify(await command('historyPage', { ...query, group: 'recentShots' })));
    const [more, setMore] = useState();
    const [busy, setBusy] = useState(false);
    const [error, warn] = useState('');
    const page = read.data, current = more && more.page === page ? more : null;
    const next = current ? current.after : page?.next;
    const shots = React.useMemo(() => {
        const live = Array.isArray(s.ocrHistory) ? s.ocrHistory : [];
        return unify([...(page?.items ?? []), ...(current?.rows ?? []), s.ocrFeedback, ...live.slice().reverse()]);
    }, [page, current, s.ocrHistory, s.ocrFeedback]);
    async function loadOlder() {
        if (!next || busy)
            return;
        setBusy(true);
        try {
            const result = verify(await props.command('historyPage', { ...query, after: next }));
            setMore({ page, rows: [...(current?.rows ?? []), ...result.items], after: result.next });
            warn('');
        }
        catch (e) {
            warn(String(e));
        }
        finally {
            setBusy(false);
        }
    }
    return { shots, error: read.error || error, refresh: read.refresh, next, loadOlder, busy };
}
export function recommend(shots, axis) {
    const scores = { early: 1, slightlyEarly: .5, late: -1, slightlyLate: -.5, fast: 1, slightlyFast: .5, slow: -1, slightlySlow: -.5, excellent: 0 };
    const sample = shots.filter(clean).map(s => scores[s[axis]]).filter(finite);
    if (!sample.length)
        return { change: 0, count: 0, confidence: 0 };
    const mean = sample.reduce((a, b) => a + b, 0) / sample.length;
    const variance = sample.reduce((a, b) => a + (b - mean) ** 2, 0) / sample.length;
    // A bounded first step, not a claim that an ordinal grade measures milliseconds.
    const confidence = Math.round(100 * Math.min(1, sample.length / 10) * (1 - Math.sqrt(variance)));
    return { change: Math.round(mean * (axis === 'timing' ? 4 : 2) * 10) / 10, count: sample.length, confidence };
}
export function download(name, content, type = 'application/json') {
    const url = URL.createObjectURL(new Blob([content], { type }));
    const a = document.createElement('a');
    a.href = url;
    a.download = name;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 30000);
}
export function csv(shots) {
    const keys = ['timestampUtc', 'profileName', 'profileId', 'gameMode', 'venue', 'teamSize', 'configurationKey', 'runId', 'sessionGeneration', 'receiptId',
        'timing', 'tempo', 'coverage', 'distance', 'pingMs', 'pingSource', 'streamJitterMs', 'streamDecodeMs', 'streamDelayAdjustmentMs',
        'sessionOffsetMs', 'actualReleaseFromPressMs', 'forecastTargetFromPressMs', 'previousCorrectionMs',
        'nextCorrectionMs', 'previousTempoCorrectionMs', 'nextTempoCorrectionMs', 'feedbackEligible', 'message',
        'id', 'sequence', 'sessionId', 'shotType', 'movingAtPress', 'actionCorrectionMs', 'actionTempoCorrectionMs', 'fillSpeedPxPerMs',
        'streamJoin', 'streamInterval', 'contested', 'strokeClamped', 'usedTimingBackup', 'usedCaptureGapTiming', 'streamCanAdapt',
        'streamDelayChanging', 'cancellationReason', 'disposition', 'adjustmentMethod', 'backupReason', 'strokeDurationMs'];
    const cell = (v) => {
        const raw = String(v ?? '');
        const safe = typeof v === 'string' && /^\s*[=+@-]/.test(raw) ? "'" + raw : raw;
        return '"' + safe.replaceAll('"', '""') + '"';
    };
    return [keys.join(','), ...shots.map(s => {
            const mode = findGameMode(s.gameMode);
            const direct = s.streamTelemetry?.direct;
            const row = { ...s, venue: s.venue ?? mode?.venue ?? s.gameMode,
                teamSize: s.teamSize ?? mode?.teamSize, pingMs: ping(s),
                pingSource: s.pingSource ?? (finite(s.streamTelemetry?.latest?.pingMs) ? 'Stream telemetry' : direct?.rttSource),
                streamJitterMs: s.streamJitterMs ?? direct?.jitterMs, streamDecodeMs: s.streamDecodeMs ?? direct?.decodeMs };
            return keys.map(k => cell(row[k])).join(',');
        })].join('\r\n');
}
export function Dashboard(props) {
    const { state = {}, status, checks } = props;
    const s = status ?? state.status ?? {}, profile = state.selectedProfile, cfg = initialConfig(state.settings, state.assistance);
    const scope = combine(profile?.id ? eq('profileId', profile.id) : undefined, cfg.gameMode ? eq('gameMode', cfg.gameMode) : undefined);
    const { shots, error } = useShots(props, combine(scope, { segment: 'graded' }));
    const matching = shots.filter(r => r.profileId === profile?.id && r.gameMode === cfg.gameMode && graded(r));
    const runId = s.lastAction?.runId ?? s.ocrFeedback?.runId ?? s.ocrHistory?.at(-1)?.runId;
    const recent = matching.filter(r => runId && r.runId === runId && s.session?.running && (s.output?.sessionGeneration == null || r.sessionGeneration === s.output.sessionGeneration));
    const liveWhere = combine(scope, runId ? eq('runId', runId) : undefined);
    const sessionSummary = useRead(props, JSON.stringify([liveWhere, s.output?.sessionGeneration]), async (command) => {
        const result = verify(await command('historyAggregate', { table: attempts, group: 'currentSession', where: liveWhere,
            groupBy: 'sessionGeneration', measures: counts }));
        return result.buckets.find((b) => b.group === s.output?.sessionGeneration)?.values;
    }, !!runId && !!profile && !!s.session?.running);
    const tally = sessionSummary.data;
    const telemetry = s.streamTelemetry ?? s.lastAction?.streamTelemetry;
    return React.createElement(React.Fragment, null,
        React.createElement(Card, { title: "Session overview", description: [profile?.name, findGameMode(cfg.gameMode)?.label].filter(Boolean).join(' · ') || 'Choose a shot profile.' },
            React.createElement(MetricGrid, null,
                React.createElement(MetricTile, { label: "Assistance", value: s.output?.armed ? 'On' : 'Off' }),
                React.createElement(MetricTile, { label: "Auto-Tune", value: cfg.policy?.locked ? 'Locked' : s.output?.armed && cfg.autoOcrTiming ? 'On' : 'Off' }),
                React.createElement(MetricTile, { label: "Session greens", value: tally ? percentage(tally.green, tally.graded) : rate(recent) }),
                React.createElement(MetricTile, { label: "Graded shots", value: String(tally?.graded ?? recent.filter(graded).length) }),
                React.createElement(MetricTile, { label: "Timing", value: ms(s.ocrEffectiveTimingMs ?? state.assistance?.startingCorrectionMs ?? state.settings?.correctionMs) }),
                React.createElement(MetricTile, { label: "Tempo correction", value: ms(state.settings?.tempoCorrectionMs) }),
                React.createElement(MetricTile, { label: "Meter confidence", value: finite(s.signal?.confidence) ? Math.round(s.signal.confidence * 100) + '%' : '—' }),
                React.createElement(MetricTile, { label: "Capture", value: s.session?.sourceStale ? 'Stale' : s.session?.running ? 'Live' : 'Stopped' }),
                React.createElement(MetricTile, { label: "Stream ping", value: ms(ping({ streamTelemetry: telemetry })) })),
            React.createElement(StatusText, null, telemetry?.message || 'No live stream statistics.')),
        React.createElement(Card, { title: "Preflight", description: "Checked against the active setup. Starting assistance remains a separate action." },
            React.createElement("div", { className: "ag-checks" }, checks.map(([name, ok]) => React.createElement("span", { key: name },
                React.createElement("strong", null, ok ? 'Ready' : 'Check'),
                " \u00B7 ",
                name)))),
        React.createElement(Card, { title: "Recent results", description: "Graded shots for this profile and mode across sessions. A green requires excellent timing and, when graded, excellent tempo." },
            (error || sessionSummary.error) && React.createElement(Notice, { tone: "danger" }, error || sessionSummary.error),
            React.createElement(MetricGrid, null, [10, 25, 50].map(n => React.createElement(MetricTile, { key: n, label: 'Last ' + n, value: rate(matching.filter(graded).slice(0, n)) }))),
            matching.slice(0, 5).map((r, i) => React.createElement(StatusText, { key: i },
                date(r),
                " \u00B7 ",
                r.timing || 'Ungraded',
                " \u00B7 ",
                r.tempo || '—',
                " \u00B7 ",
                ms(r.actionCorrectionMs)))));
}
function spread(values) {
    const sample = values.filter(finite);
    if (sample.length < 2)
        return '—';
    const mean = sample.reduce((a, b) => a + b, 0) / sample.length;
    return ms(Math.sqrt(sample.reduce((a, b) => a + (b - mean) ** 2, 0) / sample.length));
}
function Trend({ rows }) {
    const days = group(rows.filter(s => stamp(s) && graded(s)), s => new Date(stamp(s)).toLocaleDateString()).slice(0, 30).reverse();
    if (days.length < 2)
        return null;
    const values = days.map(([, list]) => 100 * list.filter(green).length / list.length);
    const x = (i) => 10 + 980 * i / (days.length - 1);
    return React.createElement("div", { className: "stack" },
        React.createElement(StatusText, null,
            "Green rate \u00B7 ",
            days[0][0],
            " through ",
            days.at(-1)[0],
            " \u00B7 ",
            days.length,
            " days played"),
        React.createElement("svg", { className: "ag-trace", role: "img", "aria-label": 'Daily green rates from ' + Math.round(Math.min(...values)) + '% to ' + Math.round(Math.max(...values)) + '%', viewBox: "0 0 1000 120", preserveAspectRatio: "none" },
            React.createElement("path", { d: "M0 10h1000M0 60h1000M0 110h1000", stroke: "currentColor", opacity: ".2" }),
            React.createElement("polyline", { points: values.map((v, i) => x(i) + ',' + (110 - v)).join(' '), fill: "none", stroke: "currentColor", strokeWidth: "3" }),
            values.map((v, i) => React.createElement("circle", { key: i, cx: x(i), cy: 110 - v, r: "4", fill: "currentColor" },
                React.createElement("title", null,
                    days[i][0],
                    " \u00B7 ",
                    Math.round(v),
                    "% \u00B7 ",
                    days[i][1].length,
                    " graded")))));
}
function Breakdown({ title, rows, by }) {
    const [limit, more] = useState(12);
    const groups = group(rows, by);
    return React.createElement(Disclosure, { title: title },
        React.createElement("div", { className: "ag-scroll" },
            React.createElement("table", null,
                React.createElement("thead", null,
                    React.createElement("tr", null, ['Group', 'Graded', 'Green', 'Early', 'Late', 'Timing σ', 'Tempo σ'].map(x => React.createElement("th", { key: x }, x)))),
                React.createElement("tbody", null, groups.slice(0, limit).map(([k, list]) => {
                    const valid = list.filter(graded);
                    return React.createElement("tr", { key: k },
                        React.createElement("td", null, by === session ? date(list.at(-1)) + ' · ' + k.slice(0, 8) : k),
                        React.createElement("td", null, valid.length),
                        React.createElement("td", null, rate(valid)),
                        React.createElement("td", null, valid.filter(x => /early/i.test(x.timing)).length),
                        React.createElement("td", null, valid.filter(x => /late/i.test(x.timing)).length),
                        React.createElement("td", null, spread(valid.map(x => x.actionCorrectionMs))),
                        React.createElement("td", null, spread(valid.map(x => x.strokeDurationMs))));
                })))),
        groups.length > limit && React.createElement(Button, { onClick: () => more(limit + 25) }, "Show more groups"));
}
export function Analytics(props) {
    if (historyEnabled(props))
        return React.createElement(HistoryAnalytics, { ...props });
    return React.createElement(LiveAnalytics, { ...props });
}
function LiveAnalytics(props) {
    const { shots, error } = useShots(props);
    const reviews = (props.status?.ocrHistory ?? []).filter((s) => s.manualReview);
    const [start, from] = useState(''), [end, to] = useState(''), [profile, choose] = useState(''), [mode, venue] = useState(''), [run, select] = useState('');
    const filter = (s) => (!start || stamp(s) >= +new Date(start + 'T00:00:00')) && (!end || stamp(s) <= +new Date(end + 'T23:59:59.999')) && (!profile || s.profileId === profile) && (!mode || modeName(s) === mode);
    const all = shots.filter(filter), rows = all.filter(s => !run || session(s) === run), valid = rows.filter(graded);
    const changes = unifiedChanges([...rows, ...reviews.filter((s) => filter(s) && (!run || session(s) === run))]);
    const s = props.status ?? props.state?.status ?? {};
    return React.createElement(React.Fragment, null,
        React.createElement(Card, { title: "Shot analytics", description: "Saved history is unavailable. Showing live feedback only. Reviews and unreadable results do not count toward percentages. Timing \u03C3 shows correction spread and tempo \u03C3 shows stroke duration spread." },
            React.createElement("div", { className: "meter-game-grid" },
                React.createElement(Field, { label: "From" },
                    React.createElement(Input, { type: "date", value: start, onChange: e => { from(e.target.value); select(''); } })),
                React.createElement(Field, { label: "Through" },
                    React.createElement(Input, { type: "date", value: end, onChange: e => { to(e.target.value); select(''); } })),
                React.createElement(Field, { label: "Filter profile" },
                    React.createElement(Select, { value: profile || '*', onValueChange: v => { choose(v === '*' ? '' : v); select(''); } },
                        React.createElement(SelectOption, { value: "*" }, "All profiles"),
                        group(shots.filter(s => s.profileId), s => s.profileId).map(([id, list]) => React.createElement(SelectOption, { key: id, value: id }, list[0].profileName || id)))),
                React.createElement(Field, { label: "Filter mode" },
                    React.createElement(Select, { value: mode || '*', onValueChange: v => { venue(v === '*' ? '' : v); select(''); } },
                        React.createElement(SelectOption, { value: "*" }, "All modes"),
                        group(shots, modeName).map(([m]) => React.createElement(SelectOption, { key: m, value: m }, m)))),
                React.createElement(Field, { label: "Session" },
                    React.createElement(Select, { value: run || '*', onValueChange: v => select(v === '*' ? '' : v) },
                        React.createElement(SelectOption, { value: "*" }, "All sessions"),
                        group(all, session).map(([id, list]) => React.createElement(SelectOption, { key: id, value: id },
                            date(list.at(-1)),
                            " \u00B7 ",
                            list.length,
                            " shots"))))),
            error && React.createElement(Notice, { tone: "danger" }, error),
            React.createElement("div", { className: "button-group" },
                React.createElement(Button, { disabled: !rows.length, onClick: () => download('Auto-Green.csv', csv(rows), 'text/csv') }, "Export CSV")),
            !rows.length ? React.createElement(StatusText, null, "No shots in this selection.") : React.createElement(React.Fragment, null,
                React.createElement(MetricGrid, null,
                    React.createElement(MetricTile, { label: "Graded", value: String(valid.length) }),
                    React.createElement(MetricTile, { label: "Green rate", value: rate(rows) }),
                    React.createElement(MetricTile, { label: "Early", value: String(valid.filter(x => /early/i.test(x.timing)).length) }),
                    React.createElement(MetricTile, { label: "Late", value: String(valid.filter(x => /late/i.test(x.timing)).length) }),
                    React.createElement(MetricTile, { label: "Clean samples", value: String(rows.filter(clean).length) })),
                React.createElement(Trend, { rows: valid }),
                React.createElement(Breakdown, { title: "Daily trend", rows: rows, by: s => stamp(s) ? new Date(stamp(s)).toLocaleDateString() : 'Unknown' }),
                React.createElement(Breakdown, { title: "Session history", rows: rows, by: session }),
                React.createElement(Breakdown, { title: "By profile", rows: rows, by: s => (s.profileName || 'Unnamed') + ' · ' + (s.profileId || '').slice(0, 8) }),
                React.createElement(Breakdown, { title: "By game mode", rows: rows, by: modeName }),
                React.createElement(Breakdown, { title: "By coverage", rows: rows, by: s => s.contested ? 'Contested' : s.coverage }),
                React.createElement(Breakdown, { title: "By distance", rows: rows, by: s => s.distance }),
                React.createElement(Breakdown, { title: "By stream latency", rows: rows, by: s => finite(ping(s)) ? Math.floor(ping(s) / 10) * 10 + '–' + (Math.floor(ping(s) / 10) * 10 + 9) + ' ms' : 'Unknown' }),
                React.createElement(Disclosure, { title: "Adjustment history" },
                    changes.slice(0, 100).map((s, i) => React.createElement(StatusText, { key: i },
                        date(s),
                        " \u00B7 ",
                        s.manualReview ? 'Manual review' : 'Auto-Tune',
                        " \u00B7 ",
                        modeName(s),
                        " \u00B7 Timing ",
                        ms(s.previousCorrectionMs),
                        " \u2192 ",
                        ms(s.nextCorrectionMs),
                        " \u00B7 Tempo ",
                        ms(s.previousTempoCorrectionMs),
                        " \u2192 ",
                        ms(s.nextTempoCorrectionMs),
                        " \u00B7 ",
                        s.message)),
                    !changes.length && React.createElement(StatusText, null, "No adjustments recorded.")))),
        React.createElement(ShotDistribution, { history: s.ocrHistory, historyPath: s.ocrHistoryPath, profileId: props.state?.selectedProfile?.id, shots: rows }));
}
function unifiedChanges(shots) {
    return [...new Map(shots.filter(s => s.adjusted).map(s => [s.timestampUtc + '/' + s.receiptId, s])).values()].sort((a, b) => stamp(b) - stamp(a));
}
export function Calibration(props) {
    const { state = {}, command, status } = props;
    const s = status ?? state.status ?? {}, profile = state.selectedProfile, cfg = initialConfig(state.settings, state.assistance);
    const key = [profile?.id, cfg.gameMode, state.assistance?.key, cfg.autoOcrTiming].join('/');
    const [target, count] = useState(10), [start, begin] = useState(0), [busy, setBusy] = useState(false), [message, notify] = useState('');
    const { shots, error, refresh } = useShots(props, combine(profile?.id ? eq('profileId', profile.id) : undefined, cfg.gameMode ? eq('gameMode', cfg.gameMode) : undefined, state.assistance?.key ? eq('configurationKey', state.assistance.key) : undefined, start ? { field: 'timestampUtc', op: 'gte', value: new Date(start).toISOString() } : undefined), 100);
    useEffect(() => { begin(0); notify(''); }, [key]);
    const attempts = start ? shots.filter(x => stamp(x) >= start && x.profileId === profile?.id && x.gameMode === cfg.gameMode &&
        (!state.assistance?.key || x.configurationKey === state.assistance.key)) : [];
    const usable = attempts.filter(clean).reverse().slice(0, target);
    const timing = recommend(usable, 'timing'), tempo = recommend(usable, 'tempo');
    const baseline = cfg.baselines?.[cfg.gameMode];
    const current = state.assistance?.startingCorrectionMs ?? state.settings?.feedbackTimingCorrections?.[state.assistance?.key] ?? baseline?.timingMs ?? 0;
    const next = { timingMs: Math.min(1000, Math.max(-1000, current + timing.change)), tempoMs: Math.min(100, Math.max(-100, (baseline?.tempoMs ?? 0) + (tempo.confidence >= 50 ? tempo.change : 0))) };
    const ready = usable.length === target && timing.confidence >= 50;
    const blocked = !profile?.usesShotMeter || !cfg.gameMode || !!s.stopping || !!s.diagnosticRecording?.isRecording || busy;
    async function apply() {
        setBusy(true);
        try {
            await command('signalConfigure', { ...meterArguments({ ...cfg, baselines: { ...cfg.baselines, [cfg.gameMode]: next } }, initialTiming(state.settings)), restart: !!s.session?.running });
            begin(0);
            notify('Saved the calibration for ' + findGameMode(cfg.gameMode)?.label + '.');
        }
        catch (e) {
            notify(String(e));
        }
        finally {
            setBusy(false);
        }
    }
    return React.createElement(Card, { title: "Guided calibration", description: "Choose a profile on Shot Profile, turn on assistance on Shot Stick, and choose a mode in Game Settings. Pause Auto-Tune before collecting practice shots. Stay on this page until finished." },
        React.createElement(StatusText, null,
            profile?.name || 'No profile',
            " \u00B7 ",
            findGameMode(cfg.gameMode)?.label || 'No mode',
            " \u00B7 ",
            s.output?.armed ? 'Assistance on' : 'Assistance off',
            " \u00B7 ",
            cfg.autoOcrTiming ? 'Auto-Tune on' : 'Auto-Tune off'),
        React.createElement(Field, { label: "Practice shots" },
            React.createElement(Input, { type: "number", min: 5, max: 50, disabled: !!start, value: target, onChange: e => count(+e.target.value) })),
        React.createElement("div", { className: "button-group" }, !start ? React.createElement(Button, { variant: "primary", disabled: blocked || !s.output?.armed || cfg.autoOcrTiming || target < 5 || target > 50 || !Number.isInteger(target), onClick: () => { begin(Date.now()); notify(''); } }, "Begin calibration")
            : React.createElement(React.Fragment, null,
                React.createElement(Button, { onClick: refresh }, "Refresh samples"),
                React.createElement(Button, { disabled: busy, onClick: () => begin(0) }, "Cancel calibration"))),
        error && React.createElement(Notice, { tone: "danger" }, error),
        !!start && React.createElement(React.Fragment, null,
            React.createElement(StatusText, { live: true },
                usable.length,
                " of ",
                target,
                " clean shots \u00B7 ",
                attempts.filter(x => !clean(x)).length,
                " excluded. Use open shots with a stable stream and readable grades."),
            React.createElement(MetricGrid, null,
                React.createElement(MetricTile, { label: "Timing step", value: ms(timing.change) }),
                React.createElement(MetricTile, { label: "Timing confidence", value: timing.confidence + '%' }),
                React.createElement(MetricTile, { label: "Tempo step", value: tempo.count ? ms(tempo.change) : '—' }),
                React.createElement(MetricTile, { label: "Tempo confidence", value: tempo.count ? tempo.confidence + '%' : '—' })),
            React.createElement(StatusText, null,
                "Proposed mode baseline ",
                ms(current),
                " \u2192 ",
                ms(next.timingMs),
                ". Tempo offset ",
                ms(baseline?.tempoMs ?? 0),
                " \u2192 ",
                ms(next.tempoMs),
                ". Confidence reflects sample size and grade consistency. Each axis needs 50% confidence. Missing tempo grades leave tempo unchanged."),
            React.createElement(Button, { variant: "primary", disabled: !ready || blocked || cfg.autoOcrTiming || (!timing.change && (!tempo.change || tempo.confidence < 50)), busy: busy, onClick: () => void apply() }, "Apply calibration"),
            ready && !timing.change && (!tempo.change || tempo.confidence < 50) && React.createElement(StatusText, null, "No correction recommended.")),
        message && React.createElement(StatusText, { live: true }, message));
}
