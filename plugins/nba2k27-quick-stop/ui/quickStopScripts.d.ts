// build-ui.mjs writes this module from quick-stop/moves.json and its Lua files.
export type QuickStopMove = {
  file: string;
  id: string;
  label: string;
  mode: 'auto' | 'l2';
  hint: string;
  source: string;
};
export type QuickStopSetting = { id: string; label: string; default: number }
  & ({ minimum: number; maximum: number; step: number; choices?: undefined } | { choices: { label: string; value: number }[] });
export const moves: QuickStopMove[];
export const settings: QuickStopSetting[];
