//! Estimate camera zoom from line support. Only measurements supported by
//! multiple rays update the persistent offsets. Keep occluded edges briefly.
use super::lines::{Lines, direction};
use accessrelay_engine_policy::prelude::Point;
use nba2k27_policy::{
    Image,
    court::{Court, Feet, Rim, ft},
    defense,
};

const LENS: [f64; 10] = [0., 0., 0., 0.15, 0.12, 0.05, -0.29, -0.47, -0.3, 0.03];
const NEVER: f64 = f64::NEG_INFINITY;
pub struct Fit {
    line: [f64; 10],
    counts: [u32; 10],
    other: [f64; 10],
    others: [u32; 10],
    seen: [f64; 10],
    anchor: Point,
    time: f64,
    zoom: f64,
    zoom_seen: f64,
    dark: bool,
    proven: u32,
    rival: u32,
}
impl Default for Fit {
    fn default() -> Self {
        Self {
            line: LENS,
            counts: [0; 10],
            other: [0.; 10],
            others: [0; 10],
            seen: [NEVER; 10],
            anchor: Point::default(),
            time: NEVER,
            zoom: 0.,
            zoom_seen: NEVER,
            dark: false,
            proven: 0,
            rival: 0,
        }
    }
}
fn probe(
    c: Court,
    center: Feet,
    normal: Feet,
    img: Image<'_>,
    steps: i32,
    dark: bool,
) -> Option<f64> {
    let low = |d: f64| {
        let p = c.screen(center + normal * d);
        let x = (p.x * img.w as f64).round_ties_even();
        let y = (p.y * img.h as f64).round_ties_even();
        if !(0.0..img.w as f64).contains(&x)
            || !(0.18 * img.h as f64..0.9 * img.h as f64).contains(&y)
        {
            return None;
        }
        let [r, g, b] = img.rgb(x as usize, y as usize);
        Some(if dark { 255 - g } else { r.min(g).min(b) })
    };
    let mut best = 0.;
    let mut result = None;
    for i in -steps..=steps {
        let d = i as f64 * 0.12;
        let Some(v) = low(d).filter(|&v| v >= 120) else {
            continue;
        };
        let (Some(a), Some(b)) = (low(d - 0.45), low(d + 0.45)) else {
            continue;
        };
        let ridge = v - a.max(b);
        if ridge < (if dark { 28 } else { 12 }) {
            continue;
        }
        let strength =
            ridge.min(85) as f64 + 0.35 * (a - b).abs().min(90) as f64 - i.abs() as f64 * 0.85;
        if strength > best {
            best = strength;
            result = Some(d);
        }
    }
    result
}
fn measure(edge: usize, c: Court, img: Image<'_>, dark: bool) -> Option<(f64, u32)> {
    let mut hits = [(0., 0usize); 20];
    let mut count = 0;
    for k in 0..20 {
        let u = (k as f64 + 0.5) / 20.;
        let side = if edge == 0 || edge == 3 { -1. } else { 1. };
        let (center, n) = if edge == 2 {
            (ft(15. * (u - 0.5), 13.75), ft(0., 1.))
        } else if edge < 5 {
            (
                ft(
                    side * if edge < 2 { 8. } else { 22. },
                    -4.5 + u * if edge < 2 { 17.5 } else { 12. },
                ),
                ft(side, 0.),
            )
        } else {
            let ray = direction((edge as f64 - 7.5 + u) * 27f64.to_radians());
            (ray * 23.75, ray)
        };
        if let Some(v) = probe(c, center, n, img, if edge >= 5 { 20 } else { 14 }, dark) {
            hits[count] = (v, k);
            count += 1;
        }
    }
    let mut best = 6;
    let mut result = None;
    for &(v, _) in &hits[..count] {
        let (mut n, mut first, mut last, mut sum) = (0, 20, 0, 0.);
        for &(other, k) in &hits[..count] {
            if (other - v).abs() > 0.36 {
                continue;
            }
            first = first.min(k);
            last = k;
            sum += other;
            n += 1;
        }
        if n > best && last >= first + 10 {
            result = Some((sum / n as f64, n));
            best = n;
        }
    }
    result
}
fn project(r: Rim, img: Image<'_>, zoom: f64) -> Option<Court> {
    Court::project(
        Rim {
            width: r.y * zoom / img.aspect(),
            ..r
        },
        img.aspect(),
        1.,
    )
}
fn support(c: Court, img: Image<'_>, dark: bool) -> u32 {
    let (mut total, mut n, mut arcs) = (0, 0, 0);
    for edge in 0..10 {
        if let Some((_, votes)) = measure(edge, c, img, dark) {
            total += votes;
            n += 1;
            arcs += i32::from(edge >= 5);
        }
    }
    if n >= 4 && arcs >= 2 && n > arcs {
        total
    } else {
        0
    }
}
fn wide(r: Rim, img: Image<'_>, dark: bool) -> Option<Court> {
    if !dark && r.y >= 0.18 {
        return None;
    }
    let mut best = 28.;
    let mut fit = None;
    for n in 0..=20 {
        let Some(c) = project(r, img, 0.13 + n as f64 * 0.003) else {
            continue;
        };
        let mut score = 0.;
        for edge in [2, 3, 4, 6, 8] {
            if let Some((off, votes)) = measure(edge, c, img, dark) {
                score += votes as f64 / (1. + off.abs());
            }
        }
        if score > best {
            fit = Some(c);
            best = score;
        }
    }
    fit
}
fn zoom(c: Court, r: Rim, img: Image<'_>) -> f64 {
    let (mut lo, mut hi) = (0.1, 0.24);
    for _ in 0..20 {
        let mid = (lo + hi) * 0.5;
        if project(r, img, mid).is_some_and(|x| x.horizon > c.horizon) {
            lo = mid;
        } else {
            hi = mid;
        }
    }
    (lo + hi) * 0.5
}
impl Fit {
    pub fn fitted_rim(&self, rim: Rim, aspect: f64) -> Rim {
        Rim {
            width: rim.y * self.zoom / aspect,
            ..rim
        }
    }
    pub fn reset(&mut self) {
        self.time = NEVER;
        self.zoom_seen = NEVER;
    }
    pub fn known(&self) -> Lines {
        Lines {
            offsets: self.line,
            ..Default::default()
        }
    }
    fn anchor(&mut self, r: Rim, img: Image<'_>) -> Option<Court> {
        let mut prev = None::<(f64, f64)>;
        let mut best = 0.5;
        let mut choice = None;
        for n in -6..=6 {
            let at = self.zoom + n as f64 * 0.0006;
            let Some((offset, _)) = project(r, img, at).and_then(|c| measure(2, c, img, true))
            else {
                prev = None;
                continue;
            };
            let (mut off, mut z) = (offset.abs(), at);
            if let Some((p, before)) = prev {
                if before * offset <= 0.
                    && (before - offset).abs() > 1e-6
                    && (before - offset).abs() < 1.
                {
                    off = 0.;
                    z = p + (at - p) * before / (before - offset);
                }
            }
            if off < best {
                best = off;
                choice = Some(z);
            }
            prev = Some((at, offset));
        }
        self.zoom = choice?;
        project(r, img, self.zoom)
    }
    fn refit(&mut self, r: Rim, img: Image<'_>) -> Option<Court> {
        let mut best = 24.;
        let mut fit = None;
        let mut next = self.zoom;
        for n in -8i32..=8 {
            let trial = self.zoom + n as f64 * 0.0012;
            let mut score = -0.5 * n.abs() as f64;
            let Some(c) = project(r, img, trial) else {
                continue;
            };
            for i in 0..10 {
                if self.counts[i] > 0 {
                    if let Some((off, votes)) = measure(i, c, img, self.dark) {
                        score += votes as f64 / (1. + 6. * (off - self.line[i]).abs());
                    }
                }
            }
            if score > best {
                best = score;
                fit = Some(c);
                next = trial;
            }
        }
        self.zoom = next;
        fit
    }
    pub fn locate(&mut self, t: f64, r: Rim, img: Image<'_>) -> (Option<Court>, bool) {
        let age = t - self.zoom_seen;
        let mut fit = if self.dark {
            None
        } else {
            defense::lane(r, img)
        };
        if let Some(c) = fit {
            self.zoom = zoom(c, r, img);
        } else {
            if (0.0..=3.).contains(&age) {
                fit = self.refit(r, img);
            }
            if fit.is_none()
                && let Some(c) = wide(r, img, self.dark)
            {
                fit = Some(c);
                self.zoom = zoom(c, r, img);
            }
        }
        if fit.is_none() || self.proven < 3 {
            let other = if !self.dark {
                wide(r, img, true)
            } else if r.y >= 0.18 {
                defense::lane(r, img)
            } else {
                wide(r, img, false)
            };
            let theirs = other.map_or(0, |c| support(c, img, !self.dark));
            if theirs > 0 && theirs > 2 * fit.map_or(0, |c| support(c, img, self.dark)) {
                self.rival += 1;
                if self.rival >= 3 {
                    self.dark = !self.dark;
                    self.rival = 0;
                    self.proven = 0;
                    self.line = LENS;
                    self.counts.fill(0);
                    self.others.fill(0);
                    self.seen.fill(NEVER);
                    fit = other;
                    if let Some(c) = fit {
                        self.zoom = zoom(c, r, img);
                    }
                }
            } else {
                self.rival = 0;
            }
        }
        if self.dark && fit.is_some() {
            fit = self.anchor(r, img).or(fit);
        }
        if fit.is_some() {
            self.zoom_seen = t;
            (fit, true)
        } else if (0.0..=1.).contains(&age) {
            (project(r, img, self.zoom), false)
        } else {
            (None, false)
        }
    }
    fn learn(&mut self, i: usize, v: f64) -> bool {
        if self.counts[i] == 0 || (v - self.line[i]).abs() <= 0.3 {
            self.counts[i] = self.counts[i].saturating_add(1);
            self.line[i] += (v - self.line[i]) * (1. / self.counts[i] as f64).max(0.04);
            self.others[i] = 0;
            return true;
        }
        self.others[i] = if self.others[i] > 0 && (v - self.other[i]).abs() <= 0.3 {
            self.others[i] + 1
        } else {
            1
        };
        self.other[i] += (v - self.other[i]) / self.others[i] as f64;
        if self.others[i] < self.counts[i].clamp(3, 20) {
            return false;
        }
        self.line[i] = self.other[i];
        self.counts[i] = self.others[i];
        self.others[i] = 0;
        true
    }
    pub fn observe(&mut self, t: f64, c: Court, img: Image<'_>, confirmed: bool) -> Lines {
        let a = c.screen(ft(0., 23.75));
        if t < self.time
            || t - self.time > 0.28
            || (a.x - self.anchor.x).abs() > 0.025
            || (a.y - self.anchor.y).abs() > 0.035
        {
            self.seen.fill(NEVER);
        }
        self.time = t;
        self.anchor = a;
        let mut l = self.known();
        for i in 0..10 {
            if let Some((v, _)) = measure(i, c, img, self.dark)
                && (!confirmed || self.learn(i, v))
            {
                l.visible |= 1 << i;
                self.seen[i] = t;
                l.offsets[i] = if confirmed { self.line[i] } else { v };
            } else if t - self.seen[i] <= 1. {
                l.held |= 1 << i;
            }
        }
        if confirmed && self.proven < 3 && l.visible.count_ones() >= 4 {
            self.proven += 1;
        }
        l
    }
}
