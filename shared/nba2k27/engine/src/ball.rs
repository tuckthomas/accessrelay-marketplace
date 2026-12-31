use super::*;
pub fn center(objects: &[Detection], predicted: Option<Point>, aspect: f64) -> Option<Point> {
    let mut best = 0.;
    let mut at = None;
    for o in objects.iter().filter(|o| o.label.read() == Ok("ball")) {
        let p = middle(o.bounds);
        let cost = o.confidence
            + if predicted.is_some_and(|b| distance(p, b, aspect) < 0.06) {
                0.2
            } else {
                0.
            };
        if cost > best {
            best = cost;
            at = Some(p);
        }
    }
    at
}
pub fn hand(ball: Option<Point>, p: &Person, aspect: f64, one: bool) -> i32 {
    let Some(at) = ball else {
        return 0;
    };
    let reach = |i: usize, confidence: f64| {
        let j = p.keypoints[i];
        if j.confidence < confidence {
            f64::INFINITY
        } else {
            distance(at, point(j.x, j.y), aspect) / p.bounds.height
        }
    };
    let (a, b) = (reach(9, 0.4), reach(10, 0.4));
    if a.is_finite() && b.is_finite() {
        if a.min(b) > 0.19 || (a - b).abs() < 0.05 {
            0
        } else if a < b {
            -1
        } else {
            1
        }
    } else if one {
        let (a, b) = (reach(9, 0.35), reach(10, 0.35));
        if a.min(b) > 0.19 {
            0
        } else if a < b {
            -1
        } else {
            1
        }
    } else {
        0
    }
}

#[derive(Default)]
pub struct Search {
    mask: Vec<u8>,
    queue: Vec<usize>,
}
impl Search {
    pub fn orange(&mut self, image: Image<'_>, p: &Person) -> i32 {
        let (l, r) = (p.keypoints[9], p.keypoints[10]);
        let (w, h) = (image.w as f64, image.h as f64);
        let size = p.bounds.height * h;
        if size < 24. || l.confidence < 0.4 || r.confidence < 0.4 {
            return 0;
        }
        let (lx, ly, rx, ry) = (l.x * w, l.y * h, r.x * w, r.y * h);
        let x0 = (lx.min(rx) - 0.29 * size) as usize;
        let y0 = (ly.min(ry) - 0.29 * size) as usize;
        let width = ((lx.max(rx) + 0.29 * size).min(w) as usize).saturating_sub(x0);
        let height = ((ly.max(ry) + 0.29 * size).min(h) as usize).saturating_sub(y0);
        if width < 3 || height < 3 || width * height > 4_194_304 {
            return 0;
        }
        let stride = width + 2;
        self.mask.resize(stride * (height + 2), 0);
        self.mask.fill(0);
        for y in 0..height {
            for x in 0..width {
                let [r, g, b] = image.rgb(x0 + x, y0 + y);
                if r >= 90 && r - g >= 24 && g - b >= 10 && r - b >= 50 && b <= 110 {
                    self.mask[(y + 1) * stride + x + 1] = 1;
                }
            }
        }
        let mut which = 0;
        for idx in stride..self.mask.len() - stride {
            if self.mask[idx] == 0 {
                continue;
            }
            self.mask[idx] = 0;
            self.queue.clear();
            self.queue.push(idx);
            let (mut x1, mut x2, mut y1, mut y2) = (stride, 0, height + 1, 0);
            let mut head = 0;
            while head < self.queue.len() {
                let k = self.queue[head];
                head += 1;
                let (x, y) = (k % stride, k / stride);
                x1 = x1.min(x);
                x2 = x2.max(x);
                y1 = y1.min(y);
                y2 = y2.max(y);
                for n in [k - 1, k + 1, k - stride, k + stride] {
                    if self.mask[n] != 0 {
                        self.mask[n] = 0;
                        self.queue.push(n);
                    }
                }
            }
            let (dx, dy) = ((x2 + 1 - x1) as f64, (y2 + 1 - y1) as f64);
            if head < 6
                || !(0.065..=0.21).contains(&((dx + dy) / size * 0.5))
                || !(0.65..=1.55).contains(&(dx / dy))
                || (head as f64) < dx * dy * 0.47
            {
                continue;
            }
            let (cx, cy) = (
                x0 as f64 + (x1 + x2 - 1) as f64 * 0.5,
                y0 as f64 + (y1 + y2 - 1) as f64 * 0.5,
            );
            let (a, b) = (
                (cx - lx).hypot(cy - ly) / size,
                (cx - rx).hypot(cy - ry) / size,
            );
            if a.min(b) > 0.19 || (a - b).abs() < 0.05 {
                continue;
            }
            let candidate = if a < b { -1 } else { 1 };
            if which != 0 && which != candidate {
                return 0;
            }
            which = candidate;
        }
        which
    }
}
pub fn street(image: Image<'_>, p: &Person) -> i32 {
    if p.bounds.height < 0.06 {
        return 0;
    }
    let r = (p.bounds.height * image.h as f64 * 0.055)
        .round_ties_even()
        .max(3.) as i32;
    let step = (r / 5).max(1) as usize;
    let blue = |[r, g, b]: [i32; 3]| b > 35 && b < 145 && b > g + 8 && b > r + 8;
    for i in [9, 10] {
        let pt = p.keypoints[i];
        if pt.confidence < 0.35 || !(0.0..=1.).contains(&pt.x) || !(0.0..=1.).contains(&pt.y) {
            continue;
        }
        let x = (pt.x * image.w as f64) as i32;
        let y = (pt.y * image.h as f64) as i32;
        for cy in (y - 2 * r..=y + 4 * r).step_by(step) {
            for cx in (x - 3 * r..=x + 3 * r).step_by(step) {
                if cx < r
                    || cy < r
                    || cx >= image.w as i32 - r
                    || cy >= image.h as i32 - r
                    || !blue(image.rgb(cx as usize, cy as usize))
                {
                    continue;
                }
                let (mut hits, mut dark, mut n) = (0, 0, 0);
                for j in (-r..=r).step_by(step) {
                    for k in (-r..=r).step_by(step) {
                        if j * j + k * k > r * r {
                            continue;
                        }
                        let rgb = image.rgb((cx + k) as usize, (cy + j) as usize);
                        n += 1;
                        hits += blue(rgb) as usize;
                        dark += (rgb[2] < 137 && rgb[1] < 83 && rgb[0] < 83) as usize;
                    }
                }
                if hits * 6 >= n && dark * 2 >= n {
                    return if i == 9 { -1 } else { 1 };
                }
            }
        }
    }
    0
}
