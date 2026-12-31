//! Stamina bars and nameplate recovery. The scratch list is retained across frames.
use super::*;
#[derive(Default)]
pub struct Marker {
    bars: Vec<(Point, f64)>,
    stars: Vec<(usize, usize, usize)>,
}
fn gold([r, g, b]: [i32; 3]) -> bool {
    r >= 105 && r - b >= 65 && g - b >= 48 && (-7..=60).contains(&(r - g))
}
fn teal([r, g, b]: [i32; 3], far: bool) -> bool {
    b >= 95 && g >= 90 && b - r >= if far { 5 } else { 28 } && g - r >= if far { 14 } else { 20 }
}
fn cyan([r, g, b]: [i32; 3]) -> bool {
    g >= 123 && b - r >= 22 && g - r >= 18
}
fn star(img: Image<'_>, x: usize, y: usize, r: usize, full: bool) -> bool {
    if x < r || y < r || x + r >= img.w || y + r >= img.h {
        return false;
    }
    let f = |a: f64| (a * r as f64).round_ties_even() as usize;
    let (a, b, c, d) = (f(0.31), f(0.81), f(0.59), f(0.95));
    let green = |x, y| img.rgb(x, y)[1];
    let (dark, white) = if full { (90, 122) } else { (85, 120) };
    if [
        (x, y + r),
        (x + d, y + a),
        (x - d, y + a),
        (x + c, y - b),
        (x - c, y - b),
    ]
    .iter()
    .any(|&(x, y)| green(x, y) > dark)
        || [
            (x, y - r),
            (x + d, y - a),
            (x - d, y - a),
            (x + c, y + b),
            (x - c, y + b),
        ]
        .iter()
        .any(|&(x, y)| green(x, y) < white)
    {
        return false;
    }
    let inner = (r / 4).max(1);
    !full
        || [
            (x - inner, y),
            (x + inner, y),
            (x, y - inner),
            (x, y + inner),
        ]
        .iter()
        .all(|&(x, y)| green(x, y) >= 125)
}
fn nameplate(img: Image<'_>, left: usize, row: usize, len: usize) -> Option<f64> {
    let min = (img.h / 360).max(len / 17).max(2);
    let max = (img.h / 100).min(len / 5);
    for y in row + min * 2..=(row + max * 6).min(img.h - max - 1) {
        for x in max.max(left.saturating_sub(max * 2))..=(left + max * 6).min(img.w - max - 1) {
            if img.rgb(x, y).iter().any(|&c| c < 150) {
                continue;
            }
            for r in min..=max {
                if y - row > 6 * r || y - row < 2 * r || x > left + 6 * r || left > x + 2 * r {
                    continue;
                }
                if star(img, x, y, r, false) && left + 9 * r < img.w {
                    return Some((left + 9 * r) as f64);
                }
            }
        }
    }
    None
}
impl Marker {
    fn add(&mut self, p: Point, score: f64) {
        if let Some(item) = self
            .bars
            .iter_mut()
            .find(|(v, _)| (v.x - p.x).abs() < 0.02 && (v.y - p.y).abs() < 0.012)
        {
            if item.1 < score {
                *item = (p, score);
            }
        } else if self.bars.len() < 128 {
            self.bars.push((p, score));
        }
    }
    pub fn find(&mut self, img: Image<'_>, last: Option<Point>, name: bool) -> Option<Point> {
        if !img.full() {
            return None;
        }
        let (w, h) = (img.w, img.h);
        let (wf, hf) = (w as f64, h as f64);
        let dx = (h / 480).max(2);
        let dy = (h / 720).max(1);
        let offset = (h * 12 / 1440).max(5);
        self.bars.clear();
        let mut y = offset.max(if name { h / 11 } else { h / 5 });
        while y < (h - offset).min((hf * 0.9) as usize) {
            let mut start = None;
            for x in (0..w).step_by(dx) {
                if gold(img.rgb(x, y)) {
                    start.get_or_insert(x);
                    continue;
                }
                let Some(from) = start.take() else {
                    continue;
                };
                let len = x - from;
                if (len as f64) < hf * if name { 0.022 } else { 0.03 } || len as f64 > hf * 0.15 {
                    continue;
                }
                let sample = |row: usize| {
                    (1..=3)
                        .filter(|k| {
                            let p = img.rgb(from + len * k / 4, row);
                            gold(p) || teal(p, false)
                        })
                        .count()
                };
                let (a, b) = (sample(y - offset), sample(y + offset));
                if a > 1 || b > 1 {
                    continue;
                }
                if !(y + 1..=y + offset).any(|row| {
                    (1..=7)
                        .filter(|k| img.rgb(from + len * k / 8, row).iter().sum::<i32>() < 360)
                        .count()
                        >= 5
                }) {
                    continue;
                }
                if name {
                    if let Some(center) = nameplate(img, from, y, len) {
                        self.add(point(center / wf, y as f64 / hf), 1.);
                    }
                    continue;
                }
                let far = (y as f64) < hf * 0.5 && (len as f64) < hf * 0.085;
                let mut split = x;
                while split < w && (split - x) as f64 <= hf * 0.012 && !teal(img.rgb(split, y), far)
                {
                    split += 1;
                }
                let mut right = split;
                while right < w && teal(img.rgb(right, y), far) {
                    right += 1;
                }
                let tail = (right - split) as f64;
                let total = (right - from) as f64;
                if tail < (hf * if far { 0.005 } else { 0.003 }).max(2.)
                    || total < hf * 0.055
                    || total > hf * 0.18
                {
                    continue;
                }
                let fit = (1. - (total - hf * 0.105).abs() / (hf * 0.06)).max(0.);
                let score = fit + 1. - 0.35 * (a + b) as f64
                    + if tail >= hf * 0.008 { 0.35 } else { 0. }
                    + if len as f64 >= hf * 0.03 { 0.25 } else { 0. };
                self.add(
                    point((from + right) as f64 * 0.5 / wf, y as f64 / hf),
                    score,
                );
            }
            y += if y < h / 2 { 1 } else { dy };
        }
        if let Some(old) = last {
            let delta = |p: Point| (p.x - old.x).abs() + (p.y - old.y).abs();
            self.bars
                .iter()
                .filter(|(p, _)| (p.x - old.x).abs() < 0.08 && (p.y - old.y).abs() < 0.10)
                .min_by(|a, b| delta(a.0).total_cmp(&delta(b.0)))
                .map(|x| x.0)
        } else {
            self.bars.sort_unstable_by(|a, b| b.1.total_cmp(&a.1));
            let &(top, score) = self.bars.first()?;
            self.bars
                .get(1)
                .is_none_or(|x| score >= x.1 + 0.25)
                .then_some(top)
        }
    }
    pub fn stars(&mut self, img: Image<'_>, bottom: f64) -> &[(usize, usize, usize)] {
        self.stars.clear();
        if !img.full() {
            return &self.stars;
        }
        let min = (img.h / 310).max(3);
        let max = (img.h / 88).max(min);
        let step = (img.h / 720).max(1);
        for y in (img.h / 4..(img.h as f64 * bottom.min(0.98)).ceil() as usize).step_by(step) {
            for x in (max * 2..img.w - max * 2).step_by(step) {
                let [r, g, b] = img.rgb(x, y);
                if g < 154 || b < 143 || r < 143 || img.rgb(x - step, y)[1] > 106 {
                    continue;
                }
                let mut end = x + 1;
                while end < x + max * 2 && img.rgb(end, y)[1] >= 125 {
                    end += 1;
                }
                let len = end - x;
                if len < min || len >= max * 2 || img.rgb(end, y)[1] > 100 {
                    continue;
                }
                let cx = (x + end - 1) / 2;
                for cy in y - step..=y + step {
                    for r in min.max(y / 132).max(len / 2)..=max.min(len + 2) {
                        if !star(img, cx, cy, r, true) {
                            continue;
                        }
                        if !self.stars.iter().any(|&(x, y, _)| {
                            (cx.abs_diff(x) + cy.abs_diff(y)) as f64 <= max as f64 * 1.5
                        }) {
                            self.stars.push((cx, cy, r));
                            if self.stars.len() == 6 {
                                return &self.stars;
                            }
                        }
                        break;
                    }
                }
            }
        }
        &self.stars
    }
    pub fn gauge(&mut self, img: Image<'_>) -> Option<Point> {
        let stars = self.stars(img, 0.89);
        let mut found = None;
        let mut best = 0;
        for faint in [false, true] {
            for &(x, row, _) in stars {
                for y in (img.h / 5).max(row - row / 8)..row - row / 32 {
                    let length = (y as f64 * 0.218).round_ties_even() as usize;
                    let depth = ((length as f64 * 0.038).round_ties_even() as usize).max(2);
                    for left in (x.saturating_sub(length / 2)
                        ..=(img.w - length).min(x + length / 10))
                        .step_by((length / 60).max(1))
                    {
                        let cap = left + length * 9 / 10;
                        let hit = img.rgb(cap, y);
                        if !cyan(hit) {
                            continue;
                        }
                        let n = if img.rgb(cap, y + depth)[1] <= img.rgb(cap, y + depth - 1)[1] {
                            depth
                        } else {
                            depth - 1
                        };
                        if !faint && hit[1] - img.rgb(cap, y + n)[1] < 32 {
                            continue;
                        }
                        let edges = if faint { depth - 1..=depth + 1 } else { n..=n };
                        for edge in edges {
                            let (mut matched, mut top, mut teal, mut score) = (0, 0, 0, 0);
                            for j in 0..15 {
                                let i = left + (2 * j + 1) * length / 30;
                                let color = img.rgb(i, y);
                                let g = color[1];
                                let bottom = img.rgb(i, y + edge)[1];
                                let below = g - bottom;
                                if faint {
                                    teal += (j >= 12 && cyan(color)) as i32;
                                    if below < 14 {
                                        continue;
                                    }
                                    let above = (2..depth.max(3))
                                        .map(|u| g - img.rgb(i, y - u)[1])
                                        .max()
                                        .unwrap_or(0);
                                    if above < 8 {
                                        continue;
                                    }
                                    score += below.min(40) + above.min(40);
                                } else {
                                    if g < 125 || bottom > 140 || below < 38 {
                                        continue;
                                    }
                                    teal += (j >= 12 && cyan(color)) as i32;
                                    top += (g - img.rgb(i, y - (depth / 3).max(2))[1] >= 31) as i32;
                                    score += 105.min(below);
                                }
                                matched += 1;
                            }
                            if teal < 2
                                || if faint {
                                    matched < 9
                                } else {
                                    matched < 10 || top < 5
                                }
                            {
                                continue;
                            }
                            score += if faint {
                                200 * matched
                            } else {
                                40 * top + 110 * teal
                            };
                            if score > best {
                                best = score;
                                found = Some(point(
                                    (left as f64 + length as f64 * 0.5) / img.w as f64,
                                    (y as f64 + depth as f64 * 0.4) / img.h as f64,
                                ));
                            }
                        }
                    }
                }
            }
            if found.is_some() {
                break;
            }
        }
        found
    }
    pub fn observe(&mut self, img: Image<'_>, prior: Option<Point>) -> Option<Point> {
        self.find(img, prior, false)
            .or_else(|| self.gauge(img))
            .or_else(|| self.find(img, prior, true))
    }
}
