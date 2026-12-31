use super::defense::Cue;
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{Image, ball, basket::Basket, court::Rim, drives, sense};
const NEVER: f64 = f64::NEG_INFINITY;
#[derive(Default, Copy, Clone)]
struct Disc {
    x: f64,
    y: f64,
    color: usize,
}
#[derive(Default)]
pub struct Flight {
    basket: Basket,
    rim: Option<Rim>,
    seen: f64,
    contact: f64,
    arc: Disc,
    arc_at: f64,
    painted: [f64; 3],
    previous: Vec<Disc>,
    current: Vec<Disc>,
    mask: Vec<u8>,
    queue: Vec<usize>,
    seq: Option<i64>,
    last: Cue,
}
impl Flight {
    pub fn reset(&mut self) {
        self.rim = None;
        self.previous.clear();
        self.seen = NEVER;
        self.contact = NEVER;
        self.arc_at = NEVER;
        self.painted.fill(NEVER);
        self.current.clear();
        self.seq = None;
        self.last = Cue::None;
    }
    pub fn observe(&mut self, q: &Input, v: &View<'_>, reset: bool) -> Cue {
        let detected = drives(q);
        if detected && self.seq == Some(q.frame.object_sequence) {
            return self.last;
        }
        let t = (if detected {
            q.frame.object_capture
        } else {
            q.frame.capture
        }) as f64
            / q.frequency as f64;
        let dt = t - self.seen;
        let img = Image::new(v);
        if self.rim.is_none() || dt <= 0. || dt > 0.35 {
            self.reset();
        }
        let found = self.basket.find(t, img, self.rim).or_else(|| {
            if detected {
                sense::rim(v.objects).map(Rim::from)
            } else {
                None
            }
        });
        let Some(r) = found.filter(|r| {
            (0.15..=0.33).contains(&r.y)
                && self
                    .rim
                    .is_none_or(|a| (a.x - r.x).abs() <= 0.07 && (a.y - r.y).abs() <= 0.05)
        }) else {
            self.reset();
            return Cue::None;
        };
        self.rim = Some(r);
        self.seen = t;
        self.current.clear();
        self.seq = detected.then_some(q.frame.object_sequence);
        if reset {
            self.previous.clear();
            self.arc_at = NEVER;
            self.last = if (0.0..=0.42).contains(&(t - self.contact)) {
                Cue::Carom
            } else {
                Cue::None
            };
            return self.last;
        }
        if !detected {
            self.find(img, r);
        } else if let Some(at) = ball::center(v.objects, None, 1.) {
            let span = 0.155 * r.y;
            let b = Disc {
                x: (at.x - r.x) * img.aspect() / span,
                y: (at.y - r.y) / span,
                color: 3,
            };
            if b.x.abs() <= 8. && (-6.0..=1.6).contains(&b.y) {
                self.current.push(b);
            }
        }
        for color in 1..=2 {
            if self.current.iter().filter(|b| b.color == color).count() >= 6 {
                self.painted[color] = t;
            }
            if t - self.painted[color] <= 1. {
                self.current.retain(|b| b.color != color);
            }
        }
        let mut cue = Cue::None;
        for &b in &self.current {
            let at = b.x.abs() <= 1.45 && (-1.6..=0.45).contains(&b.y);
            if t > self.arc_at
                && t - self.arc_at <= 0.52
                && b.color == self.arc.color
                && at
                && b.x.abs() < self.arc.x.abs()
                && b.y > self.arc.y
            {
                cue = Cue::Rim;
            }
            for &a in &self.previous {
                if a.color != b.color {
                    continue;
                }
                let dy = b.y - a.y;
                let distance = (b.x - a.x).hypot(dy);
                let inward = a.x.abs() - b.x.abs();
                if distance < (dt * 0.8).max(0.12) || distance > 0.7 + 26. * dt || inward < -0.35 {
                    continue;
                }
                let arc = inward > 0.12
                    && a.y.min(b.y) < -1.2
                    && b.x.abs() < 6.
                    && (dy > 0. || a.y > -3.7);
                if at && (arc || dy > 0.08 && a.y < -0.45 || dy < -0.12 && a.y > 0. && b.y < 0.05) {
                    cue = Cue::Rim;
                } else if arc && cue == Cue::None {
                    self.arc_at = t;
                    self.arc = b;
                    cue = Cue::Flight;
                }
            }
        }
        if cue == Cue::Rim {
            self.contact = t;
            self.arc_at = NEVER;
        }
        std::mem::swap(&mut self.current, &mut self.previous);
        self.last = cue;
        cue
    }
    fn find(&mut self, img: Image<'_>, r: Rim) {
        let (w, h) = (img.w, img.h);
        let span = 0.155 * r.y * h as f64;
        let (cx, cy) = ((r.x * w as f64) as usize, (r.y * h as f64) as usize);
        let step = (h / 720).max(1);
        let x0 = cx.saturating_sub((span * 8.) as usize);
        let y0 = cy.saturating_sub((span * 6.) as usize).max(h / 15);
        let cols = (cx + (span * 8.) as usize).min(w).saturating_sub(x0) / step;
        let rows = (cy + (span * 1.6) as usize).min(h).saturating_sub(y0) / step;
        self.mask.resize(rows * cols, 0);
        for y in 0..rows {
            for x in 0..cols {
                let [r, g, b] = img.rgb(x0 + x * step, y0 + y * step);
                self.mask[y * cols + x] =
                    if b > 36 && b < 165 && b > g + 10 && b > r + 12 && g < 99 && r < 91 {
                        1
                    } else if r > 83 && r < 191 && r > g + 38 && g > b + 11 && g < 108 {
                        2
                    } else {
                        0
                    };
            }
        }
        let diameter = span / step as f64;
        let mut counts = [0u8; 3];
        for seed in 0..self.mask.len() {
            let color = self.mask[seed] as usize;
            if color == 0 || counts[color] >= 6 {
                continue;
            }
            self.queue.clear();
            self.queue.push(seed);
            self.mask[seed] = 0;
            let (mut l, mut r, mut top, mut b, mut i) = (cols, 0, rows, 0, 0);
            while i < self.queue.len() {
                let k = self.queue[i];
                i += 1;
                let (x, y) = (k % cols, k / cols);
                l = l.min(x);
                r = r.max(x);
                top = top.min(y);
                b = b.max(y);
                for yy in y.saturating_sub(1)..=(y + 1).min(rows - 1) {
                    for xx in x.saturating_sub(1)..=(x + 1).min(cols - 1) {
                        let n = yy * cols + xx;
                        if self.mask[n] as usize == color {
                            self.mask[n] = 0;
                            self.queue.push(n);
                        }
                    }
                }
            }
            let (dx, dy) = ((r + 1 - l) as f64, (b + 1 - top) as f64);
            if dx.min(dy) < 0.15 * diameter
                || dx.max(dy) > 0.67 * diameter
                || dx < dy * 0.5
                || dy < dx * 0.5
                || (i as f64) < 0.28 * dx * dy
            {
                continue;
            }
            let disc = Disc {
                x: (x0 as f64 + (l + r) as f64 * 0.5 * step as f64 - cx as f64) / span,
                y: (y0 as f64 + (top + b) as f64 * 0.5 * step as f64 - cy as f64) / span,
                color,
            };
            if color == 2 && disc.x.abs() < 0.65 && disc.y.abs() < 0.2 {
                continue;
            }
            counts[color] += 1;
            self.current.push(disc);
        }
    }
}
