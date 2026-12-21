// The native profile store limits names to 80 UTF-16 code units. A programmatic
// default bypasses the input's maxLength, so reserve room for the suffix here.
export function suggestedCopyName(name) {
    const suffix = ' copy';
    return name.slice(0, 80 - suffix.length).replace(/[\uD800-\uDBFF]$/, '').trimEnd() + suffix;
}
export const MIN_HEIGHT_INCHES = 69; // 5' 9"
export const MAX_HEIGHT_INCHES = 88; // 7' 4"
export const MAX_WINGSPAN_OFFSET_INCHES = 6; // +6" over player height (up to 7' 10" at 7' 4")
export function formatFeetInches(inches) {
    const safe = Math.max(0, Math.round(inches));
    return `${Math.floor(safe / 12)}' ${safe % 12}"`;
}
export function splitFeetInches(inches) {
    return { feet: String(Math.floor(inches / 12)), inches: String(inches % 12) };
}
export function parseFeetInches(feet, inches) {
    if (feet.trim() === '' || inches.trim() === '')
        return NaN;
    const f = Number(feet), i = Number(inches);
    if (!Number.isInteger(f) || !Number.isInteger(i) || i < 0 || i > 11)
        return NaN;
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
export const shootButtons = [
    ['x', 'X'], ['y', 'Y'], ['a', 'A'], ['b', 'B'], ['leftBumper', 'LB'], ['rightBumper', 'RB'],
];
export const triggerLabels = {
    a: 'A', b: 'B', x: 'X', y: 'Y', leftBumper: 'LB', rightBumper: 'RB', leftTrigger: 'LT', rightTrigger: 'RT',
    dPadUp: 'D-pad up', dPadDown: 'D-pad down', dPadLeft: 'D-pad left', dPadRight: 'D-pad right',
    leftStick: 'Left stick click', rightStick: 'Right stick click', menu: 'Menu', view: 'View',
    leftUp: 'Left stick up', leftDown: 'Left stick down', leftLeft: 'Left stick left', leftRight: 'Left stick right',
    rightUp: 'Right stick up', rightDown: 'Right stick down', rightLeft: 'Right stick left', rightRight: 'Right stick right',
    largeRight: 'P4 · Large right paddle', largeLeft: 'P3 · Large left paddle',
    smallRight: 'P2 · Small right paddle', smallLeft: 'P1 · Small left paddle', physicalStick: 'Physical right-stick down',
};
export function isDirectionalTrigger(inputMode, trigger) {
    return inputMode === 'rhythm' && (trigger === 'physicalStick' || /^(left|right)(Up|Down|Left|Right)$/.test(trigger));
}
export function initialConfig(s, assistance) {
    const p = s?.pluginAssistance ?? {};
    const shared = assistance?.gameSettings ?? {};
    const { style: legacyStyle, AutoOcrTiming: importedTuning, ConsecutiveMissesRequired: importedCount, PoseDetection, PoseMeterSearch, PoseShotGrouping, ...rest } = p;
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
export function initialTiming(s) {
    return {
        ...s,
        minimumConfidence: s?.pluginAssistance?.enabled ? s.minimumConfidence : 0.65,
        maximumUncertaintyMs: s?.pluginAssistance?.enabled ? s.maximumUncertaintyMs : 12,
        ...(!s?.pluginAssistance && !s?.estimatedVideoDelayMs && !s?.estimatedInputDelayMs && !s?.correctionMs
            ? { estimatedVideoDelayMs: 60, estimatedInputDelayMs: 15 } : {}),
    };
}
export function meterArguments(configuration, settings) {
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
