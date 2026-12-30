export const dribbleStyles = `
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
@media (max-width: 900px) {
  .dribble-builder-layout { grid-template-columns: minmax(0, 1fr); }
  .dribble-step-row { grid-template-columns: 34px minmax(0, 1fr); }
  .dribble-step-wait, .dribble-step-end, .dribble-step-actions { grid-column: 1 / -1; }
  .dribble-step-actions { justify-content: flex-start; }
  .dribble-binding-row { grid-template-columns: minmax(0, 1fr); }
  .dribble-binding-actions { justify-content: flex-start; }
  .dribble-ref-grid { grid-template-columns: minmax(0, 1fr); }
}
`;

export const quickStopStyles = `
.quick-stop-mode-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-3); }
.quick-stop-mode-card { display: flex; flex-direction: column; gap: var(--space-2); padding: var(--space-4); border: 1px solid var(--line); border-radius: var(--radius-md); background: var(--surface-raised); min-width: 0; }
.quick-stop-mode-head { display: flex; align-items: center; justify-content: space-between; gap: var(--space-2); flex-wrap: wrap; }
.quick-stop-mode-head strong { color: var(--ink); font-size: var(--text-base); font-weight: var(--weight-semibold); }
.quick-stop-mode-badges { display: flex; align-items: center; gap: var(--space-1); flex-wrap: wrap; }
.quick-stop-mode-desc { margin: 0; color: var(--muted); font-size: var(--text-sm); line-height: 1.45; }
.quick-stop-sequence { margin: 0; padding: var(--space-2) var(--space-3); border: 1px solid var(--line); border-radius: var(--radius-sm); background: var(--surface-inset); color: var(--ink); font-size: var(--text-sm); font-variant-numeric: tabular-nums; }
.quick-stop-duration { margin: 0; color: var(--muted); font-size: var(--text-sm); font-variant-numeric: tabular-nums; }
@media (max-width: 900px) {
  .quick-stop-mode-grid { grid-template-columns: minmax(0, 1fr); }
}
`;
