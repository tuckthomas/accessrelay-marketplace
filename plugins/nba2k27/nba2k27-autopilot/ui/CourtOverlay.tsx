import { React, Card, Toggle } from './host.js';

export type CourtOptions = { showPaint: boolean; showThreePoint: boolean; showMidRange: boolean };
type GuidePath = {
  ink: 'primary' | 'secondary' | 'accent';
  points: { x: number; y: number }[];
  estimated: boolean;
  fill: boolean;
};
type Guides = { width: number; height: number; paths: GuidePath[] };

function Diagram({ value }: { value: CourtOptions }) {
  // Geometry preview in feet. The baseline is 5.25 ft behind the rim.
  const join = 5.25 + Math.sqrt(23.75 ** 2 - 22 ** 2);
  const arc = `M-22 0 V${join} A23.75 23.75 0 0 0 22 ${join} V0`;
  return <svg role="img" aria-label="Court diagram" viewBox="-27 -2 54 34">
    <g fill="none" stroke="currentColor" opacity=".4" strokeWidth=".2">
      <path d="M-25 31 V0 H25 V31 M-3 4 H3 M0 4 V4.5" />
      <circle cx="0" cy="5.25" r=".75" />
    </g>
    {value.showMidRange && <path d={arc + ' H8 V19 H-8 V0 Z'} className="accent court-area" />}
    {value.showPaint && <rect x="-8" y="0" width="16" height="19" className="secondary court-line" />}
    {value.showThreePoint && <path d={arc} className="primary court-line" />}
  </svg>;
}

function LiveGuides({ guides, preview, value }: { guides: Guides; preview?: string; value: CourtOptions }) {
  const { width, height, paths } = guides;
  const visible = { primary: value.showThreePoint, secondary: value.showPaint, accent: value.showMidRange };
  return <svg role="img" aria-label="Live court overlay" viewBox={`0 0 ${width} ${height}`}>
    {preview && <image href={preview} width={width} height={height} opacity=".65" />}
    {paths.map(({ ink, points, fill, estimated }, i) => {
      if (!visible[ink]) return null;
      const coordinates = points.map(p => `${p.x * width},${p.y * height}`).join(' ');
      return fill ? <polygon key={i} className={ink + ' court-area'} points={coordinates} /> :
        <polyline key={i} className={ink + ' court-line' + (estimated ? ' estimated' : '')} points={coordinates} />;
    })}
  </svg>;
}

export function CourtOverlay({ value, disabled, save, running, guides, preview }: {
  value: CourtOptions; disabled: boolean; save: (patch: Partial<CourtOptions>) => void;
  running: boolean; guides?: Guides; preview?: string;
}) {
  const enabled = value.showPaint || value.showThreePoint || value.showMidRange;
  const live = enabled && running && guides?.paths?.length;
  return <Card title="Court overlay" description="Show guides in the player during capture. Change them here or in the player’s Autopilot menu.">
    <div className="autopilot-court">
      <div className="stack">
        <Toggle label="Paint boundary" checked={value.showPaint} disabled={disabled}
          info="Outline the lane up to the free-throw line." onChange={showPaint => save({ showPaint })} />
        <Toggle label="Three-point line" checked={value.showThreePoint} disabled={disabled}
          info="Trace the arc and both straight corner lines." onChange={showThreePoint => save({ showThreePoint })} />
        <Toggle label="Mid-range area" checked={value.showMidRange} disabled={disabled}
          info="Highlight the space between the lane and the three-point line." onChange={showMidRange => save({ showMidRange })} />
        <p>Solid lines show detected markings. Dashed lines show estimates.</p>
      </div>
      <figure>
        {live && guides ? <LiveGuides guides={guides} preview={preview} value={value} /> : <Diagram value={value} />}
        <figcaption>{live ? 'Live court overlay' : enabled && running ? 'Court diagram · Waiting for a clear view of the basket' :
          enabled ? 'Court diagram · Start capture for live guides' : 'Court diagram · Guides off'}</figcaption>
      </figure>
    </div>
  </Card>;
}
