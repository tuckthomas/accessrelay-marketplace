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
