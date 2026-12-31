use super::*;
use std::ops::{Add, Mul, Neg, Sub};
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Feet {
    pub x: f64,
    pub y: f64,
}
pub fn ft(x: f64, y: f64) -> Feet {
    Feet { x, y }
}
impl Add for Feet {
    type Output = Self;
    fn add(self, r: Self) -> Self {
        ft(self.x + r.x, self.y + r.y)
    }
}
impl Sub for Feet {
    type Output = Self;
    fn sub(self, r: Self) -> Self {
        ft(self.x - r.x, self.y - r.y)
    }
}
impl Mul<f64> for Feet {
    type Output = Self;
    fn mul(self, r: f64) -> Self {
        ft(self.x * r, self.y * r)
    }
}
impl Neg for Feet {
    type Output = Self;
    fn neg(self) -> Self {
        self * (-1.)
    }
}
impl Feet {
    pub fn len(self) -> f64 {
        self.x.hypot(self.y)
    }
    pub fn unit(self) -> Self {
        let n = self.len();
        if n > 1e-6 {
            self * (1. / n)
        } else {
            Self::default()
        }
    }
    pub fn dot(self, b: Self) -> f64 {
        self.x * b.x + self.y * b.y
    }
}
#[derive(Clone, Copy, Default, Debug)]
pub struct Rim {
    pub x: f64,
    pub y: f64,
    pub width: f64,
}
impl From<Region> for Rim {
    fn from(r: Region) -> Self {
        let p = middle(r);
        Self {
            x: p.x,
            y: p.y,
            width: r.width,
        }
    }
}
#[derive(Clone, Copy, Debug)]
pub struct Court {
    aspect: f64,
    pub horizon: f64,
    sin: f64,
    cos: f64,
    across: f64,
    out: f64,
    pub scale: f64,
}
impl Court {
    pub fn project(r: Rim, aspect: f64, scale: f64) -> Option<Self> {
        if !(1.0..=3.).contains(&aspect)
            || !(0.05..=0.55).contains(&r.y)
            || !r.x.is_finite()
            || !r.width.is_finite()
            || r.width <= 0.
        {
            return None;
        }
        let scale = if scale.is_finite() {
            scale.clamp(0.75, 1.35)
        } else {
            1.
        };
        let span = r.width * aspect * 10. / 1.7;
        let slope = (0.5 - r.y + span) / 1.05;
        let offset = (span * (1. + slope * slope).sqrt()).clamp(0.1, 0.29);
        let horizon = r.y - offset;
        let t = 0.5 - horizon;
        let hyp = t.hypot(1.05);
        let (sin, cos) = (t / hyp, 1.05 / hyp);
        let depth = 10.5 / (cos * offset);
        Some(Self {
            aspect,
            scale,
            horizon,
            sin,
            cos,
            across: (r.x - 0.5) * aspect * depth / 1.05,
            out: (depth - 10. * sin) / cos,
        })
    }
    pub fn screen(self, p: Feet) -> Point {
        let depth = (self.out - p.y / self.scale) * self.cos + 20. * self.sin;
        point(
            0.5 + (p.x / self.scale + self.across) * 1.05 / (self.aspect * depth),
            self.horizon + 21. / (self.cos * depth),
        )
    }
    pub fn floor(self, p: Point) -> Feet {
        let depth = 21. / (self.cos * (p.y - self.horizon).max(0.03));
        ft(
            ((p.x - 0.5) * self.aspect * depth / 1.05 - self.across) * self.scale,
            (self.out - (depth - 20. * self.sin) / self.cos) * self.scale,
        )
    }
    pub fn boundary(self, img: Image<'_>) -> Boundary {
        let mut top = self.screen(ft(0., -5.25)).y;
        if !img.full() || !(0.12..=0.75).contains(&top) {
            return Boundary {
                court: self,
                top,
                left: -25.,
                right: 25.,
            };
        }
        let align = |side: i32, top: f64| {
            let mut best = 0.;
            let mut score = 22.;
            let step = (img.h / 360).max(1);
            for n in -6i32..=6 {
                let shift = n as f64 * 0.4;
                let (mut sum, mut count, mut strong) = (0, 0, 0);
                for i in 0..42 {
                    let y = top + (0.88 - top) * (i + 2) as f64 / 46.;
                    let p = if side == 0 {
                        self.screen(ft(i as f64 - 20.5, -5.25 + shift))
                    } else {
                        self.screen(ft(side as f64 * 25. + shift, self.floor(point(0.5, y)).y))
                    };
                    let (x, y) = (
                        (p.x * img.w as f64).round_ties_even() as usize,
                        (p.y * img.h as f64).round_ties_even() as usize,
                    );
                    if x < step || x >= img.w - step || y < step || y >= img.h - step {
                        continue;
                    }
                    let (dx, dy) = if side == 0 { (0, step) } else { (step, 0) };
                    let a = img.rgb(x - dx, y - dy);
                    let b = img.rgb(x + dx, y + dy);
                    let contrast = (a[0] - b[0]).abs() + (a[1] - b[1]).abs() + (a[2] - b[2]).abs();
                    sum += (contrast / 3).min(65);
                    strong += (contrast > 60) as i32;
                    count += 1;
                }
                if count < 14 || (strong as f64) < count as f64 * 0.48 {
                    continue;
                }
                let quality = sum as f64 / count as f64 - n.abs() as f64;
                if quality > score {
                    score = quality;
                    best = shift;
                }
            }
            best
        };
        top = self.screen(ft(0., -5.25 + align(0, top))).y;
        Boundary {
            court: self,
            top,
            left: -25. + align(-1, top),
            right: 25. + align(1, top),
        }
    }
}
#[derive(Clone, Copy)]
pub struct Boundary {
    pub court: Court,
    pub top: f64,
    pub left: f64,
    pub right: f64,
}
impl Boundary {
    pub fn contains(self, p: &Person) -> bool {
        let mut f = foot(p);
        let (a, b) = (p.keypoints[15], p.keypoints[16]);
        if a.confidence >= 0.45
            && b.confidence >= 0.45
            && ((a.x + b.x) * 0.5 - f.x).abs() < p.bounds.width * 0.45
        {
            f.x = (a.x + b.x) * 0.5;
        }
        if f.y < self.top || f.y >= 0.89 || f.y > 0.78 && !(0.08..=0.92).contains(&f.x) {
            return false;
        }
        let at = self.court.floor(f);
        (self.left..=self.right).contains(&at.x) && at.y <= 88.75
    }
    pub fn subject(p: &Person, marker: Option<Point>) -> bool {
        let f = foot(p);
        marker.is_some_and(|m| (f.x - m.x).abs() < 0.025 && (f.y - m.y + 0.025).abs() < 0.035)
    }
}
pub fn scoreboard(img: Image<'_>) -> bool {
    let (mut blue, mut panel) = (0, 0);
    for line in 0..6 {
        let y = ((0.932 + line as f64 * 0.007) * img.h as f64) as usize;
        let [r, _, b] = img.rgb((0.215 * img.w as f64) as usize, y);
        blue += (b > r + 55 && b > 95) as i32;
        let [r, _, b] = img.rgb((0.32 * img.w as f64) as usize, y);
        panel += (b > 40 && b < 100 && b > r + 15) as i32;
    }
    blue >= 3 && panel >= 3
}
#[cfg(test)]
mod cases {
    use super::*;
    #[test]
    fn floor_and_screen_round_trip() {
        for scale in [0.75, 1., 1.35] {
            let c = Court::project(
                Rim {
                    x: 0.48,
                    y: 0.2,
                    width: 0.021,
                },
                16. / 9.,
                scale,
            )
            .unwrap();
            for p in [ft(0., 0.), ft(11., 8.), ft(-15., 17.)] {
                assert!((c.floor(c.screen(p)) - p).len() < 1e-8);
            }
        }
    }
}
