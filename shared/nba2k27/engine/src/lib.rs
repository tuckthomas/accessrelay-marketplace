//! Shared court reading used by the independently packaged controllers.
use accessrelay_engine_policy::prelude::*;
pub mod ball;
pub mod sense;
#[derive(Clone, Copy)]
pub struct Image<'a> {
    pub w: usize,
    pub h: usize,
    pub stride: usize,
    pub data: &'a [u8],
}
impl<'a> Image<'a> {
    pub fn new(v: &View<'a>) -> Self {
        Self {
            w: v.request.width as usize,
            h: v.request.height as usize,
            stride: v.request.stride as usize,
            data: v.pixels,
        }
    }
    pub fn aspect(self) -> f64 {
        self.w as f64 / self.h as f64
    }
    pub fn rgb(self, x: usize, y: usize) -> [i32; 3] {
        if x >= self.w || y >= self.h {
            return [0; 3];
        }
        let i = x * 4 + y * self.stride;
        [
            self.data[i + 2] as i32,
            self.data[i + 1] as i32,
            self.data[i] as i32,
        ]
    }
    pub fn full(self) -> bool {
        self.w >= 640
            && self.h >= 360
            && self.stride >= self.w * 4
            && self.data.len() >= self.h * self.stride
    }
}
pub fn distance(a: Point, b: Point, aspect: f64) -> f64 {
    ((a.x - b.x) * aspect).hypot(a.y - b.y)
}
pub fn point(x: f64, y: f64) -> Point {
    Point { x, y }
}
pub fn foot(p: &Person) -> Point {
    point(
        p.bounds.left + 0.5 * p.bounds.width,
        p.bounds.top + p.bounds.height,
    )
}
pub fn middle(r: Region) -> Point {
    point(r.left + r.width * 0.5, r.top + r.height * 0.5)
}
pub fn current(q: &Input) -> bool {
    q.frame.object_state == 5 && q.frame.object_mode != 0
}
pub fn drives(q: &Input) -> bool {
    current(q) && q.frame.object_mode == 2
}
/// The detector only watches. The add-on's own search decides.
pub fn compares(q: &Input) -> bool {
    current(q) && q.frame.object_mode == 1
}
/// Zero means that a method found nothing.
pub fn compare(search: i32, detector: i32) -> u32 {
    match (search, detector) {
        (a, b) if a == b => AGREED,
        (0, _) => DETECTOR_ONLY,
        (_, 0) => SEARCH_ONLY,
        _ => DIFFERENT,
    }
}
pub mod arrows;
pub mod basket;
pub mod court;
pub mod defense;
pub mod drive;
pub mod identity;
pub mod marker;
