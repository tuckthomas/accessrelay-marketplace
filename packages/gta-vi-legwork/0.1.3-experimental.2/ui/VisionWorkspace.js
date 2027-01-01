import { React, useState, Button, Card, Field, Slider, Notice } from './host.js';
import { pluginStyles } from './pluginStyles.js';
const id = 'gta-vi-legwork';
const key = id + '.settings';
const defaults = { control: 'LeftTrigger', shotsPerTarget: 2, strength: 65, radius: 16 };
function preferences() {
    try {
        const value = JSON.parse(localStorage.getItem(key) ?? 'null');
        if (Number.isInteger(value?.shotsPerTarget) && value.shotsPerTarget >= 1 && value.shotsPerTarget <= 10 &&
            Number.isInteger(value.strength) && value.strength >= 10 && value.strength <= 100 &&
            Number.isInteger(value?.radius) && value.radius >= 5 && value.radius <= 25)
            return { ...defaults, shotsPerTarget: Number(value.shotsPerTarget), strength: Number(value.strength), radius: Number(value.radius) };
    }
    catch { /* Use the defaults if storage is unavailable. */ }
    return defaults;
}
export function GtaViLegworkWorkspace({ status, command }) {
    const [settings, setSettings] = useState(preferences);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const live = status?.movement;
    const enabled = live?.id === id && !!live.enabled;
    const other = !!live?.enabled && !enabled || !!status?.autopilot?.active;
    const running = !!status?.session?.running;
    const connected = !!status?.controllerConnection?.connected;
    async function run(action, payload) {
        setError('');
        setBusy(true);
        try {
            if (action === 'movementSet' && !enabled) {
                await command('movementConfigure', { id, settings });
                try {
                    localStorage.setItem(key, JSON.stringify(settings));
                }
                catch { /* Already saved in Studio. */ }
            }
            await command(action, payload);
        }
        catch (e) {
            setError(e instanceof Error ? e.message : String(e));
        }
        finally {
            setBusy(false);
        }
    }
    return React.createElement(Card, { title: "Leg shots", description: "Hold LT to aim at a visible leg, fire automatically, then move to the next person. Release LT to stop and reset the sequence." },
        React.createElement("style", null, pluginStyles),
        React.createElement("div", { className: "legwork-stack" },
            React.createElement("div", { className: "row" },
                !running && React.createElement(Button, { disabled: busy, onClick: () => void run('start', { loadModel: false }) }, "Start capture"),
                !connected && React.createElement(Button, { disabled: busy, onClick: () => void run('connectOutput') }, "Connect controller output"),
                React.createElement(Button, { active: enabled, disabled: busy || (!enabled && (other || !running || !connected)), onClick: () => void run('movementSet', enabled ? { id, enabled: false } :
                        { id, enabled: true, control: settings.control, settings }) }, enabled ? 'Disable Legwork' : 'Enable Legwork')),
            React.createElement("p", { role: "status" }, enabled ? live.message : other ? 'Stop the active movement assistance before enabling Legwork.' :
                'Off. Settings save when you enable Legwork.'),
            error && React.createElement(Notice, { tone: "danger" }, error),
            React.createElement("div", { className: "legwork-grid" },
                React.createElement(Field, { label: "Shots per target", valueText: String(settings.shotsPerTarget), info: "The magazine count must drop before a round counts. Use a single-shot weapon for precise counts." },
                    React.createElement(Slider, { "aria-label": "Shots per target", min: 1, max: 10, step: 1, disabled: busy || enabled, value: settings.shotsPerTarget, onChange: e => setSettings({ ...settings, shotsPerTarget: Number(e.target.value) }) })),
                React.createElement(Field, { label: "Aim strength", valueText: settings.strength + '%', info: "Lower this if the crosshair overshoots the leg." },
                    React.createElement(Slider, { "aria-label": "Aim strength", min: 10, max: 100, step: 5, disabled: busy || enabled, value: settings.strength, onChange: e => setSettings({ ...settings, strength: Number(e.target.value) }) })),
                React.createElement(Field, { label: "Acquisition radius", valueText: settings.radius + '%', info: "Maximum distance from the crosshair for the first lock, as a percentage of screen width." },
                    React.createElement(Slider, { "aria-label": "Acquisition radius", min: 5, max: 25, step: 1, disabled: busy || enabled, value: settings.radius, onChange: e => setSettings({ ...settings, radius: Number(e.target.value) }) }))),
            React.createElement("p", null, "Keep the ammunition display visible. Flick the right stick left or right to switch targets. Hold the stick to steer manually."),
            React.createElement("p", null, "Legwork can also select allies and bystanders. The counter shows rounds fired, not confirmed hits.")));
}
