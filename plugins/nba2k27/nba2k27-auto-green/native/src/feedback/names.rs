//! Name image matching. Persist only packed letter/outline bits in the profile's
//! existing name image format. Pixel scans use the classified mask when available.
use super::ocr::Crop;
use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use sha2::{Digest, Sha256};
use std::path::{Path, PathBuf};
use unicode_normalization::UnicodeNormalization;

pub(crate) trait TextLine {
    fn line(&self) -> &str;
    fn confidence(&self) -> f64;
    fn bounds(&self) -> Crop;
}
impl TextLine for Value {
    fn line(&self) -> &str {
        s(self, "text")
    }
    fn confidence(&self) -> f64 {
        n(self, "confidence")
    }
    fn bounds(&self) -> Crop {
        Crop::read(&self["bounds"])
    }
}
impl TextLine for crate::live_v3::Line {
    fn line(&self) -> &str {
        self.text.read().unwrap_or_default()
    }
    fn confidence(&self) -> f64 {
        self.confidence
    }
    fn bounds(&self) -> Crop {
        let r = self.bounds;
        Crop {
            l: r.left,
            t: r.top,
            w: r.width,
            h: r.height,
        }
    }
}
fn path(init: &Value) -> Option<PathBuf> {
    let name = &init["label"];
    let text = s(name, "text");
    let dir = s(init, "directory");
    if text.trim().is_empty() || dir.is_empty() {
        return None;
    }
    let category = if b(name, "isLastName") { "last" } else { "tag" };
    let hash = Sha256::digest(format!("{category}\n{text}").as_bytes());
    Some(
        Path::new(dir)
            .join("NameImages")
            .join(format!("{}.name", &format!("{hash:x}")[..32])),
    )
}
fn resembles(name: &Value, text: &str) -> bool {
    let normalize = |value: &str| value.trim().nfc().collect::<String>();
    let actual = normalize(text);
    let expected = normalize(s(name, "text"));
    if expected.is_empty() {
        return false;
    }
    let contains = |actual: &str, expected: &str| {
        actual.match_indices(expected).any(|(i, v)| {
            !actual[..i]
                .chars()
                .next_back()
                .is_some_and(char::is_alphanumeric)
                && !actual[i + v.len()..]
                    .chars()
                    .next()
                    .is_some_and(char::is_alphanumeric)
        })
    };
    if !b(name, "isLastName") {
        return contains(&actual, &expected);
    }
    let fold = |c: char| match c.to_uppercase().next().unwrap_or(c) {
        'L' | '1' | '|' => 'I',
        c => c,
    };
    let mut expected = expected
        .chars()
        .filter(|v| !v.is_whitespace())
        .map(fold)
        .collect::<Vec<_>>();
    let chars = actual
        .trim_start_matches(['*', '?', ' '])
        .chars()
        .collect::<Vec<_>>();
    let positions = chars
        .iter()
        .enumerate()
        .filter(|(_, c)| !c.is_whitespace())
        .map(|(j, c)| (j, fold(*c)))
        .collect::<Vec<_>>();
    // OCR can join spaces in a last name. Check word boundaries in the
    // unmodified line so an adjacent badge does not become part of it.
    if positions.windows(expected.len()).any(|window| {
        let first = window[0].0;
        let last = window[window.len() - 1].0 + 1;
        (first == 0 || !chars[first - 1].is_alphanumeric())
            && (last == chars.len() || !chars[last].is_alphanumeric())
            && window.iter().map(|c| c.1).eq(expected.iter().copied())
    }) {
        return true;
    }
    let mut seen = positions.into_iter().map(|c| c.1).collect::<Vec<_>>();
    seen.dedup();
    expected.dedup();
    expected.len() > 2 && seen == expected
}
fn colors(f: &Frame<'_>, x: usize, y: usize) -> (u8, u8) {
    let [b, g, r, _] = f.pixel(x, y).to_le_bytes();
    (b.min(g).min(r), b.max(g).max(r))
}
fn white(f: &Frame<'_>, x: usize, y: usize) -> bool {
    if !f.mask.is_empty() {
        return f.mask[y * f.width.div_ceil(8) + x / 8] & (2 << (4 * (x % 8))) != 0;
    }
    let (lo, hi) = colors(f, x, y);
    lo >= 148 && hi - lo < 22
}
struct Stencil {
    w: usize,
    h: usize,
    frame: usize,
    marks: Vec<u8>,
}
impl Stencil {
    fn decode(bytes: &[u8]) -> Option<Self> {
        if bytes.len() < 10 || &bytes[..4] != b"NRN1" {
            return None;
        }
        let word = |at: usize| u16::from_le_bytes([bytes[at], bytes[at + 1]]) as usize;
        let (w, h, frame) = (word(4), word(6), word(8));
        if !(8..=1024).contains(&w)
            || !(5..=160).contains(&h)
            || frame < 360
            || bytes.len() != 10 + (w * h).div_ceil(4)
        {
            return None;
        }
        let marks: Vec<_> = (0..w * h)
            .map(|i| (bytes[10 + i / 4] >> (i % 4 * 2)) & 3)
            .collect();
        if !marks.contains(&1) || !marks.contains(&2) || marks.contains(&3) {
            return None;
        }
        Some(Self { w, h, frame, marks })
    }
    fn encode(&self) -> Vec<u8> {
        let mut bytes = b"NRN1".to_vec();
        for val in [self.w, self.h, self.frame] {
            bytes.extend_from_slice(&(val as u16).to_le_bytes());
        }
        for chunk in self.marks.chunks(4) {
            bytes.push(
                chunk
                    .iter()
                    .enumerate()
                    .fold(0, |packed, (idx, mark)| packed | (mark << (2 * idx))),
            );
        }
        bytes
    }
    fn cut(f: &Frame<'_>, area: Crop, height: usize) -> Option<Self> {
        let width = area.w * f.width as f64;
        let tall = area.h * f.height as f64;
        let x = area.l * f.width as f64;
        let y = area.t * f.height as f64;
        let left = (x - tall * 0.25) as usize;
        let top = (y - tall * 0.30) as usize;
        let w = ((x + width + tall * 0.35).ceil() as usize)
            .min(f.width)
            .checked_sub(left)?;
        let h = ((y + tall * 1.30).ceil() as usize)
            .min(f.height)
            .checked_sub(top)?;
        if !(12..=1024).contains(&w) || !(8..=160).contains(&h) || !(360..=16384).contains(&height)
        {
            return None;
        }
        let colors: Vec<_> = (0..w * h)
            .map(|i| colors(f, i % w + left, i / w + top))
            .collect();
        let mut bright: Vec<_> = colors
            .iter()
            .map(|&(lo, hi)| lo >= 148 && hi - lo < 22)
            .collect();
        let mut parts = Vec::new();
        let mut queue = Vec::new();
        for start in 0..w * h {
            if !bright[start] {
                continue;
            }
            queue.clear();
            queue.push(start);
            bright[start] = false;
            let (mut head, mut edge, mut light) = (0, false, 0usize);
            while head < queue.len() {
                let p = queue[head];
                head += 1;
                let x = p % w;
                let y = p / w;
                edge |= x == 0 || x + 1 == w || y == 0 || y + 1 == h;
                light += colors[p].0 as usize;
                for (inside, idx) in [
                    (x > 0, p.wrapping_sub(1)),
                    (x + 1 < w, p + 1),
                    (y > 0, p.wrapping_sub(w)),
                    (y + 1 < h, p + w),
                ] {
                    if inside && bright[idx] {
                        bright[idx] = false;
                        queue.push(idx);
                    }
                }
            }
            if !edge && queue.len() >= 4 {
                parts.push((queue.clone(), light as f64 / queue.len() as f64));
            }
        }
        parts.sort_by_key(|v| std::cmp::Reverse(v.0.len()));
        let light = parts
            .iter()
            .take((parts.len() / 2).max(1))
            .map(|v| v.1)
            .reduce(f64::max)?;
        let mut marks = vec![0; w * h];
        let mut letters = 0;
        for (indices, mean) in parts {
            if mean >= light - 22.0 {
                letters += indices.len();
                for index in indices {
                    marks[index] = 1;
                }
            }
        }
        let reach = (tall / 12.0).round_ties_even().max(1.0) as usize;
        let (mut around, mut outline) = (0, 0);
        let (mut l, mut t, mut r, mut z) = (w, h, 0, 0);
        for p in 0..w * h {
            let (x, y) = (p % w, p / w);
            if marks[p] != 1 {
                let nearby = (y.saturating_sub(reach)..=(y + reach).min(h - 1)).any(|row| {
                    marks[row * w + x.saturating_sub(reach)..=row * w + (x + reach).min(w - 1)]
                        .contains(&1)
                });
                if !nearby {
                    continue;
                }
                around += 1;
                if colors[p].1 >= 110 {
                    continue;
                }
                marks[p] = 2;
                outline += 1;
            }
            l = l.min(x);
            r = r.max(x);
            t = t.min(y);
            z = z.max(y);
        }
        if letters < 40 || outline < 40 || outline * 100 < around * 45 || letters * 10 > w * h * 6 {
            return None;
        }
        if ((r + 1 - l) as f64) < width * 0.75 || ((z + 1 - t) as f64) < tall * 0.4 {
            return None;
        }
        let mut kept = Vec::new();
        for row in t..=z {
            kept.extend_from_slice(&marks[row * w + l..=row * w + r]);
        }
        Some(Self {
            w: r - l + 1,
            h: z - t + 1,
            frame: height,
            marks: kept,
        })
    }
    fn level(&self, scale: f64) -> Option<Level> {
        let w = (self.w as f64 * scale).round_ties_even() as usize;
        let h = (self.h as f64 * scale).round_ties_even() as usize;
        if !(12..=1024).contains(&w) || !(5..=160).contains(&h) {
            return None;
        }
        let mut marks = vec![0; w * h];
        for y in 0..h {
            let top = (y * self.h) as f64 / h as f64;
            let bottom = ((y + 1) * self.h) as f64 / h as f64;
            for x in 0..w {
                let left = (x * self.w) as f64 / w as f64;
                let right = ((x + 1) * self.w) as f64 / w as f64;
                let mut areas = [0.0_f64; 3];
                for row in top as usize..(bottom.ceil() as usize).min(self.h) {
                    let dy = bottom.min((row + 1) as f64) - top.max(row as f64);
                    for col in left as usize..(right.ceil() as usize).min(self.w) {
                        areas[self.marks[row * self.w + col] as usize] +=
                            dy * (right.min((col + 1) as f64) - left.max(col as f64));
                    }
                }
                let total = (bottom - top) * (right - left);
                marks[y * w + x] = if areas[1] >= 0.7 * total {
                    1
                } else if areas[2] >= 0.5 * total && areas[1] < 0.25 * total {
                    2
                } else {
                    0
                };
            }
        }
        Level::new(w, h, marks, scale)
    }
    fn levels(&self, height: usize) -> Vec<Level> {
        let factor = 1.0 + (0.4 * self.h as f64 / self.w as f64).clamp(0.02, 0.07);
        let mut size = 0.5;
        let mut levels = Vec::new();
        while size <= 1.75 {
            if let Some(level) = self.level(size * height as f64 / self.frame as f64) {
                levels.push(level);
            }
            size *= factor;
        }
        levels
    }
}
#[derive(Default)]
struct Area {
    x: usize,
    y: usize,
    r: usize,
    z: usize,
    stride: usize,
    bits: Vec<u64>,
}
impl Area {
    fn read(&mut self, f: &Frame<'_>, x: usize, y: usize, r: usize, z: usize) {
        self.x = x.min(f.width);
        self.y = y.min(f.height);
        self.r = r.min(f.width);
        self.z = z.min(f.height);
        self.stride = self.r.saturating_sub(self.x).div_ceil(64) + 1;
        self.bits.clear();
        self.bits
            .resize(self.stride * self.z.saturating_sub(self.y), 0);
        for row in self.y..self.z {
            let offset = (row - self.y) * self.stride;
            for col in self.x..self.r {
                if white(f, col, row) {
                    let k = col - self.x;
                    self.bits[offset + k / 64] |= 1 << (k % 64);
                }
            }
        }
    }
    fn bits(&self, x: usize, y: usize) -> u64 {
        let x = x - self.x;
        let offset = (y - self.y) * self.stride + x / 64;
        match x % 64 {
            0 => self.bits[offset],
            k => (self.bits[offset] >> k) | (self.bits[offset + 1] << (64 - k)),
        }
    }
}
struct Level {
    w: usize,
    h: usize,
    scale: f64,
    pairs: Vec<(u64, u64)>,
    counts: (f64, f64),
    points: [(usize, usize); 30],
}
#[derive(Clone, Copy)]
struct Hit {
    x: usize,
    y: usize,
    w: usize,
    h: usize,
    score: f64,
    rival: f64,
    level: usize,
}
impl Hit {
    fn center(self) -> (f64, f64) {
        (
            self.x as f64 + self.w as f64 * 0.5,
            self.y as f64 + self.h as f64 * 0.5,
        )
    }
    fn bounds(self, f: &Frame<'_>) -> (f64, f64, f64, f64, f64) {
        (
            self.x as f64 / f.width as f64,
            self.y as f64 / f.height as f64,
            self.w as f64 / f.width as f64,
            self.h as f64 / f.height as f64,
            self.score,
        )
    }
    // Count nearby sizes and subpixel shifts as one label. A separate label
    // must lose by a clear margin even if it was found at the same scale.
    fn consider(mut self, mut other: Self) -> Self {
        if other.score > self.score {
            std::mem::swap(&mut self, &mut other);
        }
        let (x, y) = self.center();
        let (ox, oy) = other.center();
        if (x - ox).abs() >= self.w as f64 * 0.5 || (y - oy).abs() >= self.h as f64 {
            self.rival = self.rival.max(other.score);
        } else {
            self.rival = self.rival.max(other.rival);
        }
        self
    }
    fn clear(self, threshold: f64) -> bool {
        self.score >= threshold && self.score - self.rival >= 0.15
    }
}
impl Level {
    fn new(w: usize, h: usize, marks: Vec<u8>, scale: f64) -> Option<Self> {
        let pitch = w.div_ceil(64);
        let mut pairs = vec![(0, 0); pitch * h];
        let mut letters = Vec::new();
        let mut outlines = Vec::new();
        let mut inner = Vec::new();
        for x in 0..w {
            for y in 0..h {
                let idx = y * w + x;
                let pixel = &mut pairs[y * pitch + x / 64];
                match marks[idx] {
                    1 => {
                        letters.push((x, y));
                        pixel.0 |= 1 << (x % 64);
                        if x > 0
                            && x + 1 < w
                            && y > 0
                            && y + 1 < h
                            && [idx - 1, idx + 1, idx - w, idx + w]
                                .iter()
                                .all(|&i| marks[i] == 1)
                        {
                            inner.push((x, y));
                        }
                    }
                    2 => {
                        outlines.push((x, y));
                        pixel.1 |= 1 << (x % 64);
                    }
                    _ => (),
                }
            }
        }
        if letters.len() < 30 || outlines.len() < 20 {
            return None;
        }
        let counts = (letters.len() as f64, outlines.len() as f64);
        let points = std::array::from_fn(|j| {
            let points = if j >= 15 {
                &outlines
            } else if inner.len() >= 30 {
                &inner
            } else {
                &letters
            };
            points[(2 * (j % 15) + 1) * points.len() / 30]
        });
        Some(Self {
            w,
            h,
            scale,
            pairs,
            counts,
            points,
        })
    }
    fn score(&self, area: &Area, x: usize, y: usize) -> f64 {
        if x < area.x || y < area.y || x + self.w > area.r || y + self.h > area.z {
            return -1.0;
        }
        let (mut a, mut b) = (0, 0);
        let pitch = self.w.div_ceil(64);
        for (idx, &(white, dark)) in self.pairs.iter().enumerate() {
            let bits = area.bits(x + idx % pitch * 64, y + idx / pitch);
            a += (bits & white).count_ones();
            b += (bits & dark).count_ones();
        }
        a as f64 / self.counts.0 - b as f64 / self.counts.1
    }
    fn search(&self, area: &Area, level: usize, step: usize) -> Option<Hit> {
        self.search_range(area, level, step, (area.x, area.y, area.r, area.z))
    }
    fn near(
        &self,
        area: &Area,
        level: usize,
        x: f64,
        y: f64,
        across: f64,
        down: f64,
    ) -> Option<Hit> {
        let left = x - self.w as f64 * 0.5;
        let top = y - self.h as f64 * 0.5;
        self.search_range(
            area,
            level,
            1,
            (
                (left - across) as usize,
                (top - down) as usize,
                (left + across) as usize,
                (top + down) as usize,
            ),
        )
    }
    fn search_range(
        &self,
        area: &Area,
        level: usize,
        step: usize,
        (left, top, right, bottom): (usize, usize, usize, usize),
    ) -> Option<Hit> {
        if area.x + self.w > area.r || area.y + self.h > area.z {
            return None;
        }
        let right = right.min(area.r - self.w);
        let bottom = bottom.min(area.z - self.h);
        let mut best: Option<Hit> = None;
        for y in (top.max(area.y)..=bottom).step_by(step) {
            for x in (left.max(area.x)..=right).step_by(64) {
                let (mut a, mut b, mut c, mut d, mut drop) = (0u64, 0u64, 0u64, 0u64, 0u64);
                for (j, &(dx, dy)) in self.points.iter().enumerate() {
                    let mut miss = area.bits(x + dx, y + dy);
                    if j < 15 {
                        miss = !miss;
                    }
                    let c1 = a & miss;
                    a ^= miss;
                    let c2 = b & c1;
                    b ^= c1;
                    let c3 = c & c2;
                    c ^= c2;
                    d ^= c3;
                    drop |= d & (c | b & a);
                    if drop == u64::MAX {
                        break;
                    }
                }
                let mut possible = !drop;
                if right - x < 63 {
                    possible &= (1u64 << (right - x + 1)) - 1;
                }
                while possible != 0 {
                    let col = x + possible.trailing_zeros() as usize;
                    possible &= possible - 1;
                    let score = self.score(area, col, y);
                    let hit = Hit {
                        x: col,
                        y,
                        w: self.w,
                        h: self.h,
                        score,
                        rival: -1.,
                        level,
                    };
                    best = Some(best.map_or(hit, |old| old.consider(hit)));
                }
            }
        }
        let mut hit = best?;
        for _ in 0..6 {
            let start = hit;
            for dy in start.y.saturating_sub(1)..=start.y + 1 {
                for dx in start.x.saturating_sub(1)..=start.x + 1 {
                    let score = self.score(area, dx, dy);
                    if score > hit.score {
                        hit = Hit {
                            x: dx,
                            y: dy,
                            score,
                            ..hit
                        };
                    }
                }
            }
            if hit.score == start.score {
                break;
            }
        }
        Some(hit)
    }
}

pub(super) struct Reader {
    label: Value,
    path: Option<PathBuf>,
    candidate: Option<Stencil>,
    missed: u32,
}
fn share(state: &mut Value, image: Option<&Stencil>) {
    let encoded = image.map(|v| STANDARD.encode(v.encode()));
    state["stencil"] = json!(encoded);
    state["sourceHeight"] = json!(image.map(|v| v.frame));
    state["missedNames"] = json!(0);
    state["imageRevision"] = json!(i(&state, "imageRevision").wrapping_add(1));
}
impl Reader {
    pub fn new(init: &Value, store: &Evidence) -> Self {
        let label = init["label"].clone();
        let file = path(init);
        let hz = tick_freq(init);
        let key = json!(file);
        let changed = if let Ok(mut state) = store.lock() {
            state["hz"] = json!(hz);
            state["label"] != label || state["imagePath"] != key
        } else {
            false
        };
        if changed {
            let image = file
                .as_ref()
                .filter(|p| p.metadata().is_ok_and(|m| m.len() < 65536))
                .and_then(|p| std::fs::read(p).ok())
                .and_then(|bytes| Stencil::decode(&bytes));
            if let Ok(mut state) = store.lock() {
                if state["label"] != label || state["imagePath"] != key {
                    state["label"] = label.clone();
                    state["imagePath"] = key;
                    state["bar"] = Value::Null;
                    share(&mut state, image.as_ref());
                }
            }
        }
        Self {
            label,
            path: file,
            candidate: None,
            missed: 0,
        }
    }
    pub fn waiting(&self) -> bool {
        self.candidate.is_some()
    }
    pub fn needs(&self, store: &Evidence) -> bool {
        !s(&self.label, "text").is_empty()
            && store.lock().is_ok_and(|v| {
                v["stencil"].is_null()
                    || i(&v, "missedNames") >= 250
                    || n(&v, "frameHeight") > n(&v, "sourceHeight") * 1.2
            })
    }
    pub fn offer(
        &mut self,
        f: &Frame<'_>,
        regions: &[impl TextLine],
        crop: Crop,
        store: &Evidence,
    ) -> bool {
        if s(&self.label, "text").is_empty() || crop.h <= 0.0 {
            return false;
        }
        let height = store
            .lock()
            .ok()
            .and_then(|v| v["frameHeight"].as_u64())
            .map(|v| v as usize)
            .unwrap_or_else(|| (f.height as f64 / crop.h).round_ties_even() as usize);
        let mut cut = None;
        for r in regions
            .iter()
            .filter(|r| r.confidence() >= 0.65 && resembles(&self.label, r.line()))
            .take(4)
        {
            let mut area = r.bounds();
            let extra = r
                .line()
                .trim()
                .chars()
                .count()
                .saturating_sub(s(&self.label, "text").chars().count());
            if extra > 0 {
                let left =
                    area.w * extra as f64 / (extra + s(&self.label, "text").chars().count()) as f64;
                area.l += left;
                area.w -= left;
            }
            if let Some(image) = Stencil::cut(f, area, height) {
                if cut.is_some() {
                    return false;
                }
                cut = Some((image, area));
            }
        }
        let Some((cut, area)) = cut else {
            self.missed += 1;
            if self.missed > 2 {
                self.candidate = None;
            }
            return false;
        };
        self.missed = 0;
        let Some(earlier) = self.candidate.replace(cut) else {
            return false;
        };
        let mut near = Area::default();
        let x = area.l * f.width as f64;
        let y = area.t * f.height as f64;
        let h = area.h * f.height as f64;
        near.read(
            f,
            (x - 2.0 * h) as usize,
            (y - h) as usize,
            (x + area.w * f.width as f64 + 2.0 * h) as usize,
            (y + 2.0 * h) as usize,
        );
        if !earlier
            .levels(height)
            .iter()
            .any(|v| v.search(&near, 0, 1).is_some_and(|h| h.score >= 0.5))
        {
            return false;
        }
        let best = self
            .candidate
            .take()
            .filter(|v| v.h >= earlier.h)
            .unwrap_or(earlier);
        if let Ok(mut state) = store.lock() {
            if state["label"] != self.label || state["imagePath"] != json!(self.path) {
                return false;
            }
            share(&mut state, Some(&best));
            drop(state);
            if let Some(file) = &self.path {
                if let Some(parent) = file.parent() {
                    let _ = std::fs::create_dir_all(parent);
                }
                let tmp = file.with_extension(format!(
                    "{}.tmp",
                    time::OffsetDateTime::now_utc().unix_timestamp_nanos()
                ));
                if std::fs::write(&tmp, best.encode()).is_ok()
                    && std::fs::rename(&tmp, file).is_err()
                {
                    let _ = std::fs::remove_file(tmp);
                }
            }
        }
        true
    }
}
// The builder owns the stencil, never the caller's frame or mask. Join it on
// session teardown before Studio can release this native library.
#[derive(Default)]
struct Drawing(Option<std::thread::JoinHandle<(Vec<Level>, usize)>>);
impl Drawing {
    fn start(encoded: String, height: usize) -> Self {
        Self(
            std::thread::Builder::new()
                .name("name image sizes".into())
                .spawn(move || {
                    let Some(stencil) = STANDARD
                        .decode(encoded)
                        .ok()
                        .and_then(|bytes| Stencil::decode(&bytes))
                    else {
                        return (Vec::new(), 0);
                    };
                    let levels = stencil.levels(height);
                    let target = height as f64 / stencil.frame as f64;
                    let likely = levels
                        .iter()
                        .enumerate()
                        .min_by(|(_, a), (_, b)| {
                            (a.scale - target)
                                .abs()
                                .total_cmp(&(b.scale - target).abs())
                        })
                        .map_or(0, |(j, _)| j);
                    (levels, likely)
                })
                .ok(),
        )
    }
    fn ready(&mut self, wait: bool) -> Option<(Vec<Level>, usize)> {
        if !wait && !self.0.as_ref()?.is_finished() {
            return None;
        }
        self.0.take()?.join().ok()
    }
}
impl Drop for Drawing {
    fn drop(&mut self) {
        if let Some(task) = self.0.take() {
            let _ = task.join();
        }
    }
}
#[derive(Default)]
pub struct Tracker {
    drawing: Drawing,
    reader: Option<Reader>,
    matched: Option<(f64, f64, f64, f64, f64)>,
    rev: i64,
    height: usize,
    levels: Vec<Level>,
    likely: usize,
    turn: usize,
    bar: usize,
    court: usize,
    area: Area,
    last: Option<(f64, f64, i64)>,
    offset: Option<(f64, f64)>,
}
impl Tracker {
    pub fn observe_text(
        &mut self,
        init: &Value,
        store: &Evidence,
        frame: &Frame<'_>,
        regions: &[impl TextLine],
    ) -> bool {
        if self
            .reader
            .as_ref()
            .is_none_or(|v| v.label != init["label"] || v.path != path(init))
        {
            self.reader = Some(Reader::new(init, store));
        }
        let Some(reader) = self.reader.as_mut() else {
            return false;
        };
        reader.needs(store)
            && reader.offer(
                frame,
                regions,
                Crop {
                    l: 0.0,
                    t: 0.0,
                    w: 1.0,
                    h: 1.0,
                },
                store,
            )
    }
    pub fn matched(&self) -> Option<(f64, f64, f64, f64, f64)> {
        self.matched
    }
    pub fn forget_position(&mut self) {
        self.last = None;
        self.offset = None;
        self.matched = None;
        self.turn = 0;
        self.bar = 0;
        self.court = 0;
    }
    fn prepare(&mut self, store: &Evidence, f: &Frame<'_>, wait: bool) -> Option<f64> {
        self.matched = None;
        let (revision, image, hz) = {
            let mut state = store.lock().ok()?;
            let rev = i(&state, "imageRevision");
            state["frameHeight"] = json!(f.height);
            let encoded = if self.rev != rev || self.height != f.height {
                state["stencil"].as_str().map(str::to_owned)
            } else {
                None
            };
            (rev, encoded, n(&state, "hz").max(1.0))
        };
        if self.rev != revision || self.height != f.height {
            *self = Self {
                reader: self.reader.take(),
                rev: revision,
                height: f.height,
                ..Default::default()
            };
            if let Some(encoded) = image {
                self.drawing = Drawing::start(encoded, f.height);
            }
        }
        if let Some((levels, likely)) = self.drawing.ready(wait) {
            self.levels = levels;
            self.likely = likely;
        }
        Some(hz)
    }
    // Capture setup is given a single still. Only here can the caller
    // wait for the resized image and search all positions and scales.
    pub fn find_anywhere(&mut self, store: &Evidence, f: &Frame<'_>) {
        if self.prepare(store, f, true).is_none() || self.levels.is_empty() {
            return;
        }
        self.area.read(f, 0, 0, f.width, f.height);
        self.matched = self
            .levels
            .iter()
            .enumerate()
            .filter_map(|(j, level)| level.search(&self.area, j, if level.h >= 24 { 2 } else { 1 }))
            .reduce(Hit::consider)
            .filter(|v| v.clear(0.62))
            .map(|v| v.bounds(f));
    }
    pub fn locate(
        &mut self,
        store: &Evidence,
        f: &Frame<'_>,
        bars: &[(f64, f64)],
        ticks: i64,
        during_shot: bool,
    ) -> Option<(f64, f64)> {
        let only = if let [v] = bars { Some(*v) } else { None };
        let Some(hz) = self.prepare(store, f, false) else {
            return only;
        };
        let found = if self.levels.is_empty() {
            None
        } else {
            self.find(f, bars, ticks, hz, during_shot)
        };
        let bar = if let Some(hit) = found {
            let (x, y) = hit.center();
            self.last = Some((x, y, ticks));
            self.likely = hit.level;
            self.bar = 0;
            self.court = 0;
            let h = f.height as f64;
            let w = f.width as f64;
            let size = hit.h as f64 / h;
            self.matched = Some(hit.bounds(f));
            let mut nearest = f64::MAX;
            let mut candidate = None;
            for &(bx, by) in bars {
                let dx = (bx * w - x) / h;
                let dy = by - y / h;
                if dx.abs() > 0.13 || !(-0.12..=-0.015).contains(&dy) {
                    continue;
                }
                let dist = if let Some((a, b)) = self.offset {
                    (dx - a * size).abs() + (dy - b * size * size).abs()
                } else {
                    dx.abs() - dy
                };
                if dist < nearest {
                    nearest = dist;
                    candidate = Some((bx, by));
                }
            }
            if let Some((bx, by)) = candidate.filter(|_| self.offset.is_none() || nearest < 0.035) {
                let ox = (bx * w - x) / h / size;
                let oy = (by - y / h) / (size * size);
                self.offset = Some(if let Some((a, b)) = self.offset {
                    (a + 0.2 * (ox - a), b + 0.2 * (oy - b))
                } else {
                    (ox, oy)
                });
                Some((bx, by))
            } else {
                self.offset.map(|(a, b)| {
                    (
                        ((x + a * size * h) / w).clamp(0.0, 1.0),
                        (y / h + b * size * size).clamp(0.0, 1.0),
                    )
                })
            }
        } else {
            only
        };
        if let Ok(mut state) = store.lock() {
            if let Some((x, y)) = bar {
                state["bar"] = json!({"x":x,"y":y,"ticks":ticks});
            }
            if found.is_some() || self.levels.is_empty() {
                state["missedNames"] = json!(0);
            } else if only.is_some() && !during_shot {
                state["missedNames"] = json!((i(&state, "missedNames") + 1).min(1000));
            }
        }
        bar
    }
    fn by_likelihood(&self, index: usize) -> usize {
        let room = self.likely.min(self.levels.len() - 1 - self.likely);
        let step = index.div_ceil(2);
        if step <= room {
            if index % 2 == 1 {
                self.likely + step
            } else {
                self.likely - step
            }
        } else if self.likely < self.levels.len() - 1 - self.likely {
            index
        } else {
            self.levels.len() - 1 - index
        }
    }
    fn around(&mut self, f: &Frame<'_>, x: f64, y: f64, across: f64, down: f64, level: usize) {
        let size = &self.levels[level.min(self.levels.len() - 1)];
        let dx = across + size.w as f64 * 0.5 + 2.0;
        let dy = down + size.h as f64 * 0.5 + 2.0;
        self.area.read(
            f,
            (x - dx) as usize,
            (y - dy) as usize,
            (x + dx) as usize,
            (y + dy) as usize,
        );
    }
    fn find(
        &mut self,
        f: &Frame<'_>,
        bars: &[(f64, f64)],
        ticks: i64,
        hz: f64,
        during: bool,
    ) -> Option<Hit> {
        let height = f.height as f64;
        let len = self.levels.len();
        if let Some((x, y, t)) = self
            .last
            .filter(|&(_, _, at)| ticks >= at && ms(at, ticks, hz) < 500.0)
        {
            let wait = ms(t, ticks, hz) / 1000.0;
            let mut best: Option<Hit> = None;
            for (reach, spread) in [
                (0.03, 2),
                (
                    (0.07 + wait * 0.5).min(0.14),
                    if wait < 0.1 { 1 } else { 3 },
                ),
            ] {
                self.around(f, x, y, height * reach, height * reach, self.likely + 3);
                for away in 0..=spread {
                    for j in [
                        self.likely.checked_sub(away),
                        (away > 0).then_some(self.likely + away),
                    ]
                    .into_iter()
                    .flatten()
                    {
                        if let Some(hit) = self.levels.get(j).and_then(|v| {
                            v.near(&self.area, j, x, y, height * reach, height * reach)
                        }) {
                            best = Some(best.map_or(hit, |old| old.consider(hit)));
                        }
                    }
                    if away == 1 && best.is_some_and(|v| v.clear(0.65)) {
                        break;
                    }
                }
                if best.is_some_and(|v| v.clear(0.5)) {
                    return best;
                }
            }
        }
        if during {
            return None;
        }
        self.turn += 1;
        let hit = if self.turn % 2 == 0 && !bars.is_empty() {
            let mut best: Option<Hit> = None;
            let mut left = 6;
            while left > 0 {
                let index = (self.bar / len) % bars.len().min(8);
                let start = self.bar % len;
                let steps = left.min(len - start);
                let x = bars[index].0 * f.width as f64 + height * 0.01;
                let y = (bars[index].1 + 0.065) * height;
                self.around(f, x, y, height * 0.12, height * 0.06, len - 1);
                for turn in start..start + steps {
                    let j = self.by_likelihood(turn);
                    if let Some(hit) =
                        self.levels[j].near(&self.area, j, x, y, height * 0.12, height * 0.06)
                    {
                        best = Some(best.map_or(hit, |old| old.consider(hit)));
                    }
                }
                self.bar += steps;
                left -= steps;
            }
            best.filter(|v| v.clear(0.55))?
        } else {
            let j = self.by_likelihood(self.court / 6 % len);
            let part = self.court % 6;
            self.court += 1;
            let tall = (f.height - f.height / 3).div_ceil(6);
            let top = f.height / 3 + tall * part;
            let size = &self.levels[j];
            self.area.read(f, 0, top, f.width, top + tall + size.h);
            size.search(&self.area, j, if size.h >= 24 { 2 } else { 1 })
                .filter(|v| v.clear(0.62))?
        };
        let (x, y) = hit.center();
        self.around(f, x, y, height * 0.008, height * 0.008, hit.level + 3);
        (hit.level.saturating_sub(3)..=(hit.level + 3).min(len - 1))
            .filter_map(|j| {
                self.levels[j].near(&self.area, j, x, y, height * 0.008, height * 0.008)
            })
            .chain(std::iter::once(hit))
            .reduce(Hit::consider)
            .filter(|v| v.clear(0.55))
    }
}
