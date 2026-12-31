import { React, Button, Card, DataTable, Disclosure, Field, Input, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, useEffect, useRef, useState } from './host.js';
import { attempts, combine, counts, emptyFilters, eq, interval, percentage, readAll, reportedFields, unclassified, useRead, verify, where } from './History.js';
import { csv, date, download, ms } from './Performance.js';
import { findGameMode } from './ShotProfile.js';
import { ShotDistribution } from './ShotDistribution.js';
import { TimingRecommendations } from './TimingRecommendations.js';
const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
const day = { unit: 'day', timeZone };
const displayTime = (raw) => new Date(raw).toLocaleString();
const recent = (a, b) => Date.parse(b.lastUtc) - Date.parse(a.lastUtc);
const modeLabel = (id) => findGameMode(id)?.label ?? id ?? 'Unclassified';
const fields = ['profileId', 'profileName', 'gameMode', 'configurationKey', 'sessionId', 'timing', 'tempo', 'coverage', 'actionCorrectionMs',
    'shotType', 'movingAtPress', 'strokeDurationMs', 'streamJoin', 'streamInterval', 'pingMs'];
const summary = [...counts, { name: 'timingSpread', op: 'stdev', field: 'actionCorrectionMs' },
    { name: 'tempoSpread', op: 'stdev', field: 'strokeDurationMs' }];
const groupings = [
    ['day', 'Day'], ['sessionId', 'Session'], ['timing', 'Timing grade'], ['tempo', 'Tempo grade'], ['profileId', 'Profile'],
    ['gameMode', 'Game mode'], ['configurationKey', 'Configuration'], ['shotType', 'Shot type'], ['movingAtPress', 'Movement'],
    ['coverage', 'Coverage'], ['distance', 'Distance'], ['pingMs', 'Stream latency'], ['streamJoin', 'Stream coverage']
];
function caption(bucket, by) {
    if (by === 'day')
        return new Date(bucket.startUtc).toLocaleDateString();
    if (bucket.group == null)
        return 'Unclassified';
    if (by === 'sessionId')
        return displayTime(bucket.firstUtc);
    if (by === 'profileId')
        return bucket.profileName || String(bucket.group);
    if (by === 'gameMode')
        return modeLabel(String(bucket.group));
    if (by === 'movingAtPress')
        return bucket.group ? 'Moving' : 'Set';
    if (by === 'pingMs')
        return ms(bucket.group);
    return String(bucket.group);
}
async function aggregate(command, group, filter, by, measures = counts) {
    const options = by === 'day' ? { bucket: day } : by ? { groupBy: by } : {};
    return verify(await command('historyAggregate', { table: attempts, where: filter, group, measures, ...options })).buckets;
}
function Choice({ label, selected, rows, by, onChange }) {
    return React.createElement(Field, { label: label },
        React.createElement(Select, { value: selected || '*', onValueChange: v => onChange(v === '*' ? '' : v) },
            React.createElement(SelectOption, { value: "*" }, "All"),
            rows.map(b => {
                const value = String(b.group ?? unclassified);
                return React.createElement(SelectOption, { key: value, value: value },
                    caption(b, by),
                    " \u00B7 ",
                    b.values.shots,
                    " shots");
            })));
}
function Rates({ data }) {
    const v = data?.values, valid = v?.graded ?? 0, early = v?.early ?? 0, late = v?.late ?? 0, green = v?.green ?? 0;
    return React.createElement(React.Fragment, null,
        React.createElement(MetricGrid, null,
            React.createElement(MetricTile, { label: "Attempts", value: String(v?.shots ?? 0) }),
            React.createElement(MetricTile, { label: "Graded", value: String(valid) }),
            React.createElement(MetricTile, { label: "Green rate", value: percentage(green, valid), detail: valid ? '95% interval ' + interval(green, valid) : 'No graded shots' }),
            React.createElement(MetricTile, { label: "Early", value: String(early) }),
            React.createElement(MetricTile, { label: "Late", value: String(late) }),
            React.createElement(MetricTile, { label: "Timing bias", value: valid ? (early === late ? 'Balanced' : percentage(Math.abs(early - late), valid) + (early > late ? ' early' : ' late')) : '—' }),
            React.createElement(MetricTile, { label: "Clean samples", value: String(v?.clean ?? 0) })),
        React.createElement(StatusText, null, "Green rate uses graded attempts. The interval estimates sampling uncertainty. Bias is the difference between early and late counts divided by graded attempts."));
}
function Trends({ props, filter }) {
    const [by, choose] = useState('day'), [limit, more] = useState(12);
    const read = useRead(props, JSON.stringify([by, filter]), cmd => aggregate(cmd, 'trend', where(filter), by, summary));
    const rows = (read.data ?? []).slice().sort(recent);
    return React.createElement(Card, { title: "Trends and grades" },
        React.createElement(Field, { label: "Group results by" },
            React.createElement(Select, { value: by, onValueChange: v => { choose(v); more(12); } }, groupings.map(([value, name]) => React.createElement(SelectOption, { key: value, value: value }, name)))),
        read.error ? React.createElement(Notice, { tone: "danger" }, read.error) : !rows.length ? React.createElement(StatusText, null, read.data ? 'No matching results.' : 'Loading history…') :
            React.createElement(DataTable, { caption: by === 'day' ? 'Daily trend · ' + timeZone : 'Grades by ' + groupings.find(g => g[0] === by)?.[1].toLowerCase(), headers: ['Group', 'Graded', 'Green', 'Early', 'Late', 'Clean', 'Timing σ', 'Tempo σ'], rows: rows.slice(0, limit).map((b, i) => ({ key: String(i), cells: [
                        caption(b, by), b.values.graded, percentage(b.values.green ?? 0, b.values.graded ?? 0), b.values.early, b.values.late,
                        b.values.clean, ms(b.values.timingSpread), ms(b.values.tempoSpread)
                    ] })) }),
        rows.length > limit && React.createElement(Button, { onClick: () => more(limit + 25) }, "Show more groups"),
        React.createElement(StatusText, null, "Timing \u03C3 measures correction spread. Tempo \u03C3 measures stroke duration spread."));
}
function Exports({ props, filter }) {
    const [busy, working] = useState(false), [message, report] = useState('');
    const generation = useRef(0);
    useEffect(() => () => { generation.current++; }, []);
    async function exportRows(format) {
        const id = ++generation.current;
        const args = { table: attempts, where: where(filter), fields: reportedFields, group: 'shotExport' };
        working(true);
        report('');
        try {
            if (format === 'JSONL') {
                const result = verify(await props.command('historyExport', args));
                if (generation.current === id)
                    report('Exported ' + result.count + ' attempts to ' + result.fileName + '.');
            }
            else {
                const rows = await readAll(props.command, args, () => generation.current === id);
                if (generation.current !== id)
                    return;
                download('Auto-Green.csv', csv(rows), 'text/csv');
                report('Exported ' + rows.length + ' attempts.');
            }
        }
        catch (e) {
            if (generation.current === id)
                report(String(e));
        }
        finally {
            if (generation.current === id)
                working(false);
        }
    }
    return React.createElement(React.Fragment, null,
        React.createElement("div", { className: "button-group" },
            React.createElement(Button, { disabled: busy, onClick: () => void exportRows('CSV') }, "Export CSV"),
            React.createElement(Button, { disabled: busy, onClick: () => void exportRows('JSONL') }, "Export JSONL")),
        React.createElement(StatusText, { live: true }, busy ? 'Exporting the complete selection…' : message));
}
function Evidence({ props, id }) {
    const [hint, notify] = useState('');
    const read = useRead(props, id, async (cmd) => {
        const detail = verify(await cmd('historyDetail', { table: attempts, id }));
        const evidence = verify(await cmd('historyEvidence', { id }));
        return { detail, items: evidence.items };
    });
    async function open(e) {
        try {
            const result = verify(await props.command('historyEvidenceOpen', { evidenceId: e.evidenceId, as: e.kind === 'shotClip' ? 'player' : 'folder' }));
            notify(result.opened ? 'Opened recording.' : 'Evidence is ' + result.availability + '.');
        }
        catch {
            notify('Evidence is no longer available. Refresh history to check again.');
        }
    }
    if (read.error)
        return React.createElement(Notice, null, read.error);
    if (!read.data)
        return React.createElement(StatusText, null, "Loading shot\u2026");
    const { detail, items } = read.data, row = detail.row;
    return React.createElement("div", { className: "stack" },
        React.createElement(StatusText, null,
            date(row),
            " \u00B7 ",
            row.profileName,
            " \u00B7 ",
            modeLabel(row.gameMode),
            " \u00B7 ",
            row.message),
        React.createElement(StatusText, null,
            "Correction ",
            ms(row.actionCorrectionMs),
            " \u00B7 Fill speed ",
            row.fillSpeedPxPerMs ?? '—',
            " px/ms \u00B7 Ping ",
            ms(row.pingMs),
            " \u00B7 ",
            row.streamJoin === 'matched' ? 'Stream interval ' + row.streamInterval : row.streamJoin === 'gap' ? 'Missing stream interval' : 'No linked stream'),
        detail.reviews.map((r) => React.createElement(StatusText, { key: r.id },
            "Manual review \u00B7 ",
            date(r),
            " \u00B7 ",
            r.message)),
        items.length ? items.map(e => React.createElement(Button, { key: e.evidenceId, disabled: !['local', 'archived'].includes(e.availability), onClick: () => void open(e) },
            e.kind,
            " \u00B7 ",
            e.availability)) : React.createElement(StatusText, null, "No linked recording."),
        hint && React.createElement(StatusText, { live: true }, hint));
}
function Comparison({ props, pair }) {
    const read = useRead(props, JSON.stringify(pair), async (command) => {
        return Promise.all(pair.map(async (sessionId, i) => {
            const context = verify(await command('historySessionContext', { sessionId }));
            const list = await aggregate(command, 'comparison' + i, eq('sessionId', sessionId), 'configurationKey');
            const profiles = await aggregate(command, 'compareProfile' + i, eq('sessionId', sessionId), 'profileId');
            return { context, profile: profiles.length === 1 ? profiles[0].group : null, config: list.length === 1 ? list[0].group : null, values: list[0]?.values };
        }));
    });
    if (read.error)
        return React.createElement(Notice, null, read.error);
    if (!read.data)
        return React.createElement(StatusText, null, "Loading session context\u2026");
    const [a, b] = read.data;
    if (!a.profile || !a.config || !a.context.modeKey || a.profile !== b.profile || a.config !== b.config || a.context.modeKey !== b.context.modeKey ||
        a.context.profileRevision !== b.context.profileRevision)
        return React.createElement(StatusText, null, "Choose two sessions with the same profile, mode and configuration.");
    return React.createElement(React.Fragment, null,
        React.createElement(DataTable, { caption: "Comparable sessions", headers: ['Session', 'Game build', 'Studio', 'Add-on', 'Graded', 'Green', 'Clean'], rows: read.data.map(({ context, values: v }, i) => ({ key: String(i), cells: [i ? 'After' : 'Before', context.gameBuild ?? 'Unknown', context.hostBuild ?? 'Unknown', context.pluginVersion ?? 'Unknown',
                    v.graded, percentage(v.green ?? 0, v.graded ?? 0), v.clean] })) }),
        React.createElement(StatusText, null, "Session comparisons describe observed changes. Unknown build information limits attribution."));
}
function ChangeComparison({ props, change }) {
    const read = useRead(props, change.id, async (command) => {
        const base = combine(eq('profileId', change.profileId), eq('gameMode', change.modeKey), eq('configurationKey', change.configurationKey), eq('sessionId', change.sessionId), { segment: 'clean' });
        return Promise.all(['lt', 'gte'].map(async (op) => (await aggregate(command, 'change' + op, combine(base, { field: 'timestampUtc', op, value: change.timestampUtc })))[0]?.values));
    });
    if (read.error)
        return React.createElement(Notice, null, read.error);
    if (!read.data)
        return React.createElement(StatusText, null, "Loading comparison\u2026");
    return React.createElement(StatusText, null,
        read.data.map((v, i) => (i ? 'From change' : 'Before') + ' · ' + (v?.clean ?? 0) + ' clean · ' + percentage(v?.green ?? 0, v?.graded ?? 0) + ' green').join(' / '),
        " \u00B7 Same session, profile, configuration and mode.");
}
function Records({ props, filter, table }) {
    const isShot = table === attempts, review = table === 'ShotReviews';
    const [stack, setStack] = useState([]), [selected, select] = useState();
    const after = stack.at(-1);
    const read = useRead(props, JSON.stringify([filter, table, after]), async (command) => verify(await command('historyPage', {
        table, group: 'rows' + table, where: where(filter, table), ...(isShot ? { fields } : review ? {
            fields: ['profileId', 'gameMode', 'attemptId', 'previousCorrectionMs', 'nextCorrectionMs', 'message']
        } : {}), limit: 50, withTotal: true, ...(after ? { after } : {})
    })));
    const page = read.data;
    const title = isShot ? 'Recorded attempts' : review ? 'Manual reviews' : 'Adjustment history';
    return React.createElement(Disclosure, { title: title + (page ? ' · ' + page.total : '') }, read.error ? React.createElement(Notice, { tone: "danger" }, read.error) : !page ? React.createElement(StatusText, null, "Reading history\u2026") : !page.items.length ?
        React.createElement(StatusText, null, "No records in this selection.") : React.createElement(React.Fragment, null,
        review && filter.config && React.createElement(StatusText, null, "Reviews use the selected profile, mode, session and dates. The configuration is recorded on their linked attempt."),
        page.items.map((r) => {
            const detail = isShot ? r.id : r.attemptId;
            const comparable = !isShot && !review && r.profileId && r.modeKey && r.sessionId && r.configurationKey;
            return React.createElement("div", { className: "stack", key: r.id },
                React.createElement(StatusText, null,
                    date(r),
                    " \u00B7 ",
                    modeLabel(isShot ? r.gameMode : r.modeKey ?? r.gameMode),
                    " \u00B7 ",
                    isShot ?
                        [r.profileName, r.shotType, r.timing || 'Ungraded', r.tempo, ms(r.actionCorrectionMs)].filter(Boolean).join(' · ') :
                        review ? [r.profileId, r.message, ms(r.previousCorrectionMs) + ' → ' + ms(r.nextCorrectionMs)].filter(Boolean).join(' · ') :
                            [r.profileId, r.actor || 'Unknown actor', r.setting, ms(r.oldValueMs) + ' → ' + ms(r.newValueMs),
                                r.appliedValueMs != null ? 'Applied ' + ms(r.appliedValueMs) : '',
                                { persisted: 'Saved', sessionOnly: 'Session only', saveFailed: 'Save failed', rejected: 'Rejected' }[r.saveOutcome] ?? 'Save unknown', r.reason].filter(Boolean).join(' · ')),
                (detail || comparable) && React.createElement(Button, { variant: "ghost", "aria-expanded": selected?.id === r.id, onClick: () => select(selected?.id === r.id ? undefined : r) },
                    detail ? 'Inspect shot' : 'Compare clean grades',
                    " \u00B7 ",
                    date(r)),
                selected?.id === r.id && (detail ? React.createElement(Evidence, { props: props, id: detail }) : React.createElement(ChangeComparison, { props: props, change: r })));
        }),
        React.createElement("div", { className: "button-group" },
            after && React.createElement(Button, { onClick: () => { setStack(stack.slice(0, -1)); select(undefined); } }, "Newer records"),
            page.next && React.createElement(Button, { onClick: () => { setStack([...stack, page.next]); select(undefined); } }, "Older records"))));
}
export function HistoryAnalytics(props) {
    const [filter, set] = useState(emptyFilters);
    const [compare, other] = useState('');
    const [revision, refresh] = useState(0);
    const change = (key, value) => { set({ ...filter, [key]: value, ...(key === 'session' ? {} : { session: '' }) }); other(''); };
    const key = JSON.stringify([filter, revision]);
    const query = where(filter);
    const selection = useRead(props, String(revision), async (cmd) => {
        const profile = await aggregate(cmd, 'profileOptions', undefined, 'profileId');
        const mode = await aggregate(cmd, 'modeOptions', undefined, 'gameMode');
        const config = await aggregate(cmd, 'configOptions', undefined, 'configurationKey');
        return { profile, mode, config };
    });
    const sessions = useRead(props, JSON.stringify([{ ...filter, session: '' }, revision]), async (cmd) => (await aggregate(cmd, 'sessionOptions', where({ ...filter, session: '' }), 'sessionId')).sort(recent));
    const totals = useRead(props, key, async (cmd) => (await aggregate(cmd, 'totals', query))[0] ?? null);
    const message = totals.error || sessions.error || selection.error;
    const pair = [filter.session, compare].map(id => sessions.data?.find(b => b.group === id)).filter((x) => !!x).sort((a, b) => recent(b, a));
    const s = props.status ?? props.state?.status ?? {};
    return React.createElement(React.Fragment, null,
        React.createElement(Card, { title: "Shot analytics", description: "All saved attempts in the selection. Manual reviews and unreadable grades are excluded from the green rate." },
            React.createElement("div", { className: "meter-game-grid" },
                React.createElement(Field, { label: "From" },
                    React.createElement(Input, { type: "date", value: filter.from, onChange: e => change('from', e.target.value) })),
                React.createElement(Field, { label: "Through" },
                    React.createElement(Input, { type: "date", value: filter.through, onChange: e => change('through', e.target.value) })),
                React.createElement(Choice, { label: "Filter profile", selected: filter.profile, rows: selection.data?.profile ?? [], by: "profileId", onChange: v => change('profile', v) }),
                React.createElement(Choice, { label: "Filter mode", selected: filter.mode, rows: selection.data?.mode ?? [], by: "gameMode", onChange: v => change('mode', v) }),
                React.createElement(Choice, { label: "Configuration", selected: filter.config, rows: selection.data?.config ?? [], by: "configurationKey", onChange: v => change('config', v) }),
                React.createElement(Choice, { label: "Session", selected: filter.session, rows: sessions.data ?? [], by: "sessionId", onChange: v => change('session', v) }),
                filter.session && filter.session !== unclassified && React.createElement(Choice, { label: "Compare session", selected: compare, by: "sessionId", rows: (sessions.data ?? []).filter(b => b.group && b.group !== filter.session), onChange: other })),
            React.createElement("div", { className: "button-group" },
                React.createElement(Button, { onClick: () => refresh(n => n + 1) }, "Refresh history"),
                React.createElement(Button, { onClick: () => { set(emptyFilters); other(''); } }, "Clear filters")),
            message && React.createElement(Notice, { tone: "danger" }, message),
            s.history?.state === 'importing' && React.createElement(StatusText, { live: true }, "Import in progress. Totals may change."),
            totals.data === undefined ? !totals.error && React.createElement(StatusText, { live: true }, "Loading history\u2026") : totals.data ?
                React.createElement(React.Fragment, null,
                    React.createElement(Rates, { data: totals.data }),
                    React.createElement(Exports, { key: key, props: props, filter: filter })) : React.createElement(StatusText, null, "No shots in this selection."),
            pair.length === 2 && React.createElement(Comparison, { props: props, pair: [String(pair[0].group), String(pair[1].group)] })),
        React.createElement(Trends, { key: key, props: props, filter: filter }),
        React.createElement(TimingRecommendations, { ...props }),
        React.createElement(Card, { title: "Attempts and corrections", description: "Each correction shows the proposed value and its save outcome. A failed save may still affect the current session." }, [attempts, 'ShotReviews', 'CalibrationHistory'].map(table => React.createElement(Records, { key: key + table, props: props, filter: filter, table: table }))),
        Array.isArray(s.ocrHistory) && s.ocrHistory.length > 0 && React.createElement(Disclosure, { title: "Live controller measurements" },
            React.createElement(StatusText, null, "These detailed measurements use the live feedback buffer independently of the history filters."),
            React.createElement(ShotDistribution, { history: s.ocrHistory, profileId: props.state?.selectedProfile?.id, shots: s.ocrHistory.filter((r) => !r.manualReview) })));
}
