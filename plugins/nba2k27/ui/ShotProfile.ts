// The native profile store limits names to 80 UTF-16 code units. A programmatic
// default bypasses the input's maxLength, so reserve room for the suffix here.
export function suggestedCopyName(name: string) {
  const suffix = ' copy';
  return name.slice(0, 80 - suffix.length).replace(/[\uD800-\uDBFF]$/, '').trimEnd() + suffix;
}

export const MIN_HEIGHT_INCHES = 69; // 5' 9"
export const MAX_HEIGHT_INCHES = 88; // 7' 4"
export const MAX_WINGSPAN_OFFSET_INCHES = 6; // +6" over player height (up to 7' 10" at 7' 4")

export type BuildType = 'custom' | 'goat';
export type GoatBuild = {
  id: string;
  name: string;
  position: 'PG' | 'SG' | 'SF' | 'PF' | 'C';
  heightInches: number;
  wingspanInches: number;
  threePointRating: number;
  base: string;
  upperRelease1: string;
  upperRelease2: string;
  release1Percent: number;
  defaultShotSpeed: number;
};

export const DEFAULT_GOAT_BUILD_ID = 'magic-johnson';
export const GOAT_BUILDS: readonly GoatBuild[] = [
  // Point Guards (PG · 8)
  { id: 'magic-johnson', name: 'Magic Johnson', position: 'PG', heightInches: 81, wingspanInches: 85, threePointRating: 70, base: 'Magic Johnson', upperRelease1: 'Magic Johnson', upperRelease2: 'Magic Johnson', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'penny-hardaway', name: 'Penny Hardaway', position: 'PG', heightInches: 79, wingspanInches: 83, threePointRating: 80, base: 'Penny Hardaway', upperRelease1: 'Penny Hardaway', upperRelease2: 'Penny Hardaway', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'gilbert-arenas', name: 'Gilbert Arenas', position: 'PG', heightInches: 75, wingspanInches: 82, threePointRating: 89, base: 'Ayo Dosunmu', upperRelease1: 'Marcus Smart', upperRelease2: 'Marcus Smart', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'derrick-rose', name: 'Derrick Rose', position: 'PG', heightInches: 75, wingspanInches: 80, threePointRating: 70, base: 'Derrick Rose', upperRelease1: 'Derrick Rose', upperRelease2: 'Derrick Rose', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'allen-iverson', name: 'Allen Iverson', position: 'PG', heightInches: 72, wingspanInches: 75, threePointRating: 80, base: 'Allen Iverson', upperRelease1: 'Allen Iverson', upperRelease2: 'Allen Iverson', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'luka-doncic', name: 'Luka Doncic', position: 'PG', heightInches: 80, wingspanInches: 83, threePointRating: 89, base: 'Luka Doncic', upperRelease1: 'Luka Doncic', upperRelease2: 'Luka Doncic', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'russell-westbrook', name: 'Russell Westbrook', position: 'PG', heightInches: 75, wingspanInches: 80, threePointRating: 65, base: 'Russell Westbrook', upperRelease1: 'Russell Westbrook', upperRelease2: 'Russell Westbrook', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'shai-gilgeous-alexander', name: 'Shai Gilgeous-Alexander', position: 'PG', heightInches: 78, wingspanInches: 84, threePointRating: 80, base: 'Shai Gilgeous-Alexander', upperRelease1: 'Shai Gilgeous-Alexander', upperRelease2: 'Shai Gilgeous-Alexander', release1Percent: 50, defaultShotSpeed: 2 },
  // Shooting Guards (SG · 6)
  { id: 'klay-thompson', name: 'Klay Thompson', position: 'SG', heightInches: 79, wingspanInches: 81, threePointRating: 99, base: 'Klay Thompson', upperRelease1: 'Klay Thompson', upperRelease2: 'Klay Thompson', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'kobe-bryant', name: 'Kobe Bryant', position: 'SG', heightInches: 78, wingspanInches: 83, threePointRating: 75, base: 'Kobe Bryant', upperRelease1: 'Kobe Bryant', upperRelease2: 'Kobe Bryant', release1Percent: 50, defaultShotSpeed: 3 },
  { id: 'ray-allen', name: 'Ray Allen', position: 'SG', heightInches: 77, wingspanInches: 80, threePointRating: 97, base: 'Ray Allen', upperRelease1: 'Ray Allen', upperRelease2: 'Ray Allen', release1Percent: 50, defaultShotSpeed: 4 },
  { id: 'michael-jordan', name: 'Michael Jordan', position: 'SG', heightInches: 78, wingspanInches: 83, threePointRating: 70, base: 'Michael Jordan', upperRelease1: 'Michael Jordan', upperRelease2: 'Michael Jordan', release1Percent: 50, defaultShotSpeed: 3 },
  { id: 'anthony-edwards', name: 'Anthony Edwards', position: 'SG', heightInches: 76, wingspanInches: 81, threePointRating: 91, base: 'Anthony Edwards', upperRelease1: 'Anthony Edwards', upperRelease2: 'Anthony Edwards', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'james-harden', name: 'James Harden', position: 'SG', heightInches: 77, wingspanInches: 83, threePointRating: 93, base: 'James Harden', upperRelease1: 'James Harden', upperRelease2: 'James Harden', release1Percent: 50, defaultShotSpeed: 2 },
  // Small Forwards (SF · 6)
  { id: 'carmelo-anthony', name: 'Carmelo Anthony', position: 'SF', heightInches: 80, wingspanInches: 84, threePointRating: 85, base: 'Carmelo Anthony', upperRelease1: 'Carmelo Anthony', upperRelease2: 'Carmelo Anthony', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'andrei-kirilenko', name: 'Andrei Kirilenko', position: 'SF', heightInches: 81, wingspanInches: 84, threePointRating: 83, base: 'Haywood Highsmith', upperRelease1: 'Miles Bridges', upperRelease2: 'Miles Bridges', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'kawhi-leonard', name: 'Kawhi Leonard', position: 'SF', heightInches: 79, wingspanInches: 87, threePointRating: 83, base: 'Kawhi Leonard', upperRelease1: 'Kawhi Leonard', upperRelease2: 'Kawhi Leonard', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'lebron-james', name: 'LeBron James', position: 'SF', heightInches: 80, wingspanInches: 84, threePointRating: 80, base: 'LeBron James', upperRelease1: 'LeBron James', upperRelease2: 'LeBron James', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'elgin-baylor', name: 'Elgin Baylor', position: 'SF', heightInches: 77, wingspanInches: 80, threePointRating: 80, base: 'Brook Lopez', upperRelease1: 'Jabari Smith Jr.', upperRelease2: 'Jabari Smith Jr.', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'paul-george', name: 'Paul George', position: 'SF', heightInches: 81, wingspanInches: 83, threePointRating: 85, base: 'Paul George', upperRelease1: 'Paul George', upperRelease2: 'Paul George', release1Percent: 50, defaultShotSpeed: 2 },
  // Power Forwards (PF · 4)
  { id: 'anthony-davis', name: 'Anthony Davis', position: 'PF', heightInches: 82, wingspanInches: 86, threePointRating: 70, base: 'Anthony Davis', upperRelease1: 'Anthony Davis', upperRelease2: 'Anthony Davis', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'dirk-nowitzki', name: 'Dirk Nowitzki', position: 'PF', heightInches: 85, wingspanInches: 88, threePointRating: 96, base: 'Dirk Nowitzki', upperRelease1: 'Dirk Nowitzki', upperRelease2: 'Dirk Nowitzki', release1Percent: 50, defaultShotSpeed: 3 },
  { id: 'kevin-garnett', name: 'Kevin Garnett', position: 'PF', heightInches: 83, wingspanInches: 89, threePointRating: 75, base: 'Kevin Garnett', upperRelease1: 'Kevin Garnett', upperRelease2: 'Kevin Garnett', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'zion-williamson', name: 'Zion Williamson', position: 'PF', heightInches: 78, wingspanInches: 82, threePointRating: 60, base: 'Zion Williamson', upperRelease1: 'Zion Williamson', upperRelease2: 'Zion Williamson', release1Percent: 50, defaultShotSpeed: 2 },
  // Centers (C · 5)
  { id: 'dwight-howard', name: 'Dwight Howard', position: 'C', heightInches: 83, wingspanInches: 89, threePointRating: 25, base: 'Dwight Howard', upperRelease1: 'Dwight Howard', upperRelease2: 'Dwight Howard', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'hakeem-olajuwon', name: 'Hakeem Olajuwon', position: 'C', heightInches: 84, wingspanInches: 87, threePointRating: 60, base: 'Nikola Vucevic', upperRelease1: 'DeMarcus Cousins', upperRelease2: 'DeMarcus Cousins', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'wilt-chamberlain', name: 'Wilt Chamberlain', position: 'C', heightInches: 85, wingspanInches: 96, threePointRating: 25, base: 'Patrick Ewing', upperRelease1: 'Sam Perkins', upperRelease2: 'Sam Perkins', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'karl-anthony-towns', name: 'Karl-Anthony Towns', position: 'C', heightInches: 84, wingspanInches: 88, threePointRating: 90, base: 'Karl-Anthony Towns', upperRelease1: 'Karl-Anthony Towns', upperRelease2: 'Karl-Anthony Towns', release1Percent: 50, defaultShotSpeed: 2 },
  { id: 'shaquille-oneal', name: "Shaquille O'Neal", position: 'C', heightInches: 85, wingspanInches: 91, threePointRating: 25, base: "Shaquille O'Neal 38", upperRelease1: "Shaquille O'Neal", upperRelease2: "Shaquille O'Neal", release1Percent: 50, defaultShotSpeed: 3 },
];

export function findGoatBuild(id?: string | null) {
  const key = id?.trim().toLowerCase();
  if (!key) return undefined;
  return GOAT_BUILDS.find(build => build.id === key);
}

export function formatFeetInches(inches: number) {
  const safe = Math.max(0, Math.round(inches));
  return `${Math.floor(safe / 12)}' ${safe % 12}"`;
}

export function splitFeetInches(inches: number) {
  return { feet: String(Math.floor(inches / 12)), inches: String(inches % 12) };
}

export function parseFeetInches(feet: string, inches: string) {
  if (feet.trim() === '' || inches.trim() === '') return NaN;
  const f = Number(feet), i = Number(inches);
  if (!Number.isInteger(f) || !Number.isInteger(i) || i < 0 || i > 11) return NaN;
  return f * 12 + i;
}

export const meterDefaults = {
  version: 1, enabled: true, inputMode: 'rhythm', trigger: 'largeRight', activation: 'hold',
  shotMeterGraphic: 'Curve', shotMeterSize: 'Large', shotMeterPlacement: 'To The Side', gamertag: '',
  viewport: { left: 0, top: 0, width: 1, height: 1 },
  targetRed: 80, targetGreen: 210, targetBlue: 95, colorToleranceDegrees: 30, holdMs: 70, acquisitionWindowMs: 800,
  strokeDurationMs: 56, anchorFraction: 0.85, upHoldMs: 48, targetProgress: 0.75, smoothStroke: false,
  autoOcrTiming: true, consecutiveMissesRequired: 2, gameBuild: '',
  poseDetection: true, poseMeterSearch: true, poseShotGrouping: true,
};

export const paddleTriggers = ['largeRight', 'largeLeft', 'smallRight', 'smallLeft'];
export const shootButtons: readonly [string, string][] = [
  ['x', 'X'], ['y', 'Y'], ['a', 'A'], ['b', 'B'], ['leftBumper', 'LB'], ['rightBumper', 'RB'],
];
export const triggerLabels: Record<string, string> = {
  a: 'A', b: 'B', x: 'X', y: 'Y', leftBumper: 'LB', rightBumper: 'RB', leftTrigger: 'LT', rightTrigger: 'RT',
  dPadUp: 'D-pad up', dPadDown: 'D-pad down', dPadLeft: 'D-pad left', dPadRight: 'D-pad right',
  leftStick: 'Left stick click', rightStick: 'Right stick click', menu: 'Menu', view: 'View',
  leftUp: 'Left stick up', leftDown: 'Left stick down', leftLeft: 'Left stick left', leftRight: 'Left stick right',
  rightUp: 'Right stick up', rightDown: 'Right stick down', rightLeft: 'Right stick left', rightRight: 'Right stick right',
  largeRight: 'P4 · Large right paddle', largeLeft: 'P3 · Large left paddle',
  smallRight: 'P2 · Small right paddle', smallLeft: 'P1 · Small left paddle', physicalStick: 'Physical right-stick down',
};

export function isDirectionalTrigger(inputMode: string, trigger: string) {
  return inputMode === 'rhythm' && (trigger === 'physicalStick' || /^(left|right)(Up|Down|Left|Right)$/.test(trigger));
}

export function initialConfig(s: any, assistance?: any) {
  const p = s?.pluginAssistance ?? {};
  const shared = assistance?.gameSettings ?? {};
  const { style: legacyStyle, AutoOcrTiming: importedTuning, ConsecutiveMissesRequired: importedCount,
    PoseDetection, PoseMeterSearch, PoseShotGrouping, ...rest } = p;
  const shotMeterGraphic = shared.shotMeterGraphic ?? p.shotMeterGraphic ?? (legacyStyle === 'Arrow 2' ? 'Arrow 2' : meterDefaults.shotMeterGraphic);
  const legacyStick = p.confirmed && !p.trigger ? { trigger: 'physicalStick' } : {};
  return {
    ...meterDefaults, ...rest, ...legacyStick,
    autoOcrTiming: p.autoOcrTiming ?? importedTuning ?? meterDefaults.autoOcrTiming,
    consecutiveMissesRequired: p.consecutiveMissesRequired ?? importedCount ?? meterDefaults.consecutiveMissesRequired,
    poseDetection: p.poseDetection ?? PoseDetection ?? meterDefaults.poseDetection,
    poseMeterSearch: p.poseMeterSearch ?? PoseMeterSearch ?? meterDefaults.poseMeterSearch,
    poseShotGrouping: p.poseShotGrouping ?? PoseShotGrouping ?? meterDefaults.poseShotGrouping,
    gamertag: shared.gamertag ?? p.gamertag ?? '',
    shotMeterGraphic,
    shotMeterSize: shared.shotMeterSize ?? p.shotMeterSize ?? meterDefaults.shotMeterSize,
    shotMeterPlacement: shared.shotMeterPlacement ?? p.shotMeterPlacement ?? meterDefaults.shotMeterPlacement,
    enabled: true, gameBuild: p.gameBuild || s?.trainingCapture?.gameBuild || '',
  };
}

export function initialTiming(s: any) {
  return {
    ...s,
    minimumConfidence: s?.pluginAssistance?.enabled ? s.minimumConfidence : 0.65,
    maximumUncertaintyMs: s?.pluginAssistance?.enabled ? s.maximumUncertaintyMs : 12,
    ...(!s?.pluginAssistance && !s?.estimatedVideoDelayMs && !s?.estimatedInputDelayMs && !s?.correctionMs
      ? { estimatedVideoDelayMs: 60, estimatedInputDelayMs: 15 } : {}),
  };
}

export function meterArguments(configuration: any, settings: any) {
  return {
    configuration,
    videoDelayMs: settings.estimatedVideoDelayMs ?? 0,
    inputDelayMs: settings.estimatedInputDelayMs ?? 0,
    correctionMs: settings.correctionMs ?? 0,
    tempoCorrectionMs: settings.tempoCorrectionMs ?? 0,
    minimumConfidence: settings.minimumConfidence ?? 0.65,
    maximumUncertaintyMs: settings.maximumUncertaintyMs ?? 12,
    shootButton: settings.shootButton ?? 'x',
    streamTelemetry: settings.streamTelemetry ?? { enabled: true, region: { left: 0.45, top: 0, width: 0.55, height: 0.22 } },
  };
}
