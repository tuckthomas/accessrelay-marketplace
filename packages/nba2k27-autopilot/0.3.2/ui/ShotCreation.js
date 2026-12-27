import { React, Card, Field, Input, Toggle, useState } from './host.js';
export const creationDefaults = {
    createSpace: true, useDribbleMoves: true, allowCounters: true, allowStepbacks: true,
    allowHesitations: true, quickStop: true, shootWhenOpen: true, avoidContestedShots: true,
    varyShotLocations: true, minDistanceFt: 12, maxDistanceFt: 21, separationFt: 4.5,
    maxMoves: 3, predictionMs: 250, urgencySeconds: 5, aggressiveness: 70,
};
const switches = [
    ['createSpace', 'Create space'], ['useDribbleMoves', 'Use dribble moves'],
    ['allowCounters', 'Allow counters'], ['allowStepbacks', 'Allow stepbacks'],
    ['allowHesitations', 'Allow hesitations'], ['quickStop', 'Quick Stop'],
    ['shootWhenOpen', 'Shoot when open'], ['avoidContestedShots', 'Avoid contested shots'],
    ['varyShotLocations', 'Vary shot locations'],
];
const numeric = [
    ['minDistanceFt', 'Preferred mid-range minimum (ft)', 1, 23.75, 0.25],
    ['maxDistanceFt', 'Preferred mid-range maximum (ft)', 1, 23.75, 0.25],
    ['separationFt', 'Desired separation at release (ft)', 1, 12, 0.25],
    ['maxMoves', 'Maximum consecutive moves including counters', 1, 6, 1],
    ['predictionMs', 'Defender prediction horizon (ms)', 0, 1000, 1],
    ['urgencySeconds', 'Shot-clock urgency (seconds)', 1, 23, 1],
    ['aggressiveness', 'Offensive aggressiveness (%)', 0, 100, 1],
];
export function ShotCreation({ value, locked, save }) {
    const [draft, setDraft] = useState(null);
    return React.createElement(Card, { title: "Shot creation", description: "Saved for the active controller profile. Preferred distances guide positioning within the selected shot zone." },
        React.createElement("div", { className: "stack" },
            switches.map(([key, label]) => React.createElement(Toggle, { key: key, label: label, disabled: locked, checked: value[key], onChange: checked => save({ ...value, [key]: checked }) })),
            numeric.map(([key, label, min, max, step]) => React.createElement(Field, { key: key, label: label },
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
