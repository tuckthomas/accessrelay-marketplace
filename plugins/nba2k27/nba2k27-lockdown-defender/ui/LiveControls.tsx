import { React, Button, Card, Field, Notice, Select, SelectOption, Slider, Toggle, useEffect, useRef, useState, type VisionWorkspaceProps } from './host.js';

const id = 'nba2k27-lockdown-defender';
const controls = [
  ['SmallLeft', 'Upper left paddle'], ['SmallRight', 'Upper right paddle'],
  ['LargeLeft', 'Lower left paddle'], ['LargeRight', 'Lower right paddle'],
  ['LeftBumper', 'Left bumper'], ['RightBumper', 'Right bumper'], ['LeftTrigger', 'Left trigger'],
  ['LeftStick', 'Left stick click'], ['RightStick', 'Right stick click'],
] as const;
const sliders = [
  ['distance', 'Defensive distance', 2, 10, 0.5, ' ft',
    'Sets the gap between your defender and the matchup on the basket side. Decrease it to contest jumpers or increase it for more room to react to drives.'],
  ['aggression', 'Aggression', 10, 100, 5, '%',
    'Controls how far the left stick moves to close a gap. Raise it for quicker closeouts. Lower it if your defender overshoots.'],
  ['prediction', 'Prediction', 0, 350, 10, ' ms',
    'Projects both players’ positions this many milliseconds ahead. Lower it if fakes pull you out of position. At zero, the target uses current positions.'],
  ['smoothing', 'Movement smoothing', 0, 85, 5, '%',
    'Sets how much of the previous stick movement carries into the next adjustment. Higher values reduce jitter but slow changes of direction.'],
] as const;
const defaults = { control: 'SmallLeft', distance: 5, aggression: 85, prediction: 200, smoothing: 30,
  defenseMode: 'sagZone', sitPaint: false, smartLt: true, handsUp: true, rebound: true, attemptSteals: false };
const key = id + '.preferences';
function preferences(): typeof defaults {
  try {
    const saved = JSON.parse(localStorage.getItem(key) ?? 'null');
    if (controls.some(([value]) => value === saved?.control) &&
      sliders.every(([name, , min, max]) => Number.isFinite(saved[name]) && saved[name] >= min && saved[name] <= max))
      return { ...defaults, ...saved };
  } catch { /* A private webview can have storage disabled. */ }
  return defaults;
}

export function LiveControls({ status, command }: VisionWorkspaceProps) {
  const [settings, setSettings] = useState(preferences);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // Keep the native overlay in sync without arming movement or saving the enabled state.
  const pending = useRef<(() => void) | null>(null);
  useEffect(() => {
    if (settings === defaults) return;
    const save = () => {
      pending.current = null;
      void command('movementConfigure', { id, settings }).catch(reason =>
        setError(reason instanceof Error ? reason.message : String(reason)));
    };
    pending.current = save;
    const timer = setTimeout(save, 150);
    return () => clearTimeout(timer);
  }, [settings, command]);
  useEffect(() => () => pending.current?.(), []);
  const live = status?.movement;
  const enabled = live?.id === id && live.enabled;
  const locked = !!enabled || !!status?.autopilot?.active;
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
  return <Card title="Live defense" description="Hold to guard manually or start Autopilot for automatic defense. Settings apply on the next activation.">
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
      <Field label="Hold to guard" info="Choose a control you can hold while defending. Its usual game action stays active. Move the left stick to steer manually while retaining stance assistance. Release the control to stop.">
        <Select value={settings.control} disabled={locked} onValueChange={control => change({ control })}>
          {controls.map(([value, label]) => <SelectOption key={value} value={value}>{label}</SelectOption>)}
        </Select>
      </Field>
      <p>{settings.sitPaint ? `Hold ${selected} to protect the rim.` :
        `Hold ${selected} near your matchup. The closest player can be a teammate in street clothes.`}</p>
      <Toggle label="Sit Paint" checked={settings.sitPaint} disabled={locked}
        description="Stay near the rim to contest drives and rebound. Use in modes without defensive three seconds, such as Street Kings."
        info="Overrides assignment and fallback defense while guarding manually or running Autopilot. Enable Rebound for automatic rebound attempts in Autopilot."
        onChange={sitPaint => change({ sitPaint })} />
      <div className="form-grid">
        {sliders.map(([name, label, min, max, step, unit, info]) =>
          <Field key={name} label={label} info={info} valueText={settings[name] + unit}>
            <Slider disabled={locked || (settings.sitPaint && name === 'distance')} min={min} max={max} step={step} value={settings[name]}
              onChange={event => change({ [name]: Number(event.target.value) })} />
          </Field>)}
      </div>
      <Toggle label="Smart LT feathering" checked={settings.smartLt} disabled={locked}
        info="Hold LT for small corrections within 5.5 feet. Release beyond 7 feet, on sprint, or at 80% stick movement. Wait half a second before re-engaging."
        onChange={smartLt => change({ smartLt })} />
      <Toggle label="Auto hands-up contest" checked={settings.handsUp} disabled={locked}
        info="Hold the right stick up while LT is held or when the left stick is neutral on defense. Sprinting releases the contest. This does not press Y."
        onChange={handsUp => change({ handsUp })} />
      <Field label="Defense when the assignment is lost"
        info="Autopilot holds the assigned lane through a brief obstruction. Choose the fallback after tracking expires. Protect the paint avoids chasing the ball handler."
      >
        <Select value={settings.defenseMode} disabled={locked || settings.sitPaint} onValueChange={defenseMode => change({ defenseMode })}>
          <SelectOption value="sagZone">Protect the paint</SelectOption>
          <SelectOption value="ballHandler">Shade opponent ball-handler</SelectOption>
        </Select>
      </Field>
      <Toggle label="Rebound" checked={settings.rebound} disabled={locked}
        info="During Autopilot defense, move toward the rim after a detected shot release and jump once when in range."
        onChange={rebound => change({ rebound })} />
      <Toggle label="Attempt steals" checked={settings.attemptSteals} disabled={locked}
        info="During Autopilot defense, tap X on a confirmed low dribble in reach. Attempts are spaced at least 2.5 seconds apart and can cause fouls."
        onChange={attemptSteals => change({ attemptSteals })} />
      <p className="subtle">For combined use, start Auto-Green first. Defense shares its pose model and yields during shots. Disable defense to change settings.</p>
    </div>
  </Card>;
}
