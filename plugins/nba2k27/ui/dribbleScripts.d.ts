// build-ui.mjs writes this module from dribble-moves/moves.json and its Lua files.
export type DribbleMove = { file: string; id: string; label: string; hint: string; source: string };
export type DribbleSetting = { id: string; label: string; default: number }
  & ({ minimum: number; maximum: number; step: number; choices?: undefined } | { choices: { label: string; value: number }[] });
export const moves: DribbleMove[];
export const settings: DribbleSetting[];
