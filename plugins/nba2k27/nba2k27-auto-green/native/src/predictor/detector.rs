use super::{
    pixels::{Image, Meter, Rect},
    shell,
};
#[cfg(test)]
#[path = "detector_tests.rs"]
mod detector_tests;
use serde_json::Value;
#[derive(Clone, Copy, Default)]
struct Blob {
    l: usize,
    t: usize,
    r: usize,
    b: usize,
    n: usize,
    foot: f64,
    cx: f64,
    cy: f64,
}
#[derive(Clone, Copy)]
struct Seed {
    x: f64,
    y: f64,
    side: f64,
    n: usize,
}
#[derive(Default)]
pub(super) struct Detector {
    mask: Vec<u64>,
    acquisition_hint: Option<Rect>,
    grid: (usize, usize),
    screen: Screen,
    queue: Vec<usize>,
    blobs: Vec<Blob>,
    deep: Vec<Seed>,
    prior: Option<(Meter, i64)>,
    gray: Option<(Meter, i64)>,
    pub opening: Option<(Meter, i64)>,
    pub ambiguous: bool,
    pub matched_rails: bool,
    vx: f64,
    vy: f64,
    misses: u32,
    capless: u32,
    pan: super::motion::Pan,
}
const GRAY_SHIFTS: [f64; 5] = [0., -0.18, 0.18, -0.32, 0.32];
const OUTLINE_SHIFTS: [f64; 3] = [0., -0.12, 0.12];
const MAX_BANDS: usize = 4096;

#[derive(Default)]
struct Screen {
    bands: Vec<[f64; 6]>,
    scores: Vec<[i32; 4]>,
    ranges: Vec<std::ops::Range<usize>>,
    active: bool,
}
impl Screen {
    // Keep the original candidate order. A failed or unsupported batch
    // falls through to the entire CPU search, never a partial result.
    fn prepare(&mut self, f: &Image<'_>, blobs: &[Blob], gray: bool) {
        self.active = false;
        if blobs.is_empty() || !f.f.has_bands() {
            return;
        }
        let arrow = f.color.arrow;
        let fits = if arrow {
            1
        } else if gray {
            10
        } else {
            6
        };
        if blobs.len() > MAX_BANDS / fits {
            return;
        }
        self.ranges.clear();
        self.bands.clear();
        let h = f.height();
        let rail = 21. * f.scale;
        for b in blobs {
            let start = self.bands.len();
            if arrow {
                let x = (b.l + b.r) as f64 * 0.5;
                let y = if gray {
                    b.b as f64 + 1. - h
                } else {
                    b.t as f64
                };
                let first = (y + 0.08 * h).ceil();
                let last = (y + 0.90 * h).floor();
                if y >= 0. && y + h < f.h() && last - first >= 11. {
                    if last - first > 4096. {
                        return;
                    }
                    self.bands.push([x, first, last - first, 0., 0., f.bar()]);
                }
            } else if gray {
                if b.b as f64 >= h {
                    for side in [-1., 1.] {
                        for shift in GRAY_SHIFTS {
                            self.bands.push([
                                b.foot + side * 0.04 * h + shift * rail,
                                b.b as f64 - 0.96 * h,
                                h,
                                side * 0.19 * h,
                                -side * 0.07 * h,
                                rail,
                            ]);
                        }
                    }
                }
            } else if b.cy + h < f.h() {
                for side in [-1., 1.] {
                    for shift in OUTLINE_SHIFTS {
                        self.bands.push([
                            b.cx + shift * rail,
                            b.cy,
                            h,
                            side * 0.19 * h,
                            -side * 0.07 * h,
                            rail,
                        ]);
                    }
                }
            }
            self.ranges.push(start..self.bands.len());
        }
        if self.bands.is_empty() {
            return;
        }
        self.scores.resize(self.bands.len(), [0; 4]);
        let outline_rows: [f32; 28] = std::array::from_fn(|i| (i + 2) as f32 / 30.);
        let mut opts = crate::BandSettings::default();
        let rows: &[f32] = if arrow {
            opts.edges = Some([0.48, 0.72, 12., 16.]);
            &[]
        } else if gray {
            opts.filter = [0.38, 62., 168., 15., 52., 3., 0.];
            opts.border = Some([0.78, 1.15, 15., 30., 0.44, 0.055, 5., 9., 32., 9., 23.]);
            opts.fill = Some([0.06, 1.24, 0.1, 0.22, 136., 52., 2., 0.83, 1.12]);
            &[0.24, 0.39, 0.55, 0.71, 0.84]
        } else {
            opts.filter = [0.1, 70., 255., 18., 34., 12., 1.];
            opts.contrast = Some([0.32, 0.6, 25., 55., 0.7, 55., 50., 0.2, 0.3, 0.5]);
            &outline_rows
        };
        self.active = f.f.bands(&self.bands, rows, &opts, &mut self.scores);
    }
    fn allows(&self, index: usize, fit: usize, gray: bool, arrow: bool) -> bool {
        if !self.active {
            return true;
        }
        let range = &self.ranges[index];
        let j = range.start + fit;
        if j >= range.end {
            return false;
        }
        let [support, contrast, bright, last] = self.scores[j];
        if arrow {
            // The exact CPU fit can translate this seed by at most half a
            // bar while refining its foot. Allow all newly exposed rows.
            let slack = (0.5 * self.bands[j][5]).ceil() + 1.;
            contrast > 0
                && (support as f64 + slack) >= contrast as f64 * if gray { 0.78 } else { 0.65 }
        } else if gray {
            support >= 3 && bright >= 5 && last > 0
        } else {
            support >= 12 && contrast as f64 / 4096. / 28. * 1.6 >= 0.38
        }
    }
    fn any(&self, index: usize, gray: bool, arrow: bool) -> bool {
        !self.active || (0..self.ranges[index].len()).any(|j| self.allows(index, j, gray, arrow))
    }
}

/// Discard entire horizontal flashes (scoreboard borders, text) even when
/// the run crosses a word. All other neutral samples keep their position.
fn trim_runs(row: &mut [u64], limit: usize) {
    let mut run = 0;
    for i in 0..row.len() {
        let bits = row[i];
        if bits == 0 && run == 0 {
            continue;
        }
        let mut k = 0;
        while k < 64 {
            let word = bits >> k;
            let ones = word.trailing_ones() as usize;
            run += ones;
            k += ones;
            if k == 64 && i + 1 < row.len() {
                break;
            }
            if run > limit {
                let end = i * 64 + k;
                let start = end - run;
                for j in start / 64..=(end - 1) / 64 {
                    let offset = j * 64;
                    let mask = (u64::MAX << start.saturating_sub(offset))
                        & (u64::MAX >> (64 - (end - offset).min(64)));
                    row[j] &= !mask;
                }
            }
            run = 0;
            if k == 64 {
                break;
            }
            k += (bits >> k).trailing_zeros() as usize;
        }
    }
}

impl Detector {
    pub fn set_acquisition_hint(&mut self, hint: Option<Rect>) {
        self.acquisition_hint = hint;
    }
    pub fn reset(&mut self) {
        self.acquisition_hint = None;
        self.prior = None;
        self.gray = None;
        self.opening = None;
        self.ambiguous = false;
        self.matched_rails = false;
        self.vx = 0.;
        self.vy = 0.;
        self.misses = 0;
        self.capless = 0;
    }
    fn components(&mut self, f: &Image<'_>, area: Rect, gray: bool, step: usize) {
        let align =
            |start: usize, origin: usize| start + (origin % step + step - start % step) % step;
        let left = align(area.l as usize, self.grid.0);
        let top = align(area.t as usize, self.grid.1);
        let w = (area.r as usize).saturating_sub(left) / step;
        let h = (area.b as usize).saturating_sub(top) / step;
        self.blobs.clear();
        self.deep.clear();
        if w < 2 || h < 2 {
            return;
        }
        let pitch = w.div_ceil(64);
        self.mask.resize(pitch * h, 0);
        let max_run = (f.h() * if f.color.arrow { 0.055 } else { 0.035 } / step as f64) as usize;
        for (j, row) in self.mask.chunks_exact_mut(pitch).enumerate() {
            f.seeds(row, left, top + j * step, w, step, gray);
            if gray {
                trim_runs(row, max_run);
            }
        }
        // A zero word eliminates 64 possible starts, even on the scalar path.
        let mut word = 0;
        while word < self.mask.len() {
            let bits = self.mask[word];
            if bits == 0 {
                word += 1;
                continue;
            }
            self.mask[word] = bits & (bits - 1);
            let start = (word / pitch) * w + (word % pitch) * 64 + bits.trailing_zeros() as usize;
            self.queue.clear();
            self.queue.push(start);
            let (mut l, mut r, mut t, mut b) = (w, 0, h, 0);
            let mut sum_x = 0usize;
            let mut sum_y = 0usize;
            let mut k = 0;
            while k < self.queue.len() {
                let p = self.queue[k];
                k += 1;
                let x = p % w;
                let y = p / w;
                sum_x += x;
                sum_y += y;
                l = l.min(x);
                r = r.max(x);
                t = t.min(y);
                b = b.max(y);
                let a = x.saturating_sub(1);
                let z = (x + 1).min(w - 1);
                for v in y.saturating_sub(1)..=(y + 1).min(h - 1) {
                    for word in a / 64..=z / 64 {
                        let offset = word * 64;
                        let window = (u64::MAX << a.saturating_sub(offset))
                            & (u64::MAX >> (63 - (z - offset).min(63)));
                        let cell = &mut self.mask[v * pitch + word];
                        let mut bits = *cell & window;
                        *cell &= !window;
                        while bits != 0 {
                            let u = offset + bits.trailing_zeros() as usize;
                            bits &= bits - 1;
                            self.queue.push(v * w + u);
                        }
                    }
                }
            }
            if k < 2 {
                continue;
            }
            let bw = ((r - l + 1) * step) as f64;
            let bh = ((b - t + 1) * step) as f64;
            let bar = f.bar();
            let length = f.height();
            let mut foot = 0.;
            if gray {
                if k < 3 || b == t {
                    continue;
                }
                if f.color.arrow {
                    if k < 4 || bw < 6. || bw > f.h() * 0.07 || bh > f.h() * 0.40 {
                        continue;
                    }
                } else {
                    let mean = (k * step * step) as f64 / bh;
                    if bh < 0.055 * length
                        || bh > 1.05 * length
                        || bw > f.h() * 0.12
                        || bw > 2. * bh
                        || mean < 1.
                        || mean > f.h() * 0.032
                    {
                        continue;
                    }
                    let mut count = 0;
                    for &p in &self.queue {
                        if p / w + 1 >= b {
                            foot += (p % w) as f64;
                            count += 1;
                        }
                    }
                    foot = left as f64 + step as f64 * foot / count as f64;
                }
            } else if f.color.arrow {
                if k < 8
                    || bw < 6f64.max(f.h() * 0.008)
                    || bw > f.h() * 0.08
                    || bw > bar * 1.35
                    || bh < 4.
                {
                    continue;
                }
            } else {
                let area = (k * step * step) as f64;
                if bh >= 1.1 * bar
                    && bh <= 0.74 * length
                    && bw >= 0.6 * bar
                    && bw <= 0.42 * length
                    && area >= 0.3 * bar * bh
                    && area <= 1.6 * bar * bh.max(bar)
                {
                    let ty = 1. / (1. + 0.69f64.powi(2)).sqrt();
                    for side in [-1., 1.] {
                        let tx = side * 0.69 * ty;
                        let along = |p: usize| (p % w) as f64 * tx + (p / w) as f64 * ty;
                        let tip = self
                            .queue
                            .iter()
                            .map(|&p| along(p))
                            .fold(f64::INFINITY, f64::min);
                        let limit = tip + 0.45 * bar / step as f64;
                        let (mut lo, mut hi) = (f64::INFINITY, f64::NEG_INFINITY);
                        for &p in &self.queue {
                            if along(p) <= limit {
                                let a = (p % w) as f64 * ty - (p / w) as f64 * tx;
                                lo = lo.min(a);
                                hi = hi.max(a);
                            }
                        }
                        let across = (hi - lo) * step as f64;
                        if across < 0.5 * bar || across > 1.7 * bar {
                            continue;
                        }
                        let z = tip + 0.22 * bar / step as f64;
                        let mid = (lo + hi) * 0.5;
                        self.deep.push(Seed {
                            x: left as f64 + (z * tx + mid * ty) * step as f64,
                            y: top as f64 + (z * ty - mid * tx) * step as f64,
                            side,
                            n: k,
                        });
                    }
                }
                if k as f64 > 400f64.max(f.h() * f.h() * 0.0003)
                    || bw > f.h() * 0.045
                    || bh > f.h() * 0.035
                    || bw.max(bh) < 2f64.max(bar * 0.16)
                {
                    continue;
                }
            }
            self.blobs.push(Blob {
                l: left + l * step,
                r: left + r * step,
                t: top + t * step,
                b: top + b * step,
                n: k,
                foot,
                cx: left as f64 + (sum_x as f64 / k as f64) * step as f64,
                cy: top as f64 + (sum_y as f64 / k as f64) * step as f64,
            });
        }
        self.blobs.sort_unstable_by_key(|b| std::cmp::Reverse(b.n));
        self.deep.sort_unstable_by_key(|s| std::cmp::Reverse(s.n));
    }
    fn search(&mut self, f: &Image<'_>, area: Rect, gray: bool) -> Option<Meter> {
        let step = if gray {
            (f.f.height / 420).max(1)
        } else if (area.r - area.l) * (area.b - area.t) <= 48000. {
            1
        } else {
            (f.f.height / 720).max(1)
        };
        self.components(f, area, gray, step);
        let mut best: Option<Meter> = None;
        let mut second = 0f64;
        let blobs = &self.blobs[..self.blobs.len().min(if gray { 160 } else { 24 })];
        self.screen.prepare(f, blobs, gray);
        // Enqueue all surviving regions first, allowing one host readback
        // to satisfy many samples. An outline score never rejects a cap.
        if !f.f.mask.is_empty() {
            for (index, b) in blobs.iter().enumerate() {
                if (gray || f.color.arrow) && !self.screen.any(index, gray, f.color.arrow) {
                    continue;
                }
                if f.color.arrow {
                    let y = if gray {
                        b.b as f64 + 1. - f.height()
                    } else {
                        b.t as f64
                    };
                    if y >= 0. && y + f.height() < f.h() {
                        f.queue((b.l + b.r) as f64 * 0.5, y);
                    }
                } else if !gray {
                    f.queue(b.cx, b.cy);
                } else if b.b as f64 >= f.height() {
                    f.queue(b.foot, b.b as f64 - 0.96 * f.height());
                }
            }
        }
        for (index, &blob) in blobs.iter().enumerate() {
            if (gray || f.color.arrow) && !self.screen.any(index, gray, f.color.arrow) {
                continue;
            }
            let x = (blob.l + blob.r) as f64 * 0.5;
            let candidate = if f.color.arrow {
                let top = if gray {
                    blob.b as f64 + 1. - f.height()
                } else {
                    blob.t as f64
                };
                if top < 0. || top + f.height() >= f.h() {
                    continue;
                }
                shaft(f, x, top, gray)
            } else if gray {
                if (blob.b as f64) < f.height() {
                    continue;
                }
                let fill = (blob.b - blob.t + step) as f64;
                let bar = 21. * f.scale;
                let y = blob.b as f64 - 0.96 * f.height();
                let mut chosen = None;
                let mut quality = f64::NEG_INFINITY;
                for (k, side) in [-1., 1.].into_iter().enumerate() {
                    for (j, shift) in GRAY_SHIFTS.into_iter().enumerate() {
                        if !self.screen.allows(index, k * 5 + j, true, false) {
                            continue;
                        }
                        let cx = blob.foot + side * 0.04 * f.height() + shift * bar;
                        let Some(m) = shell::ribbon(f, cx, y, side, bar, true, true) else {
                            continue;
                        };
                        let diff = (m.progress * m.span - fill).abs();
                        if diff > (0.65 * bar).max((2 * step) as f64) {
                            continue;
                        }
                        let fit = m.score
                            - 0.65 * (m.foot - blob.b as f64).abs() / (0.96 * f.height())
                            - 0.30 * diff / bar;
                        if fit > quality {
                            quality = fit;
                            chosen = Some(m);
                        }
                    }
                }
                chosen
            } else {
                cap(f, blob, step, false).or_else(|| {
                    if blob.n < 32 && !self.banner(f, blob.cy) && f.color.is_green() {
                        cap(f, blob, step, true)
                    } else {
                        None
                    }
                })
            };
            if let Some(c) = candidate {
                rank(c, &mut best, &mut second, gray);
            }
        }
        if !gray && best.is_none_or(|m| !m.verified) {
            for s in self.deep.iter().take(12) {
                if let Some(v) = best {
                    if (v.x - s.x).abs() > f.bar()
                        || (v.y - s.y).abs() > f.bar()
                        || v.side != s.side
                    {
                        continue;
                    }
                    if let Some(r) = shell::deep_fit(f, s.x, s.y, s.side, v.score) {
                        if (r.progress - v.progress).abs() < 0.12 {
                            best = Some(r);
                            break;
                        }
                    }
                    continue;
                }
                f.queue(s.x, s.y);
                for offset in [0., -0.18, 0.18, -0.36, 0.36] {
                    let d = offset * f.bar();
                    if let Some(c) = shell::ribbon(
                        f,
                        s.x + s.side * 0.69 * d,
                        s.y + d,
                        s.side,
                        f.bar(),
                        true,
                        false,
                    ) {
                        let m = if c.verified {
                            c
                        } else {
                            shell::deep_fit(f, s.x, s.y, s.side, c.score)
                                .filter(|m| (c.progress - m.progress).abs() < 0.12)
                                .unwrap_or(c)
                        };
                        rank(m, &mut best, &mut second, false);
                        break;
                    }
                }
            }
        }
        if best.is_none() && !gray && !f.color.arrow {
            let h = f.height();
            for (index, b) in blobs.iter().enumerate() {
                if b.cy + h >= f.h() || self.banner(f, b.cy) {
                    continue;
                }
                let mut strongest = None;
                for (k, side) in [-1., 1.].into_iter().enumerate() {
                    for (j, shift) in OUTLINE_SHIFTS.into_iter().enumerate() {
                        if !self.screen.allows(index, k * 3 + j, false, false) {
                            continue;
                        }
                        let x = b.cx + shift * 21. * f.scale;
                        let score = shell::outline(f, x, b.cy, side);
                        if score >= 0.55 && strongest.is_none_or(|(_, _, q)| score > q) {
                            strongest = Some((x, side, score));
                        }
                    }
                }
                // An outline localizes a possible meter. The forecast only
                // accepts fresh paired rails and a foot-connected strip.
                if let Some((x, side, score)) = strongest {
                    if let Some(v) = shell::refine(f, x, b.cy, side, score) {
                        rank(v, &mut best, &mut second, false);
                    }
                }
            }
        }
        if best.is_some_and(|m| second > m.score - 0.06) {
            self.ambiguous = true;
            return None;
        }
        best
    }
    fn banner(&self, f: &Image<'_>, y: f64) -> bool {
        self.acquisition_hint
            .is_some_and(|hint| y < hint.t.min(f.h() * 0.10))
    }
    pub fn detect(
        &mut self,
        f: &Image<'_>,
        viewport: Rect,
        hint: Option<Rect>,
        now: i64,
        ms: f64,
    ) -> Option<Meter> {
        self.ambiguous = false;
        self.matched_rails = false;
        self.opening = None;
        // The sampling lattice belongs to the configured viewport. Changing
        // a pose, player indicator, or extrapolated crop never moves it.
        self.grid = (viewport.l as usize, viewport.t as usize);
        if f.scale < 0.24 {
            return None;
        }
        let dt = self
            .prior
            .map(|(_, t)| (now - t) as f64 * ms)
            .unwrap_or_default();
        if !(1.0..=70.).contains(&dt) {
            self.vx = 0.;
            self.vy = 0.;
        }
        let dx = (self.vx * dt).clamp(-0.06 * f.w(), 0.06 * f.w());
        let dy = (self.vy * dt).clamp(-0.06 * f.h(), 0.06 * f.h());
        let area = self
            .prior
            .map(|(m, _)| m.bounds.shift(dx, dy, 0.6))
            .or(hint)
            .unwrap_or(viewport)
            .clipped(viewport);
        let mut m = self.search(f, area, false);
        if self.ambiguous {
            return None;
        }
        // A HUD hint alone does not identify a unique shooter. Check the
        // viewport once on first acquisition, never while following a meter.
        let same_rect = |a: Rect, b: Rect| a.l == b.l && a.r == b.r && a.t == b.t && a.b == b.b;
        let hud_only = self.prior.is_none()
            && hint
                .zip(self.acquisition_hint)
                .is_some_and(|(a, b)| same_rect(a, b))
            && !same_rect(area, viewport);
        if let Some(local) = m.filter(|_| hud_only) {
            let wide = self.search(f, viewport, false);
            if self.ambiguous
                || wide.is_some_and(|v| !local.near(v) && v.score >= local.score - 0.06)
            {
                self.ambiguous = true;
                return None;
            }
        }
        if let Some((last, _)) = self.prior.filter(|_| dt > 0. && dt <= 70.) {
            // Pan votes only relocate the search. A vote cannot supply fill, confidence or a release.
            if m.is_none() {
                if let Some((px, py)) = self.pan.displacement(f) {
                    let moved = last.bounds.shift(px, py, 0.);
                    let cx = (moved.l + moved.r) * 0.5;
                    let cy = (moved.t + moved.b) * 0.5;
                    let rx = (0.12 * f.w()).max(1.6 * (moved.b - moved.t));
                    let ry = 0.9 * (moved.b - moved.t);
                    let expanded = Rect::new(cx - rx, cy - ry, cx + rx, cy + ry).clipped(viewport);
                    m = self
                        .search(f, expanded, false)
                        .filter(|v| v.side == last.side);
                    if self.ambiguous {
                        return None;
                    }
                }
            }
            if m.is_none() && self.capless < 3 {
                let x = last.x + dx;
                let y = last.y + dy;
                f.queue(x, y);
                if f.color.arrow {
                    m = shaft(f, x, y, true);
                } else {
                    let mut best = 0.;
                    let spacing = (f.bar() * 0.18).max(1.)
                        * if dx.abs().max(dy.abs()) > f.bar() * 0.5 {
                            (dt / 20.).clamp(1., 2.)
                        } else {
                            1.
                        };
                    for yy in [0., -spacing, spacing] {
                        for xx in [0., -spacing, spacing] {
                            if let Some(v) =
                                shell::ribbon(f, x + xx, y + yy, last.side, f.bar(), true, false)
                            {
                                if v.score > best {
                                    m = Some(v);
                                    best = v.score;
                                }
                            }
                        }
                    }
                    if m.is_none() && last.verified {
                        for u in [0., -1., 1.] {
                            if let Some(v) = shell::refine(
                                f,
                                x + u * f.scale * 0.22 * 21.,
                                y,
                                last.side,
                                last.score.min(0.80),
                            ) {
                                let rise = v.progress - last.progress;
                                if rise >= 1. / f.span() && rise <= 0.006 * dt + 2. / f.span() {
                                    m = Some(v);
                                    break;
                                }
                            }
                        }
                    }
                }
                if m.is_some() {
                    self.matched_rails = true;
                    self.capless += 1;
                }
            }
        }
        if m.is_none() {
            self.misses += 1;
            if self.prior.is_some() || hint.is_some() && self.misses % 3 == 0 {
                m = self.search(f, viewport, false);
                if self.ambiguous {
                    return None;
                }
            }
        }
        if m.is_none() {
            let gray = self
                .gray
                .map(|(g, _)| g.bounds.shift(0., 0., 1.).clipped(viewport))
                .unwrap_or(if self.misses % 9 == 0 { viewport } else { area });
            let found = self.search(f, gray, true);
            let before = self.gray;
            self.gray = found.map(|g| (g, now));
            let current = found?;
            if !f.color.arrow {
                let (last, t) = before.or(self.prior)?;
                let elapsed = (now - t) as f64 * ms;
                let near = (last.x - current.x).abs() <= last.height * 0.55
                    && (last.y - current.y).abs() <= last.height * 0.42
                    && last.side == current.side;
                let continuing = self.prior.is_some_and(|(m, _)| m.near(last));
                let rise = current.progress - last.progress;
                if !near
                    || elapsed <= 0.
                    || elapsed > 70.
                    || !continuing && (last.progress >= 0.65 || rise < 1.5 / current.height)
                    || rise > 0.006 * elapsed + 2. / current.span
                {
                    return None;
                }
                if !continuing {
                    self.opening = Some((last, t));
                }
            }
            self.matched_rails = true;
            m = Some(current);
        } else {
            self.gray = None;
        }
        let found = m?;
        if let Some((last, _)) = self.prior.filter(|_| dt > 0. && dt <= 70.) {
            let weight = if self.vx == 0. && self.vy == 0. {
                1.
            } else {
                0.6
            };
            self.vx +=
                ((found.x - last.x).clamp(-0.06 * f.w(), 0.06 * f.w()) / dt - self.vx) * weight;
            self.vy +=
                ((found.y - last.y).clamp(-0.06 * f.h(), 0.06 * f.h()) / dt - self.vy) * weight;
        }
        if !self.matched_rails {
            self.capless = 0;
        }
        self.pan.capture(f, found.bounds);
        self.misses = 0;
        self.prior = Some((found, now));
        Some(found)
    }
}
fn rank(m: Meter, best: &mut Option<Meter>, second: &mut f64, strict: bool) {
    if let Some(prior) = *best {
        if !prior.near(m) {
            if strict {
                *second = 1.;
            } else {
                *second = second.max(prior.score.min(m.score));
            }
        }
        if m.score <= prior.score {
            return;
        }
    }
    *best = Some(m);
}
pub(super) fn viewport(v: &Value, f: &Image<'_>) -> Rect {
    let l = v["left"].as_f64().unwrap_or(0.);
    let t = v["top"].as_f64().unwrap_or(0.);
    Rect::new(
        l * f.w(),
        t * f.h(),
        (l + v["width"].as_f64().unwrap_or(1.)) * f.w(),
        (t + v["height"].as_f64().unwrap_or(1.)) * f.h(),
    )
    .clipped(f.viewport())
}
fn cap(f: &Image<'_>, b: Blob, step: usize, muted: bool) -> Option<Meter> {
    let radius = step - 1 + usize::from(muted);
    let (mut sx, mut sy, mut xx, mut yy, mut xy, mut n) = (0., 0., 0., 0., 0., 0.);
    for y in b.t.saturating_sub(radius)..=(b.b + radius).min(f.f.height - 1) {
        for x in b.l.saturating_sub(radius)..=(b.r + radius).min(f.f.width - 1) {
            let p = f.raw(x, y);
            if !p.colored(f.color, muted) || p.c() < 40 && 2 * p.g - p.r - p.b < 30 {
                continue;
            }
            let x = x as f64;
            let y = y as f64;
            sx += x;
            sy += y;
            xx += x * x;
            yy += y * y;
            xy += x * y;
            n += 1.;
        }
    }
    if n < 10. {
        return None;
    }
    sx /= n;
    sy /= n;
    xx = xx / n - sx * sx;
    yy = yy / n - sy * sy;
    xy = xy / n - sx * sy;
    let spread = ((xx - yy) * (xx - yy) + 4. * xy * xy).sqrt();
    if 3. * spread < xx + yy {
        return None;
    }
    let angle = 0.5 * (2. * xy).atan2(xx - yy);
    let tilt = -angle.tan();
    if !(0.3..=1.8).contains(&tilt.abs()) {
        return None;
    }
    let side = tilt.signum();
    let width = (6. * (xx + yy + spread)).sqrt() / f.bar();
    for delta in [0., -0.18, 0.18] {
        let d = delta * f.bar();
        if let Some(v) = shell::ribbon(
            f,
            sx + side * 0.69 * d,
            sy + d,
            side,
            f.bar(),
            d != 0. || !(0.75..=1.3).contains(&width),
            false,
        ) {
            return Some(v);
        }
    }
    None
}
fn wall(f: &Image<'_>, x: f64, y: f64, q: f64) -> bool {
    let bar = f.bar();
    let a = f.at(x + q * bar * 0.48, y);
    let b = f.at(x + q * bar * 0.72, y);
    (a.l() - b.l()).abs() > 12. || (a.c() - b.c()).abs() > 16
}
pub(super) fn shaft_top(f: &Image<'_>, x: f64, guess: f64) -> Option<f64> {
    let h = f.height();
    let bar = f.bar();
    let wall = |y, q| wall(f, x, y, q);
    let foot = (guess + h).round_ties_even() as i32;
    let radius = (bar * 0.5).ceil() as i32;
    let (mut end, mut support, mut top) = (-1, 0, None);
    for row in (foot - radius).max(0)..=(foot + radius).min(f.f.height as i32 - 1) {
        let y = row as f64;
        let p = f.at(x, y);
        if p.l() >= 148. && p.c() <= 45 && wall(y, -1.) && wall(y, 1.) {
            end = row;
            support += 1;
        } else if end >= 0 && row - end >= 2 {
            if support >= 4 && (end + 1) as f64 >= h {
                top = Some((end + 1) as f64 - h);
                break;
            }
            end = -1;
            support = 0;
        }
    }
    top
}
pub(super) fn shaft(f: &Image<'_>, x: f64, guess: f64, gray: bool) -> Option<Meter> {
    let h = f.height();
    let bar = f.bar();
    let wall = |y, q| wall(f, x, y, q);
    let y = shaft_top(f, x, guess)?;
    let first = (y + 0.08 * h).ceil() as usize;
    let last = (y + 0.90 * h).floor() as usize;
    if last < first + 11 {
        return None;
    }
    let inner = (bar * 0.30).max(2.);
    let mut hist = [0usize; 256];
    for j in (first..=last).step_by(2) {
        for q in [-0.8, 0.8] {
            let p = f.at(x + q * inner, j as f64);
            if p.c() < 28 && (50.0..=165.).contains(&p.l()) {
                hist[p.l().round_ties_even() as usize] += 1;
            }
        }
    }
    let threshold = (shell::shade(&hist, 54, 161)? + 37.).max(136.);
    let gap = (bar * 0.16).round_ties_even().max(2.) as usize;
    let (mut support, mut start, mut end, mut lit, mut best, mut top, mut bottom) =
        (0, 0, 0, 0, 0, 0, 0);
    let average = |y: f64| {
        let mut total = 0.;
        let mut neutral = 0;
        for q in [-1., -0.5, 0., 0.5, 1.] {
            let p = f.at(x + q * inner, y);
            total += p.l();
            if p.c() < 30 {
                neutral += 1;
            }
        }
        (total * 0.2, neutral)
    };
    for j in first..=last {
        let row = j as f64;
        if wall(row, -1.) && wall(row, 1.) {
            support += 1;
        }
        if [-0.48, 0.48, -0.72, 0.72].into_iter().all(|q| {
            let p = f.at(x + bar * q, row);
            p.l() >= 148. && p.c() < 40
        }) {
            continue;
        }
        let (l, n) = average(row);
        if n < 3 || l < threshold {
            continue;
        }
        if lit == 0 || j - end > gap {
            start = j;
            lit = 0;
        }
        end = j;
        lit += 1;
        if j as f64 >= y + 0.76 * h && lit >= 4 && lit > best {
            best = lit;
            top = start;
            bottom = end;
        }
    }
    let score = support as f64 / (last - first + 1) as f64;
    if score < if gray { 0.78 } else { 0.65 }
        || best < 4
        || (best as f64) < (bottom - top + 1) as f64 * 0.75
    {
        return None;
    }
    let mut edge = top as f64;
    if top > first {
        let a = average(edge - 1.).0;
        let b = average(edge).0;
        if a < threshold && b >= threshold && b - a >= 8. {
            edge += (threshold - a) / (b - a) - 0.5;
        }
    }
    let span = (last - first) as f64;
    Some(Meter {
        x,
        y,
        side: 0.,
        span,
        score,
        progress: ((last as f64 - edge) / span).clamp(0., 1.),
        foot: last as f64,
        bar,
        height: h,
        inferred: gray,
        verified: true,
        bounds: Rect::new(x - 0.75 * bar, y, x + 0.75 * bar, y + h).clipped(f.viewport()),
    })
}
