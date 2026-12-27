import { React, Badge, Button, Card, Checkbox, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, Toggle, useEffect, useState, } from './host.js';
import { ShotCreation, creationDefaults } from './ShotCreation.js';
import { pluginStyles } from './pluginStyles.js';
const id = 'nba2k27-autopilot';
const defaults = {
    creation: creationDefaults,
    shotSelection: 'midRangeOnly',
    midRangeDone: 0,
    threePointDone: 0,
    midRangeTarget: 600,
    threePointTarget: 600,
    defenseMode: 'sagZone',
    autoRematch: true,
    dontPass: true,
    rebound: true,
    attemptSteals: false,
};
function parseState(raw) {
    if (!raw || typeof raw !== 'object')
        return null;
    return {
        creation: { ...creationDefaults, ...raw.creation },
        shotSelection: raw.shotSelection === 'threePointOnly' || raw.shotSelection === 'midRangeOnly' ? raw.shotSelection : 'sequential',
        midRangeDone: Math.max(0, Number(raw.midRangeDone) || 0),
        threePointDone: Math.max(0, Number(raw.threePointDone) || 0),
        midRangeTarget: Math.max(1, Number(raw.midRangeTarget) || 600),
        threePointTarget: Math.max(1, Number(raw.threePointTarget) || 600),
        defenseMode: raw.defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone',
        autoRematch: raw.autoRematch !== false,
        dontPass: raw.dontPass !== false,
        rebound: raw.rebound !== false,
        attemptSteals: raw.attemptSteals === true,
    };
}
export function Nba2k27AutopilotWorkspace({ status, command, controller }) {
    const [settings, setSettings] = useState(defaults);
    const [offlineConfirmed, setOfflineConfirmed] = useState(false);
    const [busy, setBusy] = useState(false);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const live = status?.autopilot;
    const active = live?.id === id && !!live?.active;
    const details = active ? live?.details : null;
    const running = !!status?.session?.running;
    const connected = !!status?.controllerConnection?.connected;
    const armed = !!status?.output?.armed;
    const locked = active || busy || loading;
    const midDone = details ? Math.max(0, Number(details.midRangeDone) || 0) : settings.midRangeDone;
    const threeDone = details ? Math.max(0, Number(details.threePointDone) || 0) : settings.threePointDone;
    const midTarget = details ? Math.max(1, Number(details.midRangeTarget) || settings.midRangeTarget) : settings.midRangeTarget;
    const threeTarget = details ? Math.max(1, Number(details.threePointTarget) || settings.threePointTarget) : settings.threePointTarget;
    useEffect(() => {
        let cancelled = false;
        setLoading(true);
        command('autopilotState', { id })
            .then(result => {
            const parsed = parseState(result?.state);
            if (!cancelled && parsed)
                setSettings(parsed);
        })
            .catch(reason => { if (!cancelled)
            setError(reason instanceof Error ? reason.message : String(reason)); })
            .finally(() => { if (!cancelled)
            setLoading(false); });
        return () => { cancelled = true; };
    }, [command, controller?.state?.activeProfile?.id]);
    useEffect(() => {
        if (!details)
            return;
        setSettings(prev => {
            const nextMid = Math.max(0, Number(details.midRangeDone) || 0);
            const nextThree = Math.max(0, Number(details.threePointDone) || 0);
            if (prev.midRangeDone === nextMid && prev.threePointDone === nextThree)
                return prev;
            return { ...prev, midRangeDone: nextMid, threePointDone: nextThree };
        });
    }, [details?.midRangeDone, details?.threePointDone]);
    async function save(patch) {
        const previous = settings;
        setSettings({ ...previous, ...patch });
        setBusy(true);
        setError('');
        try {
            const result = await command('autopilotConfigure', { id, settings: patch });
            const parsed = parseState(result?.state);
            if (parsed)
                setSettings(parsed);
        }
        catch (reason) {
            setSettings(previous);
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy(false);
        }
    }
    async function run(action, args) {
        setBusy(true);
        setError('');
        try {
            const result = await command(action, args);
            const parsed = parseState(result?.state);
            if (parsed)
                setSettings(parsed);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setBusy(false);
        }
    }
    return React.createElement("div", { className: "page-stack" },
        React.createElement("style", null, pluginStyles),
        React.createElement(Card, { title: "Live Autopilot (offline only)", description: "Hands-free movement, defense, and Auto-Green shot timing for offline Street Kings. Any manual controller input or F9 stops immediately." },
            React.createElement("div", { className: "stack" },
                React.createElement("label", { className: "check-row" },
                    React.createElement(Checkbox, { checked: offlineConfirmed, disabled: active, onChange: event => setOfflineConfirmed(event.target.checked) }),
                    "I am playing an offline mode (e.g., Street Kings). Stop immediately if an online venue is detected."),
                React.createElement("div", { className: "row" },
                    React.createElement(Button, { variant: active ? 'danger' : 'primary', active: active, disabled: !active && (busy || loading || !running || !connected || !offlineConfirmed), onClick: () => void run('autopilotSet', active
                            ? { id, enabled: false }
                            : { id, enabled: true, offlineConfirmed }) }, active ? 'Stop Autopilot' : 'Start Autopilot'),
                    !running && React.createElement(Button, { disabled: busy, onClick: () => void run('start', { loadModel: false }) }, "Start capture"),
                    !connected && React.createElement(Button, { disabled: busy, onClick: () => void run('connectOutput') }, "Connect controller output")),
                React.createElement("p", { role: "status" }, active ? (live?.message ?? 'Autopilot active.') : (live?.message ?? 'Off. You have manual control.')),
                details && (React.createElement("div", { className: "row" },
                    React.createElement(Badge, { tone: "neutral" }, String(details.phase ?? 'Unknown')),
                    React.createElement(Badge, { tone: "neutral" }, String(details.action ?? 'Wait')),
                    (details.phase === 'TheirBall' || details.phase === 'OurBall') && details.clock !== 24 && (React.createElement(Badge, { tone: details.across == null ? 'neutral' : 'success' }, details.across == null ? 'Locating player' : 'Player tracked')),
                    details.points != null && React.createElement(Badge, { tone: "neutral" }, 'PTS ' + details.points),
                    details.zone && React.createElement(Badge, { tone: "neutral" }, {
                        Post: 'Post (key)', MidRange: 'Mid-range', ThreePoint: '3-point', OutsideCourt: 'Outside court', Backcourt: 'Backcourt',
                    }[details.zone]),
                    details.clock != null && React.createElement(Badge, { tone: "neutral" }, 'SC ' + details.clock))),
                details?.actionNotice && React.createElement(Notice, { tone: "info" }, String(details.actionNotice)),
                !armed && (React.createElement(Notice, { tone: "info" }, "Auto-Green is not armed. Arm Auto-Green to enable automatic shot releases. Autopilot can still move and defend.")),
                error && React.createElement(Notice, { tone: "danger" }, error))),
        React.createElement(ShotCreation, { key: controller?.state?.activeProfile?.id, value: settings.creation, locked: locked, save: creation => void save({ creation }) }),
        React.createElement(Card, { title: "Gameplay", description: active ? 'Stop Autopilot to change these settings.' : 'Changes are saved for the next run.' },
            React.createElement("div", { className: "stack" },
                React.createElement(Toggle, { label: "Don't pass", checked: settings.dontPass, disabled: locked, description: "Skip calls for the ball to avoid passing it away. Required inbound passes still run.", onChange: dontPass => void save({ dontPass }) }),
                React.createElement(Toggle, { label: "Rebound", checked: settings.rebound, disabled: locked, description: "Move toward the basket on an opponent\u2019s shot and jump when close enough.", onChange: rebound => void save({ rebound }) }),
                React.createElement(Toggle, { label: "Attempt steals", checked: settings.attemptSteals, disabled: locked, description: "Reach for the ball when the handler is within reach. This can cause fouls.", onChange: attemptSteals => void save({ attemptSteals }) }))),
        React.createElement(Card, { title: "Autopilot shooting goals", description: "Progress carries across games. Post shots and shots inside the key do not count toward the mid-range goal." },
            React.createElement("div", { className: "stack" },
                React.createElement(Field, { label: "Shot selection", hint: "Single goals stop at the target. Sequential goals finish mid-range first, then threes." },
                    React.createElement(Select, { value: settings.shotSelection, disabled: locked, onValueChange: shotSelection => void save({ shotSelection: shotSelection }) },
                        React.createElement(SelectOption, { value: "midRangeOnly" }, "Mid-range only"),
                        React.createElement(SelectOption, { value: "threePointOnly" }, "Three-point only"),
                        React.createElement(SelectOption, { value: "sequential" }, "Sequential goals"))),
                React.createElement(MetricGrid, { columns: 2 },
                    React.createElement(MetricTile, { label: "Mid-range", value: midDone, unit: '/ ' + midTarget, detail: "Outside the key and inside the arc." },
                        React.createElement(Meter, { value: midDone, max: midTarget, label: "Mid-range progress" })),
                    React.createElement(MetricTile, { label: "Three-point", value: threeDone, unit: '/ ' + threeTarget, detail: "Beyond the arc or the corner line." },
                        React.createElement(Meter, { value: threeDone, max: threeTarget, label: "Three-point progress" }))),
                React.createElement("div", { className: "row" },
                    React.createElement(Button, { disabled: locked, onClick: () => void run('autopilotResetProgress', { id, scope: 'midRange' }) }, "Reset mid-range"),
                    React.createElement(Button, { disabled: locked, onClick: () => void run('autopilotResetProgress', { id, scope: 'threePoint' }) }, "Reset 3-point"),
                    React.createElement(Button, { disabled: locked, onClick: () => void run('autopilotResetProgress', { id, scope: 'all' }) }, "Reset both")),
                React.createElement(Field, { label: "Mid-range target makes" },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, disabled: loading || active, value: settings.midRangeTarget, onChange: event => void save({ midRangeTarget: Math.max(1, Number(event.target.value) || 600) }) })),
                React.createElement(Field, { label: "Three-point target makes" },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, disabled: loading || active, value: settings.threePointTarget, onChange: event => void save({ threePointTarget: Math.max(1, Number(event.target.value) || 600) }) })),
                React.createElement(Field, { label: "Defense when the assignment is lost", hint: "Follow the blue matchup arrows and stay between the assigned opponent and the hoop. Use this fallback when tracking is lost." },
                    React.createElement(Select, { value: settings.defenseMode, disabled: locked, onValueChange: defenseMode => void save({ defenseMode: defenseMode === 'ballHandler' ? 'ballHandler' : 'sagZone' }) },
                        React.createElement(SelectOption, { value: "sagZone" }, "Protect the paint"),
                        React.createElement(SelectOption, { value: "ballHandler" }, "Shade opponent ball-handler"))),
                React.createElement(Toggle, { label: "Advance post-game rematch prompts automatically", checked: settings.autoRematch, disabled: locked, onChange: autoRematch => void save({ autoRematch }) }),
                React.createElement(StatusText, null, "Required add-ons installed automatically via Marketplace prerequisites:"),
                React.createElement("div", { className: "autopilot-prerequisites" },
                    React.createElement(Badge, { tone: "neutral" }, "Auto-Green"),
                    React.createElement(Badge, { tone: "neutral" }, "Lockdown Defender"),
                    React.createElement(Badge, { tone: "neutral" }, "Quick Stop")))));
}
