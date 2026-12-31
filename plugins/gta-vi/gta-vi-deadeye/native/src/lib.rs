use accessrelay_engine_policy::prelude::*;
use gta_vi_policy::{Settings, Target, add, candidate, distance, hud::Hud, steer};

fn locate(p: &Person) -> Option<Target> {
    let b = p.bounds;
    let k = &p.keypoints;
    if !candidate(p, 0.30, 0.052, 0.83)
        || p.confidence < 0.65
            && k[13].confidence.max(k[14].confidence) < 0.70
            && (k[9].confidence.max(k[10].confidence) < 0.70
                || k[11].confidence.max(k[12].confidence) < 0.75)
    {
        return None;
    }
    let (mut x, mut y, mut sum, mut best, mut count) = (0., 0., 0., 0_f64, 0);
    for (i, j) in k[..5].iter().enumerate() {
        if j.confidence < 0.27 {
            continue;
        }
        let w = j.confidence * if i == 1 || i == 2 { 2. } else { 1. };
        x += w * j.x;
        y += w * j.y;
        best = best.max(j.confidence);
        sum += w;
        count += 1;
    }
    if count < 2 || best < 0.38 || k[5].confidence.max(k[6].confidence) < 0.32 {
        return None;
    }
    x /= sum;
    y /= sum;
    if x < b.left
        || x > b.left + b.width
        || y < b.top - 0.01
        || y >= b.top + b.height * 0.42
        || y < 0.
        || k[5].y.max(k[6].y) <= y
        || b.height > 0.4 && x > 0.22 && x < 0.47 && b.top + b.height > 0.79
        || (x - 0.5).abs() > 0.09
            && p.confidence < 0.70
            && k[15].confidence.max(k[16].confidence) < 0.78
    {
        return None;
    }
    Some(Target {
        x,
        y,
        height: b.height,
        aim: Point { x, y },
        score: p.confidence * best,
    })
}
struct Heads {
    settings: Settings,
    visible: Vec<Target>,
    last: Option<Target>,
    seen: i64,
    vx: f64,
    vy: f64,
    flicks: i32,
}
impl Policy for Heads {
    const ID: &'static str = "gta-vi-deadeye";
    fn open(c: &Config, i: &mut Info) -> Result<Self, i32> {
        Ok(Self {
            settings: Settings::read(c, i, false)?,
            visible: Vec::with_capacity(64),
            last: None,
            seen: 0,
            vx: 0.,
            vy: 0.,
            flicks: 0,
        })
    }
    fn reset(&mut self) {
        self.last = None;
        self.seen = 0;
        self.vx = 0.;
        self.vy = 0.;
        self.flicks = 0;
    }
    fn observe(&mut self, q: &Input, v: &View<'_>, d: &mut Decision) -> Result<(), i32> {
        let steps = q.owner.flicks.wrapping_sub(self.flicks);
        self.flicks = q.owner.flicks;
        if !Hud::new(v).visible() {
            self.last = None;
            self.seen = 0;
            self.vx = 0.;
            self.vy = 0.;
            return d
                .message
                .put("Waiting for an aiming reticle or ammunition display.");
        }
        let aspect = q.frame.source_width as f64 / q.frame.source_height as f64;
        self.visible.clear();
        for p in v.people.iter().filter_map(locate) {
            add(&mut self.visible, p, aspect);
        }
        self.visible
            .sort_unstable_by(|a, b| a.x.total_cmp(&b.x).then_with(|| a.y.total_cmp(&b.y)));
        let dt = (q.frame.capture - self.seen) as f64 / q.frequency as f64;
        if dt <= 0. || dt > 0.18 {
            self.last = None;
            self.vx = 0.;
            self.vy = 0.;
        }
        let mut index = None;
        let mut best = f64::MAX;
        for (i, t) in self.visible.iter().enumerate() {
            let cost = if let Some(prior) = self.last {
                let ratio = t.height / prior.height;
                if !(0.52..=1.9).contains(&ratio) {
                    continue;
                }
                let e = distance(
                    t.x - prior.x - self.vx * dt,
                    t.y - prior.y - self.vy * dt,
                    aspect,
                );
                if e > 0.035 + dt * 0.75 {
                    continue;
                }
                e + ratio.ln().abs() * 0.028
            } else {
                let e = distance(t.x - 0.5, t.y - 0.5, aspect);
                if e > self.settings.radius || t.score < 0.145 {
                    continue;
                }
                e
            };
            if cost < best {
                best = cost;
                index = Some(i as i32);
            }
        }
        let count = self.visible.len() as i32;
        if count == 0 || index.is_none() && steps == 0 {
            return d.message.put("Looking for a visible head.");
        }
        let i = (index.unwrap_or(if steps > 0 { -1 } else { 0 }) + steps % count).rem_euclid(count);
        let t = self.visible[i as usize];
        if let Some(last) = self.last
            && steps == 0
        {
            self.vx = 0.5 * self.vx + 0.5 * ((t.x - last.x) / dt).clamp(-0.75, 0.75);
            self.vy = 0.5 * self.vy + 0.5 * ((t.y - last.y) / dt).clamp(-0.75, 0.75);
        } else {
            self.vx = 0.;
            self.vy = 0.;
        }
        self.seen = q.frame.capture;
        self.last = Some(t);
        steer(
            d,
            t.aim,
            aspect,
            self.settings.strength,
            0.0025,
            0.135,
            0.88,
        );
        d.message.put(&format!("Head {} of {count}", i + 1))
    }
}
export_policy!(Heads);
