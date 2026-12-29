import { LiveControls } from './LiveControls.js';
import { React, Button, Card, Field, Input, Notice, Slider, useRef, useState, type VisionWorkspaceProps } from './host.js';
import { pluginStyles } from './pluginStyles.js';

type Point = { across: number; out: number };
type Scan = { seconds: number; view: {
  state: string; me?: { at: Point }; matchup?: { at: Point };
  wish?: { target: Point; reason: string };
} };
const labels = new Map(Object.entries({
  noPlayer: 'Player hidden', noHoop: 'Hoop hidden', off: 'Tracking off', choosing: 'Finding matchup',
  nobodyClose: 'Nobody in range', matchupHidden: 'Matchup hidden', guarding: 'Guarding',
  giveGround: 'Give ground', aroundScreen: 'Step around screen', set: 'Hold position', mirror: 'Mirror matchup'
}));
function validPoint(p: Point | undefined) {
  return p && Number.isFinite(p.across) && Number.isFinite(p.out);
}
function readScans(text: string): Scan[] {
  const data = JSON.parse(text);
  if (!Array.isArray(data) || !data.length || !data.every((row: Scan, i) =>
    Number.isFinite(row?.seconds) && (!i || row.seconds >= data[i-1].seconds) &&
    typeof row.view?.state === 'string' && (!row.view.me || validPoint(row.view.me.at)) &&
    (!row.view.matchup || validPoint(row.view.matchup.at)) &&
    (!row.view.wish || (validPoint(row.view.wish.target) && typeof row.view.wish.reason === 'string'))))
    throw new Error();
  return data;
}

function Court({ me, matchup, target }: { me?: Point; matchup?: Point; target?: Point }) {
  return <div className="lockdown-court">
    <svg viewBox="-27 -7 54 51" role="img" aria-label="Defensive half court with the basket at the top">
      <g fill="none" stroke="currentColor" strokeWidth=".22" opacity=".5">
        <rect x="-25" y="-5.25" width="50" height="47" />
        <path d="M-8 -5.25 V13.75 H8 V-5.25 M-22 -5.25 V8.95 A23.75 23.75 0 0 0 22 8.95 V-5.25" />
        <circle cy="13.75" r="6" />
        <path d="M-3 -1.25 H3 M-4 0 A4 4 0 0 0 4 0" />
        <circle r=".75" />
      </g>
      {me && target && <line x1={me.across} y1={me.out} x2={target.across} y2={target.out}
        stroke="currentColor" strokeDasharray=".6 .45" strokeWidth=".25" />}
      {matchup && <rect x={matchup.across - .85} y={matchup.out - .85} width="1.7" height="1.7" fill="var(--danger)" />}
      {me && <circle cx={me.across} cy={me.out} r=".85" fill="var(--accent)" />}
      {target && <circle cx={target.across} cy={target.out} r="1.2" fill="none" stroke="currentColor" strokeWidth=".3" />}
    </svg>
    <p>● You　■ Matchup　○ Suggested position</p>
  </div>;
}

export function Nba2k27LockdownDefenderWorkspace(props: VisionWorkspaceProps) {
  const [rows, setRows] = useState<Scan[]>([]);
  const [index, setIndex] = useState(0);
  const [error, setError] = useState('');
  const request = useRef(0);
  async function open(file?: File) {
    const id = ++request.current;
    setRows([]); setError(''); setIndex(0);
    if (!file) return;
    if (file.size > 64 * 1024 * 1024) { setError('Choose a report under 64 MB.'); return; }
    try {
      const data = readScans(await file.text());
      if (id !== request.current) return;
      setIndex(Math.max(0, data.findIndex(row => row.view.wish)));
      setRows(data);
    } catch {
      if (id === request.current) setError('Choose the JSON report from --defense-replay. Raw scans and ghost files have a different format.');
    }
  }
  const current = rows[index];
  const view = current?.view;
  const me = view?.me?.at, matchup = view?.matchup?.at, target = view?.wish?.target;
  const distance = (a: Point, b: Point) => Math.hypot(a.across - b.across, a.out - b.out).toFixed(1) + ' ft';
  return <><LiveControls {...props} /><Card title="Defensive replay" description="Review a recorded matchup without starting capture or sending controller input.">
    <style>{pluginStyles}</style>
    <div className="stack">
      <Field label="Replay report" info="Open a saved defense replay report to inspect tracking and movement decisions without controlling your player.">
        <Input type="file" accept=".json" onChange={event => void open(event.currentTarget.files?.[0])} />
      </Field>
      {error && <Notice tone="danger">{error}</Notice>}
      {!current && !error && <p>Choose the report.json file produced by --defense-replay. You can reuse saved pose scans without analyzing the video again.</p>}
      {current && <>
        <Field label="Scan" info="Choose a recorded observation. The court diagram, matchup distance and movement recommendation update together." valueText={current.seconds.toFixed(2) + ' s · ' + (index + 1) + ' / ' + rows.length}>
          <Slider min={0} max={rows.length - 1} step={1} value={index} onChange={event => setIndex(Number(event.target.value))} />
        </Field>
        <div className="row">
          <Button disabled={!index} onClick={() => setIndex(index - 1)}>Previous scan</Button>
          <Button disabled={index === rows.length - 1} onClick={() => setIndex(index + 1)}>Next scan</Button>
        </div>
        <p role="status">{labels.get(view.state) ?? view.state}{view.wish && ' · ' + (labels.get(view.wish.reason) ?? view.wish.reason)}</p>
        {(me || matchup) && <Court me={me} matchup={matchup} target={target} />}
        {me && matchup && <p>Matchup distance · {distance(me, matchup)}</p>}
        {me && target && <p>Distance to suggested position · {distance(me, target)}</p>}
      </>}
    </div>
  </Card></>;
}
