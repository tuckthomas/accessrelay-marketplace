import { React, Card, Field, Input, Slider, Toggle, useState } from './host.js';
export const creationDefaults = {
    createSpace: true, useScreens: true, useDribbleMoves: true, allowCounters: true, allowStepbacks: true,
    allowHesitations: true, quickStop: true, shootWhenOpen: true, avoidContestedShots: true,
    varyShotLocations: true, minDistanceFt: 12, maxDistanceFt: 21, separationFt: 4.5,
    maxMidRangeShotFt: 23.75, maxThreePointShotFt: 27.5, cornerThreePreference: 25,
    maxMoves: 3, predictionMs: 250, urgencySeconds: 5, aggressiveness: 70,
};
const switches = [
    ['createSpace', 'Create space'], ['useScreens', 'Call for a pick'], ['useDribbleMoves', 'Use dribble moves'],
    ['allowCounters', 'Allow counters'], ['allowStepbacks', 'Allow stepbacks'],
    ['allowHesitations', 'Allow hesitations'], ['quickStop', 'Quick Stop'],
    ['shootWhenOpen', 'Shoot when open'], ['avoidContestedShots', 'Avoid contested shots'],
    ['varyShotLocations', 'Vary shot locations'],
];
const numeric = [
    ['maxThreePointShotFt', 'Maximum three-point distance (ft)', 23, 41.75, 0.25],
    ['maxMidRangeShotFt', 'Maximum mid-range distance (ft)', 10, 23.75, 0.25],
    ['minDistanceFt', 'Preferred mid-range minimum (ft)', 1, 23.75, 0.25],
    ['maxDistanceFt', 'Preferred mid-range maximum (ft)', 1, 23.75, 0.25],
    ['separationFt', 'Desired separation at release (ft)', 1, 12, 0.25],
    ['maxMoves', 'Maximum consecutive moves including counters', 1, 6, 1],
    ['predictionMs', 'Offensive lookahead (ms)', 0, 1000, 1],
    ['urgencySeconds', 'Shot-clock urgency (seconds)', 1, 23, 1],
    ['aggressiveness', 'Offensive aggressiveness (%)', 0, 100, 1],
];
const help = {
    createSpace: 'Use screens and individual moves to get open when guarded.',
    useScreens: 'With Create space enabled, hold LB when guarded with the ball and turn around the approaching screener. Skip the pick on a short clock.',
    useDribbleMoves: 'Run the installed Dribble Moves scripts for the detected ball hand.',
    allowCounters: 'Allow another move after a defender closes the opening created by the previous one.',
    allowStepbacks: 'Include stepbacks when the predicted landing stays in the selected shooting zone.',
    allowHesitations: 'Include hesitation moves when choosing how to attack a defender.',
    quickStop: 'Use Quick Stop from Dribble Moves to slow down before shooting when momentum would carry you out of an opening.',
    shootWhenOpen: 'Take a balanced opening outside the preferred range while respecting both maximum distances.',
    avoidContestedShots: 'Seek more separation before shooting. The final seconds of the shot clock allow an urgent attempt.',
    varyShotLocations: 'Vary the choice between similarly open spots across possessions.',
    cornerThreePreference: 'At 0%, skip corner threes. Lower values favor the wings and top of the arc. At 100%, prefer an open corner when choosing a new spot. This controls positioning with or without the ball, not the percentage of shots taken.',
    minDistanceFt: 'Prefer mid-range shots at least this far from the basket. The key is always excluded.',
    maxDistanceFt: 'Prefer mid-range shots within this distance. The three-point line still limits the zone.',
    maxThreePointShotFt: 'Never attempt a three beyond this distance from the rim, even with the clock running down. Low limits can restrict shots to the corners.',
    maxMidRangeShotFt: 'Never attempt a mid-range shot beyond this distance from the rim. This limit overrides preferred distances and the shot clock.',
    separationFt: 'The projected gap to the nearest defender that qualifies as an open shot.',
    maxMoves: 'Limit individual dribble moves and counters during a single possession.',
    predictionMs: 'On offense, project nearby defenders ahead by this much when comparing openings. Lockdown controls movement prediction on defense.',
    urgencySeconds: 'With this many seconds remaining, prioritize a legal shot over another move.',
    aggressiveness: 'Higher values favor openings that take less time to reach.'
};
export function ShotCreation({ mode, value, locked, save }) {
    const [draft, setDraft] = useState(null);
    const [drag, setDrag] = useState(null);
    const preference = drag ?? value.cornerThreePreference;
    function commitPreference(next) {
        setDrag(null);
        if (!locked && next !== value.cornerThreePreference)
            save({ ...value, cornerThreePreference: next });
    }
    return React.createElement(Card, { title: "Shot creation", description: `Saved for ${mode} and the active controller profile. Maximum distances apply at release, including on a short clock. Preferred distances guide positioning.` },
        React.createElement("div", { className: "stack" },
            switches.map(([key, label]) => React.createElement(Toggle, { key: key, label: label, info: help[key], disabled: locked, checked: value[key], onChange: checked => save({ ...value, [key]: checked }) })),
            React.createElement(Field, { label: "Corner three preference", valueText: preference + '%', info: help.cornerThreePreference },
                React.createElement(Slider, { min: 0, max: 100, step: 5, value: preference, disabled: locked, "aria-valuetext": preference === 0 ? 'Off' : preference + '%', onPointerDown: () => setDrag(value.cornerThreePreference), onChange: event => drag === null ? commitPreference(event.target.valueAsNumber) : setDrag(event.target.valueAsNumber), onPointerUp: event => commitPreference(event.currentTarget.valueAsNumber), onPointerCancel: () => setDrag(null), onBlur: () => { if (drag !== null)
                        commitPreference(drag); } })),
            numeric.map(([key, label, min, max, step]) => React.createElement(Field, { key: key, label: label, info: help[key] },
                React.createElement(Input, { type: "number", min: min, max: max, step: step, disabled: locked, value: draft?.field === key ? draft.text : value[key], onChange: event => setDraft({ field: key, text: event.target.value }), onKeyDown: event => {
                        if (event.key === 'Enter')
                            event.currentTarget.blur();
                        if (event.key === 'Escape')
                            setDraft(null);
                    }, onBlur: event => {
                        setDraft(null);
                        const number = event.currentTarget.valueAsNumber;
                        if (!locked && Number.isFinite(number) && number !== value[key])
                            save({ ...value, [key]: number });
                    } })))));
}
