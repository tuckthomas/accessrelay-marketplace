import { React, Badge } from './host.js';

export type CurveOption = 'linear' | 'smoothstep' | 'cubicEaseInOut' | 'cubicBezier' | 'smootherstep';

const curveLabels: Record<string, string> = {
  linear: 'Linear',
  smoothstep: 'Smoothstep',
  cubicEaseInOut: 'Cubic ease in-out',
  cubicBezier: 'Cubic Bezier',
  smootherstep: 'Smootherstep',
};

function evalCubicBezier(t: number, p1x = 0.42, p2x = 0.22): number {
  const c1x = Math.max(0.01, Math.min(0.99, p1x));
  const c2x = Math.max(0.01, Math.min(0.99, p2x));
  let lo = 0, hi = 1;
  for (let i = 0; i < 24; i++) {
    const u = (lo + hi) * 0.5;
    const m = 1 - u;
    const x = 3 * m * m * u * c1x + 3 * m * u * u * c2x + u * u * u;
    if (x < t) lo = u; else hi = u;
  }
  const s = (lo + hi) * 0.5;
  return 3 * (1 - s) * s * s + s * s * s;
}

/** Matches VisionControllerAction.EvaluateCurve in AccessRelayStudio verbatim. */
export function evaluateStrokeCurve(curve: string, u: number, bezierP1X = 0.42, bezierP2X = 0.22): number {
  const t = Math.max(0, Math.min(1, u));
  if (t <= 0) return 0;
  if (t >= 1) return 1;
  switch (curve) {
    case 'smoothstep': return t * t * (3 - 2 * t);
    case 'smootherstep': return t * t * t * (t * (t * 6 - 15) + 10);
    case 'cubicEaseInOut': return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
    case 'cubicBezier': return evalCubicBezier(t, bezierP1X, bezierP2X);
    default: return t;
  }
}

/** Matches VisionControllerAction.InvertCurve in AccessRelayStudio. */
export function invertStrokeCurve(curve: string, targetY: number, bezierP1X = 0.42, bezierP2X = 0.22): number {
  const target = Math.max(0, Math.min(1, targetY));
  if (curve === 'linear' || target <= 0 || target >= 1) return target;
  let lo = 0, hi = 1;
  for (let i = 0; i < 28; i++) {
    const mid = (lo + hi) * 0.5;
    if (evaluateStrokeCurve(curve, mid, bezierP1X, bezierP2X) < target) lo = mid;
    else hi = mid;
  }
  return (lo + hi) * 0.5;
}

/** Normalized velocity dy/du where 1.0 equals constant linear speed. */
export function evaluateCurveVelocity(curve: string, u: number): number {
  const t = Math.max(0, Math.min(1, u));
  switch (curve) {
    case 'smoothstep': return 6 * t * (1 - t);
    case 'smootherstep': return 30 * t * t * (1 - t) * (1 - t);
    case 'cubicEaseInOut': return t < 0.5 ? 12 * t * t : 12 * (1 - t) * (1 - t);
    case 'cubicBezier': {
      const eps = 0.001;
      const a = Math.max(0, Math.min(1, t - eps));
      const b = Math.max(0, Math.min(1, t + eps));
      return (evaluateStrokeCurve(curve, b) - evaluateStrokeCurve(curve, a)) / Math.max(1e-6, b - a);
    }
    default: return 1;
  }
}

const INV_SQRT_2PI = 1 / Math.sqrt(2 * Math.PI);

function normalPdf(x: number, mean: number, sigma: number): number {
  if (sigma <= 1e-9) return 0;
  const z = (x - mean) / sigma;
  return (INV_SQRT_2PI / sigma) * Math.exp(-0.5 * z * z);
}

/** Matches ControllerOutputArbiter.cs jitter sampling distribution verbatim. */
export function jitterPdf(
  x: number,
  distribution: 'gaussian' | 'uniform',
  timingJitterMs: number,
  fatTailProbability: number,
  contextScale = 1,
): number {
  const j = Math.max(0, timingJitterMs);
  if (j <= 1e-9) return 0;
  if (distribution === 'uniform') {
    return Math.abs(x) <= j ? 1 / (2 * j) : 0;
  }
  const sigma = (j / 2) * Math.max(0.5, contextScale);
  const pTail = Math.max(0, Math.min(0.25, fatTailProbability));
  return (1 - pTail) * normalPdf(x, 0, sigma) + pTail * normalPdf(x, 0.35 * sigma, 1.85 * sigma);
}

function mulberry32(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

export type PreviewBin = {
  lo: number;
  hi: number;
  center: number;
  count: number;
  isOutlier: boolean;
};

export function simulateJitterHistogram(
  distribution: 'gaussian' | 'uniform',
  timingJitterMs: number,
  fatTailProbability: number,
  span: number,
  binCount = 25,
  samples = 240,
): PreviewBin[] {
  const rangeMin = -span;
  const rangeMax = span;
  const width = (rangeMax - rangeMin) / binCount;
  const bins: PreviewBin[] = Array.from({ length: binCount }, (_, i) => {
    const lo = rangeMin + i * width;
    const hi = lo + width;
    const center = (lo + hi) * 0.5;
    return {
      lo,
      hi,
      center,
      count: 0,
      isOutlier: timingJitterMs > 0 && Math.abs(center) > timingJitterMs * 1.15,
    };
  });
  if (timingJitterMs <= 1e-9) return bins;

  const rng = mulberry32(distribution === 'uniform' ? 1337 : 4207);
  const nextNormal = () => {
    const u1 = Math.max(1e-9, rng());
    const u2 = rng();
    return Math.sqrt(-2 * Math.log(u1)) * Math.cos(2 * Math.PI * u2);
  };
  const pTail = Math.max(0, Math.min(0.25, fatTailProbability));
  const cap = Math.min(30, Math.max(timingJitterMs * 2.5, timingJitterMs + 4));

  for (let i = 0; i < samples; i++) {
    let val: number;
    if (distribution === 'uniform') {
      val = (rng() * 2 - 1) * timingJitterMs;
    } else {
      const z = nextNormal();
      let sigma = timingJitterMs / 2;
      const fatTail = pTail > 0 && rng() < pTail;
      if (fatTail) sigma *= 1.85;
      const bias = fatTail ? 0.35 * (timingJitterMs / 2) : 0;
      val = Math.max(-cap, Math.min(cap, z * sigma + bias));
    }
    const idx = Math.max(0, Math.min(binCount - 1, Math.floor((val - rangeMin) / width)));
    bins[idx].count++;
  }
  return bins;
}

const fmtMs = (value: number) => {
  if (!Number.isFinite(value)) return '0';
  const rounded = Number(value.toFixed(1));
  return rounded === 0 ? '0' : String(rounded).replace('-', '−');
};

export type HumanizationPreviewProps = {
  strokeCurve: string;
  anchorFraction?: number;
  humanizationEnabled: boolean;
  jitterDistribution: 'gaussian' | 'uniform';
  timingJitterMs: number;
  fatTailProbability: number;
  microTremorPercent: number;
  contextualDrift: number;
};

export function HumanizationPreview(props: HumanizationPreviewProps) {
  const curve = props.strokeCurve || 'linear';
  const curveLabel = curveLabels[curve] ?? 'Linear';
  const anchor = Number.isFinite(props.anchorFraction) ? Math.max(0, Math.min(1, props.anchorFraction!)) : 0.85;
  const enabled = !!props.humanizationEnabled;
  const distribution: 'gaussian' | 'uniform' = props.jitterDistribution === 'uniform' ? 'uniform' : 'gaussian';
  const jitter = Number.isFinite(props.timingJitterMs) ? Math.max(0, props.timingJitterMs) : 0;
  const fatTail = distribution === 'gaussian' && Number.isFinite(props.fatTailProbability)
    ? Math.max(0, Math.min(0.25, props.fatTailProbability))
    : 0;
  const tremor = enabled && Number.isFinite(props.microTremorPercent) ? Math.max(0, props.microTremorPercent) : 0;
  const contextDrift = enabled && Number.isFinite(props.contextualDrift) ? Math.max(0, Math.min(1, props.contextualDrift)) : 0;

  // Shared SVG geometry (wide viewBox keeps 14px guardrail labels crisp and proportional)
  const W = 460, H = 240;
  const padL = 50, padR = 18, padT = 18, padB = 34;
  const plotW = W - padL - padR;
  const plotH = H - padT - padB;
  const plotBottom = padT + plotH;

  // --- Panel 1: Stroke curve easing ---
  const cSteps = 60;
  const cx = (u: number) => padL + u * plotW;
  const cyPos = (y: number) => plotBottom - y * plotH;
  const maxVelScale = 3.2;
  const cyVel = (v: number) => plotBottom - Math.min(maxVelScale, Math.max(0, v)) / maxVelScale * plotH;

  const curvePts: string[] = [];
  const velPts: string[] = [];
  const tremorPts: string[] = [];
  let peakVel = 0;
  const tremorRng = mulberry32(9001);

  for (let i = 0; i <= cSteps; i++) {
    const u = i / cSteps;
    const y = evaluateStrokeCurve(curve, u);
    const v = evaluateCurveVelocity(curve, u);
    if (v > peakVel) peakVel = v;
    const px = cx(u).toFixed(1);
    const py = cyPos(y).toFixed(1);
    curvePts.push(`${i === 0 ? 'M' : 'L'} ${px} ${py}`);
    velPts.push(`${i === 0 ? 'M' : 'L'} ${px} ${cyVel(v).toFixed(1)}`);
    if (tremor > 0) {
      const env = Math.sin(Math.PI * u);
      const offset = (i === 0 || i === cSteps) ? 0 : ((tremorRng() * 2 - 1) * (tremor / 100) * 1.8 * env);
      const ty = Math.max(0, Math.min(1, y + offset));
      tremorPts.push(`${i === 0 ? 'M' : 'L'} ${px} ${cyPos(ty).toFixed(1)}`);
    }
  }
  const curvePath = curvePts.join(' ');
  const velLinePath = velPts.join(' ');
  const velAreaPath = `${velLinePath} L ${cx(1).toFixed(1)} ${plotBottom} L ${cx(0).toFixed(1)} ${plotBottom} Z`;
  const anchorU = invertStrokeCurve(curve, anchor);
  const anchorX = cx(anchorU);
  const anchorY = cyPos(anchor);
  const tremorPath = tremorPts.join(' ');

  // --- Panel 2: Jitter distribution ---
  const baseSpan = jitter > 0 ? Math.max(6, Math.ceil(jitter * 2.2)) : 6;
  const span = Math.min(30, baseSpan);
  const binCount = 25;
  const binW = (2 * span) / binCount;
  const jx = (val: number) => padL + ((val + span) / (2 * span)) * plotW;

  const isActive = enabled && jitter > 0;
  const bins = isActive ? simulateJitterHistogram(distribution, jitter, fatTail, span, binCount, 240) : [];
  const otherDist: 'gaussian' | 'uniform' = distribution === 'gaussian' ? 'uniform' : 'gaussian';

  // Compute common density scale across active PDF, ghost comparison PDF, context PDF, and bars.
  const pdfSteps = 120;
  const activePdfRaw: Array<{ x: number; d: number }> = [];
  const ghostPdfRaw: Array<{ x: number; d: number }> = [];
  const contextPdfRaw: Array<{ x: number; d: number }> = [];
  let maxDensity = 0.05;

  const effectiveJ = jitter > 0 ? jitter : 3;
  for (let i = 0; i <= pdfSteps; i++) {
    const val = -span + (i / pdfSteps) * (2 * span);
    const dActive = jitterPdf(val, distribution, effectiveJ, fatTail, 1);
    const dGhost = jitterPdf(val, otherDist, effectiveJ, distribution === 'uniform' ? 0.05 : 0, 1);
    if (dActive > maxDensity) maxDensity = dActive;
    if (dGhost > maxDensity) maxDensity = dGhost;
    activePdfRaw.push({ x: val, d: dActive });
    ghostPdfRaw.push({ x: val, d: dGhost });
    if (isActive && distribution === 'gaussian' && contextDrift > 0) {
      const dCtx = jitterPdf(val, 'gaussian', effectiveJ, fatTail, 1 + 0.40 * contextDrift);
      if (dCtx > maxDensity) maxDensity = dCtx;
      contextPdfRaw.push({ x: val, d: dCtx });
    }
  }
  if (isActive) {
    for (const bin of bins) {
      const barDensity = bin.count / (240 * binW);
      if (barDensity > maxDensity) maxDensity = barDensity;
    }
  }
  const yScale = maxDensity * 1.15;
  const jy = (density: number) => plotBottom - (density / yScale) * plotH;

  const toStepPath = (pts: Array<{ x: number; d: number }>) =>
    pts.map((p, i) => `${i === 0 ? 'M' : 'L'} ${jx(p.x).toFixed(1)} ${jy(p.d).toFixed(1)}`).join(' ');
  const activePdfPath = toStepPath(activePdfRaw);
  const ghostPdfPath = toStepPath(ghostPdfRaw);
  const contextPdfPath = contextPdfRaw.length > 0 ? toStepPath(contextPdfRaw) : '';

  const jitterTicks = [-span, -span * 0.5, 0, span * 0.5, span];

  const curveAria = `${curveLabel} stroke easing curve, peak velocity ${peakVel.toFixed(2)} times linear speed${tremor > 0 ? `, micro-tremor ±${tremor.toFixed(1)}%` : ''}.`;
  const jitterAria = !isActive
    ? 'Humanization off or timing jitter 0 ms. Every shot uses identical 0 ms timing.'
    : `${distribution === 'uniform' ? 'Uniform flat' : 'Gaussian bell'} jitter distribution at ±${fmtMs(jitter)} ms${fatTail > 0 ? ` with ${Math.round(fatTail * 100)}% fat-tail outlier chance` : ''}.`;

  return (
    <div className="nba-humanization-preview" role="group" aria-label="Live curve easing and jitter distribution preview">
      {/* Panel 1: Stroke curve easing */}
      <div className="nba-hprev-panel">
        <div className="nba-hprev-head">
          <div className="nba-hprev-title">
            <span>Stick curve &amp; velocity</span>
            <Badge tone="neutral">{curveLabel}</Badge>
          </div>
          <span className="nba-hprev-readout">
            Peak {peakVel.toFixed(2)}×{tremor > 0 ? ` · ±${tremor.toFixed(1)}% tremor` : ''}
          </span>
        </div>
        <svg
          className="nba-hprev-svg"
          viewBox={`0 0 ${W} ${H}`}
          role="img"
          aria-label={curveAria}
          data-testid="humanization-curve-svg"
          data-curve={curve}
        >
          {/* Horizontal grid */}
          {[0, 0.25, 0.5, 0.75, 1].map(f => (
            <line key={f} className="nba-hprev-grid" x1={padL} x2={W - padR} y1={cyPos(f)} y2={cyPos(f)} />
          ))}
          <line className="nba-hprev-axis" x1={padL} x2={W - padR} y1={plotBottom} y2={plotBottom} />
          <line className="nba-hprev-axis" x1={padL} x2={padL} y1={padT} y2={plotBottom} />

          {/* Linear comparison reference */}
          {curve !== 'linear' && (
            <line
              className="nba-hprev-ref"
              x1={cx(0)} y1={cyPos(0)} x2={cx(1)} y2={cyPos(1)}
            />
          )}

          {/* Velocity dome (fixed 0..3.2x scale so curve differences visibly pop) */}
          <path className="nba-hprev-vel-area" d={velAreaPath} />
          <path className="nba-hprev-vel-line" d={velLinePath} />

          {/* Active position curve */}
          <path className="nba-hprev-curve" data-testid="humanization-curve-path" d={curvePath} />

          {/* Optional micro-tremor sample */}
          {tremorPath && <path className="nba-hprev-tremor" d={tremorPath} />}

          {/* Release anchor dot */}
          <circle className="nba-hprev-anchor" cx={anchorX} cy={anchorY} r={4.5} />

          {/* Y labels */}
          <text className="nba-hprev-label" x={padL - 5} y={cyPos(1) + 4} textAnchor="end">+100</text>
          <text className="nba-hprev-label" x={padL - 5} y={cyPos(0.5) + 4} textAnchor="end">0</text>
          <text className="nba-hprev-label" x={padL - 5} y={cyPos(0) + 4} textAnchor="end">−100</text>

          {/* X labels */}
          <text className="nba-hprev-label" x={cx(0)} y={H - 8} textAnchor="start">0%</text>
          <text className="nba-hprev-label" x={cx(0.5)} y={H - 8} textAnchor="middle">50%</text>
          <text className="nba-hprev-label" x={cx(1)} y={H - 8} textAnchor="end">100% time</text>
        </svg>
        <div className="nba-hprev-legend">
          <span><i className="nba-hprev-swatch-curve" aria-hidden="true" />Position</span>
          <span><i className="nba-hprev-swatch-vel" aria-hidden="true" />Velocity (dy/dt)</span>
          {curve !== 'linear' && <span><i className="nba-hprev-swatch-ref" aria-hidden="true" />Linear ref</span>}
          {tremor > 0 && <span><i className="nba-hprev-swatch-tremor" aria-hidden="true" />Tremor</span>}
        </div>
      </div>

      {/* Panel 2: Jitter distribution */}
      <div className="nba-hprev-panel">
        <div className="nba-hprev-head">
          <div className="nba-hprev-title">
            <span>Jitter distribution</span>
            <Badge tone={isActive ? (distribution === 'gaussian' ? 'neutral' : 'warning') : 'neutral'}>
              {!isActive ? 'Off (0 ms)' : distribution === 'uniform' ? 'Uniform flat' : 'Gaussian bell'}
            </Badge>
          </div>
          <span className="nba-hprev-readout">
            {!isActive
              ? 'Identical 0 ms'
              : `±${fmtMs(jitter)} ms${fatTail > 0 ? ` · +${Math.round(fatTail * 100)}% tail` : ''}`}
          </span>
        </div>
        <svg
          className="nba-hprev-svg"
          viewBox={`0 0 ${W} ${H}`}
          role="img"
          aria-label={jitterAria}
          data-testid="humanization-jitter-svg"
          data-distribution={isActive ? distribution : 'off'}
        >
          {/* Horizontal grid */}
          {[0.25, 0.5, 0.75, 1].map(f => (
            <line key={f} className="nba-hprev-grid" x1={padL} x2={W - padR} y1={plotBottom - f * plotH} y2={plotBottom - f * plotH} />
          ))}
          <line className="nba-hprev-axis" x1={padL} x2={W - padR} y1={plotBottom} y2={plotBottom} />

          {/* ±timingJitterMs boundary lines */}
          {jitter > 0 && (
            <>
              <line className="nba-hprev-ref" x1={jx(-jitter)} x2={jx(-jitter)} y1={padT} y2={plotBottom} />
              <line className="nba-hprev-ref" x1={jx(jitter)} x2={jx(jitter)} y1={padT} y2={plotBottom} />
            </>
          )}
          <line className="nba-hprev-zero" x1={jx(0)} x2={jx(0)} y1={padT} y2={plotBottom} />

          {!isActive ? (
            <>
              {/* Faint preview of configured distribution + sharp 0 ms spike */}
              <path className="nba-hprev-ghost" d={activePdfPath} />
              <rect
                className="nba-hprev-bar-spike"
                x={jx(0) - 4}
                y={padT + 8}
                width={8}
                height={plotBottom - (padT + 8)}
                rx={2}
              />
              <text className="nba-hprev-off-note" x={jx(0)} y={padT + 22} textAnchor="middle">
                Turn on humanization to spread shots
              </text>
            </>
          ) : (
            <>
              {/* Ghost comparison of the opposite distribution */}
              <path className="nba-hprev-ghost" d={ghostPdfPath} />

              {/* Simulated 240-shot histogram bars */}
              {bins.map((bin, i) => {
                if (bin.count <= 0) return null;
                const x1 = jx(bin.lo) + 0.8;
                const x2 = jx(bin.hi) - 0.8;
                const density = bin.count / (240 * binW);
                const top = jy(density);
                return (
                  <rect
                    key={i}
                    className={bin.isOutlier ? 'nba-hprev-bar-tail' : 'nba-hprev-bar'}
                    x={x1}
                    y={top}
                    width={Math.max(1.5, x2 - x1)}
                    height={Math.max(1, plotBottom - top)}
                    rx={1}
                  />
                );
              })}

              {/* High-load contextual drift curve */}
              {contextPdfPath && <path className="nba-hprev-context" d={contextPdfPath} />}

              {/* Exact theoretical PDF line */}
              <path className="nba-hprev-pdf" data-testid="humanization-jitter-pdf" d={activePdfPath} />
            </>
          )}

          {/* X axis ticks */}
          {jitterTicks.map((t, i) => (
            <text
              key={i}
              className="nba-hprev-label"
              x={jx(t)}
              y={H - 8}
              textAnchor={i === 0 ? 'start' : i === jitterTicks.length - 1 ? 'end' : 'middle'}
            >
              {t === 0 ? '0' : `${t > 0 ? '+' : ''}${fmtMs(t)}`}{i === jitterTicks.length - 1 ? ' ms' : ''}
            </text>
          ))}
        </svg>
        <div className="nba-hprev-legend">
          {!isActive ? (
            <>
              <span><i className="nba-hprev-swatch-curve" aria-hidden="true" />0 ms spike (off)</span>
              <span><i className="nba-hprev-swatch-ref" aria-hidden="true" />{distribution === 'uniform' ? 'Uniform preview' : 'Gaussian preview'}</span>
            </>
          ) : (
            <>
              <span><i className="nba-hprev-swatch-curve" aria-hidden="true" />{distribution === 'uniform' ? 'Uniform PDF' : 'Gaussian PDF'}</span>
              <span><i className="nba-hprev-swatch-ref" aria-hidden="true" />{distribution === 'uniform' ? 'Gaussian compare' : 'Uniform compare'}</span>
              {fatTail > 0 && <span><i className="nba-hprev-swatch-tail" aria-hidden="true" />Outliers</span>}
              {contextPdfPath && <span><i className="nba-hprev-swatch-ctx" aria-hidden="true" />High load</span>}
            </>
          )}
        </div>
      </div>
    </div>
  );
}
