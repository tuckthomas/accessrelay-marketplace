//! Court-space tracks, pass geometry, pressure rings and inertia.
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    Image,
    court::{Court, Feet, ft},
    foot, point,
};
use std::collections::VecDeque;

pub fn height(c: Court, p: &Person, aspect: f64) -> Option<f64> {
    let base = foot(p).y;
    let depth = base - c.horizon;
    if p.confidence < 0.35 || p.bounds.height < 0.075 || base >= 0.99 || depth <= 0.12 {
        return None;
    }
    let pitch = 0.5 - c.horizon;
    let tilt = pitch / (1.05 * 1.05 + pitch * pitch);
    let above = |y: f64| 20. * (base - y) / (depth * (1. - tilt * (y - c.horizon)));
    let mut best = 0f64;
    for side in 0..2 {
        let [s, h, k, a] = [5, 11, 13, 15].map(|i| p.keypoints[i + side]);
        if s.confidence
            .min(h.confidence)
            .min(k.confidence)
            .min(a.confidence)
            < 0.7
            || !(s.y < h.y && h.y < k.y && k.y < a.y)
            || (a.y - base).abs() > p.bounds.height * 0.2
        {
            continue;
        }
        let body = above(s.y) - above(a.y);
        let torso = (above(s.y) - above(h.y)) / body;
        let shin = (above(k.y) - above(a.y)) / body;
        if !(0.31..=0.46).contains(&torso)
            || !(0.23..=0.37).contains(&shin)
            || (s.x - a.x).abs() * aspect > (a.y - s.y) * 0.32
            || (k.x - (h.x + a.x) * 0.5).abs() * aspect > (a.y - s.y) * 0.15
        {
            continue;
        }
        let value = body / 0.77;
        if (5.0..=8.).contains(&value) {
            best = best.max(value);
        }
    }
    (best > 0.).then_some(best)
}
pub fn pressure(c: Court, me: Feet, img: Image<'_>) -> Option<Feet> {
    let p = c.screen(me);
    let (w, h) = (img.w as f64, img.h as f64);
    let size = (c.screen(me + ft(1., 0.)).x - p.x) * w;
    if !(4.0..=w * 0.04).contains(&size) || !p.valid() {
        return None;
    }
    let (cx, cy) = ((p.x * w) as i32, (p.y * h) as i32);
    let step = ((size * 0.15) as usize).max(1);
    let red = |x: i32, y: i32| {
        let [r, g, b] = img.rgb(x as usize, y as usize);
        r >= 155 && r - g > 84 && r - b > 75
    };
    let dx = (size * 9.) as i32;
    let dy = (size * 4.) as i32;
    let mut count = 0;
    for y in ((cy - dy).max(0)..(cy + dy).min(img.h as i32)).step_by(step) {
        for x in ((cx - dx).max(0)..(cx + dx).min(img.w as i32)).step_by(step) {
            count += i32::from(red(x, y));
        }
    }
    if count < 28 {
        return None;
    }
    let outline: [(f64, f64); 32] =
        std::array::from_fn(|i| (std::f64::consts::PI * i as f64 / 16.).sin_cos());
    let (dx, dy) = ((size * 7.) as i32, (size * 3.) as i32);
    let mut best = 14;
    let mut found = None;
    for y in (cy - dy..=cy + dy).step_by(step) {
        for x in (cx - dx..=cx + dx).step_by(step) {
            let (x, y) = (x as f64, y as f64);
            let at = c.floor(point(x / w, y / h));
            if (at - me).len() > 8. || at.x.abs() > 25. || at.y < -5.25 {
                continue;
            }
            let scale = (c.screen(at + ft(1., 0.)).x - x / w) * w;
            for radius in [2.1, 2.4, 2.7] {
                let rx = radius * scale;
                let ry = rx * 0.48;
                if x <= rx || x + rx >= w || y <= ry || y + ry >= h {
                    continue;
                }
                let (mut hits, mut quadrants) = (0, 0);
                for (i, &(sin, cos)) in outline.iter().enumerate() {
                    if red((x + rx * cos) as i32, (y + ry * sin) as i32) {
                        hits += 1;
                        quadrants |= 1 << (i / 8);
                    }
                }
                if hits > best && quadrants == 15 {
                    best = hits;
                    found = Some(at);
                }
            }
        }
    }
    found
}
pub fn passer(c: Court, label: Point, at: Feet, bodies: &[Feet]) -> Option<Feet> {
    let mut result = c.floor(label);
    let mut best = 0.065;
    for &b in bodies {
        let p = c.screen(b);
        let error = (p.x - label.x).abs() * 1.6 + (p.y - label.y).abs();
        if error < best {
            best = error;
            result = b;
        }
    }
    (result.x.abs() <= 25.75 && (-6.0..=89.).contains(&result.y) && (result - at).len() > 3.)
        .then_some(result)
}
pub fn penalty(from: Feet, to: Feet, bodies: &[Feet]) -> f64 {
    let line = to - from;
    let len = line.len();
    let dir = line.unit();
    let mut clear = 6f64;
    for &b in bodies {
        let delta = b - from;
        if delta.len() < 1.8 {
            continue;
        }
        let along = delta.dot(dir).clamp(0., len);
        clear = clear.min((delta - dir * along).len());
    }
    4. * (3.75 - clear).max(0.) + (len - 18.).max(0.) * 0.8 + (7. - len).max(0.) * 1.3
}
pub fn open(from: Feet, to: Feet, bodies: &[Feet]) -> bool {
    (5.0..=24.).contains(&(to - from).len()) && penalty(from, to, bodies) <= 4.
}
pub fn run(at: Feet, from: Feet, bodies: &[Feet]) -> f64 {
    let mut best = f64::INFINITY;
    let mut x = 0.;
    for i in -3i32..=3 {
        let p = at + ft(i as f64 * 2.5, -10.);
        if p.x.abs() > 22.5 {
            continue;
        }
        let score = penalty(from, p, bodies) + i.abs() as f64 * 0.45 + p.x.abs() * 0.06;
        if score < best {
            best = score;
            x = i as f64 * 0.22;
        }
    }
    x
}
#[derive(Default, Clone, Copy)]
struct Height {
    value: f64,
    n: u32,
}
impl Height {
    fn add(&mut self, sample: Option<f64>) {
        if let Some(s) = sample {
            self.n = self.n.saturating_add(1);
            self.value += (s - self.value) / (self.n.min(6) as f64);
        }
    }
}
#[derive(Default, Clone, Copy)]
pub struct Body {
    pub at: Feet,
    pub v: Feet,
    pub n: u32,
    pub time: f64,
    pub id: u64,
    height: Height,
}
#[derive(Default)]
pub struct Read {
    pub tracks: Vec<Body>,
    pub guard: Option<Body>,
    scratch: Vec<Body>,
    own: Height,
    next: u64,
    last: f64,
}
impl Read {
    pub fn reset(&mut self) {
        self.tracks.clear();
        self.guard = None;
        self.own = Height::default();
    }
    pub fn taller(&self) -> bool {
        self.own.n >= 3
            && self
                .guard
                .is_some_and(|g| g.height.n >= 3 && g.height.value - self.own.value >= 0.25)
    }
    pub fn observe(
        &mut self,
        t: f64,
        at: Feet,
        v: Feet,
        players: &[Feet],
        own: Option<f64>,
        heights: &[(Feet, f64)],
    ) {
        let dt = t - self.last;
        self.last = t;
        if dt <= 0. || dt > 0.35 {
            self.reset();
        }
        self.own.add(own);
        self.guard = None;
        self.scratch.clear();
        let mut best = 0.;
        for &p in players {
            if !p.len().is_finite() {
                continue;
            }
            let mut body = Body {
                at: p,
                n: 1,
                time: t,
                ..Default::default()
            };
            let mut nearest = 1. + 20. * dt;
            let mut second = f64::INFINITY;
            let mut prior = None;
            for &old in &self.tracks {
                if old.time < t - dt - 0.001 {
                    continue;
                }
                let d = (old.at + old.v * dt - p).len();
                if d < nearest {
                    second = nearest;
                    nearest = d;
                    prior = Some(old);
                } else {
                    second = second.min(d);
                }
            }
            if let Some(a) = prior.filter(|a| {
                second - nearest > 0.25
                    && !players
                        .iter()
                        .any(|&q| q != p && (a.at + a.v * dt - q).len() <= nearest + 0.25)
            }) {
                let delta = p - a.at;
                let measured = delta.unit() * (delta.len() / dt).min(22.);
                body.v = if a.n == 1 {
                    measured
                } else {
                    a.v * 0.55 + measured * 0.45
                };
                body.id = a.id;
                body.height = a.height;
                if (p - at).len() < 10. {
                    body.n = a.n.saturating_add(1);
                }
            } else {
                self.next += 1;
                body.id = self.next;
            }
            body.height
                .add(heights.iter().find(|(a, _)| *a == p).map(|v| v.1));
            self.scratch.push(body);
            let offset = p - at;
            if body.n < 3 || offset.len() > 9. {
                continue;
            }
            let side = -offset.unit().dot(at.unit());
            let closing = (v - body.v).dot(offset.unit());
            let mirror = v.unit().dot(body.v.unit());
            let score = 6. - offset.len()
                + 2. * side
                + (closing / 4.).clamp(-2., 2.)
                + 1.5 * mirror
                + 0.2 * body.n.min(6) as f64;
            if score > best && !(side < -0.3 && closing < 2. && mirror < 0.6) {
                best = score;
                self.guard = Some(body);
            }
        }
        for &old in &self.tracks {
            if self.scratch.len() >= 128 {
                break;
            }
            if t - old.time <= 0.32
                && ((old.at - at).len() < 9. || old.at.x.abs() >= 17. && old.at.y <= 9.)
                && !self
                    .scratch
                    .iter()
                    .any(|a| a.id == old.id || (a.at - old.at).len() <= 1. + 22. * dt)
            {
                self.scratch.push(Body {
                    v: Feet::default(),
                    ..old
                });
            }
        }
        std::mem::swap(&mut self.tracks, &mut self.scratch);
    }
    pub fn gap(&self, at: Feet, horizon: f64) -> f64 {
        let mut gap = 20f64;
        for b in &self.tracks {
            let v2 = b.v.dot(b.v);
            let dt = if v2 < 0.001 {
                0.
            } else {
                ((at - b.at).dot(b.v) / v2).clamp(0., horizon)
            };
            gap = gap.min((b.at + b.v * dt - at).len());
        }
        gap
    }
    pub fn congestion(&self, a: Feet, b: Feet) -> f64 {
        let path = b - a;
        if path.len() < 0.25 {
            return 0.;
        }
        let mut cost = 0.;
        let dir = path.unit();
        for body in &self.tracks {
            let d = (body.at - a).dot(dir);
            if d > 0. && d < path.len() {
                cost += (3. - (a + dir * d - body.at).len()).max(0.);
            }
        }
        cost
    }
}
#[derive(Default)]
pub struct Momentum {
    sent: VecDeque<(f64, Feet)>,
    path: VecDeque<(f64, Feet)>,
}
impl Momentum {
    pub fn reset(&mut self) {
        self.sent.clear();
        self.path.clear();
    }
    pub fn sent(&mut self, t: f64, v: Feet, sprint: bool) {
        while self.sent.len() >= 128 || self.sent.front().is_some_and(|a| a.0 >= t || t - a.0 > 0.5)
        {
            self.sent.pop_front();
        }
        self.sent.push_back((
            t,
            if v.len() < 0.2 {
                Feet::default()
            } else {
                v * if sprint { 17. } else { 13. }
            },
        ));
    }
    pub fn velocity(&mut self, t: f64, p: Feet) -> Feet {
        while self.path.len() >= 96
            || self
                .path
                .front()
                .is_some_and(|a| t - a.0 > if self.path.len() > 1 { 0.22 } else { 0.35 })
        {
            self.path.pop_front();
        }
        self.path.push_back((t, p));
        let mean = self.path.iter().map(|a| a.0).sum::<f64>() / self.path.len() as f64;
        let mut sum = Feet::default();
        let mut spread = 0.;
        for &(time, p) in &self.path {
            let dt = time - mean;
            sum = sum + p * dt;
            spread += dt * dt;
        }
        if spread < 1e-5 {
            Feet::default()
        } else {
            sum * (1. / spread)
        }
    }
    pub fn coast(&self, t: f64, v: Feet) -> Feet {
        if self.sent.front().is_none_or(|a| t - a.0 < 0.1) {
            return v * 0.28;
        }
        let mut speed = v;
        let mut moved = Feet::default();
        let mut step = 0.02;
        while step <= 0.6 {
            let want = if step < 0.3 {
                self.sent
                    .iter()
                    .rev()
                    .find(|a| a.0 <= t + step - 0.3)
                    .map_or(v, |a| a.1)
            } else {
                Feet::default()
            };
            speed = speed
                + (want - speed) * (0.02 / if want.len() < speed.len() { 0.12 } else { 0.35 });
            moved = moved + speed * 0.02;
            step += 0.02;
        }
        moved
    }
}
