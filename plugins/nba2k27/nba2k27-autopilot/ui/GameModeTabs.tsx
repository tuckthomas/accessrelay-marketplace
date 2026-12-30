import { React, Button } from './host.js';
import { modeLogos } from './modeLogos.js';

export const gameModes = [
  { id: 'street-kings', label: 'Street Kings' },
  { id: 'open-court-athletics', label: 'Open Court Athletics' },
] as const;

export type GameModeId = typeof gameModes[number]['id'];
export const modePanelId = 'autopilot-mode-panel';
export const modeTabId = (id: GameModeId) => 'autopilot-mode-' + id;

// Studio's shared Tabs has no custom icons or locked state, so this uses its
// tab styles, roles and keys with the shared Button.
export function GameModeTabs({ value, locked, onChange }: {
  value: GameModeId; locked: boolean; onChange: (id: GameModeId) => void;
}) {
  return <div className="tabs autopilot-modes" role="tablist" aria-label="Game mode">
    {gameModes.map(({ id, label }, index) => <Button key={id} id={modeTabId(id)} role="tab"
      aria-selected={value === id} aria-controls={modePanelId} tabIndex={value === id ? 0 : -1}
      className={value === id ? 'active' : ''} disabled={locked}
      onClick={() => { if (value !== id) onChange(id); }}
      onKeyDown={event => {
        const last = gameModes.length - 1;
        const next = event.key === 'Home' ? 0 : event.key === 'End' ? last :
          event.key === 'ArrowRight' ? (index === last ? 0 : index + 1) :
          event.key === 'ArrowLeft' ? (index === 0 ? last : index - 1) : -1;
        if (next < 0) return;
        event.preventDefault();
        (event.currentTarget.parentElement?.children[next] as HTMLElement | undefined)?.focus();
        if (gameModes[next].id !== value) onChange(gameModes[next].id);
      }}>
      <img src={modeLogos[id]} alt="" draggable={false} />
      <span data-tab-label={label}>{label}</span>
    </Button>)}
  </div>;
}
