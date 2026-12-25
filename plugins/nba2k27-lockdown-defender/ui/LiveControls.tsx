import { React, Button, Card, Field, Notice, Select, SelectOption, Slider, useState, type VisionWorkspaceProps } from './host.js';

const id = 'nba2k27-lockdown-defender';
const controls = [
  ['SmallLeft', 'Upper left paddle'], ['SmallRight', 'Upper right paddle'],
  ['LargeLeft', 'Lower left paddle'], ['LargeRight', 'Lower right paddle'],
  ['LeftBumper', 'Left bumper'], ['RightBumper', 'Right bumper'], ['LeftTrigger', 'Left trigger'],
  ['LeftStick', 'Left stick click'], ['RightStick', 'Right stick click'],
] as const;
const sliders = [
  ['distance', 'Defensive distance', 2, 10, 0.5, ' ft'],
  ['aggression', 'Aggression', 10, 100, 5, '%'],
  ['prediction', 'Prediction', 0, 350, 10, ' ms'],
  ['smoothing', 'Movement smoothing', 0, 85, 5, '%'],
] as const;
const defaults = { control: 'SmallLeft', distance: 5, aggression: 85, prediction: 200, smoothing: 30 };
const key = id + '.preferences';
function preferences(): typeof defaults {
  try {
    const saved = JSON.parse(localStorage.getItem(key) ?? 'null');
    if (controls.some(([value]) => value === saved?.control) &&
      sliders.every(([name, , min, max]) => Number.isFinite(saved[name]) && saved[name] >= min && saved[name] <= max))
      return saved;
  } catch { /* A private webview can have storage disabled. */ }
  return defaults;
}

export function LiveControls({ status, command }: VisionWorkspaceProps) {
  const [settings, setSettings] = useState(preferences);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const live = status?.movement;
  const enabled = live?.id === id && live.enabled;
  const running = !!status?.session?.running;
  const connected = !!status?.controllerConnection?.connected;
  const selected = controls.find(([value]) => value === settings.control)?.[1];
  function change(patch: Partial<typeof defaults>) {
    const next = { ...settings, ...patch };
    setSettings(next);
    try { localStorage.setItem(key, JSON.stringify(next)); } catch { /* Keep session settings. */ }
  }
  async function run(action: string, args?: any) {
    setBusy(true); setError('');
    try { await command(action, args); }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  }
  return <Card title="Live defense" description="Off at startup. Release the control or move the left stick to take over. After an override, release and hold again.">
    <div className="stack">
      <div className="row">
        <Button active={!!enabled} disabled={!enabled && (busy || !running || !connected)}
          onClick={() => void run('movementSet', enabled ? { id, enabled: false } : { id, enabled: true, control: settings.control, settings })}>
          {enabled ? 'Disable Lockdown Defender' : 'Enable Lockdown Defender'}
        </Button>
        {!running && <Button disabled={busy} onClick={() => void run('start', { loadModel: false })}>Start capture</Button>}
        {!connected && <Button disabled={busy} onClick={() => void run('connectOutput')}>Connect controller output</Button>}
      </div>
      <p role="status">{enabled ? live.message : 'Off. You have manual control.'}</p>
      {error && <Notice tone="danger">{error}</Notice>}
      <Field label="Hold to guard">
        <Select value={settings.control} disabled={!!enabled} onValueChange={control => change({ control })}>
          {controls.map(([value, label]) => <SelectOption key={value} value={value}>{label}</SelectOption>)}
        </Select>
      </Field>
      <p>Hold {selected} near your matchup. The closest player can be a teammate in street clothes. The control still performs its usual game action.</p>
      <div className="form-grid">
        {sliders.map(([name, label, min, max, step, unit]) =>
          <Field key={name} label={label} valueText={settings[name] + unit}>
            <Slider disabled={!!enabled} min={min} max={max} step={step} value={settings[name]}
              onChange={event => change({ [name]: Number(event.target.value) })} />
          </Field>)}
      </div>
      <p className="subtle">For combined use, start Auto-Green first. Defense shares its pose model and yields during shots. Disable defense to change settings.</p>
    </div>
  </Card>;
}
