//! Camera-pitch correction from the rim and contrast-supported sidelines.
use super::{
    Frame, Value,
    capture::{Point, Rect, point},
    f,
};

const FOCAL: f64 = 1.05;
#[derive(Clone, Copy)]
pub(super) struct Boundary {
    aspect: f64,
    horizon: f64,
    sin: f64,
    cos: f64,
    across: f64,
    out: f64,
    top: f64,
    left: f64,
    right: f64,
}
impl Boundary {
    pub fn scoreboard(frame: &Frame<'_>) -> bool {
        if frame.width < 300 || frame.height < 170 {
            return false;
        }
        let mut blue = 0;
        let mut panel = 0;
        for row in 0..6 {
            let offset =
                ((0.932 + row as f64 * 0.007) * frame.height as f64) as usize * frame.stride;
            let at = offset + (0.215 * frame.width as f64) as usize * 4;
            let dark = offset + (0.32 * frame.width as f64) as usize * 4;
            let d = frame.pixels;
            if d[at] > 95 && d[at] as i32 - d[at + 2] as i32 > 55 {
                blue += 1
            }
            if (41..100).contains(&d[dark]) && d[dark] as i32 - d[dark + 2] as i32 > 15 {
                panel += 1
            }
        }
        blue >= 3 && panel >= 3
    }

    fn screen(&self, x: f64, y: f64) -> Point {
        let depth = (self.out - y) * self.cos + 20. * self.sin;
        (
            0.5 + (x + self.across) * FOCAL / (self.aspect * depth),
            self.horizon + FOCAL * 20. / (self.cos * depth),
        )
    }
    fn floor(&self, x: f64, y: f64) -> Point {
        let depth = FOCAL * 20. / (self.cos * (y - self.horizon).max(0.03));
        (
            (x - 0.5) * self.aspect * depth / FOCAL - self.across,
            self.out - (depth - 20. * self.sin) / self.cos,
        )
    }
    pub fn measure(frame: &Frame<'_>, aspect: f64) -> Option<Self> {
        if frame.width < 320 || frame.height < 180 || !(1.0..=3.).contains(&aspect) {
            return None;
        }
        let (x, y, width) = find_rim(frame)?;
        if !(0.05..=0.55).contains(&y) {
            return None;
        }
        let expected = y * 0.155 / aspect;
        let span = width.clamp(expected * 0.85, expected * 1.1) * aspect * 10. / 1.7;
        let slope = (0.5 - y + span) / FOCAL;
        let offset = (span * 1f64.hypot(slope)).clamp(0.1, 0.29);
        let horizon = y - offset;
        let t = 0.5 - horizon;
        let length = FOCAL.hypot(t);
        let sin = t / length;
        let cos = FOCAL / length;
        let depth = FOCAL * 10. / (cos * offset);
        let mut c = Self {
            aspect,
            horizon,
            sin,
            cos,
            across: (x - 0.5) * aspect * depth / FOCAL,
            out: (depth - 10. * sin) / cos,
            top: 0.,
            left: -25.,
            right: 25.,
        };
        c.top = c.screen(0., -5.25).1;
        if (0.12..=0.75).contains(&c.top) {
            c.top = c.screen(0., -5.25 + c.align(frame, 0)).1;
            c.left += c.align(frame, -1);
            c.right += c.align(frame, 1);
        }
        Some(c)
    }
    fn align(&self, img: &Frame<'_>, side: i32) -> f64 {
        let mut best = 0.;
        let mut score = 22.;
        let step = 1.max(img.height / 360);
        for shift in -6i32..=6 {
            let (mut valid, mut strong, mut sum) = (0, 0, 0);
            for j in 0..42 {
                let y = self.top + (0.88 - self.top) * (j + 2) as f64 / 46.;
                let (u, v) = if side == 0 {
                    self.screen(j as f64 - 20.5, -5.25 + shift as f64 * 0.4)
                } else {
                    self.screen(side as f64 * 25. + shift as f64 * 0.4, self.floor(0.5, y).1)
                };
                let x = (u * img.width as f64).round_ties_even() as usize;
                let y = (v * img.height as f64).round_ties_even() as usize;
                if x < step || x >= img.width - step || y < step || y >= img.height - step {
                    continue;
                }
                let k = y * img.stride + 4 * x;
                let distance = step * if side == 0 { img.stride } else { 4 };
                let contrast = (0..3)
                    .map(|c| {
                        img.pixels[k + c - distance].abs_diff(img.pixels[k + c + distance]) as i32
                    })
                    .sum::<i32>();
                sum += (contrast / 3).min(65);
                if contrast > 60 {
                    strong += 1
                }
                valid += 1;
            }
            if valid < 14 || strong * 100 < valid * 48 {
                continue;
            }
            let quality = sum as f64 / valid as f64 - shift.abs() as f64;
            if quality > score {
                score = quality;
                best = shift as f64 * 0.4
            }
        }
        best
    }
    pub fn contains(&self, r: Rect, k: &Value) -> bool {
        let mut x = r.cx();
        let y = r.bottom();
        if f(&k[15]["confidence"]) >= 0.45 && f(&k[16]["confidence"]) >= 0.45 {
            let ankle = (point(&k[15]).0 + point(&k[16]).0) * 0.5;
            if (ankle - x).abs() < r.w * 0.45 {
                x = ankle
            }
        }
        if y < self.top || y >= 0.89 || y > 0.78 && !(0.08..=0.92).contains(&x) {
            return false;
        }
        let (across, out) = self.floor(x, y);
        (self.left..=self.right).contains(&across) && out <= 88.75
    }
}
fn white(img: &Frame<'_>, l: f64, w: f64, t: f64, h: f64) -> f64 {
    let (mut white, mut count) = (0, 0);
    for y in (t as usize..img.height.min((t + h).ceil() as usize)).step_by(2) {
        for x in (l as usize..img.width.min((l + w).ceil() as usize)).step_by(2) {
            let k = y * img.stride + 4 * x;
            let p = &img.pixels[k..k + 3];
            let min = *p.iter().min().unwrap();
            let max = *p.iter().max().unwrap();
            count += 1;
            if min > 110 && max - min < 60 {
                white += 1
            }
        }
    }
    white as f64 / count.max(1) as f64
}
fn find_rim(img: &Frame<'_>) -> Option<(f64, f64, f64)> {
    let (w, h) = (img.width as f64, img.height as f64);
    let left = (w * 0.28) as usize;
    let top = (h * 0.05) as usize;
    let cols = (w * 0.44) as usize / 2;
    let rows = (h * 0.36) as usize / 2;
    let mut mask = vec![false; cols * rows];
    for (n, yes) in mask.iter_mut().enumerate() {
        let k = (top + (n / cols) * 2) * img.stride + (left + (n % cols) * 2) * 4;
        let (b, g, r) = (
            img.pixels[k] as i32,
            img.pixels[k + 1] as i32,
            img.pixels[k + 2] as i32,
        );
        *yes = r > 120 && r - b > 45 && g * 5 < r * 3 && r - g > 60;
    }
    let mut best = None;
    let mut best_score = f64::NEG_INFINITY;
    let mut queue = vec![];
    for seed in 0..mask.len() {
        if !mask[seed] {
            continue;
        }
        let (mut x0, mut x1, mut y0, mut y1) = (cols, 0, rows, 0);
        mask[seed] = false;
        queue.clear();
        queue.push(seed);
        let mut n = 0;
        while n < queue.len() {
            let idx = queue[n];
            n += 1;
            let x = idx % cols;
            let y = idx / cols;
            x0 = x0.min(x);
            x1 = x1.max(x);
            y0 = y0.min(y);
            y1 = y1.max(y);
            for yy in y.saturating_sub(1)..=(y + 1).min(rows - 1) {
                for xx in x.saturating_sub(2)..=(x + 2).min(cols - 1) {
                    let j = yy * cols + xx;
                    if mask[j] {
                        mask[j] = false;
                        queue.push(j)
                    }
                }
            }
        }
        let width = ((x1 - x0 + 1) * 2) as f64;
        let height = ((y1 - y0 + 1) * 2) as f64;
        if width < h * 0.012 || width > h * 0.062 || height > width || height < 3. {
            continue;
        }
        let l = (left + x0 * 2) as f64;
        let t = (top + y0 * 2) as f64;
        let net = white(img, l + width * 0.2, width * 0.6, t + height, width * 0.7);
        if net < 0.3 {
            continue;
        }
        let square = height > width * 0.55
            && n as f64 * 4. < width * height * 0.5
            && white(
                img,
                l + width * 0.2,
                width * 0.6,
                t + height * 0.3,
                height * 0.4,
            ) > 0.8;
        let x = (l + width * 0.5) / w;
        let y = if square {
            t + height - 2. + height * 0.25
        } else if height > width * 0.55 {
            t + height - 2. - width * 0.15
        } else {
            t + height.min(width * 0.3) * 0.5
        } / h;
        if y < 0.07 && (0.35..0.65).contains(&x) || width < y * h * 0.075 {
            continue;
        }
        let score = net - 2.4 * (x - 0.5).abs() - y
            + (if square { 0.3 } else { 0. })
            + (width / h * 6.).min(0.3);
        if score > best_score {
            best_score = score;
            best = Some((x, y, width * (if square { 0.75 } else { 1. }) / w))
        }
    }
    best
}
