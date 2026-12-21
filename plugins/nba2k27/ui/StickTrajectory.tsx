import { React, useEffect, useState, Badge, Button, Card } from './host.js';

export type StickTrajectory = {
  durationMs: number; fullUpHoldMs: number; anchorFraction: number;
  anchorTimeFraction: number; smooth: boolean; automaticDown: boolean;
};

const ms = (value: number) => Number(value.toFixed(3)).toString().replace('-', '−');

export function StickTrajectoryGraph({ stroke, correctionMs }: { stroke: StickTrajectory; correctionMs: number }) {
  const { durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, smooth, automaticDown } = stroke;
  const start = correctionMs - anchorTimeFraction * durationMs;
  const up = start + durationMs, neutral = up + fullUpHoldMs;

  // Use readable time ticks near the shot, even for a large signed correction.
  const roughTick = (neutral - start) / 4;
  const magnitude = 10 ** Math.floor(Math.log10(roughTick));
  const tick = ([1, 2, 5, 10].find(step => step * magnitude >= roughTick) ?? 10) * magnitude;
  const first = Math.floor(start / tick) * tick, last = Math.ceil(neutral / tick) * tick;
  const span = Math.max(1, last - first);
  const ticks = Array.from({ length: Math.round(span / tick) + 1 }, (_, i) => first + i * tick);
  const x = (time: number) => 100 * (time - first) / span;
  // Cubic control points one third apart in time give the engine's 3t² − 2t³ smoothstep.
  const ramp = smooth
    ? `C ${x(start + durationMs / 3)} 100 ${x(up - durationMs / 3)} 0 ${x(up)} 0`
    : `L ${x(up)} 0`;
  const down = automaticDown ? `M 0 100 H ${x(start)}` : `M ${x(start)} 100`;
  const path = `${down} ${ramp} H ${x(neutral)} V 50 H 100`;
  const areaPath = `${path} V 100 H ${automaticDown ? 0 : x(start)} Z`;
  const anchor = `${ms(correctionMs)} ms`;
  const description = `${automaticDown ? 'The shot input sends the right stick down. The hold varies with the meter.' : 'The physical stick supplies the initial down hold.'} The ${smooth ? 'smooth' : 'linear'} upstroke takes ${ms(durationMs)} ms. The release point is ${anchor} relative to the delay-compensated meter target. The stick holds full up for ${ms(fullUpHoldMs)} ms and returns to center. Horizontal output stays centered during the assisted stroke.`;

  const [playing, setPlaying] = useState(false);
  const [animTime, setAnimTime] = useState<number | null>(null);
  const [scrubTime, setScrubTime] = useState<number | null>(null);

  useEffect(() => {
    setPlaying(false);
    setAnimTime(null);
    setScrubTime(null);
  }, [durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, smooth, automaticDown, correctionMs]);

  useEffect(() => {
    if (!playing) { setAnimTime(null); return; }
    const leadWait = automaticDown ? 28 : 0;
    const total = leadWait + span + 20;
    const started = performance.now();
    let frame = 0;
    const step = (now: number) => {
      const elapsed = ((now - started) * 0.2) % total;
      setAnimTime(first - leadWait + elapsed);
      frame = requestAnimationFrame(step);
    };
    frame = requestAnimationFrame(step);
    return () => cancelAnimationFrame(frame);
  }, [playing, automaticDown, first, span]);

  function evalStickY(t: number) {
    if (t < start) return automaticDown ? -1 : -1;
    if (t <= up) {
      const u = Math.max(0, Math.min(1, (t - start) / durationMs));
      const s = smooth ? (3 * u * u - 2 * u * u * u) : u;
      return -1 + 2 * s;
    }
    if (t <= neutral) return 1;
    return 0;
  }

  function phaseLabel(t: number) {
    if (t < first && automaticDown) return 'Waiting for meter';
    if (t < start) return automaticDown ? 'Down hold' : 'Physical stick';
    if (t <= up) return Math.abs(t - correctionMs) <= 2.5 ? 'Release target' : 'Upstroke';
    if (t <= neutral) return 'Full-up hold';
    return 'Centered';
  }

  const activeTime = animTime ?? scrubTime ?? correctionMs;
  const activeY = evalStickY(activeTime);
  const activePct = Math.round(activeY * 100);
  const activeText = activePct === 0 ? 'Centered (0%)' : activePct > 0 ? `+${activePct}% Up` : `${activePct}% Down`;
  const thumbPx = -activeY * 28;
  const upstrokeWidth = Math.max(0, x(up) - x(start));
  const holdWidth = Math.max(0, x(neutral) - x(up));
  const cursorVisible = animTime !== null || scrubTime !== null;
  const cursorInTimed = activeTime >= first && activeTime <= last;

  return <Card title="Auto-green stick trajectory"><figure className="nba-stick-graph">
    <div className="nba-stick-key">
      <div className="nba-stick-meta">
        <Badge tone="neutral">{smooth ? 'Smoothstep' : 'Linear'} · {automaticDown ? 'Auto down' : 'Physical stick'}</Badge>
        <Button active={playing} onClick={() => setPlaying(value => !value)}>
          {playing ? 'Pause' : 'Preview 0.2×'}
        </Button>
      </div>
      <div className="nba-stick-kpis">
        <span className="nba-stick-chip">Upstroke <strong>{ms(durationMs)} ms</strong></span>
        <span className="nba-stick-chip">Hold <strong>{ms(fullUpHoldMs)} ms</strong></span>
        <span className="nba-stick-pill"><i aria-hidden="true" />Release point {anchor}</span>
      </div>
    </div>

    <div className="nba-stick-stage">
      <div className="nba-stick-surface">
        <div className="nba-stick-surface-head">
          <span>{cursorVisible ? `${activeTime < first ? 'Wait' : `${ms(activeTime)} ms`} · ${phaseLabel(activeTime)}` : 'Hover or scrub timeline'}</span>
          <span className="nba-stick-axis-hint">Y +100% ↔ −100%</span>
        </div>
        <div className="nba-stick-chart" role="img" aria-label={description}>
          <div className="nba-stick-levels" aria-hidden="true"><span>Up</span><span>0</span><span>Down</span></div>
          <div className="nba-stick-grid" aria-hidden="true">
            {automaticDown && <div className="nba-stick-lead">
              <svg viewBox="0 0 100 100" preserveAspectRatio="none">
                <path className="nba-stick-curve" vectorEffect="non-scaling-stroke" d="M 0 50 H 24 V 100 H 54" />
                <path className="nba-stick-wait" vectorEffect="non-scaling-stroke" d="M 56 100 H 98" />
              </svg><span className="nba-stick-onset">Input</span>
            </div>}
            <div
              className="nba-stick-timed"
              onPointerMove={e => {
                if (playing) return;
                const rect = e.currentTarget.getBoundingClientRect();
                const ratio = Math.max(0, Math.min(1, (e.clientX - rect.left) / Math.max(1, rect.width)));
                setScrubTime(first + ratio * span);
              }}
              onPointerLeave={() => { if (!playing) setScrubTime(null); }}
            >
              <div className="nba-stick-band nba-stick-band-upstroke" style={{ left: `${x(start)}%`, width: `${upstrokeWidth}%` }}>
                {upstrokeWidth >= 12 && <span>Upstroke</span>}
              </div>
              <div className="nba-stick-band nba-stick-band-hold" style={{ left: `${x(up)}%`, width: `${holdWidth}%` }}>
                {holdWidth >= 12 && <span>Hold</span>}
              </div>
              {ticks.map((time, i) => <div className="nba-stick-tick" style={{ left: `${x(time)}%` }} key={i}><span>{ms(time)}</span></div>)}
              <div className="nba-stick-target-line" style={{ left: `${x(correctionMs)}%` }} />
              <svg viewBox="0 0 100 100" preserveAspectRatio="none">
                <defs>
                  <linearGradient id="nbaStickArea" x1="0" y1="0" x2="0" y2="1">
                    <stop offset="0%" stopColor="var(--accent)" stopOpacity={0.22} />
                    <stop offset="100%" stopColor="var(--accent)" stopOpacity={0.02} />
                  </linearGradient>
                </defs>
                <path className="nba-stick-curve" vectorEffect="non-scaling-stroke" d={path} />
                <path className="nba-stick-area" d={areaPath} />
              </svg>
              <i className="nba-stick-anchor" style={{ left: `${x(correctionMs)}%`, top: `${100 * (1 - anchorFraction)}%` }} />
              {cursorVisible && cursorInTimed && (
                <>
                  <div className="nba-stick-cursor-line" style={{ left: `${x(activeTime)}%` }} />
                  <i className="nba-stick-cursor-dot" style={{ left: `${x(activeTime)}%`, top: `${50 * (1 - activeY)}%` }} />
                </>
              )}
            </div>
          </div>
        </div>
        <div className="nba-stick-axis">Time from release target (ms)</div>
      </div>

      <div className="nba-stick-dial-card" aria-hidden="true">
        <span className="nba-stick-dial-title">Right stick</span>
        <div className="nba-stick-pad">
          <div className="nba-stick-pad-h" />
          <div className="nba-stick-pad-v" />
          <span className="nba-stick-pad-plus">+</span>
          <span className="nba-stick-pad-minus">−</span>
          <div className="nba-stick-dial-trail" style={{
            height: `${Math.abs(thumbPx)}px`,
            top: activeY >= 0 ? `${46 - Math.abs(thumbPx)}px` : '46px',
          }} />
          <div className="nba-stick-dial-head" style={{ transform: `translateY(${thumbPx}px)` }} />
        </div>
        <div className="nba-stick-dial-readout">
          <strong>{phaseLabel(activeTime)}</strong>
          <span>{activeText}</span>
        </div>
      </div>
    </div>
  </figure></Card>;
}
