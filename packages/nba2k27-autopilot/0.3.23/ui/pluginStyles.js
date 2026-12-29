export const pluginStyles = `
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
