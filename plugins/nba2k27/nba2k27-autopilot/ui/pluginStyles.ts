export const pluginStyles = `
.autopilot-modes { gap: var(--space-2); }
.autopilot-modes > .button {
  flex: 1 1 0;
  flex-direction: column;
  margin-bottom: 0;
  padding: var(--space-3) var(--space-2);
  border-radius: var(--radius-md) var(--radius-md) 0 0;
  box-shadow: none;
  white-space: normal;
}
.autopilot-modes > .button:active:not(:disabled) { transform: none; box-shadow: none; }
.autopilot-modes > .button:hover:not(:disabled) { background: var(--hover); color: var(--ink); }
.autopilot-modes > .button.active { background: var(--selected); color: var(--ink); }
.autopilot-modes > .button:disabled:not(.active) { color: var(--button-disabled-text); cursor: not-allowed; }
.autopilot-modes svg {
  width: 2rem;
  height: 2rem;
  fill: none;
  stroke: currentColor;
  stroke-width: 1.75;
  stroke-linecap: round;
  stroke-linejoin: round;
}
.autopilot-court {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 17rem), 1fr));
  gap: 1rem;
  align-items: center;
}
.autopilot-court figure { margin: 0; }
.autopilot-court svg {
  display: block;
  width: 100%;
  max-height: 19rem;
  background: var(--surface-inset);
  border-radius: var(--radius-md);
}
.autopilot-court figcaption { margin-top: .5rem; font-size: var(--text-sm); }
.autopilot-court .primary { color: var(--chart-secondary); }
.autopilot-court .secondary { color: var(--warning); }
.autopilot-court .accent { color: var(--success); }
.autopilot-court .court-line {
  fill: none;
  stroke: currentColor;
  stroke-width: 2.5;
  stroke-linejoin: round;
  vector-effect: non-scaling-stroke;
}
.autopilot-court .court-area { fill: currentColor; fill-opacity: .32; }
.autopilot-court .estimated { stroke-dasharray: 7 5; }
.autopilot-prerequisites {
  display: flex;
  flex-wrap: wrap;
  gap: 0.5rem;
}
`;
