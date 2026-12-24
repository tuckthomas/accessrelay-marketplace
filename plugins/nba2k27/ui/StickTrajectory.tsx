import { React, useEffect, useState, Badge, Button, Card } from './host.js';

export type StickVariation = {
  distribution: 'gaussian' | 'uniform';
  timingJitterMs: number;
  tempoJitterMs: number;
  fatTailProbability: number;
  axisDriftMinPercent: number;
  axisDriftMaxPercent: number;
  microTremorPercent: number;
  contextualDrift: number;
};

export type StickTrajectory = {
  durationMs: number; fullUpHoldMs: number; anchorFraction: number;
  anchorTimeFraction: number; smooth: boolean; automaticDown: boolean;
  curve?: string; variation?: StickVariation | null;
};

const curveLabels: Record<string, string> = {
  linear: 'Linear',
  smoothstep: 'Smoothstep',
  cubicEaseInOut: 'Cubic ease in-out',
  cubicBezier: 'Cubic Bezier',
  smootherstep: 'Smootherstep',
};

function evalCubicBezier(t: number, p1x = 0.42, p2x = 0.22) {
  let lo = 0, hi = 1;
  for (let i = 0; i < 20; i++) {
    const u = (lo + hi) * 0.5;
    const m = 1 - u;
    const x = 3 * m * m * u * p1x + 3 * m * u * u * p2x + u * u * u;
    if (x < t) lo = u; else hi = u;
  }
  const s = (lo + hi) * 0.5;
  return 3 * (1 - s) * s * s + s * s * s;
}

function evalCurve(curve: string, u: number) {
  const t = Math.max(0, Math.min(1, u));
  if (t <= 0) return 0;
  if (t >= 1) return 1;
  switch (curve) {
    case 'smoothstep': return t * t * (3 - 2 * t);
    case 'smootherstep': return t * t * t * (t * (t * 6 - 15) + 10);
    case 'cubicEaseInOut': return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
    case 'cubicBezier': return evalCubicBezier(t);
    default: return t;
  }
}

const ms = (value: number) => Number(value.toFixed(3)).toString().replace('-', '−');

export function StickTrajectoryGraph({ stroke, correctionMs }: { stroke: StickTrajectory; correctionMs: number }) {
  const { durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, smooth, automaticDown, variation } = stroke;
  const activeCurve = stroke.curve || (smooth ? 'smoothstep' : 'linear');
  const curveLabel = curveLabels[activeCurve] ?? (smooth ? 'Smoothstep' : 'Linear');
  const start = correctionMs - anchorTimeFraction * durationMs;
  const up = start + durationMs, neutral = up + fullUpHoldMs;
  const jitterMs = variation ? Math.max(0, variation.timingJitterMs) : 0;
  const tempoJitterMs = variation ? Math.max(0, variation.tempoJitterMs) : 0;
  const driftMax = variation ? Math.max(0, variation.axisDriftMaxPercent) : 0;
  const driftMin = variation ? Math.max(0, Math.min(driftMax, variation.axisDriftMinPercent)) : 0;
  const previewDriftFrac = variation && driftMax > 0 ? ((driftMin + driftMax) * 0.5) / 100 : 0;

  // Use readable time ticks near the shot, even for a large signed correction.
  const visualStart = start - jitterMs - tempoJitterMs * 0.5;
  const visualEnd = neutral + jitterMs + tempoJitterMs * 0.5;
  const roughTick = (visualEnd - visualStart) / 4;
  const magnitude = 10 ** Math.floor(Math.log10(Math.max(1, roughTick)));
  const tick = ([1, 2, 5, 10].find(step => step * magnitude >= roughTick) ?? 10) * magnitude;
  const first = Math.floor(visualStart / tick) * tick, last = Math.ceil(visualEnd / tick) * tick;
  const span = Math.max(1, last - first);
  const ticks = Array.from({ length: Math.round(span / tick) + 1 }, (_, i) => first + i * tick);
  const x = (time: number) => 100 * (time - first) / span;

  // Preserve exact cubic Bezier command for smoothstep. Sample 32 segments for other curves.
  const ramp = activeCurve === 'linear'
    ? `L ${x(up)} 0`
    : activeCurve === 'smoothstep'
      ? `C ${x(start + durationMs / 3)} 100 ${x(up - durationMs / 3)} 0 ${x(up)} 0`
      : Array.from({ length: 32 }, (_, i) => {
          const u = (i + 1) / 32;
          return `L ${x(start + u * durationMs).toFixed(2)} ${(100 * (1 - evalCurve(activeCurve, u))).toFixed(2)}`;
        }).join(' ');
  const down = automaticDown ? `M 0 100 H ${x(start)}` : `M ${x(start)} 100`;
  const path = `${down} ${ramp} H ${x(neutral)} V 50 H 100`;
  const areaPath = `${path} V 100 H ${automaticDown ? 0 : x(start)} Z`;

  // Envelope showing ±timing and ±tempo jitter bounds around the upstroke.
  const envelopePath = variation && (jitterMs > 0 || tempoJitterMs > 0)
    ? (() => {
        const fastStart = start - jitterMs - tempoJitterMs * anchorTimeFraction;
        const fastDur = Math.max(8, durationMs - tempoJitterMs);
        const slowStart = start + jitterMs + tempoJitterMs * anchorTimeFraction;
        const slowDur = durationMs + tempoJitterMs;
        const segs = 20;
        const leftPts = Array.from({ length: segs + 1 }, (_, i) => {
          const u = i / segs;
          return `${i === 0 ? 'M' : 'L'} ${x(fastStart + u * fastDur).toFixed(2)} ${(100 * (1 - evalCurve(activeCurve, u))).toFixed(2)}`;
        }).join(' ');
        const rightPts = Array.from({ length: segs + 1 }, (_, i) => {
          const u = 1 - i / segs;
          return `L ${x(slowStart + u * slowDur).toFixed(2)} ${(100 * (1 - evalCurve(activeCurve, u))).toFixed(2)}`;
        }).join(' ');
        return `${leftPts} ${rightPts} Z`;
      })()
    : '';

  const anchor = `${ms(correctionMs)} ms`;
  const variationSummary = variation
    ? ` Humanization is on (${variation.distribution === 'uniform' ? 'uniform' : 'Gaussian'}, ±${ms(jitterMs)} ms timing, ±${ms(tempoJitterMs)} ms tempo, ${ms(driftMin)}–${ms(driftMax)}% X wobble).`
    : ' Horizontal output stays centered during the assisted stroke.';
  const description = `${automaticDown ? 'The shot input sends the right stick down. The hold varies with the meter.' : 'The physical stick supplies the initial down hold.'} The ${curveLabel.toLowerCase()} upstroke takes ${ms(durationMs)} ms. The release point is ${anchor} relative to the delay-compensated meter target. The stick holds full up for ${ms(fullUpHoldMs)} ms and returns to center.${variationSummary}`;

  const [playing, setPlaying] = useState(false);
  const [animTime, setAnimTime] = useState<number | null>(null);
  const [scrubTime, setScrubTime] = useState<number | null>(null);

  useEffect(() => {
    setPlaying(false);
    setAnimTime(null);
    setScrubTime(null);
  }, [durationMs, fullUpHoldMs, anchorFraction, anchorTimeFraction, activeCurve, automaticDown, correctionMs]);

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
    if (t < start) return -1;
    if (t <= up) {
      const u = Math.max(0, Math.min(1, (t - start) / durationMs));
      const s = evalCurve(activeCurve, u);
      return -1 + 2 * s;
    }
    if (t <= neutral) return 1;
    return 0;
  }

  function evalStickX(t: number) {
    if (previewDriftFrac <= 0) return 0;
    if (t < start) return 0;
    if (t <= up) {
      const u = Math.max(0, Math.min(1, (t - start) / durationMs));
      return previewDriftFrac * Math.sin(Math.PI * u);
    }
    if (t <= neutral) return previewDriftFrac * 0.28;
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
  const activeX = evalStickX(activeTime);
  const activePctY = Math.round(activeY * 100);
  const activePctX = Math.round(activeX * 100);
  const activeText = previewDriftFrac > 0
    ? `X ${activePctX >= 0 ? '+' : ''}${activePctX}% · Y ${activePctY >= 0 ? '+' : ''}${activePctY}%`
    : activePctY === 0 ? 'Centered (0%)' : activePctY > 0 ? `+${activePctY}% Up` : `${activePctY}% Down`;
  const thumbPxY = -activeY * 28;
  const thumbPxX = activeX * 140; // Exaggerate subtly on the small dial so 2–8% wobble is clearly visible.
  const upstrokeWidth = Math.max(0, x(up) - x(start));
  const holdWidth = Math.max(0, x(neutral) - x(up));
  const cursorVisible = animTime !== null || scrubTime !== null;
  const cursorInTimed = activeTime >= first && activeTime <= last;

  const dialArcPath = previewDriftFrac > 0
    ? Array.from({ length: 21 }, (_, i) => {
        const u = i / 20;
        const t = start + u * durationMs;
        const cx = 46 + evalStickX(t) * 140;
        const cy = 46 - evalStickY(t) * 28;
        return `${i === 0 ? 'M' : 'L'} ${cx.toFixed(1)} ${cy.toFixed(1)}`;
      }).join(' ')
    : '';

  return <Card title="Auto-green stick trajectory"><figure className="nba-stick-graph">
    <div className="nba-stick-key">
      <div className="nba-stick-meta">
        <Badge tone="neutral">{curveLabel} · {automaticDown ? 'Auto down' : 'Physical stick'}</Badge>
        {variation && (
          <Badge tone="warning">{variation.distribution === 'uniform' ? 'Uniform' : 'Gaussian'} · ±{ms(jitterMs)} ms</Badge>
        )}
        <Button active={playing} onClick={() => setPlaying(value => !value)}>
          {playing ? 'Pause' : 'Preview 0.2×'}
        </Button>
      </div>
      <div className="nba-stick-kpis">
        <span className="nba-stick-chip">Upstroke <strong>{ms(durationMs)} ms</strong></span>
        <span className="nba-stick-chip">Hold <strong>{ms(fullUpHoldMs)} ms</strong></span>
        {variation && driftMax > 0 && (
          <span className="nba-stick-chip">X wobble <strong>{ms(driftMin)}–{ms(driftMax)}%</strong></span>
        )}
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
                {envelopePath && <path className="nba-stick-envelope" vectorEffect="non-scaling-stroke" d={envelopePath} />}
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
          {dialArcPath && (
            <svg className="nba-stick-dial-svg" viewBox="0 0 92 92">
              <path className="nba-stick-dial-arc" d={dialArcPath} />
            </svg>
          )}
          <span className="nba-stick-pad-plus">+</span>
          <span className="nba-stick-pad-minus">−</span>
          <div className="nba-stick-dial-trail" style={{
            height: `${Math.abs(thumbPxY)}px`,
            top: activeY >= 0 ? `${46 - Math.abs(thumbPxY)}px` : '46px',
          }} />
          <div className="nba-stick-dial-head" style={{ transform: `translate(${thumbPxX}px, ${thumbPxY}px)` }} />
        </div>
        <div className="nba-stick-dial-readout">
          <strong>{phaseLabel(activeTime)}</strong>
          <span>{activeText}</span>
        </div>
      </div>
    </div>
  </figure></Card>;
}
