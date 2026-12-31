use super::{court::Rim, *};
#[derive(Default)]
pub struct Basket {
    framed: Option<(f64, Rim)>,
    red: Vec<bool>,
    queue: Vec<usize>,
}
fn low(img: Image<'_>, x: usize, y: usize) -> i32 {
    let [r, g, b] = img.rgb(x, y);
    r.min(g).min(b)
}
fn side(img: Image<'_>, x: usize, y: usize, gap: usize) -> bool {
    (x.saturating_sub(gap)..=x + gap).any(|i| {
        let v = low(img, i, y);
        i >= gap * 3
            && v > 140
            && low(img, i - 3 * gap, y) < v - 40
            && low(img, i + 3 * gap, y) < v - 40
    })
}
fn framed(img: Image<'_>) -> Option<Rim> {
    if !img.full() || img.w < img.h {
        return None;
    }
    let (w, h) = (img.w, img.h);
    let gap = (h / 160).max(3);
    let mut best = 0;
    let mut basket = None;
    for y in gap.max(h / 25)..(h as f64 * 0.28).ceil() as usize {
        let mut i = w / 4;
        while i < w * 3 / 4 {
            if low(img, i, y) <= 140 {
                i += 1;
                continue;
            }
            let left = i;
            while i + 1 < w && low(img, i + 1, y) > 140 {
                i += 1;
            }
            let x = i;
            i += 1;
            let n = i - left;
            let len = n as f64;
            let rim = y as f64 + 0.567 * len;
            let expected = 0.152 * 3.6 * rim;
            if len < (h as f64) * 0.04
                || len < expected * 0.8
                || len > expected * 1.2
                || n <= best
                || y as f64 + 0.6 * len >= h as f64
            {
                continue;
            }
            let mut score = 0;
            for k in 1..=8 {
                let across = left + n * k / 9;
                let down = y + (0.56 * len * k as f64 / 9.) as usize;
                let v = low(img, across, y);
                score += (v > 140
                    && low(img, across, y - gap) < v - 40
                    && low(img, across, y + 2 * gap) < v - 40) as usize;
                score += side(img, left, down, gap) as usize + side(img, x, down, gap) as usize;
            }
            if score < 18 {
                continue;
            }
            let (cx, cy, half, tall) = ((left + x) / 2, rim as usize, n / 8, (n / 14).max(2));
            let mut red = 0;
            for j in cy - tall..=cy + tall {
                for k in cx - half..=cx + half {
                    let [r, g, b] = img.rgb(k, j);
                    red += (r > 120 && r - g.max(b) > 45) as usize;
                }
            }
            if red * 8 < (tall * 2 + 1) * (half * 2 + 1) {
                continue;
            }
            best = n;
            basket = Some(Rim {
                x: (left + x + 1) as f64 / 2. / w as f64,
                y: rim / h as f64,
                width: len / 3.6 / w as f64,
            });
        }
    }
    basket
}
fn street(img: Image<'_>) -> Option<Rim> {
    let (w, h) = (img.w, img.h);
    let mut best = 0;
    let mut basket = None;
    let hi = |x, y| {
        let [r, g, b] = img.rgb(x, y);
        r > 140 && r - g.max(b) > 38
    };
    let stripe = |x: i32, y: i32, dx: i32, dy: i32| {
        let [r, g, b] = img.rgb(x as usize, y as usize);
        (58..=155).contains(&g)
            && (b - g).abs() < 22
            && (r - g).abs() < 22
            && g > img.rgb((x - dx) as usize, (y - dy) as usize)[1] + 14
            && g > img.rgb((x + dx) as usize, (y + dy) as usize)[1] + 14
    };
    for y in h / 10..(h as f64 * 0.34).ceil() as usize {
        let mut i = w / 3;
        while i < w * 2 / 3 {
            if !hi(i, y) {
                i += 2;
                continue;
            }
            let mut left = i;
            while left > 0 && hi(left - 1, y) {
                left -= 1;
            }
            while i + 1 < w && hi(i + 1, y) {
                i += 1;
            }
            let center = (left + i) / 2;
            let length = (i - left + 1) as f64;
            i += 2;
            if length < (y as f64) * 0.022 || length > y as f64 * 0.09 {
                continue;
            }
            let radius = (0.083 * y as f64).round_ties_even() as usize;
            if center < radius
                || img.rgb(center + radius, y)[1] > 140
                || img.rgb(center - radius, y)[1] > 140
            {
                continue;
            }
            for r in (radius as f64 * 0.86) as i32..=(radius as f64 * 1.17) as i32 {
                let top = y as i32 - (r as f64 * 1.5).round_ties_even() as i32;
                let edge = (r / 4).max(2);
                let mut score = 0;
                for k in -3..=3 {
                    score += stripe(center as i32 + k * r / 4, top, 0, edge) as usize;
                    let row = top + (k + 4) * r * 3 / 16;
                    score += stripe(center as i32 - r, row, edge, 0) as usize
                        + stripe(center as i32 + r, row, edge, 0) as usize;
                }
                if score >= 14 && score > best {
                    best = score;
                    basket = Some(Rim {
                        x: center as f64 / w as f64,
                        y: (y as f64 + r as f64 * 0.22) / h as f64,
                        width: 1.8 * r as f64 / w as f64,
                    });
                }
            }
        }
    }
    basket
}
fn white(img: Image<'_>, x: f64, w: f64, y: f64, h: f64) -> f64 {
    let (mut hits, mut n) = (0, 0);
    for j in (y as usize..((y + h).ceil() as usize).min(img.h)).step_by(2) {
        for i in (x as usize..((x + w).ceil() as usize).min(img.w)).step_by(2) {
            let [r, g, b] = img.rgb(i, j);
            let lo = r.min(g).min(b);
            hits += (lo > 110 && r.max(g).max(b) - lo < 60) as usize;
            n += 1;
        }
    }
    hits as f64 / n.max(1) as f64
}
impl Basket {
    pub fn find(&mut self, now: f64, img: Image<'_>, last: Option<Rim>) -> Option<Rim> {
        if !img.full() || img.w < img.h {
            return None;
        }
        if let Some(board) = framed(img) {
            self.framed = Some((now, board));
            return Some(board);
        }
        let r = street(img).or_else(|| self.components(img, last))?;
        if let Some((t, board)) = self.framed
            && (0.0..=10.).contains(&(now - t))
            && ((r.x - board.x).abs() >= 0.04 || (r.y - board.y).abs() >= 0.04)
        {
            return None;
        }
        Some(r)
    }
    fn components(&mut self, img: Image<'_>, last: Option<Rim>) -> Option<Rim> {
        let (w, h) = (img.w as f64, img.h as f64);
        let (left, top, cols, rows) = (
            (w * 0.28) as usize,
            (h * 0.05) as usize,
            (w * 0.44) as usize / 2,
            (h * 0.36) as usize / 2,
        );
        self.red.resize(cols * rows, false);
        for y in 0..rows {
            for x in 0..cols {
                let [r, g, b] = img.rgb(left + x * 2, top + y * 2);
                self.red[y * cols + x] = r > 120 && r - b > 45 && g * 5 < r * 3 && r - g > 60;
            }
        }
        let mut best = None;
        let mut score = f64::NEG_INFINITY;
        for seed in 0..self.red.len() {
            if !self.red[seed] {
                continue;
            }
            let (mut x0, mut x1, mut y0, mut y1) = (cols, 0, rows, 0);
            self.red[seed] = false;
            self.queue.clear();
            self.queue.push(seed);
            let mut n = 0;
            while n < self.queue.len() {
                let i = self.queue[n];
                n += 1;
                let (x, y) = (i % cols, i / cols);
                x0 = x0.min(x);
                x1 = x1.max(x);
                y0 = y0.min(y);
                y1 = y1.max(y);
                for ny in y.saturating_sub(1)..=(y + 1).min(rows - 1) {
                    for nx in x.saturating_sub(2)..=(x + 2).min(cols - 1) {
                        let j = ny * cols + nx;
                        if self.red[j] {
                            self.red[j] = false;
                            self.queue.push(j);
                        }
                    }
                }
            }
            let (dx, dy) = ((x1 - x0 + 1) as f64 * 2., (y1 - y0 + 1) as f64 * 2.);
            if dx < h * 0.012 || dx > h * 0.062 || dy > dx || dy < 3. {
                continue;
            }
            let (l, t, b) = (
                (left + 2 * x0) as f64,
                (top + 2 * y0) as f64,
                (top + 2 * y1) as f64,
            );
            let net = white(img, l + dx * 0.2, dx * 0.6, b + 2., dx * 0.7);
            if net < 0.3 {
                continue;
            }
            let square = dy > dx * 0.55
                && (n as f64) * 4. < dx * dy * 0.5
                && white(img, l + dx * 0.2, dx * 0.6, t + dy * 0.3, dy * 0.4) > 0.8;
            let x = (l + dx * 0.5) / w;
            let y = if square {
                b + dy * 0.25
            } else if dy > dx * 0.55 {
                b - dx * 0.15
            } else {
                t + dy.min(dx * 0.3) * 0.5
            } / h;
            if y < 0.07 && x > 0.35 && x < 0.65 || dx < y * h * 0.075 {
                continue;
            }
            let mut rank = net - 2.4 * (x - 0.5).abs() - y
                + (dx / h * 6.).min(0.3)
                + if square { 0.3 } else { 0. };
            if last.is_some_and(|r| (x - r.x).abs() < 0.04 && (y - r.y).abs() < 0.04) {
                rank += 0.6;
            }
            if rank > score {
                score = rank;
                best = Some(Rim {
                    x,
                    y,
                    width: if square { dx * 0.75 } else { dx } / w,
                });
            }
        }
        best
    }
}
