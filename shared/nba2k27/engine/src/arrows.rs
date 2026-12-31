use super::{court::*, *};
type Rgb = [i32; 3];
fn diff(a: Rgb, b: Rgb) -> f64 {
    let (r, g, b) = (a[0] - b[0], a[1] - b[1], a[2] - b[2]);
    (r.abs() + g.abs() + b.abs() + (r - g).abs() + (g - b).abs()) as f64 / 3.
}
#[derive(Default)]
struct Appearance {
    kit: [Rgb; 12],
    known: bool,
    last: Point,
    speed: Point,
    time: f64,
}
impl Appearance {
    fn sample(img: Image<'_>, horizon: f64, x: f64, y: f64, colors: &mut [Rgb; 12]) -> f64 {
        let h = (y - horizon) * 0.32;
        if h < 16. || x < 0.3 * h || x >= img.w as f64 - 0.3 * h || y < h || y >= img.h as f64 {
            return 0.;
        }
        let r = ((h * 0.018) as usize).max(1);
        let mut contrast = 0.;
        for row in 0..4 {
            let cy = (y - h * (0.73 - 0.12 * row as f64)) as usize;
            for col in 0..3 {
                let cx = (x + (col as f64 - 1.) * h * 0.06) as usize;
                let a = img.rgb(cx - r, cy);
                let b = img.rgb(cx + r, cy);
                let c = img.rgb(cx, cy - r);
                let d = img.rgb(cx, cy + r);
                colors[3 * row + col] = std::array::from_fn(|i| (a[i] + b[i] + c[i] + d[i]) / 4);
            }
            let center = colors[3 * row + 1];
            let left = diff(center, img.rgb((x - 0.23 * h) as usize, cy));
            let right = diff(center, img.rgb((x + 0.23 * h) as usize, cy));
            let spread = diff(center, colors[3 * row]) + diff(center, colors[3 * row + 2]);
            contrast += left.min(right).min(90.) - 0.25 * spread;
        }
        contrast / 4.
    }
    fn find(
        &mut self,
        img: Image<'_>,
        court: Court,
        expected: Feet,
        now: f64,
        learn: bool,
    ) -> Option<Feet> {
        let f = court.screen(expected);
        let (w, h) = (img.w as f64, img.h as f64);
        let size = (f.y - court.horizon) * h * 0.32;
        if !learn && !self.known || !(16.0..=h).contains(&size) {
            return None;
        }
        let dt = now - self.time;
        let (mut cx, mut cy) = (f.x * w, f.y * h);
        if self.known && dt > 0. && dt <= 0.25 {
            let (px, py) = (
                (self.last.x + self.speed.x * dt) * w,
                (self.last.y + self.speed.y * dt) * h,
            );
            if (px - cx).abs() < size * 0.6 && (py - cy).abs() < size * 0.6 {
                cx += (px - cx) * 0.8;
                cy += (py - cy) * 0.8;
            }
        }
        let mut best = if self.known { 38. } else { -12. };
        let mut found = None;
        let mut colors = [[0; 3]; 12];
        let range = if learn {
            6
        } else {
            (6. + 24. * dt).clamp(7., 13.) as i32
        };
        for dy in -range..=range {
            for dx in -range..=range {
                let (x, y) = (cx + dx as f64 * size * 0.055, cy + dy as f64 * size * 0.07);
                let contrast = Self::sample(img, court.horizon * h, x, y, &mut colors);
                if contrast < 10. {
                    continue;
                }
                let error = if self.known {
                    (0..12)
                        .map(|i| diff(self.kit[i], colors[i]).min(85.))
                        .sum::<f64>()
                } else {
                    0.
                };
                let score = error / 12. + 1.25 * (dx as f64).hypot(dy as f64)
                    - contrast * if self.known { 0.16 } else { 1. };
                if score >= best {
                    continue;
                }
                let at = court.floor(point(x / w, y / h));
                if at.x.abs() > 27. || !(-7.0..=85.).contains(&at.y) {
                    continue;
                }
                best = score;
                found = Some((at, colors));
            }
        }
        let (at, selected) = found?;
        let current = court.screen(at);
        self.speed = if self.known && dt > 0.01 && dt <= 0.25 {
            point(
                0.45 * self.speed.x + 0.55 * (current.x - self.last.x) / dt,
                0.45 * self.speed.y + 0.55 * (current.y - self.last.y) / dt,
            )
        } else {
            Point::default()
        };
        self.time = now;
        self.last = current;
        if learn {
            for (old, new) in self.kit.iter_mut().zip(selected) {
                *old = if self.known {
                    std::array::from_fn(|i| (old[i] * 2 + new[i]) / 3)
                } else {
                    new
                };
            }
            self.known = true;
        }
        Some(at)
    }
}
#[derive(Clone, Copy)]
struct Arrow {
    at: Feet,
    contrast: f64,
    span: f64,
}
#[derive(Default)]
pub struct Arrows {
    tracked: Option<Feet>,
    seen: f64,
    switch: Option<(Feet, f64)>,
    candidate: Option<(Feet, f64)>,
    velocity: Feet,
    appearance: Appearance,
    pub coast: bool,
    blue: Vec<u8>,
    queue: Vec<usize>,
    arrows: Vec<Arrow>,
}
impl Arrows {
    pub fn reset(&mut self) {
        self.tracked = None;
        self.candidate = None;
        self.switch = None;
        self.velocity = Feet::default();
        self.appearance = Appearance::default();
        self.coast = false;
    }
    fn find(&mut self, img: Image<'_>, court: Court) {
        let (w, h) = (img.w, img.h);
        let step = (h as f64 / 720.).round_ties_even().max(1.) as usize;
        let (left, top) = (w / 9, h / 6);
        let (cols, rows) = ((w - 2 * left) / step, (h * 85 / 100 - top) / step);
        self.blue.resize(cols * rows, 0);
        for y in 0..rows {
            for x in 0..cols {
                let [r, g, b] = img.rgb(left + x * step, top + y * step);
                let contrast = b - r.max(g);
                self.blue[y * cols + x] = if b >= 33 && contrast >= 9 && g <= 120 && r <= 120 {
                    contrast as u8
                } else {
                    0
                };
            }
        }
        let scale = h as f64 / (720. * step as f64);
        for seed in 0..self.blue.len() {
            let mut peak = self.blue[seed];
            if peak == 0 {
                continue;
            }
            self.queue.clear();
            self.queue.push(seed);
            self.blue[seed] = 0;
            let (mut x0, mut x1, mut y0, mut y1, mut head) = (cols, 0, rows, 0, 0);
            while head < self.queue.len() {
                let i = self.queue[head];
                head += 1;
                let (x, y) = (i % cols, i / cols);
                x0 = x0.min(x);
                x1 = x1.max(x);
                y0 = y0.min(y);
                y1 = y1.max(y);
                for yy in y.saturating_sub(2)..=(y + 2).min(rows - 1) {
                    for xx in x.saturating_sub(2)..=(x + 2).min(cols - 1) {
                        let at = yy * cols + xx;
                        if self.blue[at] != 0 {
                            peak = peak.max(self.blue[at]);
                            self.blue[at] = 0;
                            self.queue.push(at);
                        }
                    }
                }
            }
            let (dx, dy) = ((x1 - x0 + 1) as f64, (y1 - y0 + 1) as f64);
            if peak < 16
                || dx < 8. * scale
                || dy < 4. * scale
                || dx > 70. * scale
                || dy > 42. * scale
                || dx < dy * 0.72
                || (head as f64) < 12. * scale * scale
                || head as f64 > dx * dy * 0.68
            {
                continue;
            }
            let y = (top as f64 + (y0 + y1) as f64 * 0.5 * step as f64) / h as f64;
            let at = court.floor(point(
                (left as f64 + (x0 + x1) as f64 * 0.5 * step as f64) / w as f64,
                y,
            ));
            if at.x.abs() > 26. || !(-6.0..=90.).contains(&at.y) {
                continue;
            }
            let edge = court.floor(point(
                (left as f64 + (x1 as f64 + 0.5) * step as f64) / w as f64,
                y,
            ));
            if self.arrows.len() >= 256 {
                self.arrows.clear();
                return;
            }
            self.arrows.push(Arrow {
                at,
                contrast: peak as f64,
                span: 2. * (edge.x - at.x) / court.scale,
            });
        }
    }
    pub fn observe(
        &mut self,
        now: f64,
        img: Image<'_>,
        court: Court,
        people: &[Person],
        origin: Option<Point>,
        own: Option<usize>,
    ) -> Option<Feet> {
        self.coast = false;
        let dt = now - self.seen;
        if self.tracked.is_some()
            && (dt < 0. || dt > if self.appearance.known { 1.25 } else { 0.4 })
        {
            self.reset();
        }
        let predicted = self.tracked.map(|p| p + self.velocity * dt.clamp(0., 0.2));
        let (mut pair, mut single) = (None, None);
        let (mut best, mut next, mut solo) = (0., 0_f64, 0.);
        let player = origin.map(|p| court.floor(p)).unwrap_or_default();
        self.arrows.clear();
        if origin.is_some() {
            self.find(img, court);
        }
        let eligible = || {
            people
                .iter()
                .enumerate()
                .filter(|(i, p)| {
                    Some(*i) != own && p.confidence >= 0.35 && p.bounds.height >= 0.055
                })
                .map(|(_, p)| court.floor(foot(p)))
        };
        for arrow in &self.arrows {
            let ray = arrow.at - player;
            let n = ray.len();
            if !(5.0..=55.).contains(&n)
                || arrow.contrast < 26.
                || arrow.span < 1.05
                || n < 8. && arrow.span < 1.55
            {
                continue;
            }
            let direction = ray.unit();
            let mut end = arrow.at + direction * 3.5;
            if end.x.abs() > 27. || !(-7.0..=85.).contains(&end.y) {
                continue;
            }
            let mut support = 0_f64;
            for near in &self.arrows {
                let offset = near.at - player;
                if !(0.8..=7.).contains(&offset.len()) || offset.len() >= n * 0.7 {
                    continue;
                }
                let alignment = offset.unit().dot(direction);
                if alignment > 0.73 {
                    support = support.max(alignment);
                }
            }
            let (mut nearest, mut runner) = (4., f64::INFINITY);
            let mut feet = None;
            for at in eligible() {
                let len = (at - end).len();
                if len < nearest {
                    runner = nearest;
                    nearest = len;
                    feet = Some(at);
                } else {
                    runner = runner.min(len);
                }
            }
            if let Some(f) = feet
                && runner - nearest > 0.85
            {
                end = f;
            }
            let mut score = arrow.contrast * (1. + support);
            if predicted.is_some_and(|p| (p - end).len() < 5.) {
                score *= 1.5;
            }
            if support == 0. {
                if score >= if feet.is_some() { 36. } else { 52. } && score > solo {
                    single = Some(end);
                    solo = score;
                }
            } else if score > best {
                next = best;
                best = score;
                pair = Some(end);
            } else {
                next = next.max(score);
            }
        }
        let mut found = pair.filter(|_| best > next * 1.2);
        let limit = 3. + 16. * dt.min(0.2);
        if pair.is_none()
            && let (Some(one), Some((old, t))) = (single, self.candidate)
            && now > t
            && now - t <= 0.3
            && (one - old).len() < 4.
            && predicted.is_none_or(|p| (one - p).len() < limit)
        {
            found = Some(one);
        }
        self.candidate = single.filter(|_| pair.is_none()).map(|p| (p, now));
        if let (Some(p), Some(held)) = (found, predicted)
            && (p - held).len() > limit
        {
            let confirmed = self.switch.is_some_and(|(s, t)| {
                now > t && now - t <= 0.3 && (p - s).len() < 2. + 18. * (now - t)
            });
            self.switch = Some((p, now));
            if !confirmed {
                found = None;
            } else {
                self.appearance = Appearance::default();
                self.velocity = Feet::default();
            }
        } else {
            self.switch = None;
        }
        if let Some(assigned) = found {
            if predicted.is_some_and(|last| (assigned - last).len() > 6. + 22. * dt.min(0.2)) {
                self.appearance = Appearance::default();
            }
            self.appearance.find(img, court, assigned, now, true);
        } else if let Some(expected) = predicted {
            let mut visible = self.appearance.find(img, court, expected, now, false);
            let (mut nearest, mut second, mut follow) = (f64::INFINITY, f64::INFINITY, None);
            for p in eligible() {
                if origin.is_some() && (p - player).len() < 1. {
                    continue;
                }
                let len = (p - visible.unwrap_or(expected)).len();
                if len < nearest {
                    second = nearest;
                    nearest = len;
                    follow = Some(p);
                } else {
                    second = second.min(len);
                }
            }
            if visible.is_some_and(|p| {
                p.y < -3.
                    || self.tracked.is_some_and(|t| t.len() < 7.) && p.len() > 8. && nearest > 2.
            }) {
                visible = None;
            }
            if visible.is_some() {
                found = if nearest < 1.6 && second - nearest > 0.5 {
                    follow
                } else {
                    visible
                };
            } else if !self.appearance.known && nearest < 2. + 18. * dt && second - nearest > 0.85 {
                found = follow;
            }
        }
        let valid = |p: &Feet| p.x.abs() <= 26. && (-6.0..=89.).contains(&p.y);
        let Some(p) = found.filter(valid) else {
            self.coast = dt <= 0.4 && predicted.is_some_and(|a| valid(&a));
            return predicted.filter(|_| self.coast);
        };
        self.velocity = if let Some(old) = self.tracked
            && dt > 0.01
            && dt <= 0.4
            && (p - old).len() < 2. + 22. * dt
        {
            let delta = p - old;
            self.velocity * 0.6 + delta.unit() * ((delta.len() / dt).min(18.) * 0.4)
        } else {
            Feet::default()
        };
        self.tracked = Some(p);
        self.seen = now;
        Some(p)
    }
}
