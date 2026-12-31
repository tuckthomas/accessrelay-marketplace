use super::court::*;
use std::collections::VecDeque;
#[derive(Clone, Copy, Default)]
pub struct Body {
    pub at: Feet,
    pub velocity: Feet,
    pub certainty: f64,
}
#[derive(Default)]
pub struct History {
    samples: VecDeque<(f64, Feet)>,
}
impl History {
    pub fn clear(&mut self) {
        self.samples.clear();
    }
    pub fn observe(&mut self, now: f64, at: Feet) -> Body {
        if let Some(&(t, p)) = self.samples.back()
            && (now <= t || now - t > 0.35 || (at - p).len() > 1.25 + 24. * (now - t))
        {
            self.clear();
        }
        while self.samples.front().is_some_and(|(t, _)| now - t > 0.55) || self.samples.len() >= 64
        {
            self.samples.pop_front();
        }
        let first = self.samples.front().copied().unwrap_or((now, at));
        let (t, p) = self
            .samples
            .iter()
            .rev()
            .find(|(t, _)| now - t >= 0.10)
            .copied()
            .unwrap_or(first);
        self.samples.push_back((now, at));
        let dt = now - t;
        let delta = at - p;
        if dt < 0.025 || delta.len() < 0.20 {
            return Body {
                at,
                ..Default::default()
            };
        }
        let mut v = delta.unit() * (delta.len() / dt).min(18.);
        let mut certainty = 0.45;
        if t - first.0 >= 0.06 {
            let prior = p - first.1;
            let agreement = v.unit().dot(prior.unit());
            if prior.len() > 0.25 && agreement < -0.25 {
                self.clear();
                self.samples.extend([(t, p), (now, at)]);
                certainty = 0.20;
            } else if prior.len() > 0.25 && agreement > 0. {
                let mut trend = (at - first.1) * (1. / (now - first.0));
                if trend.len() > 18. {
                    trend = trend.unit() * 18.;
                }
                v = v + (trend - v) * (0.4 * agreement);
                certainty += 0.55 * agreement;
            }
        }
        Body {
            at,
            velocity: v,
            certainty: certainty * ((v.len() - 1.) / 6.).clamp(0., 1.),
        }
    }
}
#[derive(Default)]
pub struct Stance {
    held: bool,
    next: f64,
}
impl Stance {
    pub fn update(&mut self, t: f64, gap: f64, speed: f64, sprint: bool) -> bool {
        if self.held && (sprint || speed >= 0.8 || gap > 7.) {
            self.held = false;
            self.next = t + 0.5;
        }
        if !self.held && !sprint && speed <= 0.45 && gap <= 5.5 && t >= self.next {
            self.held = true;
        }
        self.held
    }
}
pub fn intercept(
    me: Body,
    other: Body,
    others: impl Iterator<Item = Feet>,
    delay: f64,
    distance: f64,
) -> (Feet, Feet) {
    let certainty = other.certainty.clamp(0., 1.);
    let expected = other.at + other.velocity * (delay * certainty);
    let n = expected.len();
    let rush = (-other.velocity.dot(expected.unit())).max(0.);
    let gap = (distance + 2.5 * (1. - certainty) + 0.3 * rush).min(n * 0.5);
    let mut target = expected.unit() * (n - gap).min(30. - distance);
    let mine = me.at + me.velocity * delay;
    let path = target - mine;
    if path.len() >= 2. {
        let along = path.unit();
        let across = ft(along.y, -along.x);
        for body in others {
            let diff = body - mine;
            let ahead = diff.dot(along);
            let side = diff.dot(across);
            if ahead >= 0.5 && ahead <= path.len().min(6.) && side.abs() <= 1.8 {
                target = body + across * if side > 0. { -2.2 } else { 2.2 };
                break;
            }
        }
    }
    let error = target - mine;
    if error.len() < 0.5 && other.velocity.len() < 2. {
        return (Feet::default(), target);
    }
    let speed = other.velocity * (0.6 * certainty) + error * 4.;
    (speed * (1. / speed.len().max(18.)), target)
}
