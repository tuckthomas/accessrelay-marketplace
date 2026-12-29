export const pluginStyles = `
.gc-root {
  display: flex;
  flex-direction: column;
  gap: 16px;
}
.gc-stack {
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.gc-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.gc-grid-2 {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(240px, 1fr));
  gap: 12px;
}
.gc-grid-3 {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
  gap: 12px;
}
.gc-muted {
  color: var(--ink-muted);
  font-size: 14px;
  margin: 0;
}
.gc-code {
  margin: 0;
  padding: 10px 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--surface-alt);
  color: var(--ink);
  font-family: var(--font-mono);
  font-size: 14px;
  overflow-x: auto;
  white-space: pre-wrap;
  word-break: break-all;
}
`;
