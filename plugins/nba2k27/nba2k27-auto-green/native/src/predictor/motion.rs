use super::pixels::{Image, Rect};
use crate::{live_v3::*, signal::Signal};
use serde_json::{Value, json};

#[cfg(test)]
pub(super) fn held(c: &Value, tap: bool, rhythm: bool, button: i64) -> bool {
    crate::signal::legacy(c, &Value::Null, |s| trigger_held(s, tap, rhythm, button))
}
pub(super) fn trigger_held(signal: &Signal<'_>, tap: bool, rhythm: bool, button: i64) -> bool {
    let c = signal.c;
    if c.flags & CONNECTED == 0 {
        return false;
    }
    if tap {
        return c.token > 0;
    }
    if !rhythm {
        return i64::from(c.buttons) & button != 0;
    }
    if c.flags & VIRTUAL != 0 {
        return true;
    }
    if c.assigned == 0 {
        return c.held_since > 0 || c.token > 0;
    }
    let mut mask = u32::from(c.buttons) | ((c.paddles & 15) << 18);
    if c.lt >= 30 {
        mask |= 0x10000;
    }
    if c.rt >= 30 {
        mask |= 0x20000;
    }
    mask & c.assigned != 0
}

// The online scoreboard has two colored panels and a dark clock. Requiring
// two full rows avoids inferring competition from a missing meter cap.
pub(super) fn scoreboard(f: &Image<'_>) -> bool {
    let (w, h) = (f.f.width, f.f.height);
    if w < 320 || h < 180 {
        return false;
    }
    f.f.queue(
        (w * 264 / 768) as i32,
        (h * 390 / 432) as i32,
        (w * 486 / 768 + 1) as i32,
        (h * 410 / 432 + 1) as i32,
    );
    let mut hits = 0;
    for row in [390, 400, 410] {
        let y = h * row / 432;
        let (mut red, mut dark, mut blue) = (0, 0, 0);
        for x in (0..64).step_by(4) {
            let l = f.raw(w * (264 + x) / 768, y);
            let c = f.raw(w * (346 + x) / 768, y);
            let r = f.raw(w * (422 + x) / 768, y);
            red += i32::from(l.r > l.b + 35 && l.r > l.g + 26);
            blue += i32::from(r.b > r.r + 35 && r.b > r.g + 15);
            dark += i32::from(c.hi() < 85);
        }
        hits += i32::from(red >= 10 && blue >= 10 && dark >= 10);
    }
    hits >= 2
}

#[cfg(test)]
pub(super) fn read(trigger: &Value, moving: bool, ms: f64) -> Value {
    movement(
        super::i(trigger, "timestamp"),
        &crate::signal::history(trigger),
        moving,
        ms,
    )
}
pub(super) fn movement(press: i64, history: &[Poll], moving: bool, ms: f64) -> Value {
    let Some(last) = history.last().filter(|p| press > 0 && p.at == press) else {
        return Value::Null;
    };
    let mut next = press;
    let (mut peak, mut run, mut held) = (0f64, 0f64, 0.);
    let (mut stopped, mut released) = (None, None);
    let (mut n, mut deflected) = (0, 0);
    for p in history.iter().rev() {
        let t = p.at;
        if t <= 0 {
            break;
        }
        let dt = (next - t) as f64 * ms;
        let age = (press - t) as f64 * ms;
        if age > 500. || dt > 40. || n > 0 && dt <= 0. {
            break;
        }
        n += 1;
        next = t;
        let travel = f64::from(p.x).hypot(f64::from(p.y)) / 32768.;
        peak = peak.max(travel);
        if travel < 0.5 {
            if deflected >= 2 && held >= 25. {
                break;
            }
            held = 0.;
            run = 0.;
            deflected = 0;
            stopped = None;
            released = None;
            continue;
        }
        deflected += 1;
        held += dt;
        run = run.max(travel);
        stopped.get_or_insert(age);
        if p.rt >= 128 && last.rt < 128 {
            released.get_or_insert(age);
        }
    }
    if n < 2 {
        return Value::Null;
    }
    let sustained = deflected >= 2 && held >= 25.;
    if !sustained {
        released = None;
    }
    let quick = !moving && sustained && run >= 0.75 && stopped.is_some_and(|v| v <= 300.);
    json!({"quickStop":quick,"peakTravel":peak.min(1.),"lastMovementMs":stopped,"sprintReleaseMs":released,"samples":n})
}

#[derive(Default)]
struct Patch {
    x: i32,
    y: i32,
    luma: [u8; 25],
}
#[derive(Default)]
pub(super) struct Pan {
    patches: [Patch; 4],
    count: usize,
}
fn lum(f: &Image<'_>, x: i32, y: i32) -> u8 {
    let p = f.raw(x as usize, y as usize);
    ((p.r + 2 * p.g + p.b) / 4) as u8
}
impl Pan {
    pub fn capture(&mut self, f: &Image<'_>, r: Rect) {
        self.count = 0;
        let s = (f.f.height as i32 / 180).max(2);
        for side in [-1., 1.] {
            for t in [-0.25, 1.25] {
                let x = ((r.l + r.r) * 0.5 + side * 0.19 * f.h()).round_ties_even() as i32;
                let y = (r.t + (r.b - r.t) * t).round_ties_even() as i32;
                if x < 2 * s
                    || y < 2 * s
                    || x + 2 * s >= f.f.width as i32
                    || y + 2 * s >= f.f.height as i32
                {
                    continue;
                }
                f.f.queue(x - 2 * s, y - 2 * s, x + 2 * s + 1, y + 2 * s + 1);
                let patch = &mut self.patches[self.count];
                patch.x = x;
                patch.y = y;
                let (mut lo, mut hi) = (255, 0);
                for (j, v) in patch.luma.iter_mut().enumerate() {
                    *v = lum(f, x + (j as i32 % 5 - 2) * s, y + (j as i32 / 5 - 2) * s);
                    lo = lo.min(*v);
                    hi = hi.max(*v);
                }
                self.count += usize::from(hi - lo >= 40);
            }
        }
    }
    pub fn displacement(&self, f: &Image<'_>) -> Option<(f64, f64)> {
        if self.count < 2 {
            return None;
        }
        let s = (f.f.height as i32 / 180).max(2);
        let step = (s / 2).max(2);
        let mut votes = [(0i32, 0i32); 4];
        let mut n = 0;
        for p in &self.patches[..self.count] {
            let (w, h) = (f.f.width as i32, f.f.height as i32);
            let left = (p.x - 10 * step).max(2 * s);
            let right = (p.x + 10 * step).min(w - 2 * s - 1);
            let top = (p.y - 4 * step).max(2 * s);
            let bottom = (p.y + 4 * step).min(h - 2 * s - 1);
            f.f.queue(
                left - 2 * s,
                top - 2 * s,
                right + 2 * s + 1,
                bottom + 2 * s + 1,
            );
            let cost = |x: i32, y: i32, bound: i32| {
                let mut error = 0;
                for (j, &v) in p.luma.iter().enumerate() {
                    let sample = lum(f, x + (j as i32 % 5 - 2) * s, y + (j as i32 / 5 - 2) * s);
                    error += v.abs_diff(sample) as i32;
                    if error >= bound {
                        break;
                    }
                }
                error
            };
            let still = cost(p.x, p.y, 525);
            if still <= 75 {
                continue;
            }
            let mut best = (still - 75).min(450);
            let mut vote = None;
            for i in -4..=4 {
                for j in -10..=10 {
                    let x = p.x + j * step;
                    let y = p.y + i * step;
                    if x < left || x > right || y < top || y > bottom {
                        continue;
                    }
                    let error = cost(x, y, best);
                    if error < best {
                        best = error;
                        vote = Some((j * step, i * step));
                    }
                }
            }
            if let Some((x, y)) = vote {
                for &(a, b) in &votes[..n] {
                    if x.abs_diff(a) <= step as u32 && y.abs_diff(b) <= step as u32 {
                        return Some(((x + a) as f64 * 0.5, (y + b) as f64 * 0.5));
                    }
                }
                votes[n] = (x, y);
                n += 1;
            }
        }
        None
    }
}
