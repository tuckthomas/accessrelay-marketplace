import { React, useState, Button, Card, Field, Slider, Notice, type VisionWorkspaceProps } from './host.js';
import { pluginStyles } from './pluginStyles.js';

const id = 'gta-vi-deadeye';
const key = id + '.settings';
const defaults = { control: 'LeftTrigger', strength: 65, radius: 16 };
function preferences() {
  try {
    const value = JSON.parse(localStorage.getItem(key) ?? 'null');
    if (Number.isInteger(value?.strength) && value.strength >= 10 && value.strength <= 100 &&
      Number.isInteger(value?.radius) && value.radius >= 5 && value.radius <= 25)
      return { ...defaults, strength: Number(value.strength), radius: Number(value.radius) };
  } catch { /* Use the defaults if storage is unavailable. */ }
  return defaults;
}

export function GtaViDeadeyeWorkspace({ status, command }: VisionWorkspaceProps) {
  const [settings, setSettings] = useState(preferences);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const live = status?.movement;
  const enabled = live?.id === id && !!live.enabled;
  const other = !!live?.enabled && !enabled || !!status?.autopilot?.active;
  const running = !!status?.session?.running;
  const connected = !!status?.controllerConnection?.connected;
  async function run(action: string, payload?: object) {
    setError('');
    setBusy(true);
    try {
      if (action === 'movementSet' && !enabled) {
        await command('movementConfigure', { id, settings });
        try { localStorage.setItem(key, JSON.stringify(settings)); } catch { /* Already saved in Studio. */ }
      }
      await command(action, payload);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  }
  return <Card title="Head tracking" description="Hold LT with a weapon drawn to track a head near the crosshair. Release LT for manual aim.">
    <style>{pluginStyles}</style>
    <div className="deadeye-stack">
      <div className="row">
        {!running && <Button disabled={busy} onClick={() => void run('start', { loadModel: false })}>Start capture</Button>}
        {!connected && <Button disabled={busy} onClick={() => void run('connectOutput')}>Connect controller output</Button>}
        <Button active={enabled} disabled={busy || (!enabled && (other || !running || !connected))}
          onClick={() => void run('movementSet', enabled ? { id, enabled: false } :
            { id, enabled: true, control: settings.control, settings })}>
          {enabled ? 'Disable Deadeye' : 'Enable Deadeye'}
        </Button>
      </div>
      <p role="status">{enabled ? live.message : other ? 'Stop the active movement assistance before enabling Deadeye.' :
        'Off. Settings save when you enable Deadeye.'}</p>
      {error && <Notice tone="danger">{error}</Notice>}
      <div className="deadeye-grid">
        <Field label="Aim strength" valueText={settings.strength + '%'}
          info="Higher values move the camera faster. Lower this if the crosshair overshoots the head.">
          <Slider min={10} max={100} step={5} disabled={busy || enabled} value={settings.strength}
            onChange={e => setSettings({ ...settings, strength: Number(e.target.value) })} />
        </Field>
        <Field label="Acquisition radius" valueText={settings.radius + '%'}
          info="Maximum distance from the crosshair for the first lock, as a percentage of screen width.">
          <Slider min={5} max={25} step={1} disabled={busy || enabled} value={settings.radius}
            onChange={e => setSettings({ ...settings, radius: Number(e.target.value) })} />
        </Field>
      </div>
      <p>Flick the right stick left or right to change targets. Center the stick between flicks.
        Hold the stick to steer manually. RT stays under your control.</p>
      <p>Selection uses visible head positions. Allies and bystanders can also be selected.</p>
    </div>
  </Card>;
}
