// Single scoped stylesheet for NBA 2K27-specific diagrams, overlays, and capture editors.
// Uses exclusively Studio theme tokens (no hardcoded hex/rgb colors, no sub-14px text, unified radii).
export const nbaPluginStyles = `
.dribble-builder-layout { display: grid; grid-template-columns: minmax(220px, 280px) minmax(0, 1fr); gap: var(--space-5); align-items: start; }
.dribble-combo-list { display: flex; flex-direction: column; gap: var(--space-2); min-width: 0; }
.dribble-combo-item { width: 100%; }
.dribble-combo-meta { display: flex; flex-direction: column; gap: var(--space-1); min-width: 0; text-align: left; }
.dribble-combo-meta strong { color: var(--ink); font-size: var(--text-base); font-weight: var(--weight-semibold); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.dribble-combo-meta small { color: var(--muted); font-size: var(--text-sm); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.dribble-combo-count { margin: var(--space-1) 0 0; font-size: var(--text-sm); color: var(--muted); }
.dribble-editor-panel { display: flex; flex-direction: column; gap: var(--space-4); min-width: 0; }
.dribble-editor-head { display: flex; align-items: end; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap; }
.dribble-editor-head > .field { flex: 1; min-width: 220px; }
.dribble-editor-actions { display: flex; align-items: center; gap: var(--space-2); flex-wrap: wrap; }
.dribble-timeline { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap; padding: var(--space-3) var(--space-4); border: 1px solid var(--line); border-radius: var(--radius-md); background: var(--surface-inset); }
.dribble-timeline-track { display: flex; align-items: center; gap: var(--space-2); flex-wrap: wrap; min-width: 0; }
.dribble-timeline-item { display: inline-flex; align-items: center; gap: var(--space-2); padding: var(--space-1) var(--space-3); border-radius: var(--radius-pill); background: var(--surface-raised); border: 1px solid var(--line); color: var(--ink); font-size: var(--text-sm); font-weight: var(--weight-medium); }
.dribble-timeline-wait { color: var(--muted); font-size: var(--text-sm); font-variant-numeric: tabular-nums; }
.dribble-timeline-meta { color: var(--muted); font-size: var(--text-sm); font-weight: var(--weight-medium); font-variant-numeric: tabular-nums; white-space: nowrap; }
.dribble-add-panel { display: flex; flex-direction: column; gap: var(--space-2); padding: var(--space-4); border: 1px solid var(--line); border-radius: var(--radius-md); background: var(--surface); }
.dribble-add-label { margin: 0; font-size: var(--text-sm); font-weight: var(--weight-semibold); color: var(--ink); }
.dribble-quick-add { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.dribble-step-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: var(--space-3); }
.dribble-step-row { display: grid; grid-template-columns: 34px minmax(180px, 1.2fr) minmax(150px, 0.75fr) auto; gap: var(--space-3); align-items: end; padding: var(--space-3) var(--space-4); border: 1px solid var(--line); border-radius: var(--radius-md); background: var(--surface-raised); }
.dribble-step-num { width: 32px; height: 32px; margin-bottom: var(--space-1); border-radius: var(--radius-pill); background: var(--icon-bg); border: 1px solid var(--line); color: var(--accent); font-size: var(--text-sm); font-weight: var(--weight-bold); display: inline-flex; align-items: center; justify-content: center; font-variant-numeric: tabular-nums; }
.dribble-step-move { min-width: 0; }
.dribble-step-wait { min-width: 0; }
.dribble-step-end { display: inline-flex; align-items: center; min-height: var(--control-height); padding: 0 var(--space-2); font-size: var(--text-sm); color: var(--muted); }
.dribble-step-actions { display: flex; align-items: center; gap: var(--space-2); flex-wrap: wrap; justify-content: flex-end; }
.dribble-binding-list { display: flex; flex-direction: column; gap: var(--space-2); }
.dribble-binding-group-title { margin: 0 0 var(--space-2); font-size: var(--text-sm); font-weight: var(--weight-semibold); color: var(--muted); }
.dribble-binding-row { display: grid; grid-template-columns: minmax(200px, 260px) minmax(200px, 1fr) auto; gap: var(--space-3); align-items: center; padding: var(--space-3) var(--space-4); border: 1px solid var(--line); border-radius: var(--radius-md); background: var(--surface-raised); }
.dribble-binding-label { display: flex; align-items: center; gap: var(--space-3); min-width: 0; flex-wrap: wrap; }
.dribble-binding-label strong { color: var(--ink); font-size: var(--text-base); font-weight: var(--weight-semibold); }
.dribble-binding-control { display: flex; flex-direction: column; gap: var(--space-1); min-width: 0; }
.dribble-binding-actions { display: flex; align-items: center; gap: var(--space-2); justify-content: flex-end; min-width: 0; }
.dribble-ref-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-3); }
.dribble-ref-item { display: flex; flex-direction: column; gap: var(--space-1); padding: var(--space-3); border: 1px solid var(--line); border-radius: var(--radius-md); background: var(--surface-raised); min-width: 0; }
.dribble-ref-head { display: flex; align-items: center; justify-content: space-between; gap: var(--space-2); flex-wrap: wrap; }
.dribble-ref-head strong { color: var(--ink); font-size: var(--text-sm); font-weight: var(--weight-semibold); }
.dribble-ref-item p { margin: 0; font-size: var(--text-sm); color: var(--muted); }
.meter-profile-row { display: flex; align-items: end; gap: var(--space-4); flex-wrap: wrap; }
.meter-profile-row > .field, .meter-profile-row > .profile-picker { flex: 1; min-width: 220px; }
.meter-game-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: var(--space-4); align-items: start; }
.meter-miss-count input { max-width: 12rem; }
.meter-copy-row { margin-top: var(--space-3); padding-top: var(--space-3); border-top: 1px solid var(--line); }
.meter-game-actions { margin-top: var(--space-3); }
.meter-profile-summary { margin-top: var(--space-3); }
.nba-build-type-switch { display: inline-grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-1); padding: var(--space-1); background: var(--surface-inset); border: 1px solid var(--line); border-radius: var(--radius-md); width: fit-content; min-width: 220px; }
.nba-build-type-switch > button { width: 100%; justify-content: center; min-height: 36px; }
.meter-layout { display: grid; grid-template-columns: minmax(0, 1.35fr) minmax(340px, 0.85fr); gap: var(--space-5); align-items: start; }
.meter-layout > * { min-width: 0; }
.meter-layout.meter-direct { grid-template-columns: minmax(0, 1fr); }
.meter-direct .meter-readiness { grid-template-columns: repeat(auto-fit, minmax(min(100%, 280px), 1fr)); column-gap: var(--space-5); margin-bottom: 0; }
.meter-shot-controls { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 310px), 1fr)); gap: var(--space-4) var(--space-6); }
.meter-shot-controls > * { min-width: 0; }
.meter-workflow .meter-results { grid-template-columns: repeat(4, minmax(0, 1fr)); }
.meter-workflow .meter-results > * { min-width: 0; overflow-wrap: anywhere; }
.meter-controls { display: flex; flex-direction: column; gap: var(--space-4); }
.meter-readiness { display: grid; margin-bottom: var(--space-4); }
.meter-readiness > div { display: flex; align-items: center; justify-content: space-between; gap: var(--space-4); min-height: 48px; padding: var(--space-2) 0; border-bottom: 1px solid var(--line); }
.meter-connected { display: inline-flex; align-items: center; gap: var(--space-2); color: var(--success); }
.meter-ocr-box { display: flex; flex-direction: column; gap: var(--space-2); padding-top: var(--space-3); border-top: 1px solid var(--line); }
.meter-ocr-summary { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 340px), 1fr)); gap: var(--space-2) var(--space-4); }

.nba-stick-graph { container-type: inline-size; margin: 0; font-size: var(--text-sm); font-variant-numeric: tabular-nums; display: flex; flex-direction: column; gap: var(--space-3); }
.nba-stick-key { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: var(--space-2) var(--space-4); color: var(--ink); }
.nba-stick-meta, .nba-stick-kpis { display: inline-flex; align-items: center; flex-wrap: wrap; gap: var(--space-2); }
.nba-stick-chip { padding: var(--space-1) var(--space-3); border-radius: var(--radius-md); background: var(--surface-raised); border: 1px solid var(--line); color: var(--muted); }
.nba-stick-chip strong { color: var(--ink); }
.nba-stick-pill { display: inline-flex; align-items: center; gap: var(--space-2); padding: var(--space-1) var(--space-3); border-radius: var(--radius-pill); background: var(--warning-bg); color: var(--warning); font-weight: var(--weight-semibold); }
.nba-stick-pill i, .nba-stick-anchor { width: 10px; height: 10px; border-radius: 50%; background: var(--roi-feedback); }
.nba-stick-stage { display: grid; grid-template-columns: minmax(0, 1fr) 156px; gap: var(--space-4); align-items: stretch; }
.nba-stick-surface { background: var(--surface-raised); border: 1px solid var(--line); border-radius: var(--radius-md); padding: var(--space-3) var(--space-4); min-width: 0; }
.nba-stick-surface-head { display: flex; justify-content: space-between; flex-wrap: wrap; gap: var(--space-2); margin-bottom: var(--space-3); color: var(--muted); }
.nba-stick-axis-hint { color: var(--accent); font-weight: var(--weight-medium); }
.nba-stick-chart { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: var(--space-3); height: clamp(160px, 19cqi, 210px); }
.nba-stick-levels, .nba-stick-grid { position: relative; }
.nba-stick-levels { width: 4.5ch; color: var(--muted); }
.nba-stick-levels span { position: absolute; right: 0; transform: translateY(-50%); white-space: nowrap; }
.nba-stick-levels span:first-child { top: 0; }
.nba-stick-levels span:nth-child(2) { top: 50%; }
.nba-stick-levels span:last-child { top: 100%; }
.nba-stick-grid { display: flex; border-top: 1px dashed var(--line); border-bottom: 1px solid var(--line); }
.nba-stick-grid::before { content: ""; position: absolute; top: 50%; width: 100%; border-top: 1px dashed var(--line); }
.nba-stick-lead, .nba-stick-timed { position: relative; }
.nba-stick-lead { flex: 0 0 clamp(56px, 11%, 84px); }
.nba-stick-timed { flex: 1; min-width: 0; cursor: crosshair; }
.nba-stick-band { position: absolute; top: 0; bottom: 0; pointer-events: none; display: flex; justify-content: center; padding-top: var(--space-1); font-weight: var(--weight-semibold); }
.nba-stick-band-upstroke { background: var(--selected); opacity: 0.42; color: var(--accent); }
.nba-stick-band-hold { background: var(--surface-inset); opacity: 0.55; color: var(--muted); }
.nba-stick-graph svg { position: absolute; inset: 0; width: 100%; height: 100%; overflow: visible; }
.nba-stick-curve, .nba-stick-wait { fill: none; stroke: var(--accent); stroke-width: 2.5; stroke-linecap: round; stroke-linejoin: round; }
.nba-stick-wait { stroke: var(--line-strong); stroke-width: 2; stroke-dasharray: 4 4; }
.nba-stick-area { fill: url(#nbaStickArea); pointer-events: none; }
.nba-stick-tick { position: absolute; top: 0; height: 100%; border-left: 1px dashed var(--line); pointer-events: none; }
.nba-stick-tick span, .nba-stick-onset { position: absolute; top: 100%; margin-top: var(--space-2); color: var(--muted); }
.nba-stick-tick span { transform: translateX(-50%); }
.nba-stick-target-line { position: absolute; top: 0; bottom: 0; border-left: 1.5px dashed var(--roi-feedback); opacity: 0.7; pointer-events: none; }
.nba-stick-anchor { position: absolute; width: 13px; height: 13px; border: 2.5px solid var(--surface-raised); box-shadow: 0 0 0 4px var(--warning-bg); transform: translate(-50%, -50%); z-index: 2; pointer-events: none; }
.nba-stick-cursor-line { position: absolute; top: 0; bottom: 0; border-left: 1px solid var(--ink); opacity: 0.35; pointer-events: none; }
.nba-stick-cursor-dot { position: absolute; width: 9px; height: 9px; border-radius: 50%; background: var(--ink); border: 2px solid var(--surface-raised); transform: translate(-50%, -50%); z-index: 3; pointer-events: none; }
.nba-stick-axis { text-align: center; margin: var(--space-6) 0 0; color: var(--muted); font-weight: var(--weight-medium); }
.nba-stick-dial-card { background: var(--surface-raised); border: 1px solid var(--line); border-radius: var(--radius-md); padding: var(--space-3); display: flex; flex-direction: column; align-items: center; justify-content: space-between; gap: var(--space-2); }
.nba-stick-dial-title { color: var(--muted); font-weight: var(--weight-medium); }
.nba-stick-pad { position: relative; width: 92px; height: 92px; border-radius: 50%; border: 2px solid var(--line-strong); background: var(--surface-inset); display: flex; align-items: center; justify-content: center; }
.nba-stick-pad-h { position: absolute; left: 10px; right: 10px; top: 50%; border-top: 1px dashed var(--line); }
.nba-stick-pad-v { position: absolute; top: 10px; bottom: 10px; left: 50%; border-left: 1px dashed var(--line); }
.nba-stick-pad-plus { position: absolute; top: 2px; color: var(--muted); line-height: 1; }
.nba-stick-pad-minus { position: absolute; bottom: 2px; color: var(--muted); line-height: 1; }
.nba-stick-dial-trail { position: absolute; width: 6px; border-radius: var(--radius-pill); background: var(--accent); opacity: 0.35; }
.nba-stick-dial-head { position: relative; width: 22px; height: 22px; border-radius: 50%; background: var(--accent); border: 2.5px solid var(--surface-raised); box-shadow: var(--shadow-sm); }
.nba-stick-dial-readout { text-align: center; display: flex; flex-direction: column; line-height: 1.35; }
.nba-stick-dial-readout span { color: var(--muted); }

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
.vision-height-group { display: flex; flex-direction: column; gap: var(--space-1); }
.vision-height-group .field-hint { margin: 0; font-size: var(--text-sm); color: var(--muted); }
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

.nba-humanization-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 190px), 1fr)); gap: var(--space-4); align-items: start; }
.nba-humanization-preview { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-3); }
.nba-hprev-panel { background: var(--surface-raised); border: 1px solid var(--line); border-radius: var(--radius-md); padding: var(--space-3); display: flex; flex-direction: column; gap: var(--space-2); min-width: 0; }
.nba-hprev-head { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: var(--space-2); }
.nba-hprev-title { display: inline-flex; align-items: center; gap: var(--space-2); font-size: var(--text-sm); font-weight: var(--weight-semibold); color: var(--ink); }
.nba-hprev-readout { font-size: var(--text-sm); color: var(--muted); font-variant-numeric: tabular-nums; }
.nba-hprev-svg { display: block; width: 100%; height: auto; }
.nba-hprev-grid { stroke: var(--line); stroke-width: 1; stroke-dasharray: 3 3; }
.nba-hprev-axis { stroke: var(--line-strong); stroke-width: 1.25; }
.nba-hprev-zero { stroke: var(--line-strong); stroke-width: 1; stroke-dasharray: 2 3; }
.nba-hprev-ref { stroke: var(--line-strong); stroke-width: 1.2; stroke-dasharray: 4 3; opacity: 0.8; }
.nba-hprev-vel-area { fill: var(--roi-feedback); opacity: 0.14; pointer-events: none; }
.nba-hprev-vel-line { fill: none; stroke: var(--roi-feedback); stroke-width: 1.5; stroke-dasharray: 4 3; opacity: 0.85; pointer-events: none; }
.nba-hprev-curve { fill: none; stroke: var(--accent); stroke-width: 2.5; stroke-linecap: round; stroke-linejoin: round; }
.nba-hprev-envelope { fill: none; stroke: var(--accent); stroke-width: 1.25; opacity: 0.28; stroke-dasharray: 4 3; pointer-events: none; }
.nba-hprev-template { fill: none; stroke: var(--success); stroke-width: 1.5; opacity: 0.62; pointer-events: none; }
.nba-hprev-tremor { fill: none; stroke: var(--warning); stroke-width: 1.4; opacity: 0.85; pointer-events: none; }
.nba-flick-recorder { display: flex; flex-direction: column; gap: var(--space-3); padding: var(--space-3) var(--space-4); border: 1px solid var(--line); border-radius: var(--radius-md); background: var(--surface); }
.nba-flick-recorder-head { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap; }
.nba-flick-recorder-title { margin: 0; font-size: var(--text-sm); font-weight: var(--weight-semibold); color: var(--ink); }
.nba-flick-recorder-count { margin: 0; font-size: var(--text-sm); color: var(--muted); font-variant-numeric: tabular-nums; }
.nba-flick-recorder-actions { display: flex; align-items: center; gap: var(--space-2); flex-wrap: wrap; }
.nba-hprev-anchor { fill: var(--accent); stroke: var(--surface-raised); stroke-width: 2; }
.nba-hprev-bar { fill: var(--accent); opacity: 0.42; }
.nba-hprev-bar-tail { fill: var(--warning); opacity: 0.72; }
.nba-hprev-bar-spike { fill: var(--accent); opacity: 0.8; }
.nba-hprev-pdf { fill: none; stroke: var(--accent); stroke-width: 2.25; stroke-linejoin: round; stroke-linecap: round; }
.nba-hprev-ghost { fill: none; stroke: var(--line-strong); stroke-width: 1.4; stroke-dasharray: 4 3; opacity: 0.8; pointer-events: none; }
.nba-hprev-context { fill: none; stroke: var(--roi-feedback); stroke-width: 1.4; stroke-dasharray: 5 3; opacity: 0.85; pointer-events: none; }
.nba-hprev-label { fill: var(--muted); font-size: 14px; font-variant-numeric: tabular-nums; }
.nba-hprev-off-note { fill: var(--muted); font-size: 14px; }
.nba-hprev-legend { display: flex; flex-wrap: wrap; gap: var(--space-3); font-size: var(--text-sm); color: var(--muted); }
.nba-hprev-legend > span { display: inline-flex; align-items: center; gap: var(--space-1); }
.nba-hprev-legend i { display: inline-block; width: 12px; height: 2px; border-radius: 1px; }
.nba-hprev-swatch-curve { background: var(--accent); }
.nba-hprev-swatch-vel { background: var(--roi-feedback); }
.nba-hprev-swatch-ref { border-top: 2px dashed var(--line-strong); height: 0; }
.nba-hprev-swatch-tremor, .nba-hprev-swatch-tail { background: var(--warning); }
.nba-hprev-swatch-ctx { border-top: 2px dashed var(--roi-feedback); height: 0; }
.nba-stick-envelope { fill: var(--warning-bg); stroke: var(--warning); stroke-width: 1; stroke-dasharray: 3 3; opacity: 0.45; pointer-events: none; }
.nba-stick-dial-svg { position: absolute; inset: 0; width: 100%; height: 100%; pointer-events: none; }
.nba-stick-dial-arc { fill: none; stroke: var(--accent); stroke-width: 2.5; stroke-linecap: round; opacity: 0.65; }

.nba-hist-controls { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 220px), 1fr)); gap: var(--space-4); align-items: end; }
.nba-hist-stage { background: var(--surface-raised); border: 1px solid var(--line); border-radius: var(--radius-md); padding: var(--space-3) var(--space-4); display: flex; flex-direction: column; gap: var(--space-2); }
.nba-hist-head { display: flex; justify-content: space-between; flex-wrap: wrap; gap: var(--space-2); font-size: var(--text-sm); color: var(--muted); font-variant-numeric: tabular-nums; }
.nba-hist-legend { color: var(--accent); font-weight: var(--weight-medium); }
.nba-hist-svg { display: block; width: 100%; height: auto; }
.nba-hist-gridline { stroke: var(--line); stroke-width: 1; stroke-dasharray: 4 4; }
.nba-hist-axisline { stroke: var(--line-strong); stroke-width: 1.5; }
.nba-hist-sigma { stroke: var(--line-strong); stroke-width: 1; stroke-dasharray: 3 3; }
.nba-hist-mean { stroke: var(--roi-feedback); stroke-width: 1.5; stroke-dasharray: 5 3; }
.nba-hist-bar { fill: var(--accent); opacity: 0.78; }
.nba-hist-bar-tail { fill: var(--warning); opacity: 0.85; }
.nba-hist-bar-active { opacity: 1; stroke: var(--ink); stroke-width: 1.5; }
.nba-hist-hit { fill: transparent; cursor: crosshair; }
.nba-hist-gaussian { fill: none; stroke: var(--roi-feedback); stroke-width: 2; stroke-dasharray: 6 4; pointer-events: none; }
.nba-hist-label { fill: var(--muted); font-size: 14px; font-variant-numeric: tabular-nums; }

@media (max-width: 1080px) {
  .meter-workflow .meter-results { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .meter-layout, .vision-capture-grid, .vision-review-grid, .vision-assistance-grid { grid-template-columns: minmax(0, 1fr); }
  .vision-aside { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 900px) {
  .dribble-builder-layout { grid-template-columns: minmax(0, 1fr); }
  .dribble-step-row { grid-template-columns: 34px minmax(0, 1fr); }
  .dribble-step-wait, .dribble-step-end, .dribble-step-actions { grid-column: 1 / -1; }
  .dribble-step-actions { justify-content: flex-start; }
  .dribble-binding-row { grid-template-columns: minmax(0, 1fr); }
  .dribble-binding-actions { justify-content: flex-start; }
  .dribble-ref-grid { grid-template-columns: minmax(0, 1fr); }
}
@media (max-width: 880px) {
  .vision-context-grid { grid-template-columns: minmax(0, 1fr); }
  .vision-coordinates { grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 760px) {
  .nba-humanization-preview { grid-template-columns: minmax(0, 1fr); }
}
@media (max-width: 640px) {
  .meter-workflow .meter-results, .nba-stick-stage { grid-template-columns: minmax(0, 1fr); }
  .vision-aside { display: flex; flex-direction: column; }
  .vision-preview-head { flex-direction: column; align-items: flex-start; }
  .vision-profile-tools { flex-direction: column; }
}
`;
