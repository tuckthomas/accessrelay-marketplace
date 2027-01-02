import { React, Badge, Button, Card, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText, Toggle, useEffect, useState, } from './host.js';
import { ShotCreation, creationDefaults } from './ShotCreation.js';
import { CourtOverlay } from './CourtOverlay.js';
import { GameModeTabs, gameModes, modePanelId, modeTabId } from './GameModeTabs.js';
import { pluginStyles } from './pluginStyles.js';
import { ProgressHistory } from './ProgressHistory.js';
import { readNativeStatus } from './nativeStatus.js';
const id = 'nba2k27-autopilot';
const defaults = {
    showPaint: false,
    showThreePoint: false,
    showMidRange: false,
    gameMode: 'street-kings',
    creation: creationDefaults,
    shotSelection: 'midRangeOnly',
    midRangeDone: 0,
    threePointDone: 0,
    midRangeTarget: 600,
    threePointTarget: 600,
    autoRematch: true,
    autoStartKingOfCourt: false,
    autoStartOpenRun: false,
    ignoreControllerInput: false,
    dontPass: true,
    callForPassIntervalSeconds: 2,
};
function parseState(raw) {
    if (!raw || typeof raw !== 'object')
        return null;
    return {
        showPaint: raw.showPaint === true,
        showThreePoint: raw.showThreePoint === true,
        showMidRange: raw.showMidRange === true,
        gameMode: gameModes.find(mode => mode.id === raw.gameMode)?.id ?? defaults.gameMode,
        creation: { ...creationDefaults, ...raw.creation },
        shotSelection: raw.shotSelection === 'threePointOnly' || raw.shotSelection === 'midRangeOnly' ? raw.shotSelection : 'sequential',
        midRangeDone: Math.max(0, Number(raw.midRangeDone) || 0),
        threePointDone: Math.max(0, Number(raw.threePointDone) || 0),
        midRangeTarget: Math.max(1, Number(raw.midRangeTarget) || 600),
        threePointTarget: Math.max(1, Number(raw.threePointTarget) || 600),
        autoRematch: raw.autoRematch !== false,
        autoStartKingOfCourt: raw.autoStartKingOfCourt === true,
        autoStartOpenRun: raw.autoStartOpenRun === true,
        ignoreControllerInput: raw.ignoreControllerInput === true,
        dontPass: raw.dontPass !== false,
        callForPassIntervalSeconds: Number(raw.callForPassIntervalSeconds) || defaults.callForPassIntervalSeconds,
    };
}
export function Nba2k27AutopilotWorkspace({ status, command, controller }) {
    const [settings, setSettings] = useState(defaults);
    const [busy, setBusy] = useState(false);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const live = status?.autopilot;
    const active = live?.id === id && !!live?.active;
    const observed = active ? live?.details : null;
    const encoded = observed?.pluginStatus;
    const native = React.useMemo(() => readNativeStatus(encoded), [encoded]);
    const details = native ? { ...native, ...observed } : observed;
    const terminal = !live?.active && live?.terminal?.id === id ? live.terminal.details : null;
    const terminalTicks = Number(terminal?.captureTicks) || 0;
    const report = details ?? (terminalTicks > 0 ? terminal : null);
    const running = !!status?.session?.running;
    const connected = !!status?.controllerConnection?.connected;
    const locked = active || busy || loading;
    const mode = gameModes.find(item => item.id === settings.gameMode);
    const progress = Array.isArray(report?.progress) && report.progress.length === 4 ? report.progress : undefined;
    const midDone = Math.max(0, Number(report?.midRangeDone ?? progress?.[0] ?? settings.midRangeDone) || 0);
    const threeDone = Math.max(0, Number(report?.threePointDone ?? progress?.[1] ?? settings.threePointDone) || 0);
    const midTarget = Math.max(1, Number(report?.midRangeTarget ?? progress?.[2]) || settings.midRangeTarget);
    const threeTarget = Math.max(1, Number(report?.threePointTarget ?? progress?.[3]) || settings.threePointTarget);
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
        if (loading || (!active && terminalTicks <= 0))
            return;
        setSettings(prev => {
            if (prev.midRangeDone === midDone && prev.threePointDone === threeDone)
                return prev;
            return { ...prev, midRangeDone: midDone, threePointDone: threeDone };
        });
    }, [active, loading, midDone, threeDone, terminalTicks]);
    // Native player switches share the same preferences, even during manual play.
    const controls = status?.guideControls;
    const readGuide = (key) => controls?.find((c) => c.id === key)?.boolValue;
    const paint = readGuide('showPaint'), three = readGuide('showThreePoint'), mid = readGuide('showMidRange');
    useEffect(() => {
        if (typeof paint !== 'boolean' || typeof three !== 'boolean' || typeof mid !== 'boolean')
            return;
        setSettings(prev => ({ ...prev, showPaint: paint, showThreePoint: three, showMidRange: mid }));
    }, [paint, three, mid]);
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
        React.createElement(Card, { title: "Auto-restart", description: active ? 'Stop Autopilot to change these settings.' : 'Keep playing after a game ends, until your shooting goals are done.' },
            React.createElement("div", { className: "stack" },
                React.createElement(Toggle, { label: "Advance post-game rematch prompts automatically", info: "Press A when a post-game rematch prompt appears and the selected goals are unfinished.", checked: settings.autoRematch, disabled: locked, onChange: autoRematch => void save({ autoRematch }) }),
                React.createElement(Toggle, { label: "Street Kings \u2013 King of Court", description: "Auto-start a new game after a loss. Choose Buckets, your player, and Walls in that order.", info: "While goals remain, Autopilot checks the loss recap, opens the single-player court menu and presses Start once the lineup is ready.", checked: settings.autoStartKingOfCourt, disabled: locked, onChange: autoStartKingOfCourt => void save({ autoStartKingOfCourt }) }),
                React.createElement(Toggle, { label: "Open Court Athletics \u2013 Play again", description: "Auto-start the next Open Run after a game ends.", info: "While goals remain, Autopilot presses A on both recap pages, A again at the blackboard and then Start.", checked: settings.autoStartOpenRun, disabled: locked, onChange: autoStartOpenRun => void save({ autoStartOpenRun }) }))),
        React.createElement(GameModeTabs, { value: mode.id, locked: active || loading, onChange: gameMode => void save({ gameMode }) }),
        React.createElement("div", { className: "page-stack", role: "tabpanel", id: modePanelId, "aria-labelledby": modeTabId(mode.id) },
            React.createElement(Card, { title: "Live Autopilot (offline only)", description: `Plays ${mode.label} with the settings in this tab. Starting also enables Auto-Green and Lockdown Defender. ${settings.ignoreControllerInput ? 'Use the player overlay to toggle Autopilot or press F9 to stop.' : 'Use the controller or press F9 to stop.'}` },
                React.createElement("div", { className: "stack" },
                    React.createElement("div", { className: "row" },
                        React.createElement(Button, { variant: active ? 'danger' : 'primary', active: active, disabled: !active && (busy || loading || !connected), onClick: () => void run('autopilotSet', { id, enabled: !active }) }, active ? 'Stop Autopilot' : 'Start Autopilot'),
                        !running && React.createElement(Button, { disabled: busy, onClick: () => void run('start', { loadModel: false }) }, "Start capture"),
                        !connected && React.createElement(Button, { disabled: busy, onClick: () => void run('connectOutput') }, "Connect controller output")),
                    React.createElement(Toggle, { label: "Ignore controller input during Autopilot", description: "Keep stick drift from shutting off Autopilot. Controller input still navigates media player overlays so you can toggle Autopilot manually.", info: "Blocks physical sticks, triggers, buttons, and paddles from reaching the game or stopping Autopilot while it is running. Open the player overlay with Guide or View+Menu to toggle Autopilot, or press F9 to stop.", checked: settings.ignoreControllerInput, disabled: locked, onChange: ignoreControllerInput => void save({ ignoreControllerInput }) }),
                    React.createElement("p", { role: "status" }, active ? (live?.message ?? 'Autopilot active.') : (live?.message ?? 'Off. You have manual control.')),
                    details && (details.phase || details.action || details.points != null || details.zone || details.clock != null) && (React.createElement("div", { className: "row" },
                        details.phase && React.createElement(Badge, { tone: "neutral" }, String(details.phase)),
                        details.action && React.createElement(Badge, { tone: "neutral" }, String(details.action)),
                        (details.phase === 'TheirBall' || details.phase === 'OurBall') && details.clock !== 24 && (React.createElement(Badge, { tone: details.across == null ? 'neutral' : 'success' }, details.across == null ? 'Locating player' : 'Player tracked')),
                        details.points != null && React.createElement(Badge, { tone: "neutral" }, 'PTS ' + details.points),
                        details.zone && React.createElement(Badge, { tone: "neutral" }, {
                            Post: 'Post (key)', MidRange: 'Mid-range', ThreePoint: '3-point', OutsideCourt: 'Outside court', Backcourt: 'Backcourt',
                        }[details.zone]),
                        details.clock != null && React.createElement(Badge, { tone: "neutral" }, 'SC ' + details.clock))),
                    details?.actionNotice && React.createElement(Notice, { tone: "info" }, String(details.actionNotice)),
                    error && React.createElement(Notice, { tone: "danger" }, error))),
            React.createElement(Card, { title: "Gameplay", description: active ? 'Stop Autopilot to change these settings.' : `Saved for ${mode.label}. Changes apply to the next run.` },
                React.createElement("div", { className: "stack" },
                    React.createElement(Field, { label: "Shot selection", info: "Single goals stop at the target. Sequential goals finish mid-range first, then threes." },
                        React.createElement(Select, { value: settings.shotSelection, disabled: locked, onValueChange: shotSelection => void save({ shotSelection: shotSelection }) },
                            React.createElement(SelectOption, { value: "midRangeOnly" }, "Mid-range only"),
                            React.createElement(SelectOption, { value: "threePointOnly" }, "Three-point only"),
                            React.createElement(SelectOption, { value: "sequential" }, "Sequential goals"))),
                    React.createElement(Toggle, { label: "Don't pass", checked: settings.dontPass, disabled: locked, info: "Repeat A while a teammate\u2019s ball-handler indicator is visible. Pause immediately when it disappears or the ball reaches your hands. A confirmed catch stops calls for this possession.", onChange: dontPass => void save({ dontPass }) }),
                    React.createElement(Field, { label: "Seconds between calls for the ball", info: "The first call is queued with the inbound sprint. Forward and RT stay held as A releases and presses again. This interval controls repeat calls while a teammate has the ball." },
                        React.createElement(Select, { value: String(settings.callForPassIntervalSeconds), disabled: locked, onValueChange: value => void save({ callForPassIntervalSeconds: Number(value) }) }, Array.from({ length: 20 }, (_, i) => (i + 1) / 2).map(seconds => React.createElement(SelectOption, { key: seconds, value: String(seconds) },
                            seconds.toFixed(1),
                            " s")))))),
            React.createElement(ShotCreation, { key: controller?.state?.activeProfile?.id + mode.id, mode: mode.label, value: settings.creation, locked: locked, save: creation => void save({ creation }) })),
        React.createElement(Card, { title: "Shooting goals", description: "Both game modes count toward the same goals, and progress carries across games. Post shots and shots inside the key do not count toward the mid-range goal." },
            React.createElement("div", { className: "stack" },
                React.createElement(MetricGrid, { columns: 2 },
                    React.createElement(MetricTile, { label: "Mid-range", value: midDone, unit: '/ ' + midTarget, detail: "Outside the key and inside the arc." },
                        React.createElement(Meter, { value: midDone, max: midTarget, label: "Mid-range progress" })),
                    React.createElement(MetricTile, { label: "Three-point", value: threeDone, unit: '/ ' + threeTarget, detail: "Beyond the arc or the corner line." },
                        React.createElement(Meter, { value: threeDone, max: threeTarget, label: "Three-point progress" }))),
                React.createElement("div", { className: "row" },
                    React.createElement(Button, { disabled: locked, onClick: () => void run('autopilotResetProgress', { id, scope: 'midRange' }) }, "Reset mid-range"),
                    React.createElement(Button, { disabled: locked, onClick: () => void run('autopilotResetProgress', { id, scope: 'threePoint' }) }, "Reset 3-point"),
                    React.createElement(Button, { disabled: locked, onClick: () => void run('autopilotResetProgress', { id, scope: 'all' }) }, "Reset both")),
                React.createElement(Field, { label: "Mid-range target makes", info: "Number of made two-point shots outside the key to record before completing this goal. Post shots are excluded." },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, disabled: loading || active, value: settings.midRangeTarget, onChange: event => void save({ midRangeTarget: Math.max(1, Number(event.target.value) || 600) }) })),
                React.createElement(Field, { label: "Three-point target makes", info: "Number of made shots beyond the arc or corner line to record before completing this goal." },
                    React.createElement(Input, { type: "number", min: 1, max: 10000, disabled: loading || active, value: settings.threePointTarget, onChange: event => void save({ threePointTarget: Math.max(1, Number(event.target.value) || 600) }) })),
                React.createElement(StatusText, null, "Marketplace installs these required add-ons automatically."),
                React.createElement("div", { className: "autopilot-prerequisites" },
                    React.createElement(Badge, { tone: "neutral" }, "Auto-Green"),
                    React.createElement(Badge, { tone: "neutral" }, "Lockdown Defender"),
                    React.createElement(Badge, { tone: "neutral" }, "Dribble Moves")))),
        React.createElement(ProgressHistory, { key: mode.id + '/' + controller?.state?.activeProfile?.id, command: command, mode: mode.id, profile: controller?.state?.activeProfile?.id, running: active, mid: midTarget - midDone, three: threeTarget - threeDone, enabled: !loading && status?.history?.state === 'ready' }),
        React.createElement(CourtOverlay, { value: settings, disabled: loading || busy, save: patch => void save(patch), running: running, guides: status?.guides, preview: status?.preview?.url }));
}
