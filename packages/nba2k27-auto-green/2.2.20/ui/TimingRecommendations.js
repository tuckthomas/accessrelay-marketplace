import { React, Button, Card, DataTable, Disclosure, Notice, StatusText, Toggle, hasUnsavedChanges, useEffect, useRef, useState } from './host.js';
import { attempts, combine, eq, interval, percentage, useRead, verify } from './History.js';
import { evaluate } from './TimingEvidence.js';
import { findGameMode, initialConfig } from './ShotProfile.js';
const evidenceFields = ['profileId', 'configurationKey', 'gameMode', 'sessionId', 'actionCorrectionMs', 'fillSpeedPxPerMs',
    'pingMs', 'usedTimingBackup', 'timing', 'tempo', 'cancellationReason', 'disposition', 'feedbackEligible', 'contested',
    'strokeClamped', 'usedCaptureGapTiming', 'streamDelayChanging', 'streamCanAdapt', 'coverage', 'shotType'];
function describe(arm) {
    return arm.count ? percentage(arm.good, arm.count) + ' · ' + arm.count + ' shots · 95% interval ' + interval(arm.good, arm.count) : 'No samples';
}
export function TimingRecommendations(props) {
    const { state } = props;
    const config = initialConfig(state.settings, state.assistance);
    const [show, open] = useState(false);
    const scope = { profileId: state.selectedProfile?.id, configurationKey: state.assistance?.key, modeKey: config.gameMode };
    if (!scope.profileId || !scope.configurationKey || !scope.modeKey)
        return null;
    return React.createElement(Card, { title: "Timing evidence", description: 'Selected profile · ' + state.selectedProfile?.name + ' · ' + (findGameMode(scope.modeKey)?.label ?? scope.modeKey) },
        React.createElement(StatusText, null, "Starts in observation mode. Evaluates the latest 500 attempts in this configuration. Existing Auto-Tune settings stay separate."),
        React.createElement(Button, { "aria-expanded": show, onClick: () => open(!show) }, show ? 'Hide timing evidence' : 'Review timing evidence'),
        show && React.createElement(Review, { key: JSON.stringify(scope), props: props, scope: scope }));
}
function Review({ props, scope }) {
    const [busy, working] = useState(false), [message, notify] = useState('');
    const automatic = useRef('');
    const state = props.state ?? {}, s = props.status ?? state.status ?? {};
    const blocked = busy || s.session?.running || s.stopping || s.training?.isRecording || s.diagnosticRecording?.isRecording || s.history?.state !== 'ready';
    const read = useRead(props, JSON.stringify([scope, state.assistance?.startingCorrectionMs, state.settings?.correctionMs,
        !!s.session?.running, s.history?.state, s.ocrFeedback?.timestampUtc]), async (command, active) => {
        const status = verify(await command('historyRecommendationStatus', scope));
        const filter = combine(eq('profileId', scope.profileId), eq('configurationKey', scope.configurationKey), eq('gameMode', scope.modeKey));
        const page = verify(await command('historyPage', { table: attempts, group: 'recommendationRows', where: filter, fields: evidenceFields, limit: 500 }));
        const rows = page.items;
        const contexts = new Map();
        if (status.gameBuild && status.modelHash && status.profileRevision && status.pluginVersion && status.hostBuild) {
            const counts = new Map();
            for (const row of rows)
                if (row.sessionId)
                    counts.set(row.sessionId, (counts.get(row.sessionId) ?? 0) + 1);
            const groups = verify(await command('historyAggregate', { table: attempts, group: 'recommendationSessions', where: filter, groupBy: 'sessionId',
                measures: [{ name: 'n', op: 'count' }] }));
            // A partially loaded session cannot support either partition. Bound the number of context lookups.
            const full = groups.buckets.filter((b) => b.group && counts.get(b.group) === b.values.n)
                .sort((a, b) => Date.parse(b.lastUtc) - Date.parse(a.lastUtc)).slice(0, 30);
            for (const b of full) {
                if (!active())
                    break;
                const c = await command('historySessionContext', { sessionId: b.group });
                if (c?.state === 'ready' && c.ended === true && c.modeKey === scope.modeKey)
                    contexts.set(b.group, c);
            }
        }
        return { status, analysis: evaluate(rows, scope, status, contexts, Date.now()) };
    });
    const status = read.data?.status, analysis = read.data?.analysis, decision = analysis?.decision;
    async function action(type, auto = false, settings) {
        if (!status || !decision || blocked || !status.revisionToken || hasUnsavedChanges()) {
            notify('Stop gameplay and save or discard edits before changing settings.');
            return;
        }
        const common = { ...scope, revisionToken: status.revisionToken };
        working(true);
        notify('');
        try {
            if (type === 'policy')
                verify(await props.command('historyRecommendationPolicy', { ...common, ...settings }));
            else if (type === 'undo' && status.undoId)
                verify(await props.command('historyRecommendationUndo', {
                    ...common, automatic: auto, undoId: status.undoId, reason: auto ? decision.reason : 'Manual reversal',
                    ...(auto ? { sessionIds: decision.sessionIds, sampleCount: decision.sampleCount } : {})
                }));
            else if (type === 'apply' && decision.action === 'apply')
                verify(await props.command('historyRecommendationApply', {
                    ...common, automatic: auto, currentMs: status.currentMs, proposedMs: decision.proposedMs,
                    sessionIds: decision.sessionIds, sampleCount: decision.sampleCount, reason: decision.reason
                }));
            else
                throw new Error('The recommendation is no longer current.');
            notify(type === 'apply' ? 'Timing saved.' : type === 'undo' ? 'Prior timing restored.' : 'Preference saved.');
        }
        catch {
            notify('The setting could not be changed. Recheck the active profile and current correction.');
        }
        finally {
            working(false);
            read.refresh();
        }
    }
    useEffect(() => {
        if (blocked || !status || !decision || hasUnsavedChanges() || !status.revisionToken || automatic.current === status.revisionToken)
            return;
        if ((decision.action === 'apply' && status.allowApply === true) || (decision.action === 'undo' && status.allowRollback === true)) {
            automatic.current = status.revisionToken;
            void action(decision.action, true);
        }
    }, [blocked, decision, status]);
    if (read.error)
        return React.createElement(Notice, null, "Timing evidence is unavailable. No changes were requested.");
    if (!analysis || !status || !decision)
        return React.createElement(StatusText, { live: true }, "Checking comparable sessions\u2026");
    const comparisons = [['Fill speed', analysis.fill, 'px/ms'], ['Stream ping', analysis.ping, 'ms'], ['Timing', analysis.correction, 'ms']];
    return React.createElement("div", { className: "stack" },
        React.createElement(StatusText, null, decision.reason),
        React.createElement(StatusText, null,
            analysis.sessions,
            " eligible sessions \u00B7 ",
            decision.clean,
            " clean attempts \u00B7 ",
            decision.excluded,
            " excluded, including ",
            analysis.unmatched,
            " without a comparable session, ",
            analysis.contested,
            " covered or contested and ",
            analysis.ambiguous,
            " ungraded."),
        React.createElement(Disclosure, { title: "Measurement comparisons" },
            React.createElement(DataTable, { caption: "Observed green rates at and below the median versus above it", headers: ['Measure', 'Median', 'At or below', 'Above'], rows: comparisons.map(([label, r, unit]) => ({ key: label, cells: [label, r.boundary == null ? '—' : r.boundary.toFixed(2) + ' ' + unit, describe(r.low), describe(r.high)] })) }),
            React.createElement(StatusText, null,
                "Backup timing \u00B7 ",
                describe(analysis.backup),
                ". Regular timing \u00B7 ",
                describe(analysis.regular),
                ". Both exclude ungraded and contested attempts."),
            React.createElement(StatusText, null,
                analysis.descriptiveOnly ? 'Descriptive only. This profile, mode and configuration may cover multiple builds, models or partial sessions.' :
                    'These are associations within the same build, profile, model, mode and configuration.',
                " The 95% intervals reflect shot sampling only.")),
        decision.prior && decision.next && React.createElement(React.Fragment, null,
            React.createElement(StatusText, null,
                "Timing ",
                status.currentMs,
                " ms \u2192 ",
                decision.proposedMs,
                " ms \u00B7 observed green-rate difference ",
                ((decision.next.rate - decision.prior.rate) * 100).toFixed(1),
                " percentage points."),
            React.createElement(StatusText, null,
                "Current \u00B7 ",
                describe(decision.prior),
                ". Alternative \u00B7 ",
                describe(decision.next),
                "."),
            React.createElement(Disclosure, { title: 'Supporting sessions · ' + decision.sessionIds.length }, decision.sessionIds.map(id => React.createElement(StatusText, { key: id }, id)))),
        React.createElement(Toggle, { label: "Automatically apply confirmed corrections", checked: status.allowApply === true, disabled: blocked, onChange: allowApply => void action('policy', false, { allowApply, allowRollback: status.allowRollback === true }) }),
        React.createElement(Toggle, { label: "Automatically undo a regression", checked: status.allowRollback === true, disabled: blocked, onChange: allowRollback => void action('policy', false, { allowApply: status.allowApply === true, allowRollback }) }),
        React.createElement(StatusText, null, "Automation runs only with this panel open and gameplay stopped. Each automatic change requires at least 30 clean samples per setting, a ten-point difference, separate sessions, and a 24-hour cooldown."),
        React.createElement("div", { className: "button-group" },
            React.createElement(Button, { disabled: busy, onClick: read.refresh }, "Refresh evidence"),
            decision.action === 'apply' && React.createElement(Button, { disabled: blocked, onClick: () => void action('apply') }, "Apply timing recommendation"),
            status.undoId && React.createElement(Button, { disabled: blocked, onClick: () => void action('undo') }, "Undo last timing recommendation")),
        message && React.createElement(StatusText, { live: true }, message));
}
