// build-ui.mjs writes this module from dribble-moves/moves.json and its Lua files.
export type DribbleMove = { file: string; id: string; label: string; hint: string; source: string; combo?: boolean };
export type DribbleSetting = { id: string; label: string; default: number }
  & ({ minimum: number; maximum: number; step: number; choices?: undefined } | { choices: { label: string; value: number }[] });
export const moves: DribbleMove[];
export const settings: DribbleSetting[];
/** The Lua a combo from the page is made of. Only its step list changes. */
export const comboSource: string;
