use accessrelay_engine_policy::prelude::*;
pub struct Hud<'a> {
    w: usize,
    h: usize,
    stride: usize,
    bytes: &'a [u8],
}
impl<'a> Hud<'a> {
    pub fn new(v: &View<'a>) -> Self {
        Self {
            w: v.request.width as usize,
            h: v.request.height as usize,
            stride: v.request.stride as usize,
            bytes: v.pixels,
        }
    }
    fn valid(&self) -> bool {
        self.w >= 640
            && self.h >= 360
            && self.stride >= self.w * 4
            && self.bytes.len() >= self.stride * self.h
    }
    fn index(&self, x: i32, y: i32, scale: usize) -> usize {
        (2 * y + 1) as usize * self.h / (1440 * scale) * self.stride
            + (2 * x + 1) as usize * self.w / (2560 * scale) * 4
    }
    fn ink(&self, x: i32, y: i32, scale: usize, low: u8, spread: u8) -> bool {
        let i = self.index(x, y, scale);
        let (a, b, c) = (self.bytes[i], self.bytes[i + 1], self.bytes[i + 2]);
        let min = a.min(b).min(c);
        min > low && a.max(b).max(c) - min < spread
    }
    fn ammo(&self, top: i32) -> bool {
        let (mut rows, mut broad, mut above, mut below, mut right) = (0, 0, 0, 0, 0);
        for y in -4..18 {
            let mut n = 0;
            for x in 1196..1256 {
                let hit = self.ink(x, top + y, 1, 143, 34) as i32;
                n += hit;
                if (1243..1255).contains(&x) && (0..14).contains(&y) {
                    right += hit;
                }
            }
            if y < -1 {
                above += n;
            }
            if y > 14 {
                below += n;
            }
            if above >= 50 || below >= 50 {
                return false;
            }
            if (0..14).contains(&y) {
                rows += (n >= 9) as i32;
                broad += (n > 50) as i32;
            }
        }
        rows >= 11 && broad <= 2 && right > 28
    }
    fn contrast(&self, vertical: bool, at: i32) -> i32 {
        let pair = |k| {
            let (x, y) = if vertical { (k, at) } else { (at, k) };
            self.bytes[self.index(640 + x, 360 + y, 1) + 1] as i32
        };
        2 * (pair(-1) + pair(0)) - pair(-4) - pair(-3) - pair(2) - pair(3)
    }
    pub fn visible(&self) -> bool {
        self.valid()
            && (self.ammo(46)
                || self.ammo(71)
                || (3..=24).any(|start| {
                    let mut sides = [0; 3];
                    for i in start..start + 5 {
                        sides[0] += self.contrast(false, -i - 1);
                        sides[1] += self.contrast(false, i);
                        sides[2] += self.contrast(true, i);
                    }
                    sides.iter().all(|x| *x > 360)
                }))
    }
    fn digit(&self, x: i32, top: i32) -> i32 {
        let row = |y: i32| {
            let on = |n: i32| self.ink(x + n, top + y, 2, 140, 38) as i32;
            on(3) * 4 + on(10) * 2 + on(17)
        };
        match (row(3), row(9), row(14), row(19), row(25)) {
            (0, 0, 0, 0, 0) => -2,
            (7, 5, 5, 5, 7) => 0,
            (2 | 6, 2, 2, 2, 7) => 1,
            (7, 1, 7, 4, 7) => 2,
            (7, 1, 7, 1, 7) => 3,
            (5, 5, 7, 1, 1) => 4,
            (7, 4, 7, 1, 7) => 5,
            (7, 4, 7, 5, 7) => 6,
            (7, 1 | 3, 2 | 3, 2 | 6, 4 | 6) => 7,
            (7, 5, 7, 5, 7) => 8,
            (7, 5, 7, 1, 7) => 9,
            _ => -1,
        }
    }
    fn row(&self, top: i32) -> Option<i32> {
        let mut x = 2489;
        if self.digit(x, top) < 0 {
            return None;
        }
        for _ in 0..3 {
            if self.digit(x - 23, top) < 0 {
                break;
            }
            x -= 23;
        }
        if self.digit(x - 23, top) != -2 {
            return None;
        }
        x -= 45;
        let units = self.digit(x, top);
        if units < 0 {
            return None;
        }
        let tens = self.digit(x - 23, top);
        if tens == -2 {
            return Some(units);
        }
        if tens < 0 {
            return None;
        }
        let hundreds = self.digit(x - 46, top);
        if hundreds == -2 {
            return (tens > 0).then_some(tens * 10 + units);
        }
        (hundreds > 0).then_some(hundreds * 100 + tens * 10 + units)
    }
    pub fn magazine(&self) -> Option<i32> {
        if !self.valid() {
            return None;
        }
        self.row(141).or_else(|| self.row(91))
    }
}
