export const pluginStyles = `
.dw-root {
  display: flex;
  flex-direction: column;
  gap: 16px;
}
.dw-row {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
  align-items: center;
}
.dw-grid-2 {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 14px;
}
.dw-grid-3 {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 12px;
}
.dw-chat-log {
  display: flex;
  flex-direction: column;
  gap: 12px;
  max-height: 460px;
  overflow-y: auto;
  padding: 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius-md);
  background: var(--surface-subtle);
}
.dw-msg {
  padding: 12px 14px;
  border-radius: var(--radius-md);
  border: 1px solid var(--line);
  background: var(--surface);
  font-size: 14px;
  line-height: 1.5;
  white-space: pre-wrap;
  word-break: break-word;
}
.dw-msg-user {
  border-color: var(--accent);
}
.dw-msg-tool {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 14px;
  background: var(--surface-subtle);
}
.dw-msg-role {
  font-size: 14px;
  font-weight: 600;
  color: var(--muted);
  margin-bottom: 6px;
}
.dw-pre {
  margin: 0;
  padding: 12px;
  border: 1px solid var(--line);
  border-radius: var(--radius-md);
  background: var(--surface-subtle);
  color: var(--ink);
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 14px;
  line-height: 1.45;
  white-space: pre-wrap;
  word-break: break-word;
  max-height: 360px;
  overflow-y: auto;
}
.dw-stack {
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.dw-muted {
  color: var(--muted);
  font-size: 14px;
  margin: 0;
}
.dw-colab-panel {
  padding-top: 8px;
  border-top: 1px solid var(--line);
}
.dw-ds-viewport {
  position: relative;
  border: 1px solid var(--line);
  border-radius: var(--radius-md);
  background: var(--surface-subtle);
  overflow: hidden;
  min-height: 260px;
  display: flex;
  align-items: center;
  justify-content: center;
}
.dw-ds-image {
  display: block;
  width: 100%;
  height: auto;
  user-select: none;
  pointer-events: none;
}
.dw-ds-overlay {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  cursor: crosshair;
  touch-action: none;
}
.dw-ds-label {
  font-size: 14px;
  font-weight: 600;
}
.dw-ds-guidelines {
  margin: 0;
  padding-left: 18px;
  font-size: 14px;
  line-height: 1.5;
}
@media (max-width: 880px) {
  .dw-grid-2, .dw-grid-3 {
    grid-template-columns: 1fr;
  }
}
`;
