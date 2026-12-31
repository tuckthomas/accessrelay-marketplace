use super::*;
#[derive(Clone, Copy, Default, Debug)]
pub struct Color(pub [f64; 3]);
impl Color {
    pub fn diff(self, b: Self) -> f64 {
        self.dist(b, 1.)
    }
    fn dist(self, b: Self, k: f64) -> f64 {
        ((self.0[0] - b.0[0]) * k)
            .hypot(self.0[1] - b.0[1])
            .hypot(self.0[2] - b.0[2])
    }
    pub fn blend(self, b: Self, k: f64) -> Self {
        Self(std::array::from_fn(|i| {
            self.0[i] + (b.0[i] - self.0[i]) * k
        }))
    }
    pub fn rival(self, others: &[Self]) -> Option<Self> {
        let mut channels = [[0.; 64]; 3];
        let mut count = 0;
        for &c in others.iter().take(64) {
            if c.diff(self) < 22. {
                continue;
            }
            for (i, col) in channels.iter_mut().enumerate() {
                col[count] = c.0[i];
            }
            count += 1;
        }
        if others.len() - count < 2 || count < 3 {
            return None;
        }
        let center = Self(channels.map(|mut c| {
            c[..count].sort_unstable_by(f64::total_cmp);
            c[count / 2]
        }));
        let n = others
            .iter()
            .filter(|c| c.diff(self) >= 22. && c.diff(center) < 30.)
            .count();
        (center.diff(self) > 45. && n >= 3 && n + 1 >= count).then_some(center)
    }
}
fn patch(img: Image<'_>, a: Point, b: Point, c: Point, d: Point) -> Color {
    let mut colors = [[0; 25]; 3];
    let lerp = |a: f64, b: f64, t: f64| a + (b - a) * t;
    for row in 0..5 {
        for col in 0..5 {
            let (u, v) = (0.25 + col as f64 * 0.125, 0.15 + row as f64 * 0.15);
            let coord = |a, b, c, d, max: usize| {
                ((lerp(lerp(a, b, u), lerp(c, d, u), v) * max as f64) as usize).min(max - 1)
            };
            let rgb = img.rgb(
                coord(a.x, b.x, c.x, d.x, img.w),
                coord(a.y, b.y, c.y, d.y, img.h),
            );
            for i in 0..3 {
                colors[i][row * 5 + col] = rgb[i];
            }
        }
    }
    let [r, g, b] = colors.map(|mut v| {
        v.sort_unstable();
        v[12] as f64
    });
    let y = 0.299 * r + 0.587 * g + 0.114 * b;
    Color([0.7 * y, 0.564 * (b - y), 0.713 * (r - y)])
}
pub fn jersey(img: Image<'_>, p: &Person) -> Option<Color> {
    let [a, b, c, d] = [5, 6, 11, 12].map(|i| p.keypoints[i]);
    if [a, b, c, d]
        .iter()
        .any(|k| k.confidence < 0.38 || !point(k.x, k.y).valid())
    {
        return None;
    }
    if (c.y + d.y - a.y - b.y) * 0.5 * (img.h as f64) < 6.
        || (a.x - b.x).abs().max((c.x - d.x).abs()) * (img.w as f64) < 3.
    {
        return None;
    }
    Some(patch(
        img,
        point(a.x, a.y),
        point(b.x, b.y),
        point(c.x, c.y),
        point(d.x, d.y),
    ))
}
pub fn legs(img: Image<'_>, p: &Person) -> Option<Color> {
    let k = &p.keypoints;
    let side = if k[13].confidence >= k[14].confidence {
        11
    } else {
        12
    };
    let (a, b) = (k[side], k[side + 2]);
    let half = 0.02 * p.bounds.height / img.aspect();
    if a.confidence < 0.38 || b.confidence < 0.38 {
        return None;
    }
    Some(patch(
        img,
        point(a.x - half, a.y),
        point(a.x + half, a.y),
        point(b.x - half, b.y),
        point(b.x + half, b.y),
    ))
}
#[derive(Default)]
pub struct Player {
    pub shirt: Color,
    shorts: Option<Color>,
    confirmed: Option<f64>,
    last: Option<(Point, f64)>,
    samples: u8,
}
impl Player {
    pub fn reset_motion(&mut self) {
        self.last = None;
    }
    pub fn identify(
        &mut self,
        now: f64,
        img: Image<'_>,
        people: &[Person],
        marker: Option<Point>,
        baseline: Option<f64>,
    ) -> Option<usize> {
        if self
            .confirmed
            .is_none_or(|t| !(0.0..=18.).contains(&(now - t)))
        {
            self.samples = 0;
        }
        let mut best = None;
        let (mut first, mut second) = (f64::INFINITY, f64::INFINITY);
        for (i, p) in people.iter().enumerate() {
            if p.confidence < if marker.is_some() { 0.25 } else { 0.4 } || p.bounds.height < 0.06 {
                continue;
            }
            let f = foot(p);
            let score = if let Some(m) = marker {
                let d = (f.x - m.x).abs() + (f.y - m.y + 0.025).abs();
                if d > 0.065 {
                    continue;
                }
                d
            } else {
                if baseline.is_some_and(|x| (f.x - x).abs() > 0.16)
                    || self.samples < 3
                    || f.y > 0.82 && (p.bounds.height < 0.18 || !(0.26..=0.74).contains(&f.x))
                {
                    continue;
                }
                let Some(shirt) = jersey(img, p) else {
                    continue;
                };
                let mut d = shirt.dist(self.shirt, 0.45);
                if let (Some(shorts), Some(c)) = (self.shorts, legs(img, p)) {
                    d = 0.7 * d + 0.3 * c.dist(shorts, 0.45);
                }
                if d > 22. {
                    continue;
                }
                if let Some((pos, t)) = self.last
                    && (0.0..0.4).contains(&(now - t))
                {
                    let delta = (pos.x - f.x).abs() + (pos.y - f.y).abs();
                    if delta > 0.16 {
                        continue;
                    }
                    d += 35. * delta;
                }
                d
            };
            if score < first {
                second = first;
                first = score;
                best = Some(i);
            } else {
                second = second.min(score);
            }
        }
        let i = best?;
        if second - first < if marker.is_some() { 0.018 } else { 7. } {
            return None;
        }
        let p = &people[i];
        if marker.is_some()
            && let Some(color) = jersey(img, p)
        {
            if self.samples == 0 || color.dist(self.shirt, 0.45) > 22. {
                if self.samples >= 3 {
                    return None;
                }
                self.shirt = color;
                self.shorts = None;
                self.samples = 0;
            }
            if self.confirmed.is_none_or(|t| now > t) {
                self.shirt = self.shirt.blend(color, 0.2);
                if let Some(next) = legs(img, p) {
                    self.shorts = Some(self.shorts.map_or(next, |old| old.blend(next, 0.2)));
                }
                self.samples = (self.samples + 1).min(3);
                self.confirmed = Some(now);
            }
        }
        self.last = Some((foot(p), now));
        Some(i)
    }
}
