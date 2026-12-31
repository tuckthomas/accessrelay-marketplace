//! Court markings, safety margins and release location checks.
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    court::{Court, Feet, ft},
    foot, point,
};
const ANGLE: f64 = 27. * std::f64::consts::PI / 180.;
#[derive(Clone, Copy, Default, PartialEq, Eq)]
pub enum Zone {
    #[default]
    Off,
    Paint,
    Mid,
    Three,
}
impl Zone {
    pub fn key(self) -> &'static str {
        match self {
            Self::Mid => "nba.midRange",
            Self::Three => "nba.threePoint",
            _ => "",
        }
    }
}
#[derive(Clone, Copy, Default)]
pub struct Lines {
    pub offsets: [f64; 10],
    pub visible: u32,
    pub held: u32,
}
pub fn direction(angle: f64) -> Feet {
    ft(angle.sin(), angle.cos())
}
impl Lines {
    pub fn lane(self, x: f64) -> f64 {
        8. + self.offsets[usize::from(x >= 0.)]
    }
    pub fn top(self) -> f64 {
        13.75 + self.offsets[2]
    }
    fn end(self, x: f64) -> f64 {
        23.75 + self.offsets[if x < 0. { 5 } else { 9 }]
    }
    pub fn corner(self, x: f64) -> f64 {
        (22. + self.offsets[3 + usize::from(x >= 0.)]).min(self.end(x) - 0.05)
    }
    pub fn join(self, x: f64) -> f64 {
        (self.corner(x) / self.end(x)).asin()
    }
    pub fn in_corner(self, p: Feet) -> bool {
        p.x.abs() >= 16. && p.y <= (self.end(p.x) * self.join(p.x).cos() + 1.).max(10.)
    }
    pub fn radius(self, a: f64) -> f64 {
        if !a.is_finite() {
            return 23.75;
        }
        let i = (a / ANGLE + 2.).clamp(0., 4.);
        let n = i as usize;
        let f = i - n as f64;
        23.75 + self.offsets[n + 5] * (1. - f) + self.offsets[(n + 6).min(9)] * f
    }
    pub fn paint(self, p: Feet) -> f64 {
        (p.x.abs() - self.lane(p.x)).max(p.y - self.top())
    }
    pub fn side(self, p: Feet) -> bool {
        p.x.abs() - self.lane(p.x) > p.y - self.top()
    }
    pub fn gap(self, p: Feet) -> f64 {
        (p.x.abs() - self.corner(p.x)).max(p.len() - self.radius(p.x.atan2(p.y)))
    }
    pub fn outer(self, p: Feet) -> f64 {
        (self.corner(p.x) / p.x.abs().max(0.001)).min(self.radius(p.x.atan2(p.y)))
    }
    pub fn spot(self, p: Feet, mid: bool) -> Feet {
        let ray = p.unit();
        let inner = (self.lane(ray.x) / ray.x.abs().max(0.001)).min(self.top() / ray.y.max(0.001));
        let outer = self.outer(ray);
        ray * if mid {
            (inner + outer) * 0.5
        } else {
            outer + 1.75
        }
    }
    pub fn zone(self, p: Feet) -> Zone {
        if !p.len().is_finite() || p.x.abs() > 25. || !(-5.25..=88.75).contains(&p.y) {
            Zone::Off
        } else if self.paint(p) <= 0. {
            Zone::Paint
        } else if self.gap(p) > 0. {
            Zone::Three
        } else {
            Zone::Mid
        }
    }
    pub fn clearance(self, goal: Zone, p: Feet) -> f64 {
        let edges = (25. - p.x.abs()).min(5.25 + p.y);
        if goal == Zone::Mid {
            edges.min(-self.gap(p)).min(self.paint(p))
        } else {
            edges.min(self.gap(p)).min(41.75 - p.y)
        }
    }
    pub fn eligible(self, goal: Zone, p: Feet, error: f64) -> bool {
        self.clearance(goal, p) > error
            && matches!(goal, Zone::Mid | Zone::Three)
            && self.zone(p) == goal
    }
    pub fn waypoint(self, p: Feet, target: Feet) -> Feet {
        let buffer = (self.paint(target) - 0.05).clamp(0.25, 3.);
        let side = self.lane(-1.).max(self.lane(1.)) + buffer;
        let top = self.top() + buffer;
        let sign = if p.x < 0. { -1. } else { 1. };
        if p.x.abs() < side && p.y < top {
            return if side - p.x.abs() < top - p.y {
                ft(sign * (side + 3.), p.y.max(2.))
            } else {
                ft(p.x, top + 3.)
            };
        }
        if p.y >= top && target.y >= top || sign * p.x >= side && sign * target.x >= side {
            return target;
        }
        let (mut x0, mut x1) = (p.x, target.x);
        if p.y >= top || target.y >= top {
            let crossing = x0 + (x1 - x0) * (top - p.y) / (target.y - p.y);
            if p.y >= top {
                x0 = crossing;
            } else {
                x1 = crossing;
            }
        }
        if x0.min(x1) >= side || x0.max(x1) <= -side {
            return target;
        }
        ft(
            (if p.y < top {
                sign
            } else if target.x == 0. {
                0.
            } else {
                target.x.signum()
            }) * (side + 2.),
            top + 2.,
        )
    }
    pub fn guides(self, c: Court, d: &mut Decision, show: [bool; 3]) {
        let mut draw = |a: Feet, b: Feet, style| {
            let (a, b) = (c.screen(a), c.screen(b));
            if !a.valid() || !b.valid() || d.segments as usize >= d.guides.len() {
                return;
            }
            d.guides[d.segments as usize] = Segment {
                a,
                b,
                style,
                reserved: 0,
            };
            d.segments += 1;
        };
        if show[0] || show[2] {
            let top = self.top();
            let left = -self.lane(-1.);
            let right = self.lane(1.);
            draw(ft(left, -5.25), ft(left, top), 1);
            draw(ft(left, top), ft(right, top), 1);
            draw(ft(right, top), ft(right, -5.25), 1);
        }
        if show[1] || show[2] {
            let (a, b) = (-self.join(-1.), self.join(1.));
            let arc = |theta: f64| direction(theta) * self.radius(theta);
            draw(ft(-self.corner(-1.), -5.25), arc(a), 2);
            for i in 0..24 {
                draw(
                    arc(a + (b - a) * (i as f64 / 24.)),
                    arc(a + (b - a) * ((i + 1) as f64 / 24.)),
                    2,
                );
            }
            draw(arc(b), ft(self.corner(1.), -5.25), 2);
        }
    }
}
#[derive(Default, Clone, Copy)]
pub struct Shoes {
    known: bool,
    feet: [Option<Feet>; 2],
}
impl Shoes {
    pub fn read(c: Court, l: Lines, at: Feet, gauge: Option<Point>, pose: Option<&Person>) -> Self {
        let edge = if at.x < 0. { 3 } else { 4 };
        let Some(m) = gauge.filter(|_| (l.visible | l.held) & (1 << edge) != 0) else {
            return Self::default();
        };
        let mut result = Self {
            known: true,
            ..Default::default()
        };
        let Some(p) = pose.filter(|p| {
            p.bounds.height >= 0.075
                && (foot(p).x - m.x).abs() <= 0.04
                && (foot(p).y - m.y + 0.025).abs() <= 0.045
        }) else {
            return result;
        };
        for i in 0..2 {
            let a = p.keypoints[15 + i];
            if a.confidence < 0.55 || (a.y - foot(p).y).abs() > 0.22 * p.bounds.height {
                continue;
            }
            let f = c.floor(point(a.x, a.y + 0.08 * p.bounds.height));
            if (f - at).len() <= 3.5 {
                result.feet[i] = Some(f);
            }
        }
        result
    }
    pub fn clear(self, l: Lines, at: Feet, coast: Feet) -> bool {
        if !self.known || coast.len() > 0.4 {
            return false;
        }
        let room = if self.feet[0]
            .zip(self.feet[1])
            .is_some_and(|(a, b)| (a - b).len() >= 0.45)
        {
            0.85
        } else {
            1.55
        };
        let center = |p: Feet| l.gap(p) > room && p.x.abs() < 24.2 && p.y > -4.;
        let shoe = |p: Feet| l.gap(p) > 0.7 && p.x.abs() < 24.6 && p.y > -4.65;
        center(at)
            && center(at + coast)
            && self
                .feet
                .into_iter()
                .flatten()
                .all(|p| shoe(p) && shoe(p + coast))
    }
}
#[derive(Default)]
pub struct Release {
    previous: Option<Feet>,
    start: Feet,
    last: f64,
    since: f64,
    corner: bool,
    goal: Zone,
}
impl Release {
    pub fn reset(&mut self) {
        self.previous = None;
    }
    pub fn confirm(
        &mut self,
        t: f64,
        goal: Zone,
        at: Feet,
        l: Lines,
        error: f64,
        limit: f64,
    ) -> bool {
        let corner = goal == Zone::Three && l.in_corner(at);
        let same = self.previous.is_some_and(|p| {
            self.goal == goal
                && self.corner == corner
                && t > self.last
                && t - self.last <= (if corner { 0.2 } else { 0.3 })
                && (p - at).len() <= 0.8
                && p.len() <= limit
                && l.eligible(goal, p, error)
                && (!corner || (at - self.start).len() <= 0.45)
        });
        if !same {
            self.start = at;
            self.since = t;
        }
        self.previous = Some(at);
        self.last = t;
        self.corner = corner;
        self.goal = goal;
        same && (!corner || t - self.since >= 0.15)
    }
}
