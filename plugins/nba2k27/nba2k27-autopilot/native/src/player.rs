//! Recover a temporarily obscured marker from a learned appearance. Reject
//! ambiguous matches and do not learn from predicted positions.
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{Image, court::Boundary, foot, identity::Color, point};
type Track = (Point, f64);
fn sample(img: Image<'_>, (p, h): Track) -> Option<[Color; 6]> {
    let size = h * img.h as f64;
    let x = p.x * img.w as f64;
    let y = p.y * img.h as f64;
    if size < 28. || p.y < h || p.y >= 0.91 || x < size * 0.12 || x >= img.w as f64 - size * 0.12 {
        return None;
    }
    let mut colors = [Color::default(); 6];
    for (i, level) in [0.09, 0.28, 0.45, 0.59, 0.79, 0.94].into_iter().enumerate() {
        let (mut r, mut g, mut b) = (0., 0., 0.);
        for j in -1..=1 {
            for k in -2..=2 {
                let [u, v, w] = img.rgb(
                    (x + size * k as f64 * if i == 0 { 0.019 } else { 0.036 }) as usize,
                    (y - size * (1. - level + j as f64 * 0.022)) as usize,
                );
                r += u as f64;
                g += v as f64;
                b += w as f64;
            }
        }
        let l = (r + g + b) / 45.;
        let scale = 100. / (l.max(45.) * 15.);
        colors[i] = Color([l, (r - g) * scale, (b - g) * scale]);
    }
    Some(colors)
}
fn separated((a, h): Track, (b, _): Track) -> bool {
    (a.x - b.x).abs() > 0.15 * h || (a.y - b.y).abs() > 0.34 * h
}
#[derive(Default)]
pub struct Player {
    kit: [Color; 6],
    samples: u32,
    last: Track,
    velocity: Point,
    seen: f64,
    learned: f64,
}
impl Player {
    fn error(&self, colors: &[Color; 6]) -> f64 {
        let mut total = 0.;
        for (i, Color([l, u, v])) in colors.iter().copied().enumerate() {
            let [a, b, c] = self.kit[i].0;
            total += (0.28 * (l - a).abs() + (u - b).abs() + (v - c).abs()).min(100.)
                * if i == 1 || i == 3 { 1.5 } else { 1. };
        }
        total / 7.
    }
    fn keep(&mut self, t: f64, track: Track) -> Track {
        let dt = t - self.seen;
        if dt > 0. && dt <= 0.45 && self.last.1 > 0. {
            self.velocity = point(
                ((track.0.x - self.last.0.x) / dt).clamp(-0.45, 0.45),
                ((track.0.y - self.last.0.y) / dt).clamp(-0.6, 0.6),
            );
        }
        self.seen = t;
        self.last = track;
        track
    }
    pub fn observe(
        &mut self,
        t: f64,
        img: Image<'_>,
        marker: Option<Point>,
        subject: Option<&Person>,
        people: &[Person],
        floor: Option<Boundary>,
    ) -> Option<Track> {
        if t < self.learned || t - self.learned > 90. {
            self.samples = 0;
        }
        let dt = t - self.seen;
        let continuous = dt > 0. && dt <= 0.45 && self.last.1 > 0.;
        if !continuous {
            self.velocity = Point::default();
        }
        let predicted = point(
            self.last.0.x + self.velocity.x * dt.clamp(0., 0.18),
            self.last.0.y + self.velocity.y * dt.clamp(0., 0.18),
        );
        if let (Some(m), Some(p)) = (marker, subject.filter(|p| p.confidence >= 0.45)) {
            let f = foot(p);
            let track = (f, p.bounds.height);
            if (f.x - m.x).abs() < 0.04
                && (f.y - m.y + 0.025).abs() < 0.045
                && let Some(colors) = sample(img, track)
            {
                let n = people
                    .iter()
                    .filter(|a| {
                        (foot(a).x - m.x).abs() < 0.045 && (foot(a).y - m.y + 0.025).abs() < 0.055
                    })
                    .count();
                if n == 1 && (self.samples < 3 || self.error(&colors) < 44.) {
                    for (k, c) in self.kit.iter_mut().zip(colors) {
                        *k = if self.samples == 0 {
                            c
                        } else {
                            k.blend(c, 0.15)
                        };
                    }
                    self.samples = (self.samples + 1).min(3);
                    self.learned = t;
                }
                return Some(self.keep(t, track));
            }
        }
        if self.samples >= 3 && (marker.is_some() || continuous && floor.is_some()) {
            let mut best = None;
            let mut first = f64::INFINITY;
            let mut second = first;
            let origin = marker.unwrap_or(predicted);
            for p in people {
                let f = foot(p);
                let track = (f, p.bounds.height);
                let (dx, dy) = ((f.x - origin.x).abs(), (f.y - origin.y).abs());
                if dx > if marker.is_some() { 0.045 } else { 0.10 }
                    || dy > if marker.is_some() { 0.075 } else { 0.14 }
                {
                    continue;
                }
                let Some(colors) = sample(img, track) else {
                    continue;
                };
                let score = self.error(&colors) + 90. * dx + 50. * dy;
                if score < first {
                    second = first;
                    first = score;
                    best = Some(track);
                } else {
                    second = second.min(score);
                }
            }
            if first < 40. && second - first > 6. {
                return best.map(|a| self.keep(t, a));
            }
            if marker.is_none() && (second - first <= 6. || t - self.learned > 1.25 || !continuous)
            {
                return None;
            }
            let center = marker.map_or(predicted, |p| point(p.x, p.y - 0.025));
            let h = if continuous {
                self.last.1
            } else {
                (0.30 * center.y).clamp(0.095, 0.32)
            };
            let (mut low, mut alt, mut alternate) = (f64::INFINITY, f64::INFINITY, None);
            for j in -4i32..=4 {
                for i in -5i32..=5 {
                    for k in -1..=1 {
                        let size = h * (1. + k as f64 * 0.13);
                        let p = point(
                            center.x + i as f64 * h / img.aspect() * 0.095,
                            center.y + j as f64 * h * 0.075,
                        );
                        if let Some(c) = floor.filter(|_| marker.is_none()) {
                            let at = c.court.floor(p);
                            if p.y < c.top
                                || at.x < c.left
                                || at.x > c.right
                                || !(-5.25..=88.75).contains(&at.y)
                            {
                                continue;
                            }
                        }
                        let track = (p, size);
                        let Some(colors) = sample(img, track) else {
                            continue;
                        };
                        let cost = self.error(&colors)
                            + (i.abs() + j.abs()) as f64 * if marker.is_some() { 1.7 } else { 0.8 };
                        if cost < low {
                            if best.is_some_and(|a| separated(a, track)) {
                                alt = low;
                                alternate = best;
                            }
                            low = cost;
                            best = Some(track);
                        } else if cost < alt && best.is_some_and(|a| separated(a, track)) {
                            alt = cost;
                            alternate = Some(track);
                        }
                    }
                }
            }
            if low < 34.
                && (best.zip(alternate).is_none_or(|(a, b)| !separated(a, b)) || alt - low > 4.)
            {
                return best.map(|a| self.keep(t, a));
            }
        }
        marker.map(|m| (point(m.x, m.y - 0.025), (0.30 * m.y).clamp(0.09, 0.32)))
    }
}
