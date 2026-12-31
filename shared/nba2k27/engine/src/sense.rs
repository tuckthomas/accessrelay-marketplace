//! Detection history is indexed by observed picture. A predicted position
//! never counts as a new confirmed possession.
use super::*;
#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
pub enum Motion {
    #[default]
    Unknown,
    Handled,
    Pass,
    Shot,
    Loose,
}
#[derive(Clone, Copy, Default)]
pub struct Read {
    pub observed: Option<Point>,
    pub predicted: Option<Point>,
    pub rim: Option<Region>,
    pub repeated: bool,
    pub handler: Option<usize>,
    pub contested: bool,
    pub changed: bool,
    pub motion: Motion,
}
#[derive(Default)]
pub struct Sense {
    ball: Option<Point>,
    handler: Option<Point>,
    next: Option<Point>,
    velocity: Point,
    seen: f64,
    handled_at: f64,
    head: f64,
    beside: f64,
    next_at: f64,
    frame: Option<i64>,
    free: u32,
}
pub fn rim(objects: &[Detection]) -> Option<Region> {
    let mut best = 0.;
    let mut found = None;
    for o in objects {
        if o.label.read() != Ok("rim") || o.confidence <= best {
            continue;
        }
        best = o.confidence;
        found = Some(o.bounds);
    }
    found
}
impl Sense {
    fn flight(&self, pos: Option<Point>) -> Motion {
        let Some(at) = pos.filter(|_| self.free >= 2) else {
            return Motion::Unknown;
        };
        if self.handler.is_some() && self.velocity.y < -0.25 && at.y < self.head {
            Motion::Shot
        } else if self.velocity.x.abs() + self.velocity.y.abs() > 0.3 {
            Motion::Pass
        } else {
            Motion::Loose
        }
    }
    fn cost(at: Point, p: &Person, aspect: f64) -> f64 {
        let size = p.bounds.height;
        let mut wrist = f64::INFINITY;
        for k in &p.keypoints[9..=10] {
            if k.confidence >= 0.35 {
                wrist = wrist.min(distance(at, point(k.x, k.y), aspect) / size);
            }
        }
        if wrist <= 0.19 {
            return wrist;
        }
        let f = foot(p);
        if at.y < p.bounds.top + 0.3 * size || at.y > f.y + 0.05 * size {
            return f64::INFINITY;
        }
        let body = (at.x - f.x).abs() * aspect / size;
        if body <= 0.45 {
            0.19 + body
        } else {
            f64::INFINITY
        }
    }
    fn closest(ball: Option<Point>, people: &[Person], aspect: f64) -> (Option<usize>, bool) {
        let Some(at) = ball else {
            return (None, false);
        };
        let (mut p, mut best, mut second) = (None, f64::INFINITY, f64::INFINITY);
        for (n, b) in people.iter().enumerate() {
            if b.confidence < 0.35 || b.bounds.height < 0.06 {
                continue;
            }
            let cost = Self::cost(at, b, aspect);
            if cost < best {
                p = Some(n);
                second = best;
                best = cost;
            } else {
                second = second.min(cost);
            }
        }
        if best.is_finite() && second - best < 0.06 {
            (None, true)
        } else {
            (p, false)
        }
    }
    pub fn observe(&mut self, q: &Input, v: &View<'_>) -> Read {
        if !current(q) {
            return Read::default();
        }
        let image = Image::new(v);
        let aspect = image.aspect();
        let now = q.frame.object_capture as f64 / q.frequency as f64;
        let dt = now - self.seen;
        let repeated = Some(q.frame.object_sequence) == self.frame;
        if !repeated && (dt <= 0. || dt > 0.4) {
            *self = Self::default();
        }
        let predicted = if repeated {
            self.ball
        } else {
            self.ball
                .map(|p| point(p.x + self.velocity.x * dt, p.y + self.velocity.y * dt))
        };
        let ball = ball::center(v.objects, predicted, aspect);
        let (holder, contested) = Self::closest(ball.or(predicted), v.people, aspect);
        let mut read = Read {
            observed: ball,
            repeated,
            contested,
            rim: rim(v.objects),
            predicted: predicted.filter(|_| ball.is_none()),
            ..Default::default()
        };
        let same = |at: Point, i: usize| {
            distance(at, foot(&v.people[i]), aspect) < 0.35 * v.people[i].bounds.height
        };
        let last = holder.filter(|&i| self.handler.is_some_and(|h| same(h, i)));
        if repeated {
            read.handler = last;
            read.motion = if last.is_some() {
                Motion::Handled
            } else {
                self.flight(ball)
            };
            return read;
        }
        self.frame = Some(q.frame.object_sequence);
        let Some(at) = ball else {
            if self.free == 0 && !contested && last.is_some() {
                read.handler = last;
                read.motion = Motion::Handled;
            }
            self.next = None;
            return read;
        };
        if let Some(p) = predicted {
            self.velocity = if distance(p, at, aspect) > 0.05 + 2.7 * dt {
                Point::default()
            } else {
                point(
                    (self.velocity.x + 0.6 * (at.x - p.x) / dt).clamp(-3., 3.),
                    (self.velocity.y + 0.6 * (at.y - p.y) / dt).clamp(-3., 3.),
                )
            };
        }
        self.ball = Some(at);
        self.seen = now;
        let Some(i) = holder else {
            self.next = None;
            self.free = self.free.saturating_add(1);
            if !contested {
                read.motion = self.flight(ball);
            }
            return read;
        };
        self.free = 0;
        let f = foot(&v.people[i]);
        if last.is_none() || now - self.handled_at > 1. {
            let beside = (at.x - f.x) * aspect / v.people[i].bounds.height;
            let stayed = self.next.is_some_and(|x| same(x, i))
                && (beside - self.beside).abs() <= 3. * (now - self.next_at);
            self.beside = beside;
            self.next_at = now;
            if !stayed {
                self.next = Some(f);
                return read;
            }
            read.changed = self.handler.is_some() && last.is_none();
        }
        self.handler = Some(f);
        self.handled_at = now;
        self.head = v.people[i].bounds.top;
        self.next = None;
        read.handler = Some(i);
        read.motion = Motion::Handled;
        read
    }
}
