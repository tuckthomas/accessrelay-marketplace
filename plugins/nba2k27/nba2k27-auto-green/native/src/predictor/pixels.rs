use crate::Frame;
use serde_json::{Value, json};

#[derive(Clone, Copy, Debug, Default)]
pub(super) struct Rect {
    pub l: f64,
    pub t: f64,
    pub r: f64,
    pub b: f64,
}
impl Rect {
    pub fn new(l: f64, t: f64, r: f64, b: f64) -> Self {
        Self { l, t, r, b }
    }
    pub fn clipped(self, v: Self) -> Self {
        let c = Self::new(
            self.l.max(v.l),
            self.t.max(v.t),
            self.r.min(v.r),
            self.b.min(v.b),
        );
        if c.r > c.l && c.b > c.t { c } else { v }
    }
    pub fn shift(self, dx: f64, dy: f64, pad: f64) -> Self {
        let w = (self.r - self.l) * pad;
        let h = (self.b - self.t) * pad;
        Self::new(
            self.l + dx - w,
            self.t + dy - h,
            self.r + dx + w,
            self.b + dy + h,
        )
    }
    pub fn normalized(self, w: usize, h: usize) -> Value {
        let a = w as f64;
        let b = h as f64;
        json!({"left":self.l/a,"top":self.t/b,"width":(self.r-self.l)/a,"height":(self.b-self.t)/b})
    }
}
#[derive(Copy, Clone)]
pub(super) struct Color {
    pub hue: f64,
    pub tolerance: f64,
    pub arrow: bool,
}
impl Color {
    pub fn new(m: &Value) -> Self {
        let hue = Pixel {
            r: m["targetRed"].as_i64().unwrap_or(80) as i32,
            g: m["targetGreen"].as_i64().unwrap_or(210) as i32,
            b: m["targetBlue"].as_i64().unwrap_or(95) as i32,
        }
        .hue();
        Self {
            hue,
            tolerance: m["colorToleranceDegrees"].as_f64().unwrap_or(30.),
            arrow: m["shotMeterGraphic"] == "Arrow 2",
        }
    }
    pub fn is_green(self) -> bool {
        self.hue - self.tolerance >= 60. && self.hue + self.tolerance <= 180.
    }
    pub fn rules(self) -> Value {
        json!({"hueDegrees":self.hue,"toleranceDegrees":self.tolerance,"minimumPeak":100,"minimumChroma":40,"neutralFloor":148,"neutralChromaLimit":if self.arrow{24}else{22},"redFloor":115,"redMinusBlue":85,"greenMinusBlue":65,"redMinusGreenMin":0,"redMinusGreenMax":60})
    }
}
#[derive(Copy, Clone, Default)]
pub(super) struct Pixel {
    pub r: i32,
    pub g: i32,
    pub b: i32,
}
impl Pixel {
    fn from(raw: u32) -> Self {
        Self {
            r: ((raw >> 16) & 255) as i32,
            g: ((raw >> 8) & 255) as i32,
            b: (raw & 255) as i32,
        }
    }
    pub fn l(self) -> f64 {
        (77 * self.r + 150 * self.g + 29 * self.b) as f64 / 256.
    }
    pub fn hi(self) -> i32 {
        self.r.max(self.g).max(self.b)
    }
    pub fn lo(self) -> i32 {
        self.r.min(self.g).min(self.b)
    }
    pub fn c(self) -> i32 {
        self.hi() - self.lo()
    }
    fn hue(self) -> f64 {
        let d = self.c() as f64;
        if d == 0. {
            return 0.;
        }
        let h = if self.r == self.hi() {
            (self.g - self.b) as f64 / d
        } else if self.g == self.hi() {
            2. + (self.b - self.r) as f64 / d
        } else {
            4. + (self.r - self.g) as f64 / d
        };
        if h < 0. { 360. + 60. * h } else { 60. * h }
    }
    pub fn colored(self, s: Color, muted: bool) -> bool {
        if self.hi() < 100 || self.c() < if muted { 18 } else { 40 } {
            return false;
        }
        let d = (self.hue() - s.hue).abs();
        d.min(360. - d) <= s.tolerance
    }
    pub fn white(self, arrow: bool) -> bool {
        self.lo() >= 148 && self.c() < if arrow { 24 } else { 22 }
    }
    pub fn gold(self) -> bool {
        self.r >= 115
            && self.r - self.b >= 85
            && self.g - self.b >= 65
            && (0..=60).contains(&(self.r - self.g))
    }
}
/// AVX2 rejects only mathematically impossible green candidates. Every
/// surviving hue is still checked by Pixel::colored, including equality at
/// the sector boundaries. Neutral brightness and chroma are exact integers.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn vector_seeds(
    pixels: &[u8],
    row: &mut [u64],
    color: Color,
    step: usize,
    count: usize,
    gray: bool,
) {
    use std::arch::x86_64::*;
    let channel = _mm256_set1_epi32(255);
    let minimum = _mm256_set1_epi32(if gray { 147 } else { 99 });
    let diff = _mm256_set1_epi32(if gray {
        if color.arrow { 24 } else { 22 }
    } else {
        39
    });
    let lanes = match step {
        1 => 255,
        2 => 85,
        3 => 73,
        4 => 17,
        _ => unreachable!(),
    };
    let mut i = 0;
    while i * step * 4 + 32 <= pixels.len() {
        // SAFETY: the loop condition requires all 32 bytes, even for
        // decimation. No vector load crosses into padding or the next row.
        let v = unsafe { _mm256_loadu_si256(pixels.as_ptr().add(i * step * 4).cast()) };
        let r = _mm256_and_si256(_mm256_srli_epi32::<16>(v), channel);
        let g = _mm256_and_si256(_mm256_srli_epi32::<8>(v), channel);
        let b = _mm256_and_si256(v, channel);
        let hi = _mm256_max_epi32(r, b);
        let lo = _mm256_min_epi32(r, b);
        let possible = if gray {
            let floor = _mm256_min_epi32(g, lo);
            let range = _mm256_sub_epi32(_mm256_max_epi32(g, hi), floor);
            _mm256_and_si256(
                _mm256_cmpgt_epi32(floor, minimum),
                _mm256_cmpgt_epi32(diff, range),
            )
        } else {
            _mm256_andnot_si256(
                _mm256_cmpgt_epi32(hi, g),
                _mm256_and_si256(
                    _mm256_cmpgt_epi32(g, minimum),
                    _mm256_cmpgt_epi32(_mm256_sub_epi32(g, lo), diff),
                ),
            )
        };
        let mut bits = _mm256_movemask_ps(_mm256_castsi256_ps(possible)) as u32 & lanes;
        while bits != 0 {
            let lane = bits.trailing_zeros() as usize;
            bits &= bits - 1;
            let pos = i + lane / step;
            let k = 4 * (i * step + lane);
            if gray
                || Pixel::from(u32::from_le_bytes(pixels[k..k + 4].try_into().unwrap()))
                    .colored(color, false)
            {
                row[pos / 64] |= 1 << (pos % 64);
            }
        }
        i += 8usize.div_ceil(step);
    }
    while i < count {
        let k = 4 * i * step;
        let p = Pixel::from(u32::from_le_bytes(pixels[k..k + 4].try_into().unwrap()));
        if if gray {
            p.white(color.arrow)
        } else {
            p.colored(color, false)
        } {
            row[i / 64] |= 1 << (i % 64);
        }
        i += 1;
    }
}
pub(super) struct Image<'a> {
    pub f: &'a Frame<'a>,
    pub color: Color,
    pub scale: f64,
}
impl<'a> Image<'a> {
    pub fn new(f: &'a Frame<'a>, color: Color) -> Self {
        Self {
            f,
            color,
            scale: (f.width as f64 / 2560.).min(f.height as f64 / 1440.),
        }
    }
    pub fn w(&self) -> f64 {
        self.f.width as f64
    }
    pub fn h(&self) -> f64 {
        self.f.height as f64
    }
    pub fn span(&self) -> f64 {
        self.scale * 171.
    }
    pub fn height(&self) -> f64 {
        self.scale * if self.color.arrow { 420. } else { 174.8 }
    }
    pub fn bar(&self) -> f64 {
        self.scale * if self.color.arrow { 74. } else { 17.5 }
    }
    pub fn viewport(&self) -> Rect {
        Rect::new(0., 0., self.w(), self.h())
    }
    #[inline]
    pub fn raw(&self, x: usize, y: usize) -> Pixel {
        Pixel::from(self.f.pixel(x, y))
    }
    #[inline]
    pub fn at(&self, x: f64, y: f64) -> Pixel {
        self.raw(
            (x.round_ties_even() as usize).min(self.f.width - 1),
            (y.round_ties_even() as usize).min(self.f.height - 1),
        )
    }
    #[inline]
    pub fn flags(&self, x: usize, y: usize) -> u32 {
        (self.f.mask[y * self.f.width.div_ceil(8) + (x >> 3)] >> ((x & 7) * 4)) & 15
    }
    #[inline]
    pub fn seed(&self, x: usize, y: usize, neutral: bool) -> bool {
        if !self.f.mask.is_empty() {
            let bits = self.flags(x, y);
            if neutral {
                return bits & 2 != 0;
            }
            if bits & 8 == 0 {
                return bits & 1 != 0;
            }
        }
        let p = self.raw(x, y);
        if neutral {
            p.white(self.color.arrow)
        } else {
            p.colored(self.color, false)
        }
    }
    /// A row of sampled positions, one bit per site. The sparse classifier
    /// reads only packed mask words except at a shader hue boundary.
    pub fn seeds(
        &self,
        row: &mut [u64],
        left: usize,
        y: usize,
        count: usize,
        step: usize,
        gray: bool,
    ) {
        row.fill(0);
        if count == 0 {
            return;
        }
        let right = left + (count - 1) * step;
        debug_assert!(right < self.f.width && y < self.f.height);
        if !self.f.mask.is_empty() {
            let pitch = self.f.width.div_ceil(8);
            let mask = &self.f.mask[y * pitch..(y + 1) * pitch];
            let relevant = if gray { 0x22222222 } else { 0x99999999 };
            for word in left / 8..=right / 8 {
                let raw = mask[word];
                let mut flags = raw & relevant;
                while flags != 0 {
                    let lane = flags.trailing_zeros() as usize / 4;
                    flags &= !(15 << (lane * 4));
                    let x = word * 8 + lane;
                    if x < left || x > right || !(x - left).is_multiple_of(step) {
                        continue;
                    }
                    let i = (x - left) / step;
                    if gray
                        || raw >> (lane * 4) & 8 == 0
                        || self.raw(x, y).colored(self.color, false)
                    {
                        row[i / 64] |= 1 << (i % 64);
                    }
                }
            }
            return;
        }
        #[cfg(target_arch = "x86_64")]
        if (1..=4).contains(&step)
            && count >= 8
            && std::is_x86_feature_detected!("avx2")
            && (gray || self.color.is_green())
        {
            let start = y * self.f.stride + 4 * left;
            let pixels = &self.f.pixels[start..start + 4 * (right + 1 - left)];
            // SAFETY: runtime dispatch verifies AVX2 and pixels is an exact,
            // bounds-checked slice of this source row, including the tail.
            unsafe {
                vector_seeds(pixels, row, self.color, step, count, gray);
            }
            return;
        }
        for i in 0..count {
            if self.seed(left + i * step, y, gray) {
                row[i / 64] |= 1 << (i % 64);
            }
        }
    }
    pub fn bilinear(&self, x: f64, y: f64) -> f64 {
        let x = x.clamp(0., self.w() - 1.);
        let y = y.clamp(0., self.h() - 1.);
        let x0 = x as usize;
        let y0 = y as usize;
        let u = x - x0 as f64;
        let v = y - y0 as f64;
        let x1 = (x0 + 1).min(self.f.width - 1);
        let y1 = (y0 + 1).min(self.f.height - 1);
        let a = self.raw(x0, y0).l() * (1. - u) + self.raw(x1, y0).l() * u;
        let b = self.raw(x0, y1).l() * (1. - u) + self.raw(x1, y1).l() * u;
        a * (1. - v) + b * v
    }
    pub fn queue(&self, x: f64, y: f64) {
        if !self.f.mask.is_empty() {
            let w = if self.color.arrow {
                self.bar()
            } else {
                self.height() * 0.48
            };
            self.f.queue(
                (x - w).floor() as i32,
                (y - self.bar()).floor() as i32,
                (x + w).ceil() as i32,
                (y + self.height() * 1.28).ceil() as i32,
            );
        }
    }
    pub fn bars(&self, found: &mut Vec<(f64, f64)>) {
        found.clear();
        let mut widths = [0usize; 12];
        let dx = (self.f.height / 144).max(2);
        let dy = (self.f.height / 480).max(1);
        let max_thickness = (self.f.height / 108).max(2);
        let min_thickness = (self.f.height / 360).max(1);
        let offset = max_thickness + 3;
        let gold = |x: usize, y: usize| {
            if self.f.mask.is_empty() {
                self.raw(x, y).gold()
            } else {
                self.flags(x, y) & 4 != 0
            }
        };
        for y in (offset.max(self.f.height / 3)..self.f.height.saturating_sub(offset)).step_by(dy) {
            let mut start = None;
            for x in (0..self.f.width + dx).step_by(dx) {
                if x < self.f.width && gold(x, y) {
                    if start.is_none() {
                        start = Some(x);
                    }
                    continue;
                }
                let Some(first) = start.take() else { continue };
                let len = x - first;
                let mid = first + (len - dx) / 2;
                if (len as f64) < self.h() * 0.055 || len as f64 > self.h() * 0.21 || !gold(mid, y)
                {
                    continue;
                }
                // Gold clothing and painted floors can exhaust the candidate
                // limit before the scan reaches the player. Check both long
                // edges before counting a strip. Chroma subsampling can move
                // either edge by two adjacent rows, even on a static bar.
                let mut top = y;
                let mut bottom = y;
                while y - top < max_thickness && gold(mid, top - 1) {
                    top -= 1;
                }
                while bottom - top < max_thickness && gold(mid, bottom + 1) {
                    bottom += 1;
                }
                let thickness = bottom - top + 1;
                if !(min_thickness..=max_thickness).contains(&thickness) {
                    continue;
                }
                let tolerance = ((thickness - 1) / 2).min(2).min(self.f.height / 640);
                let mut misses = 0;
                for index in 0..9 {
                    let col = mid + index * 3 * len / 32 - 3 * len / 8;
                    if col >= self.f.width
                        || !gold(col, y)
                        || !gold(col, top + tolerance)
                        || !gold(col, bottom - tolerance)
                        || gold(col, top - tolerance - 1)
                        || gold(col, bottom + tolerance + 1)
                    {
                        misses += 1;
                        if misses > 1 {
                            break;
                        }
                    }
                }
                if misses > 1 {
                    continue;
                }
                let center = (
                    mid as f64 / self.w(),
                    (top + bottom) as f64 * 0.5 / self.h(),
                );
                // This loop is inside the downsampled frame scan. Never allocate closures per pixel.
                let mut same = None;
                for (i, p) in found.iter().enumerate() {
                    if (p.0 - center.0).abs() <= 0.055 && (p.1 - center.1).abs() <= 0.018 {
                        same = Some(i);
                        break;
                    }
                }
                if let Some(i) = same {
                    // A chroma fringe may cover only one end of a bar. Keep
                    // the midpoint of the longest supported row.
                    if len > widths[i] {
                        widths[i] = len;
                        found[i] = center;
                    }
                } else {
                    widths[found.len()] = len;
                    found.push(center);
                    if found.len() == widths.len() {
                        return;
                    }
                }
            }
        }
    }
}
#[derive(Clone, Copy, Default, Debug)]
pub(super) struct Meter {
    pub x: f64,
    pub y: f64,
    pub side: f64,
    pub span: f64,
    pub score: f64,
    pub progress: f64,
    pub foot: f64,
    pub bar: f64,
    pub height: f64,
    pub inferred: bool,
    pub verified: bool,
    pub bounds: Rect,
}
impl Meter {
    pub fn curve(
        im: &Image<'_>,
        x: f64,
        y: f64,
        side: f64,
        foot: f64,
        progress: f64,
        score: f64,
    ) -> Self {
        let h = im.height();
        let b = im.bar();
        let bounds = Rect::new(
            x - if side < 0. { 0.27 } else { 0.10 } * h - b,
            y - b,
            x + if side > 0. { 0.27 } else { 0.10 } * h + b,
            y + h + b,
        )
        .clipped(im.viewport());
        Self {
            x,
            y,
            side,
            span: im.span(),
            score,
            progress,
            foot,
            bar: b,
            height: h,
            inferred: false,
            verified: false,
            bounds,
        }
    }
    pub fn near(self, other: Self) -> bool {
        let r = 0.75 * self.bar.min(other.bar);
        (self.x - other.x).abs() <= r && (self.y - other.y).abs() <= r && self.side == other.side
    }
    pub fn ratio(self, im: &Image<'_>) -> Option<f64> {
        if self.side == 0. {
            return None;
        }
        let s = im.scale;
        let t = 1. / (1. + 0.69f64.powi(2)).sqrt();
        let r = 15. * s;
        let mut n = 0;
        let mut green = 0;
        for y in (self.y - r).floor() as usize..=((self.y + r).ceil() as usize).min(im.f.height - 1)
        {
            for x in
                (self.x - r).floor() as usize..=((self.x + r).ceil() as usize).min(im.f.width - 1)
            {
                let dx = x as f64 - self.x;
                let dy = y as f64 - self.y;
                let along = (dy + self.side * 0.69 * dx) * t;
                if ((dx - self.side * 0.69 * dy) * t).abs() > 11.5 * s
                    || along < -9.5 * s
                    || along > 11.5 * s
                {
                    continue;
                }
                n += 1;
                if im.seed(x, y, false) {
                    green += 1;
                }
            }
        }
        (n > 0).then_some(green as f64 / n as f64)
    }
}
