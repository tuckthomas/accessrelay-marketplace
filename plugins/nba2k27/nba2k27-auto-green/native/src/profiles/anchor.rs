use super::*;
use base64::engine::general_purpose::STANDARD;
use capture::*;
const TORSO: Rect = Rect {
    x: 0.3,
    y: 0.32,
    w: 0.4,
    h: 0.38,
};
type H = [f64; 8];
fn project(h: &H, (x, y): Point) -> Point {
    let z = h[6] * x + h[7] * y + 1.;
    (
        (h[0] * x + h[1] * y + h[2]) / z,
        (h[3] * x + h[4] * y + h[5]) / z,
    )
}
fn solve(pairs: &[(Point, Point)], indices: &[usize]) -> Option<H> {
    let mut rows = [[0.; 9]; 8];
    for j in 0..4 {
        let ((x, y), (u, v)) = pairs[indices[j]];
        rows[j * 2] = [x, y, 1., 0., 0., 0., -u * x, -u * y, u];
        rows[j * 2 + 1] = [0., 0., 0., x, y, 1., -v * x, -v * y, v];
    }
    for k in 0..8 {
        let pivot = (k..8).max_by(|&a, &b| rows[a][k].abs().total_cmp(&rows[b][k].abs()))?;
        if rows[pivot][k].abs() < 1e-10 {
            return None;
        }
        rows.swap(pivot, k);
        let div = rows[k][k];
        for x in &mut rows[k][k..] {
            *x /= div
        }
        let current = rows[k];
        for (j, row) in rows.iter_mut().enumerate() {
            if j != k {
                let scale = row[k];
                for index in k..9 {
                    row[index] -= current[index] * scale
                }
            }
        }
    }
    Some(rows.map(|r| r[8]))
}
fn homography(pairs: &[(Point, Point)], w: usize, h: usize) -> Option<(H, f64)> {
    if pairs.len() < 6 {
        return None;
    }
    let mut seed = 17u32;
    let mut indices: Vec<_> = (0..pairs.len()).collect();
    let mut best = 0;
    let mut transform = [0.; 8];
    for _ in 0..48 {
        for j in 0..4 {
            seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            indices.swap(j, j + seed as usize % (pairs.len() - j))
        }
        let Some(candidate) = solve(pairs, &indices) else {
            continue;
        };
        let count = pairs
            .iter()
            .filter(|&&(a, b)| {
                let p = project(&candidate, a);
                (p.0 - b.0).abs() * w as f64 <= 2. && (p.1 - b.1).abs() * h as f64 <= 2.
            })
            .count();
        if count > best {
            best = count;
            transform = candidate;
            if best == pairs.len() {
                break;
            }
        }
    }
    let confidence = best as f64 / pairs.len() as f64;
    (best >= 6 && confidence >= 0.65).then_some((transform, confidence))
}
struct Image {
    pixels: Vec<u8>,
    w: usize,
    h: usize,
}
impl Image {
    fn sample(&self, box_: Rect, side: usize, out: &mut [f64]) {
        let mut xs = [0; 16];
        for (x, target) in xs.iter_mut().enumerate().take(side) {
            *target = (((box_.x + (x as f64 + 0.5) / side as f64 * box_.w) * self.w as f64)
                as usize)
                .min(self.w - 1)
        }
        for y in 0..side {
            let row = (((box_.y + (y as f64 + 0.5) / side as f64 * box_.h) * self.h as f64)
                as usize)
                .min(self.h - 1)
                * self.w;
            for x in 0..side {
                out[y * side + x] = self.pixels[row + xs[x]] as f64
            }
        }
    }
    fn patch(&self, r: Rect, side: usize) -> Vec<f64> {
        let mut a = vec![0.; side * side];
        self.sample(r, side, &mut a);
        let avg = a.iter().sum::<f64>() / a.len() as f64;
        for n in &mut a {
            *n -= avg
        }
        let norm = a.iter().map(|x| x * x).sum::<f64>().sqrt();
        for n in &mut a {
            *n = if norm >= 1. { *n / norm } else { 0. }
        }
        a
    }
    fn find(&self, patch: &[f64], seed: Rect, radius: i32, scale_search: bool) -> (Rect, f64, f64) {
        let mut candidates = Vec::with_capacity(if scale_search { 13000 } else { 441 });
        let side = if scale_search { 16 } else { 7 };
        let mut best = -1.;
        let mut winner = seed;
        for &scale in if scale_search {
            &[1., 0.97, 1.03][..]
        } else {
            &[1.][..]
        } {
            for y in -radius..=radius {
                for x in -radius..=radius {
                    let r = Rect::new(
                        seed.x + x as f64 / self.w as f64 - seed.w * (scale - 1.) * 0.5,
                        seed.y + y as f64 / self.h as f64 - seed.h * (scale - 1.) * 0.5,
                        seed.w * scale,
                        seed.h * scale,
                    );
                    if !FULL.contains(r) {
                        continue;
                    }
                    let mut values = [0.; 256];
                    self.sample(r, side, &mut values);
                    let (mut sum, mut sq, mut dot) = (0., 0., 0.);
                    for (&v, &refval) in values.iter().zip(patch) {
                        sum += v;
                        sq += v * v;
                        dot += v * refval
                    }
                    let energy = sq - sum * sum / patch.len() as f64;
                    if energy < 4. * patch.len() as f64 {
                        continue;
                    }
                    let score = dot / energy.sqrt();
                    if score > best + 1e-6 {
                        best = score;
                        winner = r
                    }
                    candidates.push((r, score));
                }
            }
        }
        let dx = (3. / self.w as f64).max(winner.w * 0.4);
        let dy = (3. / self.h as f64).max(winner.h * 0.4);
        let second = candidates
            .into_iter()
            .filter(|(r, _)| (r.x - winner.x).abs() > dx || (r.y - winner.y).abs() > dy)
            .map(|x| x.1)
            .fold(-1., f64::max);
        (winner, best, best - second)
    }
    fn features(&self, body: Rect, court: &[Point]) -> Vec<(Rect, Vec<f64>)> {
        let mut candidates = vec![];
        for y in (8..self.h - 8).step_by(8) {
            for x in (8..self.w - 8).step_by(8) {
                let u = x as f64 / self.w as f64;
                let v = y as f64 / self.h as f64;
                if !inside(court, (u, v))
                    || u > body.x - 0.03
                        && u < body.right() + 0.03
                        && v > body.y
                        && v < body.bottom() + 0.03
                {
                    continue;
                }
                let (mut sum, mut sq) = (0., 0.);
                for yy in y - 3..=y + 3 {
                    for xx in x - 3..=x + 3 {
                        let p = self.pixels[yy * self.w + xx] as f64;
                        sum += p;
                        sq += p * p
                    }
                }
                let variance = sq / 49. - sum * sum / 2401.;
                if variance > 100. {
                    candidates.push((u, v, variance))
                }
            }
        }
        candidates.sort_by(|a, b| b.2.total_cmp(&a.2));
        let mut features: Vec<(Rect, Vec<f64>)> = vec![];
        for (u, v, _) in candidates {
            if features.iter().any(|(r, _)| {
                (r.cx() - u).abs() * (self.w as f64) < 16.
                    && (r.cy() - v).abs() * (self.h as f64) < 16.
            }) {
                continue;
            }
            let r = Rect::new(
                u - 3. / self.w as f64,
                v - 3. / self.h as f64,
                6. / self.w as f64,
                6. / self.h as f64,
            );
            features.push((r, self.patch(r, 7)));
            if features.len() == 24 {
                break;
            }
        }
        features
    }
}
pub(super) struct Lock<'a> {
    pub valid: bool,
    pub body: Rect,
    pub meter: Option<Rect>,
    pub court: &'a [Point],
    pub confidence: f64,
    pub message: &'static str,
}
pub struct Anchor {
    image: Image,
    features: Vec<(Rect, Vec<f64>)>,
    patch: Vec<f64>,
    body: Rect,
    initial: Rect,
    meter: Option<Rect>,
    court: Vec<Point>,
    view: Rect,
    lost: bool,
    air: u32,
    first: bool,
}
impl Anchor {
    pub fn new(c: &Value) -> Res<Self> {
        let image = Image {
            pixels: STANDARD
                .decode(s(&c["referenceGray"]))
                .map_err(|e| e.to_string())?,
            w: i(&c["referenceWidth"]) as usize,
            h: i(&c["referenceHeight"]) as usize,
        };
        let body = Rect::read(&c["player"]);
        let court = points(&c["court"]);
        let patch = image.patch(TORSO.absolute(body), 16);
        let features = image.features(body, &court);
        Ok(Self {
            image,
            features,
            patch,
            body,
            initial: body,
            meter: c["meter"]
                .is_object()
                .then(|| Rect::read(&c["meter"]).relative(body)),
            court,
            view: Rect::read(&c["viewport"]),
            lost: false,
            air: 0,
            first: true,
        })
    }
    fn lose(&mut self, reason: &'static str) -> Lock<'_> {
        self.lost = true;
        Lock {
            valid: false,
            body: self.body,
            meter: None,
            court: &self.court,
            confidence: 0.,
            message: reason,
        }
    }
    pub(super) fn track(&mut self, frame: &Frame<'_>, changed: bool) -> Lock<'_> {
        if self.lost || changed {
            return self.lose("Visual anchor lock was lost. Reacquire the player.");
        }
        let img = &mut self.image;
        gray(
            frame.pixels,
            frame.width,
            frame.height,
            frame.stride,
            false,
            img.w,
            img.h,
            &mut img.pixels,
        );
        let pairs = self
            .features
            .iter()
            .filter_map(|(r, p)| {
                let (found, score, margin) = img.find(p, *r, 10, false);
                (score >= 0.82 && margin >= 0.015)
                    .then_some(((r.cx(), r.cy()), (found.cx(), found.cy())))
            })
            .collect::<Vec<_>>();
        let Some((h, conf)) = homography(&pairs, img.w, img.h) else {
            return self.lose("The court landmarks no longer agree.");
        };
        let next = self
            .court
            .iter()
            .map(|p| project(&h, *p))
            .collect::<Vec<_>>();
        if next
            .iter()
            .any(|&(x, y)| !(-0.2..=1.2).contains(&x) || !(-0.2..=1.2).contains(&y))
        {
            return self.lose("The court projection left the tracked camera view.");
        }
        let t = TORSO.absolute(self.body);
        let (a, b) = (
            project(&h, (t.x, t.y)),
            project(&h, (t.right(), t.bottom())),
        );
        let seed = Rect::new(
            a.0.min(b.0),
            a.1.min(b.1),
            (b.0 - a.0).abs(),
            (b.1 - a.1).abs(),
        );
        let (found, score, margin) =
            img.find(&self.patch, seed, if self.first { 32 } else { 20 }, true);
        if score < 0.78 || margin < 0.025 {
            return self.lose("The intended player's appearance is missing or ambiguous.");
        }
        let body = Rect::new(
            found.x - found.w * 0.3 / 0.4,
            found.y - found.h * 0.32 / 0.38,
            found.w / 0.4,
            found.h / 0.38,
        );
        if !(0.4..=2.5).contains(&(body.w / self.initial.w))
            || !(0.4..=2.5).contains(&(body.h / self.initial.h))
        {
            return self.lose("Player scale changed beyond the acquired identity reference.");
        }
        self.air = if inside(&next, (body.cx(), body.bottom())) {
            0
        } else {
            self.air + 1
        };
        if self.air > 120 {
            return self.lose("The player left the marked court.");
        }
        self.court = next;
        self.body = body;
        self.first = false;
        self.features = img.features(body, &self.court);
        let crop = Rect::new(
            body.x - body.w * 0.1,
            body.y - body.h * 0.3,
            body.w * 1.2,
            body.h * 1.3,
        )
        .clip(self.view);
        Lock {
            valid: true,
            body: crop,
            meter: self.meter.map(|m| m.absolute(body).clip(self.view)),
            court: &self.court,
            confidence: conf.min(score),
            message: "Visual anchors acquired.",
        }
    }
}
