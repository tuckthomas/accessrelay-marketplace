use super::{
    choice::{Choice, Kind, LB},
    coverage::Read,
    lines::{Lines, Zone},
    options::Options,
};
use nba2k27_policy::court::{Feet, ft};
#[derive(Default)]
pub struct Screen {
    initial: Vec<(u64, f64)>,
    called: f64,
    turned: f64,
    last: f64,
    guard: u64,
    candidate: u64,
    used: bool,
    exit: Option<Feet>,
    pub active: bool,
}
impl Screen {
    pub fn plan(
        &mut self,
        t: f64,
        g: Zone,
        at: Feet,
        read: &Read,
        l: Lines,
        margin: f64,
        start: bool,
        ring: Option<Feet>,
        o: Options,
    ) -> Option<Choice> {
        if !self.active {
            if !start || self.used {
                return None;
            }
            self.guard = read.guard?.id;
            self.called = t;
            self.last = t;
            self.used = true;
            self.active = true;
        }
        let elapsed = t - self.called;
        if t - self.last > 0.2 || t < self.last || elapsed > 3.2 {
            self.active = false;
            return None;
        }
        self.last = t;
        if self.exit.is_none() {
            let Some(guard) = read.tracks.iter().find(|b| {
                b.id == self.guard && b.time == t && elapsed <= 2.1 && (b.at - at).len() <= 8.
            }) else {
                self.active = false;
                return None;
            };
            let out = at.unit();
            let tangent = ft(out.y, -out.x);
            let mut pick = None;
            let mut best = f64::INFINITY;
            for b in &read.tracks {
                if b.id == self.guard || b.time != t || Some(b.at) == ring {
                    continue;
                }
                let off = b.at - at;
                let across = off.dot(tangent);
                let range = (b.at - guard.at).len();
                let first = if let Some(pair) = self.initial.iter().find(|a| a.0 == b.id) {
                    pair.1
                } else {
                    if self.initial.len() < 128 {
                        self.initial.push((b.id, off.len()));
                    }
                    off.len()
                };
                if elapsed + 1e-6 < 0.4
                    || b.n < 2
                    || first - off.len() < 1.25
                    || !(1.4..=5.).contains(&range)
                    || !(1.6..=5.5).contains(&across.abs())
                    || !(-5.0..=0.75).contains(&off.dot(out))
                    || b.v.len() > 10.
                {
                    continue;
                }
                let dir = tangent * across.signum();
                let turn = b.at + dir * 3.5 + out * 1.6;
                let landing = o.within(
                    g,
                    if l.eligible(g, turn, margin) {
                        turn
                    } else {
                        l.spot(turn, g == Zone::Mid)
                    },
                );
                let path = landing - at;
                if g == Zone::Three && l.in_corner(landing)
                    || !l.eligible(g, landing, margin)
                    || path.dot(dir) < 3.
                    || path.len() > 11.
                    || l.waypoint(at, landing) != landing
                    || read.gap(landing, 0.25) < 2.5
                {
                    continue;
                }
                let score = range + read.congestion(at, landing) - 0.3 * read.gap(landing, 0.25);
                if score < best {
                    best = score;
                    pick = Some((b.id, landing));
                }
            }
            if pick.is_none_or(|a| a.0 != self.candidate) {
                self.candidate = pick.map_or(0, |a| a.0);
                return Some(Choice::new(Kind::Move, "Holding LB for a pick.").press(LB, 180));
            }
            self.exit = pick.map(|v| v.1);
            self.turned = t;
        }
        let exit = self.exit?;
        let delta = exit - at;
        if delta.len() < 1.25 || t - self.turned > 1.1 || read.gap(exit, 0.2) < 1.5 {
            self.active = false;
            return None;
        }
        let d = Choice::new(Kind::Move, "Turning around the pick.")
            .steer(delta.unit() * (delta.len() / 4.).clamp(0.35, 1.))
            .to(exit);
        Some(if t - self.turned < 0.18 {
            d.press(LB, 180)
        } else {
            d
        })
    }
}
