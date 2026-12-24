import { comboSource } from './dribbleScripts.js';

export type ComboStep = { move: string; wait: number };
export const maximumSteps = 12;

/** A combo is recognized by its script ID, so it can be renamed. Never change these. */
export const comboIds = Array.from({ length: 8 }, (_, index) => '5d1c0b00-27aa-4c0b-8b1d-00000000000' + (index + 1));

const list = /^local steps = \{\n([\s\S]*?)\n\}$/m;

export function writeCombo(steps: ComboStep[]) {
  return comboSource.replace(list, () => 'local steps = {\n' + steps.map(step => `    { "${step.move}", ${step.wait} },`).join('\n') + '\n}');
}

/** Returns nothing when the Lua was changed by hand, so the page never overwrites that work. */
export function readCombo(source: string): ComboStep[] | null {
  const steps = [...(list.exec(source)?.[1] ?? '').matchAll(/^    \{ "([a-z-]+)", (\d+) \},$/gm)].map(match => ({ move: match[1], wait: Number(match[2]) }));
  return steps.length && writeCombo(steps) === source ? steps : null;
}
