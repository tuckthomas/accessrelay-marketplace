import { React, DataTable, Disclosure, MetricGrid, MetricTile } from './host.js';
const grade = (value) => ({
    early: 'Early', late: 'Late', slightlyEarly: 'Slightly early', slightlyLate: 'Slightly late',
}[value] ?? value);
function detail(timing) {
    if (!timing)
        return 'Starting correction';
    const fresh = timing.evidenceExpiresUtc && Date.parse(timing.evidenceExpiresUtc) > Date.now();
    if (fresh && timing.pendingDirection)
        return `${grade(timing.pendingDirection)} · ${timing.pendingCount} of ${timing.requiredCount} confirmations`;
    const run = fresh && timing.consecutiveMisses > 1 && timing.missDirection
        ? `${timing.consecutiveMisses} consecutive ${grade(timing.missDirection)} grades` : '';
    return [run, timing.atLimit && 'Limit reached'].filter(Boolean).join(' · ') || 'No pending grades';
}
// The transient shot message clears at the next press. Keep the last accepted
// corrections in view, using only this profile, configuration and session.
export function TimingFeedback({ latest, history, profileId, configurationKey, generation, normalMs, seedMs }) {
    const current = (entry) => entry.sessionGeneration === generation && entry.profileId === profileId
        && entry.configurationKey === configurationKey;
    const active = latest && current(latest) ? latest : undefined;
    const minimal = active?.minimalGreenTiming;
    const changes = (active && Array.isArray(history) ? history : []).flatMap(entry => {
        if (!entry.adjustedTiming || !current(entry) || entry.runId !== active?.runId || entry.timingGroup === 'moving')
            return [];
        const deep = entry.timingGroup === 'minimalGreen';
        const before = entry.effectiveCorrectionMs;
        const after = deep ? entry.nextMinimalGreenCorrectionMs : entry.nextCorrectionMs;
        if (!Number.isFinite(before) || after == null || !Number.isFinite(after) || before === after)
            return [];
        return [{
                key: String(entry.receiptId),
                cells: [`#${entry.shotToken}`, deep ? 'Minimal green' : 'Normal', grade(entry.effectiveTiming),
                    `${before.toFixed(1)} → ${after.toFixed(1)} ms`],
            }];
    }).reverse();
    return React.createElement(React.Fragment, null,
        React.createElement(MetricGrid, { columns: 2 },
            React.createElement(MetricTile, { label: "Normal timing", value: normalMs.toFixed(1), unit: "ms", detail: detail(active?.normalTiming) }),
            React.createElement(MetricTile, { label: "Minimal-green timing", value: (minimal?.correctionMs ?? normalMs + seedMs).toFixed(1), unit: "ms", detail: detail(minimal) })),
        changes.length > 0 && (React.createElement(Disclosure, { title: `Timing adjustments (${changes.length})` },
            React.createElement(DataTable, { caption: "Timing changes this session, newest first", headers: ['Shot', 'Group', 'Grade', 'Correction'], rows: changes }))));
}
