use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    Image,
    court::*,
    defense::Tracking,
    drive::Body,
    identity::{Color, jersey, legs},
    point,
};

const FOCAL: f64 = 1.457;
const HORIZON: f64 = -0.10;
fn cos() -> f64 {
    FOCAL / FOCAL.hypot(0.6)
}
fn height(foot: f64, tall: f64) -> f64 {
    6.1 * cos().powi(2) * (foot - HORIZON) / tall.max(1e-3)
}
fn ankle(p: &Person) -> Option<f64> {
    let (a, b) = (p.keypoints[15], p.keypoints[16]);
    (a.confidence >= 0.38 && b.confidence >= 0.38).then_some((a.y + b.y) * 0.5)
}
#[derive(Clone, Copy)]
struct Seen {
    at: Feet,
    shirt: Option<Color>,
    legs: Option<Color>,
}
#[derive(Default)]
struct Track {
    at: Feet,
    v: Feet,
    slow: Feet,
    seen: Option<f64>,
    shirt: Color,
    legs: Color,
    shirts: u32,
    pants: u32,
}
impl Track {
    fn dt(&self, t: f64) -> f64 {
        self.seen.map_or(f64::INFINITY, |s| t - s)
    }
    fn expected(&self, t: f64) -> Feet {
        self.at + self.v * self.dt(t).min(0.4)
    }
    fn body(&self, t: f64) -> Body {
        Body {
            at: self.expected(t),
            velocity: self.v,
            certainty: (1.25 - (self.v - self.slow).len() / 9.).clamp(0., 1.),
        }
    }
    fn update(&mut self, t: f64, next: Feet) {
        let dt = self.dt(t);
        if dt > 0.4 {
            self.at = next;
            self.v = Feet::default();
            self.slow = Feet::default();
        } else {
            let guess = self.at + self.v * dt;
            let miss = next - guess;
            self.at = guess + miss * 0.6;
            self.v = self.v + miss * (0.25 / dt.max(0.03));
            if self.v.len() > 22. {
                self.v = self.v.unit() * 22.;
            }
            self.slow = self.slow + (self.v - self.slow) * (1. - (-dt / 0.3).exp());
        }
        self.seen = Some(t);
    }
    fn wear(&mut self, p: Seen) {
        if let Some(c) = p.shirt {
            self.shirt = self
                .shirt
                .blend(c, if self.shirts == 0 { 1. } else { 0.15 });
            self.shirts += 1;
        }
        if let Some(c) = p.legs {
            self.legs = self.legs.blend(c, if self.pants == 0 { 1. } else { 0.15 });
            self.pants += 1;
        }
    }
    fn unlike(&self, p: Seen) -> Option<f64> {
        let a = p
            .shirt
            .filter(|_| self.shirts >= 3)
            .map(|c| c.diff(self.shirt));
        let b = p
            .legs
            .filter(|_| self.pants >= 3)
            .map(|c| c.diff(self.legs));
        match (a, b) {
            (Some(x), Some(y)) => Some(x.max(y)),
            _ => a.or(b),
        }
    }
    fn cost(&self, p: Seen, expected: Feet, reach: f64, trust: f64) -> f64 {
        let len = (p.at - expected).len();
        if len > reach {
            return f64::INFINITY;
        }
        len / reach + trust * self.unlike(p).map_or(0.4, |v| (v / 30.).min(1.5))
    }
    fn recognize(&self, people: &[Seen], except: Option<usize>) -> Option<usize> {
        if self.shirts < 5 || self.pants < 5 {
            return None;
        }
        let (mut first, mut second, mut best) = (f64::INFINITY, f64::INFINITY, None);
        for (i, &p) in people.iter().enumerate() {
            if Some(i) == except || p.shirt.is_none() || p.legs.is_none() {
                continue;
            }
            let score = self.unlike(p)?;
            if score < first {
                second = first;
                first = score;
                best = Some(i);
            } else {
                second = second.min(score);
            }
        }
        best.filter(|_| first < 12. && second > first + 12.)
    }
}
#[derive(Default)]
pub struct Direct {
    tracking: Tracking,
    me: Track,
    them: Track,
    camera: f64,
    pressed: Option<f64>,
    locked: bool,
    gave_up: bool,
    candidate: Option<Feet>,
    rivals: Color,
    uniforms: u32,
    seen: Vec<Seen>,
    others: Vec<Feet>,
    filtered: Vec<Person>,
}
pub struct View<'a> {
    pub message: &'static str,
    pub guard: Option<(Body, Body)>,
    pub other: bool,
    pub others: &'a [Feet],
}
impl Direct {
    fn agree(&mut self, i: Option<usize>) -> Option<usize> {
        let at = self.seen[i?].at;
        if self
            .candidate
            .replace(at)
            .is_some_and(|p| (p - at).len() < 5.)
        {
            self.candidate = None;
            return i;
        }
        None
    }
    fn closest(&self, me: Option<usize>) -> Option<usize> {
        me?;
        let (mut best, mut range) = (None, 20.);
        for (i, p) in self.seen.iter().enumerate() {
            let len = (p.at - self.me.at).len();
            let teammate = self.uniforms >= 3
                && p.shirt.is_some_and(|s| {
                    s.diff(self.me.shirt) < 22. && s.diff(self.me.shirt) < s.diff(self.rivals)
                });
            if Some(i) != me && !teammate && len < range {
                best = Some(i);
                range = len;
            }
        }
        best
    }
    fn assign(&self, t: f64, mine: Feet, exact: bool) -> (Option<usize>, Option<usize>) {
        let mut best = (f64::INFINITY, None, None);
        let (dt, late) = (self.them.dt(t), self.them.dt(t) > 0.4);
        for a in std::iter::once(None).chain((0..self.seen.len()).map(Some)) {
            let first = a.map_or(1.6, |i| {
                self.me.cost(
                    self.seen[i],
                    mine,
                    if exact {
                        3.5
                    } else {
                        4.5 + 8. * self.me.dt(t).min(0.5)
                    },
                    if exact { 0.3 } else { 1. },
                )
            });
            if first + 1.6 < best.0 {
                best = (first + 1.6, a, None);
            }
            if dt > 1. || first.is_infinite() {
                continue;
            }
            for (j, &p) in self.seen.iter().enumerate() {
                let diff = self.them.unlike(p);
                let own = self.me.shirts >= 5
                    && self.them.shirts >= 5
                    && self.me.unlike(p).is_some_and(|d| {
                        diff.is_some_and(|other| {
                            if a.is_some() {
                                d < 20. && other > 1.6 * d
                            } else {
                                other > d
                            }
                        })
                    });
                if Some(j) == a || own || late && diff.is_none_or(|v| v >= 25.) {
                    continue;
                }
                let score = first
                    + self
                        .them
                        .cost(p, self.them.expected(t), 3.5 + 8. * dt.min(1.), 1.);
                if score < best.0 {
                    best = (score, a, Some(j));
                }
            }
        }
        (best.1, best.2)
    }
    fn camera(&mut self) {
        let mut values = [0.; 64];
        let mut n = 0;
        for p in &self.filtered {
            if p.confidence < 0.5
                || p.keypoints[5].confidence < 0.38
                || p.keypoints[6].confidence < 0.38
            {
                continue;
            }
            if let Some(f) = ankle(p)
                && f - p.bounds.top > 0.04
            {
                values[n] = height(f, f - p.bounds.top);
                n += 1;
            }
        }
        if n < 2 {
            return;
        }
        values[..n].sort_unstable_by(f64::total_cmp);
        let estimate = values[n * 2 / 5];
        if (14.0..=45.).contains(&estimate) {
            self.camera = if self.camera == 0. {
                estimate
            } else {
                self.camera + (estimate - self.camera) * (0.02 * n as f64).min(0.12)
            };
        }
    }
    pub fn observe(&mut self, t: f64, img: Image<'_>, people: &[Person]) -> View<'_> {
        let waiting = |message| View {
            message,
            guard: None,
            other: false,
            others: &[],
        };
        let (hoop, marker, _) = self.tracking.observe(t, img);
        let start = *self.pressed.get_or_insert(t);
        let Some(r) = hoop else {
            return waiting("Looking for the basket.");
        };
        let aspect = img.aspect();
        let boundary = Court::project(r, aspect, 1.).map(|c| c.boundary(img));
        self.filtered.clear();
        self.filtered.extend(
            people
                .iter()
                .filter(|p| boundary.is_some_and(|b| b.contains(p)) || Boundary::subject(p, marker))
                .copied(),
        );
        self.camera();
        let camera = self.camera;
        if camera == 0. {
            return waiting("Waiting for clear player poses.");
        }
        let cs = cos();
        let sn = 0.6 / FOCAL.hypot(0.6);
        let depth = FOCAL * (camera - 10.) / (cs * (r.y - HORIZON));
        let across = (r.x - 0.5) * aspect * depth / FOCAL;
        let out = (depth - (camera - 10.) * sn) / cs;
        let floor = |p: Point| {
            let depth = FOCAL * camera / (cs * (p.y - HORIZON).max(0.02));
            ft(
                (p.x - 0.5) * aspect * depth / FOCAL - across,
                out - (depth - camera * sn) / cs,
            )
        };
        let k = height(1., 1.) / (1. - HORIZON) / camera;
        self.seen.clear();
        for p in &self.filtered {
            let (a, b) = (p.keypoints[11], p.keypoints[12]);
            if a.confidence < 0.38 || b.confidence < 0.38 {
                continue;
            }
            let top = p.bounds.top;
            let mut y = ankle(p).unwrap_or(
                ((a.y + b.y) * 0.5 + 0.47 * p.bounds.height).max(top + 0.97 * p.bounds.height),
            );
            if y - top < 0.66 * k * (y - HORIZON) {
                y = (top - k * HORIZON) / (1. - k);
            }
            let at = floor(point((a.x + b.x) * 0.5, y));
            if at.x.abs() < 26. && at.y > -6. && at.y < 90. {
                self.seen.push(Seen {
                    at,
                    shirt: jersey(img, p),
                    legs: legs(img, p),
                });
            }
        }
        let drop = 0.21 * k;
        let bar = marker
            .map(|b| floor(point(b.x, (b.y + drop * HORIZON) / (1. + drop))))
            .filter(|p| self.me.dt(t) > 0.4 || (*p - self.me.expected(t)).len() < 6.);
        if bar.is_none() && self.me.dt(t) > 0.4 {
            let Some(i) = self.me.recognize(&self.seen, None) else {
                return waiting("Waiting for the stamina bar.");
            };
            self.me.update(t, self.seen[i].at);
        }
        let (me, mut them) =
            self.assign(t, bar.unwrap_or_else(|| self.me.expected(t)), bar.is_some());
        if let Some(p) = bar.or_else(|| me.map(|i| self.seen[i].at)) {
            self.me.update(t, p);
        }
        if let Some(i) = me
            && bar.is_some()
        {
            self.me.wear(self.seen[i]);
        }
        if me.is_some() && self.me.shirts >= 4 {
            let mut shirts = [Color::default(); 64];
            let mut n = 0;
            for (i, p) in self.seen.iter().enumerate() {
                if Some(i) != me
                    && let Some(shirt) = p.shirt
                {
                    shirts[n] = shirt;
                    n += 1;
                }
            }
            if let Some(rival) = self.me.shirt.rival(&shirts[..n]) {
                self.rivals = rival;
                self.uniforms = (self.uniforms + 1).min(8);
            } else {
                self.uniforms = self.uniforms.saturating_sub(1);
            }
        }
        if !self.locked && !self.gave_up {
            let closest = self.closest(me);
            if let Some(i) = self.agree(closest)
                && Some(i) != them
            {
                self.them = Track::default();
                them = Some(i);
            }
            self.locked = them.is_some_and(|i| {
                if me.is_none() {
                    self.me.dt(t) <= 0.4 && (self.seen[i].at - self.me.expected(t)).len() < 20.
                } else {
                    them == closest
                }
            });
            self.gave_up = !self.locked && t - start > 1.5;
        } else if self.locked && them.is_none() && self.them.dt(t) > 1. && me.is_some() {
            them = self.agree(self.them.recognize(&self.seen, me));
        }
        if let Some(i) = them {
            self.them.update(t, self.seen[i].at);
            self.them.wear(self.seen[i]);
        }
        self.others.clear();
        self.others.extend(
            self.seen
                .iter()
                .enumerate()
                .filter(|(i, _)| Some(*i) != me && Some(*i) != them)
                .map(|(_, p)| p.at),
        );
        let valid = marker.is_some()
            && me.is_some()
            && them.is_some()
            && self.locked
            && self.them.dt(t) <= 0.4;
        View {
            message: if self.gave_up {
                "Nobody in range. Release and hold again."
            } else if !self.locked {
                "Looking for the closest matchup."
            } else {
                "Waiting for both players and your stamina bar."
            },
            guard: valid.then(|| (self.me.body(t), self.them.body(t))),
            other: them.is_some(),
            others: &self.others,
        }
    }
}
