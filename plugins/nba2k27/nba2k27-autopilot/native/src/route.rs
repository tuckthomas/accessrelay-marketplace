use super::{
    coverage::{self, Read},
    lines::{Lines, Zone, direction},
    options::Options,
};
use nba2k27_policy::court::{Feet, ft};
pub fn lateral(from: Feet, to: Feet) -> f64 {
    (to - from).dot(ft(from.y, -from.x).unit()).abs()
}
pub struct Search<'a> {
    pub o: Options,
    pub lines: Lines,
    pub read: &'a Read,
    pub bodies: &'a [Feet],
    pub goal: Zone,
    pub at: Feet,
    pub stop: Feet,
    pub clock: i32,
    pub has: bool,
    pub passer: Option<Feet>,
    pub possession: u64,
    pub held: Option<Feet>,
}
impl Search<'_> {
    pub fn pocket(&self, side: f64) -> Feet {
        let x = (self.lines.corner(side) + 1.8).min(23.85);
        let depth = ((self.o.three - 0.1).powi(2) - x * x).max(0.).sqrt();
        self.o.within(Zone::Three, ft(side * x, depth.min(3.5)))
    }
    pub fn corner(&self, error: f64, prior: Option<Feet>) -> Option<Feet> {
        let l = self.lines;
        let o = self.o;
        let at = self.at;
        let r = self.read;
        let mut pick = None;
        let mut best = f64::INFINITY;
        for side in [-1., 1.] {
            if self.has && l.in_corner(at) && at.x * side < 0. {
                continue;
            }
            let p = self.pocket(side);
            if !l.eligible(Zone::Three, p, error + 0.15) {
                continue;
            }
            let gap = r.gap(p, o.horizon.max(0.45));
            let needed = if self.has && (at - p).len() <= 5. {
                o.gap
            } else {
                o.gap.max(6.)
            };
            if gap < needed || self.passer.is_some_and(|a| (a - p).len() < 7.) {
                continue;
            }
            let w = l.waypoint(at, p);
            let travel = (w - at).len() + (p - w).len();
            if travel / 12. + 1.2 >= self.clock as f64 {
                continue;
            }
            let mut cost =
                travel * 0.25 + r.congestion(at, w) + r.congestion(w, p) - gap.min(10.) * 0.25;
            if let Some(handler) = self.passer {
                cost += coverage::penalty(handler, p, self.bodies);
            }
            if prior.is_some_and(|a| a.x * side > 0.) {
                cost -= 3.;
            }
            if cost < best {
                best = cost;
                pick = Some(p);
            }
        }
        pick
    }
    pub fn route(&self, margin: f64, cut: Option<Feet>, corner: Option<Feet>) -> Option<Feet> {
        let l = self.lines;
        let o = self.o;
        let at = self.at;
        let r = self.read;
        let g = self.goal;
        let mut pick = None;
        let mut best = f64::NEG_INFINITY;
        let mut consider = |p: Feet, kept: bool, is_corner: bool| {
            let p = o.within(g, p);
            if !l.eligible(g, p, margin) || !is_corner && g == Zone::Three && l.in_corner(p) {
                return;
            }
            let w = l.waypoint(at, p);
            let travel = (w - at).len() + (w - p).len();
            let eta = travel / 14. + 0.3;
            let gap = r.gap(p, o.horizon.min(eta));
            let congestion = r.congestion(at, w) + r.congestion(w, p);
            let mut score = gap.min(o.gap + 2.)
                - congestion * 1.4
                - (2.5 - l.clearance(g, p)).max(0.)
                - o.preference(g, p) * 0.38
                - (self.stop - p).len() * 0.12
                - travel * 0.14
                - eta * o.aggression
                - (eta - self.clock as f64).max(0.) * 5.;
            if g == Zone::Mid {
                score -= (p.len() - l.spot(p, true).len()).abs() * 0.22;
            }
            if is_corner {
                score += (o.corner - 40) as f64 * 0.18;
            }
            if let Some(handler) = self.passer {
                score -= coverage::penalty(handler, p, self.bodies);
                if coverage::open(handler, p, self.bodies) {
                    score += 5.;
                }
            }
            if travel < 1. && gap < o.gap {
                score -= 2.;
            }
            if let Some(origin) = cut {
                score += 2. * lateral(origin, p).min(5.) - (p.len() - origin.len()).abs() * 0.4;
            }
            if !o.shoot && o.preference(g, p) > 0. {
                score -= 2.;
            }
            if kept && gap >= o.gap && congestion < 1. {
                score += 1.1;
            }
            if o.vary {
                score += 0.24 * (self.possession as f64 * 2.4 + p.x * 0.47 + p.y * 0.3).sin();
            }
            if score > best {
                best = score;
                pick = Some(p);
            }
        };
        if let Some(p) = corner {
            consider(p, self.held == Some(p), true);
        }
        if let Some(p) = self.passer {
            for i in 0..16 {
                let (y, x) = (std::f64::consts::PI * i as f64 / 8.).sin_cos();
                let ray = ft(x, y);
                consider(p + ray * 10., false, false);
                consider(p + ray * 16., false, false);
            }
        }
        if let Some(p) = self.held {
            consider(p, true, false);
        }
        if let Some(start) = cut {
            let tangent = ft(start.y, -start.x).unit() * 5.;
            for p in [
                start + tangent,
                start - tangent,
                start + tangent - start.unit() * 1.5,
                start - tangent - start.unit() * 1.5,
            ] {
                consider(p, false, false);
            }
        }
        consider(at, false, false);
        consider(self.stop, false, false);
        for side in [-1., 1.] {
            for off in [ft(side * 4., 0.), ft(side * 5., -3.), ft(side * 4., 3.)] {
                consider(self.stop + off, false, false);
            }
            for i in 1..=5 {
                consider(
                    l.spot(
                        direction(side * i as f64 * std::f64::consts::PI / 10.),
                        g == Zone::Mid,
                    ),
                    false,
                    false,
                );
            }
        }
        consider(l.spot(ft(0., 1.), g == Zone::Mid), false, false);
        pick
    }
}
