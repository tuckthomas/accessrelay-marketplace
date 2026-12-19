// Single scoped stylesheet for NBA 2K27-specific diagrams, overlays, and capture editors.
// Uses exclusively Studio theme tokens (no hardcoded hex/rgb colors, no sub-14px text, unified radii).
export const nbaPluginStyles = `
.meter-profile-row { display: flex; align-items: end; gap: var(--space-4); flex-wrap: wrap; }
.meter-profile-row > .field, .meter-profile-row > .profile-picker { flex: 1; min-width: 220px; }
.meter-copy-row { margin-top: var(--space-3); padding-top: var(--space-3); border-top: 1px solid var(--line); }
.meter-profile-summary { margin-top: var(--space-3); }
.meter-layout { display: grid; grid-template-columns: minmax(0, 1.35fr) minmax(340px, 0.85fr); gap: var(--space-5); align-items: start; }
.meter-layout > * { min-width: 0; }
.meter-layout.meter-direct { grid-template-columns: minmax(0, 1fr); }
.meter-direct .meter-readiness { grid-template-columns: repeat(auto-fit, minmax(min(100%, 280px), 1fr)); column-gap: var(--space-5); margin-bottom: 0; }
.meter-direct .meter-primary { width: fit-content; min-width: min(100%, 200px); }
.meter-direct .meter-feedback { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 190px), 1fr)); align-items: end; }
.meter-direct .meter-feedback > :is(h3, p, .button-group) { grid-column: 1 / -1; }
.meter-workflow .meter-results { grid-template-columns: repeat(4, minmax(0, 1fr)); }
.meter-workflow .meter-results > * { min-width: 0; overflow-wrap: anywhere; }
.meter-controls { display: flex; flex-direction: column; gap: var(--space-4); }
.meter-readiness { display: grid; margin-bottom: var(--space-4); }
.meter-readiness > div { display: flex; align-items: center; justify-content: space-between; gap: var(--space-4); min-height: 48px; padding: var(--space-2) 0; border-bottom: 1px solid var(--line); }
.meter-connected { display: inline-flex; align-items: center; gap: var(--space-2); color: var(--success); }
.meter-primary { width: 100%; }
.meter-progress { display: flex; align-items: baseline; gap: var(--space-2); padding: var(--space-3) 0; border-bottom: 1px solid var(--line); }
.meter-progress strong { font-size: var(--text-2xl); }
.meter-progress span { font-size: var(--text-sm); color: var(--muted); }
.meter-feedback { display: flex; flex-direction: column; gap: var(--space-3); }
.meter-ocr-box { display: flex; flex-direction: column; gap: var(--space-2); padding-top: var(--space-3); border-top: 1px solid var(--line); }
.meter-ocr-summary { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 340px), 1fr)); gap: var(--space-2) var(--space-4); }

.nba-stick-graph { container-type: inline-size; margin: 0; font-size: var(--text-sm); font-variant-numeric: tabular-nums; }
.nba-stick-key { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: var(--space-1) var(--space-4); color: var(--ink); }
.nba-stick-key span:last-child { display: inline-flex; align-items: center; gap: var(--space-2); }
.nba-stick-key i, .nba-stick-anchor { width: 11px; height: 11px; border-radius: 50%; background: var(--roi-feedback); box-shadow: 0 0 0 2px var(--surface); }
.nba-stick-chart { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: var(--space-3); height: clamp(190px, 25cqi, 320px); margin: var(--space-6) var(--space-4) 0 0; }
.nba-stick-levels, .nba-stick-grid { position: relative; }
.nba-stick-levels { width: 8ch; color: var(--muted); }
.nba-stick-levels span { position: absolute; right: 0; transform: translateY(-50%); white-space: nowrap; }
.nba-stick-levels span:nth-child(2) { top: 50%; }
.nba-stick-levels span:last-child { top: 100%; }
.nba-stick-grid { display: flex; box-shadow: inset 0 1px var(--line), inset 0 -1px var(--line); }
.nba-stick-grid::before { content: ""; position: absolute; top: 50%; width: 100%; border-top: 1px dashed var(--line); }
.nba-stick-lead, .nba-stick-timed { position: relative; }
.nba-stick-lead { flex: 0 0 clamp(52px, 10%, 84px); }
.nba-stick-timed { flex: 1; min-width: 0; }
.nba-stick-graph svg { position: absolute; inset: 0; width: 100%; height: 100%; overflow: visible; }
.nba-stick-curve, .nba-stick-break { fill: none; stroke: var(--accent); stroke-width: 3; stroke-linejoin: round; vector-effect: non-scaling-stroke; }
.nba-stick-break { stroke: var(--muted); stroke-width: 1.5; }
.nba-stick-tick { position: absolute; height: 100%; border-left: 1px dotted var(--line); }
.nba-stick-tick span, .nba-stick-onset { position: absolute; top: 100%; margin-top: var(--space-2); color: var(--muted); }
.nba-stick-tick span { transform: translateX(-50%); }
.nba-stick-anchor { position: absolute; transform: translate(-50%, -50%); }
.nba-stick-axis { text-align: center; margin: var(--space-8) 0 var(--space-2); color: var(--ink); }

.vision-preview-head { display: flex; justify-content: space-between; gap: var(--space-4); padding: var(--space-5); align-items: center; flex-wrap: wrap; }
.vision-preview-head h2 { margin-top: var(--space-1); font-size: var(--text-xl); }
.vision-preview-head .eyebrow { margin: 0; }
.vision-preview-actions { display: flex; align-items: center; gap: var(--space-2); flex-wrap: wrap; max-width: 100%; }
.vision-recording-state { display: flex; align-items: center; gap: var(--space-2); padding: var(--space-3) var(--space-5); background: var(--surface); border-top: 1px solid var(--line); font-size: var(--text-sm); line-height: 1.5; color: var(--ink); }
.vision-context-grid { display: grid; grid-template-columns: minmax(180px, 1fr) auto; gap: var(--space-4); align-items: end; }
.vision-summary { display: flex; flex-wrap: wrap; gap: var(--space-2) var(--space-4); border-top: 1px solid var(--line); padding-top: var(--space-3); margin-top: var(--space-4); align-items: center; color: var(--muted); font-size: var(--text-sm); }
.vision-capture-grid { display: grid; grid-template-columns: minmax(0, 1.85fr) minmax(270px, 0.9fr); gap: var(--space-5); align-items: start; }
.vision-preview { border: 1px solid var(--line); border-radius: var(--radius-lg); background: var(--surface); overflow: hidden; min-width: 0; }
.vision-anchor-overlay { position: absolute; inset: 0; width: 100%; height: 100%; pointer-events: none; }
.vision-stage { position: relative; aspect-ratio: 16 / 10; display: flex; align-items: center; justify-content: center; background: var(--surface-inset); overflow: hidden; border-top: 1px solid var(--line-strong); border-bottom: 1px solid var(--line-strong); }
.vision-stage > img { display: block; width: 100%; height: 100%; object-fit: contain; }
.vision-stage-empty { max-width: 370px; text-align: center; padding: var(--space-6); color: var(--ink); display: flex; flex-direction: column; align-items: center; gap: var(--space-3); }
.vision-stage-empty > span { display: inline-flex; align-items: center; justify-content: center; background: var(--icon-bg); border: 1px solid var(--line); border-radius: var(--radius-xl); width: 72px; height: 72px; color: var(--accent); box-shadow: var(--shadow-sm); }
.vision-preview-foot { display: flex; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap; padding: var(--space-3) var(--space-5); color: var(--muted); font-size: var(--text-sm); }
.vision-aside { display: flex; flex-direction: column; gap: var(--space-5); }
.vision-areas { display: grid; grid-template-columns: 1fr 1fr; gap: var(--space-3) var(--space-4); }
.vision-areas > div { display: flex; align-items: center; gap: var(--space-2); font-size: var(--text-sm); }
.vision-areas i { width: 10px; height: 10px; border-radius: var(--radius-sm); flex-shrink: 0; }
.vision-areas svg { margin-left: auto; color: var(--muted); }
.vision-status-line { display: flex; align-items: flex-start; gap: var(--space-2); color: var(--muted); font-size: var(--text-sm); line-height: 1.5; }
.vision-assistance-grid { display: grid; grid-template-columns: 1.25fr 1fr; gap: var(--space-5); }
.vision-baseline { background: var(--surface-elevated); border: 1px solid var(--line); border-radius: var(--radius-md); padding: var(--space-4); display: flex; flex-direction: column; gap: var(--space-2); font-size: var(--text-sm); }
.vision-divider { height: 1px; background: var(--line); margin: var(--space-1) 0; }
.vision-height-fields { display: grid; grid-template-columns: 1fr 1fr; gap: var(--space-2); }
.vision-blend { display: flex; justify-content: space-between; gap: var(--space-3); font-size: var(--text-sm); margin-bottom: var(--space-2); }
.vision-profile-tools { border-top: 1px solid var(--line); padding-top: var(--space-4); display: flex; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap; }
.vision-region-steps { display: flex; gap: var(--space-2); flex-wrap: wrap; }
.vision-region-step { width: auto; align-items: center; gap: var(--space-2); padding: var(--space-2) var(--space-3); border-radius: var(--radius-md); }
.vision-region-step-dot { width: 22px; height: 22px; display: inline-flex; align-items: center; justify-content: center; color: var(--on-accent); border-radius: var(--radius-sm); }
.vision-area-help { font-size: var(--text-sm); color: var(--muted); line-height: 1.6; }
.vision-area-help strong { color: var(--ink); }
.vision-mark-frame { position: relative; width: 100%; line-height: 0; touch-action: none; user-select: none; border: 1px solid var(--line); border-radius: var(--radius-md); overflow: hidden; background: var(--surface-inset); cursor: crosshair; }
.vision-mark-frame > img { display: block; width: 100%; height: auto; pointer-events: none; }
.vision-region-box { position: absolute; border: 2px dashed; box-sizing: border-box; pointer-events: none; }
.vision-region-box.active { border-width: 3px; border-style: solid; background: var(--surface-tint); }
.vision-region-box > span { position: absolute; top: 0; left: 0; padding: var(--space-1) var(--space-2); color: var(--on-accent); font-size: var(--text-sm); line-height: 1; white-space: nowrap; border-radius: 0 0 var(--radius-sm) 0; max-width: 100%; overflow: hidden; }
.vision-coordinates { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: var(--space-3); }
.vision-layout-count { margin-right: auto; color: var(--muted); font-size: var(--text-sm); }
.vision-review-grid { display: grid; grid-template-columns: minmax(0, 1.35fr) minmax(310px, 0.9fr); gap: var(--space-5); align-items: start; }
.vision-review-regions { display: flex; gap: var(--space-2); flex-wrap: wrap; }
.vision-review-frame { aspect-ratio: 16 / 11; background: var(--surface-inset); border: 1px solid var(--line); border-radius: var(--radius-md); overflow: hidden; display: flex; justify-content: center; align-items: center; }
.vision-review-frame img { max-width: 100%; max-height: 100%; object-fit: contain; }
.vision-review-position { display: flex; justify-content: space-between; font-size: var(--text-sm); color: var(--muted); font-variant-numeric: tabular-nums; }
.vision-review-position strong { color: var(--ink); font-weight: var(--weight-semibold); }
.vision-frame-controls { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); }
.vision-marker { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); padding: var(--space-3) 0; border-bottom: 1px solid var(--line); }
.vision-marker > span { display: flex; flex-direction: column; gap: var(--space-1); color: var(--muted); font-size: var(--text-sm); }
.vision-marker strong { font-size: var(--text-sm); color: var(--ink); font-weight: var(--weight-semibold); }
.vision-shot-list { display: flex; flex-direction: column; gap: var(--space-2); border-top: 1px solid var(--line); padding-top: var(--space-3); }
.vision-shot-row { display: flex; align-items: center; gap: var(--space-2); }
.vision-shot-row > .ui-list-row { flex: 1; }
.vision-shot-meta { font-size: var(--text-sm); color: var(--muted); white-space: nowrap; }

@media (max-width: 1080px) {
  .meter-workflow .meter-results { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .meter-layout, .vision-capture-grid, .vision-review-grid, .vision-assistance-grid { grid-template-columns: minmax(0, 1fr); }
  .vision-aside { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 880px) {
  .vision-context-grid { grid-template-columns: minmax(0, 1fr); }
  .vision-coordinates { grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 640px) {
  .meter-workflow .meter-results { grid-template-columns: minmax(0, 1fr); }
  .vision-aside { display: flex; flex-direction: column; }
  .vision-preview-head { flex-direction: column; align-items: flex-start; }
  .vision-profile-tools { flex-direction: column; }
}
`;
