import { React, Field, Input } from './host.js';

export type Box = { left: number; top: number; width: number; height: number };
export type Run = (action: string, args?: any, done?: (result: any) => void) => Promise<any>;

export const full: Box = { left: 0, top: 0, width: 1, height: 1 };

export const areas: readonly [string, string, string][] = [
  ['Gameplay', 'var(--roi-player)', 'Keep the full gameplay picture, including the court and space above it for raised hands and the ball. Leave out browser controls and black bars.'],
  ['Player anchor', 'var(--roi-meter)', 'Mark your intended player once, including their body and feet. Tracking follows the torso; the captured region adds room for raised hands and the ball.'],
  ['Meter anchor', 'var(--roi-feedback)', 'Mark the full meter search area while it is visible. Its position and size follow the player anchor.'],
  ['Shot feedback', 'var(--roi-identity)', 'Include the fixed HUD panel where timing, tempo and contest feedback appear.'],
  ['Court anchor', 'var(--accent)', 'Click four floor corners in order around the court. Court markings track camera motion; this outline does not crop the player’s upper body.'],
];

export const categories = ['Mixed / unclassified', 'Stationary', 'Catch-and-shoot', 'Off-dribble', 'Pull-up', 'Fade / leaner', 'Step-back', 'Free throw'];

export const num = (value: unknown, digits = 1) => typeof value === 'number' && Number.isFinite(value) ? value.toFixed(digits) : '—';

export const fresh = () => ({
  id: crypto.randomUUID(),
  name: "Custom - Point Guard - 6'6 (6'6 WS)",
  buildType: 'custom',
  goatBuild: '',
  position: 'PG',
  isOnline: false,
  heightInches: 78,
  wingspanInches: 78,
  threePointRating: 80,
  base: '',
  upperRelease1: '',
  upperRelease2: '',
  usesShotMeter: true,
  meterReleaseType: '',
  shotSpeed: 4,
  release1Percent: 50,
  cameraView: '2K',
  gamertag: '',
});

export function AnchorOverlay({ tracking, width, height }: { tracking: any; width: number; height: number }) {
  return <svg className="vision-anchor-overlay" viewBox={`0 0 ${width} ${height}`} role="img" aria-label="Tracked NBA capture anchors">
    <polygon points={(tracking.court ?? []).map((p: any) => `${p.x * width},${p.y * height}`).join(' ')} fill="none" stroke="var(--accent)" strokeWidth={2} vectorEffect="non-scaling-stroke" />
    {([
      ['Player', tracking.player, 'var(--roi-meter)'],
      ['Meter', tracking.meter, 'var(--roi-feedback)'],
      ['Feedback', tracking.feedback, 'var(--roi-identity)'],
    ] as const).map(([label, box, color]) => box && (
      <rect key={label} x={box.left * width} y={box.top * height} width={box.width * width} height={box.height * height}
        fill="none" stroke={tracking.valid ? color : 'var(--danger)'} strokeWidth={2} vectorEffect="non-scaling-stroke" />
    ))}
    {(tracking.keypoints ?? []).filter((point: any) => point.confidence >= 0.35).map((point: any, index: number) => (
      <circle key={index} cx={point.x * width} cy={point.y * height} r={3} fill="var(--roi-player)" vectorEffect="non-scaling-stroke" />
    ))}
  </svg>;
}

export function NumberField({ label, value, min, max, onChange, disabled = false }: {
  label: string; value: number; min: number; max: number; onChange: (value: number) => void; disabled?: boolean;
}) {
  return <Field label={label}>
    <Input type="number" value={Number.isFinite(value) ? value : ''} min={min} max={max} step={1} disabled={disabled}
      onChange={e => onChange(e.target.value === '' ? NaN : +e.target.value)} />
  </Field>;
}
