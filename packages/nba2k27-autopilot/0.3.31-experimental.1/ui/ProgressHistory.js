import { React, Button, Card, MetricGrid, MetricTile, StatusText, useEffect, useState } from './host.js';
const table = 'AutopilotObservations';
export function pace(games, rewards) {
    const timed = games.filter(g => g.startedAtZero && g.spanSeconds >= 60 && g.observedSeconds >= g.spanSeconds * .9
        && g.observedSeconds <= g.spanSeconds && Number.isInteger(g.threePointProgress) && Number.isInteger(g.midRangeProgress));
    const hours = timed.reduce((sum, g) => sum + g.observedSeconds, 0) / 3600;
    const verified = timed.flatMap(g => {
        const hits = rewards.filter(r => r.gameId === g.gameId && r.source === 'repeatedEarnedVc' && Number.isInteger(r.vc) && r.vc > 0);
        return hits.length === 1 ? [{ seconds: g.observedSeconds, vc: hits[0].vc }] : [];
    });
    const rate = (key) => timed.length < 3 ? null : timed.reduce((sum, g) => sum + g[key], 0) / hours;
    return { count: timed.length, hours, rewards: verified.length, three: rate('threePointProgress'), mid: rate('midRangeProgress'),
        vc: verified.length < 3 ? null : Math.round(verified.reduce((sum, r) => sum + r.vc, 0) * 3600 / verified.reduce((sum, r) => sum + r.seconds, 0)) };
}
function projection(remaining, rate) {
    if (remaining <= 0)
        return 'Complete';
    if (!rate)
        return '—';
    return Math.ceil(remaining / rate * 60) + ' min';
}
export function ProgressHistory({ command, profile, mode, enabled, mid, three, running }) {
    const [revision, refresh] = useState(0);
    const [history, set] = useState();
    const [message, notify] = useState('');
    const current = React.useRef(command);
    current.current = command;
    useEffect(() => {
        if (!enabled || !profile)
            return;
        let active = true;
        const query = async (action, group, args, kind) => {
            const result = await current.current(action, { table, group, where: { all: [
                        { field: 'profileId', op: 'eq', value: profile }, { field: 'gameMode', op: 'eq', value: mode },
                        ...(kind ? [{ field: 'kind', op: 'eq', value: kind }] : [])
                    ] }, ...args });
            if (!['ready', 'importing'].includes(result?.state))
                throw new Error('Gameplay history is unavailable.');
            return result;
        };
        async function read() {
            const totals = async (group, groupBy, kind) => (await query('historyAggregate', group, { groupBy, measures: [{ name: 'count', op: 'count' }] }, kind)).buckets;
            const kinds = await totals('observedKinds', 'kind');
            if (!active)
                return;
            const games = (await query('historyPage', 'observedGames', { limit: 50,
                fields: ['gameId', 'observedSeconds', 'spanSeconds', 'startedAtZero', 'threePointProgress', 'midRangeProgress'] }, 'gameEnd')).items;
            const rewards = (await query('historyPage', 'observedRewards', { limit: 50, fields: ['gameId', 'vc', 'source'] }, 'reward')).items;
            if (!active)
                return;
            const shots = await totals('observedZones', 'zone', 'attempt'), makes = await totals('scoringZones', 'zone', 'make');
            const outcomes = await totals('possessionResults', 'source', 'possessionResult');
            if (active)
                set({ games, rewards, kinds, shots, makes, outcomes });
        }
        set(undefined);
        notify('');
        void read().catch(e => { if (active)
            notify(String(e)); });
        return () => { active = false; };
    }, [profile, mode, enabled, revision, running]);
    if (!enabled || !profile)
        return null;
    const sample = pace(history?.games ?? [], history?.rewards ?? []);
    const count = (kind) => String(history?.kinds.find(b => b.group === kind)?.values.count ?? '—');
    const zones = Array.from(new Set([...(history?.shots ?? []), ...(history?.makes ?? [])].map(b => b.group)));
    return React.createElement(Card, { title: "Gameplay history", description: "Observed events for this controller profile and mode. Makes require a confirmed rise in player points." },
        React.createElement(Button, { onClick: () => refresh(n => n + 1) }, "Refresh gameplay history"),
        message ? React.createElement(StatusText, null, message) : !history ? React.createElement(StatusText, null, "Reading observations\u2026") : !history.kinds.length ?
            React.createElement(StatusText, null, "No recorded gameplay yet.") : React.createElement(React.Fragment, null,
            React.createElement(MetricGrid, null,
                React.createElement(MetricTile, { label: "Shot banners", value: count('attempt') }),
                React.createElement(MetricTile, { label: "Confirmed baskets", value: count('make') }),
                React.createElement(MetricTile, { label: "Possessions, both teams", value: count('possession') }),
                React.createElement(MetricTile, { label: "Turnover notices", value: count('turnover') })),
            history.outcomes.length > 0 && React.createElement(StatusText, null,
                "Completed possessions on this team \u00B7 ",
                history.outcomes.map(b => b.values.count + ' ' + (b.group === 'confirmedPlayerPoints' ? 'with confirmed player scoring' : b.group === 'turnoverNotice' ? 'with a turnover notice' : 'unresolved')).join(' · ')),
            React.createElement(StatusText, null, "Possessions with missing clock coverage or conflicting evidence remain unresolved."),
            zones.map(zone => React.createElement(StatusText, { key: zone ?? 'unknown' },
                zone ?? 'Unknown zone',
                " \u00B7 ",
                history.shots.find(b => b.group === zone)?.values.count ?? '—',
                " attempts \u00B7 ",
                history.makes.find(b => b.group === zone)?.values.count ?? '—',
                " baskets")),
            React.createElement(StatusText, null, "Zone counts use separate observations. A missing shot banner cannot establish a missed shot."),
            React.createElement(MetricGrid, null,
                React.createElement(MetricTile, { label: "Mid-range time left", value: projection(mid, sample.mid) }),
                React.createElement(MetricTile, { label: "Three-point time left", value: projection(three, sample.three) }),
                React.createElement(MetricTile, { label: "VC per observed hour", value: String(sample.vc ?? '—') })),
            React.createElement(StatusText, null,
                sample.count,
                " qualifying games from the latest ",
                history.games.length,
                " completed \u00B7 ",
                (sample.hours * 60).toFixed(1),
                " observed minutes \u00B7 ",
                sample.rewards,
                " verified rewards."),
            React.createElement(StatusText, null, "Estimates require three games starting at zero with at least a minute of play and 90% coverage. VC also requires three repeated reward readings from separate games. Menus and unseen time are excluded.")));
}
