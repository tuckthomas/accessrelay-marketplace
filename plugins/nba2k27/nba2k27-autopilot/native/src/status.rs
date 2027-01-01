//! Package-owned, display-only APS1 packet. Keep this in sync with
//! ui/nativeStatus.ts. Numeric fields are little-endian and positions are
//! measured in hundredths of a foot. No strings are allocated on the worker.
use super::{
    choice::Kind,
    lines::{Lines, Zone},
    moves::Moves,
    options::Options,
    tracker::Phase,
};
use accessrelay_engine_policy::prelude::DisplayRecord;
use nba2k27_policy::court::Feet;

pub fn notices(o: Options, moves: &Moves) -> u8 {
    u8::from(o.dribbles && !moves.dribbles()) | (u8::from(o.quick && !moves.quick()) << 1)
}

#[derive(Default)]
pub struct Status {
    pub phase: Phase,
    pub action: Kind,
    pub clock: Option<i32>,
    pub points: Option<i32>,
    pub at: Option<Feet>,
    pub lines: Lines,
    pub notices: u8,
}
impl Status {
    pub fn write(&self, out: &mut DisplayRecord) {
        let name = self.action.name().as_bytes();
        if name.len() > 16 {
            return;
        }
        let mut b = [0u8; 32];
        b[..4].copy_from_slice(b"APS1");
        b[4] = match self.phase {
            Phase::Unknown => 0,
            Phase::Stopped => 1,
            Phase::Attack => 2,
            Phase::Defend => 3,
        };
        let at = self
            .at
            .filter(|p| p.x.abs() <= 30. && (-11.0..=94.).contains(&p.y));
        if self.phase == Phase::Attack
            && let Some(p) = at
        {
            b[5] = if p.y > 41.75 {
                5
            } else {
                match self.lines.zone(p) {
                    Zone::Paint => 1,
                    Zone::Mid => 2,
                    Zone::Three => 3,
                    Zone::Off => 4,
                }
            };
        }
        b[6] = self
            .clock
            .filter(|n| (0..=24).contains(n))
            .map_or(u8::MAX, |v| v as u8);
        b[7] = self.notices;
        let points = self
            .points
            .filter(|n| (0..=9999).contains(n))
            .map_or(u16::MAX, |v| v as u16);
        b[8..10].copy_from_slice(&points.to_le_bytes());
        let encode = |x: f64| (x * 100.).round_ties_even() as i16;
        let x = at.map_or(i16::MIN, |p| encode(p.x));
        let y = at.map_or(i16::MIN, |p| encode(p.y));
        b[10..12].copy_from_slice(&x.to_le_bytes());
        b[12..14].copy_from_slice(&y.to_le_bytes());
        b[14] = name.len() as u8;
        b[16..16 + name.len()].copy_from_slice(name);
        out.bytes[..b.len()].copy_from_slice(&b);
        out.count = b.len() as u32;
    }
}

#[cfg(test)]
mod cases {
    use super::*;
    use nba2k27_policy::court::ft;

    #[test]
    fn matches_workspace_fixture_and_keeps_zero_distinct_from_unknown() {
        let mut out = DisplayRecord::default();
        Status {
            phase: Phase::Attack,
            action: Kind::Move,
            clock: Some(9),
            points: Some(12),
            at: Some(ft(1.25, 18.)),
            notices: 1,
            ..Default::default()
        }
        .write(&mut out);
        assert_eq!(out.count, 32);
        assert_eq!(&out.bytes[..4], b"APS1");
        assert_eq!(&out.bytes[4..16], &[2, 2, 9, 1, 12, 0, 125, 0, 8, 7, 10, 0]);
        assert_eq!(&out.bytes[16..26], b"MoveToSpot");
        assert_eq!(&out.bytes[26..32], &[0; 6]);
        Status {
            clock: Some(0),
            points: Some(0),
            ..Default::default()
        }
        .write(&mut out);
        assert_eq!(&out.bytes[6..10], &[0; 4]);
        Status::default().write(&mut out);
        assert_eq!(&out.bytes[6..14], &[255, 0, 255, 255, 0, 128, 0, 128]);
    }
}
