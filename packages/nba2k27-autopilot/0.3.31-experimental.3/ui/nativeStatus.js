// Package-private APS1 bytes from native/src/status.rs. An older companion
// can omit the whole record. Keep the host's plain status message available.
const phases = [undefined, 'Stopped', 'OurBall', 'TheirBall'];
const zones = [undefined, 'Post', 'MidRange', 'ThreePoint', 'OutsideCourt', 'Backcourt'];
const actions = new Set([
    'Wait', 'Inbound', 'BringUp', 'GetOpen', 'MoveToSpot', 'CreateSpace',
    'SettleAndShoot', 'Defend', 'Rebound', 'Steal', 'AdvanceMenu',
]);
export function readNativeStatus(encoded) {
    if (typeof encoded !== 'string' || encoded.length !== 44)
        return;
    let packet;
    try {
        packet = atob(encoded);
    }
    catch {
        return;
    }
    if (packet.length !== 32 || !packet.startsWith('APS1'))
        return;
    const bytes = Uint8Array.from(packet, c => c.charCodeAt(0));
    const view = new DataView(bytes.buffer);
    const phase = bytes[4], zone = bytes[5], clock = bytes[6], missing = bytes[7];
    const points = view.getUint16(8, true);
    const x = view.getInt16(10, true), y = view.getInt16(12, true);
    const located = x !== -32768;
    const length = bytes[14];
    if (phase >= phases.length || zone >= zones.length || (clock !== 255 && clock > 24) || missing > 3 ||
        (points !== 65535 && points > 9999) || located !== (y !== -32768) ||
        (located && (Math.abs(x) > 3000 || y < -1100 || y > 9400)) ||
        (zone !== 0 && (!located || phase !== 2)) || length < 1 || length > 16 ||
        bytes[15] !== 0 || bytes.subarray(16 + length).some(b => b !== 0))
        return;
    const action = packet.slice(16, 16 + length);
    if (!actions.has(action))
        return;
    return {
        phase: phases[phase], action, zone: zones[zone],
        clock: clock === 255 ? undefined : clock,
        points: points === 65535 ? undefined : points,
        across: located ? x / 100 : undefined,
        outFt: located ? y / 100 : undefined,
        actionNotice: (missing & 1) !== 0
            ? 'Install or update Dribble Moves to enable individual moves. Movement and pull-ups remain available.'
            : (missing & 2) !== 0
                ? 'Update Dribble Moves to enable Quick Stop. Autopilot will ease off the stick to settle.'
                : undefined,
    };
}
