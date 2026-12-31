use accessrelay_engine_policy::prelude::*;
use gta_vi_policy::{Settings, Target, add, candidate, distance, hud::Hud, steer};
fn locate(p: &Person) -> Option<Target> {
    if !candidate(p, 0.35, 0.06, 0.82) {
        return None;
    }
    let b = p.bounds;
    let k = &p.keypoints;
    let visible = |i: usize, c: f64| {
        k[i].confidence >= c
            && (b.left..=b.left + b.width).contains(&k[i].x)
            && (b.top..=b.top + b.height).contains(&k[i].y)
    };
    if !visible(5, 0.4) && !visible(6, 0.4) {
        return None;
    }
    let mut best = None;
    let mut quality = 0.;
    for i in 11..=12 {
        if !visible(i, 0.45) || !visible(i + 2, 0.50) {
            continue;
        }
        let (a, z) = (k[i], k[i + 2]);
        if a.y < b.top + 0.28 * b.height
            || z.y - a.y < b.height * 0.055
            || z.y - a.y > b.height * 0.45
        {
            continue;
        }
        let foot = visible(i + 4, 0.45) && k[i + 4].y > z.y;
        if !foot && (p.confidence < 0.70 || z.confidence < 0.72) {
            continue;
        }
        let q = a.confidence.min(z.confidence) + if foot { 0.1 } else { 0. };
        if q > quality {
            quality = q;
            best = Some(i);
        }
    }
    let i = best?;
    let (a, z) = (k[i], k[i + 2]);
    let other = if visible(23 - i, 0.35) { k[23 - i] } else { a };
    Some(Target {
        x: (a.x + other.x) * 0.5,
        y: (a.y + other.y) * 0.5,
        height: b.height,
        aim: Point {
            x: a.x + 0.72 * (z.x - a.x),
            y: a.y + 0.72 * (z.y - a.y),
        },
        score: quality * p.confidence,
    })
}
struct Track {
    pose: Target,
    seen: i64,
    shots: u32,
}
#[derive(Default)]
struct Run {
    target: Option<usize>,
    request: u32,
    ack: u32,
    completed: u32,
    aligned: i64,
    last_shot: i64,
    last_hud: i64,
    last_mag: Option<i32>,
    before: Option<i32>,
    stable: u32,
    misses: u32,
    waiting: bool,
    flicks: i32,
}
struct Legs {
    settings: Settings,
    people: Vec<Track>,
    visible: Vec<Target>,
    available: Vec<usize>,
    state: Run,
}
impl Legs {
    fn associate(&mut self, v: &View<'_>, now: i64, aspect: f64, hz: i64) {
        self.visible.clear();
        for p in v.people.iter().filter_map(locate) {
            add(&mut self.visible, p, aspect);
        }
        while !self.visible.is_empty() {
            let mut found = None;
            let mut best = f64::MAX;
            for (n, t) in self.people.iter().enumerate() {
                if t.seen == now {
                    continue;
                }
                for (k, leg) in self.visible.iter().enumerate() {
                    let ratio = leg.height / t.pose.height;
                    if !(0.55..=1.8).contains(&ratio) {
                        continue;
                    }
                    let delta = distance(leg.x - t.pose.x, leg.y - t.pose.y, aspect);
                    if delta > 0.022 + ((now - t.seen) as f64 * 0.55 / hz as f64).min(0.045) {
                        continue;
                    }
                    let cost = delta + ratio.ln().abs() * 0.035;
                    if cost < best {
                        best = cost;
                        found = Some((n, k));
                    }
                }
            }
            let Some((n, k)) = found else {
                break;
            };
            self.people[n].pose = self.visible.remove(k);
            self.people[n].seen = now;
        }
        for &pose in &self.visible {
            if self.people.len() < 64 {
                self.people.push(Track {
                    pose,
                    seen: now,
                    shots: 0,
                });
            }
        }
        self.available.clear();
        self.available.extend(
            self.people
                .iter()
                .enumerate()
                .filter(|(_, t)| t.seen == now && t.shots < self.settings.count)
                .map(|(n, _)| n),
        );
        self.available
            .sort_unstable_by(|a, b| self.people[*a].pose.x.total_cmp(&self.people[*b].pose.x));
    }
}
fn pause(r: &mut Run, d: &mut Decision, stop: bool, text: &str) -> Result<(), i32> {
    r.aligned = 0;
    if stop {
        d.flags |= STOP;
    }
    d.message.put(text)
}
impl Policy for Legs {
    const ID: &'static str = "gta-vi-legwork";
    fn open(c: &Config, i: &mut Info) -> Result<Self, i32> {
        Ok(Self {
            settings: Settings::read(c, i, true)?,
            people: Vec::with_capacity(64),
            visible: Vec::with_capacity(64),
            available: Vec::with_capacity(64),
            state: Run::default(),
        })
    }
    fn reset(&mut self) {
        self.people.clear();
        self.state = Run::default();
    }
    fn observe(&mut self, q: &Input, v: &View<'_>, d: &mut Decision) -> Result<(), i32> {
        let now = q.frame.capture;
        let ms = |at: i64| (now - at) as f64 * 1000. / q.frequency as f64;
        let aspect = q.frame.source_width as f64 / q.frame.source_height as f64;
        let magazine = Hud::new(v).magazine();
        let r = &mut self.state;
        let mut steps = q.owner.flicks.wrapping_sub(r.flicks);
        r.flicks = q.owner.flicks;
        if q.owner.pulse > r.ack {
            r.ack = q.owner.pulse;
            r.last_shot = now;
            r.waiting = true;
            r.aligned = 0;
        }
        r.stable = if magazine.is_some() && r.last_mag == magazine {
            r.stable.saturating_add(1)
        } else {
            1
        };
        r.last_mag = magazine;
        let Some(mag) = magazine else {
            if r.last_hud != 0 && ms(r.last_hud) > 750. {
                return pause(r, d, true, "Ammunition display lost. Release LT to reset.");
            }
            return pause(r, d, false, "Waiting for the ammunition display.");
        };
        r.last_hud = now;
        self.associate(v, now, aspect, q.frequency);
        let r = &mut self.state;
        if r.waiting && r.stable >= 2 {
            if let (Some(before), Some(n)) = (r.before, r.target)
                && mag < before
            {
                self.people[n].shots += (before - mag) as u32;
                r.waiting = false;
                r.misses = 0;
                if self.people[n].shots >= self.settings.count {
                    r.completed += 1;
                    self.available.retain(|id| *id != n);
                    r.target = None;
                    r.aligned = 0;
                    steps = 0;
                }
            } else if r.before.is_some_and(|x| mag > x) {
                return pause(r, d, true, "Magazine changed. Release LT to reset.");
            } else if ms(r.last_shot) >= 800. {
                r.waiting = false;
                r.misses += 1;
                if r.misses >= 2 {
                    return pause(
                        r,
                        d,
                        true,
                        "No round detected. Check the weapon and release LT.",
                    );
                }
            }
        }
        if mag == 0 {
            return pause(r, d, true, "Magazine empty. Reload and release LT.");
        }
        if let Some(n) = r.target
            && self.people[n].seen != now
        {
            if r.waiting || ms(self.people[n].seen) <= 900. {
                return pause(r, d, false, "Leg hidden. Waiting for a clear view.");
            }
            return pause(
                r,
                d,
                true,
                "Target lost before the last round. Release LT to reset.",
            );
        }
        if r.target.is_none() {
            let mut best = if r.completed == 0 {
                self.settings.radius
            } else {
                f64::MAX
            };
            for &n in &self.available {
                let p = self.people[n].pose.aim;
                let delta = distance(p.x - 0.5, p.y - 0.5, aspect);
                if delta <= best {
                    best = delta;
                    r.target = Some(n);
                }
            }
            r.aligned = 0;
            if r.target.is_none() {
                if r.completed > 0 {
                    return pause(
                        r,
                        d,
                        true,
                        "No more visible targets. Release LT to start again.",
                    );
                }
                return pause(r, d, false, "Looking for a visible leg near the crosshair.");
            }
        }
        if steps != 0 && !r.waiting && self.available.len() > 1 {
            let n = self.available.len() as i32;
            let i = self
                .available
                .iter()
                .position(|id| Some(*id) == r.target)
                .ok_or(INVALID)? as i32;
            r.target = Some(self.available[(i + steps % n).rem_euclid(n) as usize]);
            r.aligned = 0;
        }
        let idx = r.target.ok_or(INVALID)?;
        let t = &self.people[idx];
        let tol = (t.pose.height / aspect * 0.045).clamp(0.0025, 0.009);
        let centered = steer(
            d,
            t.pose.aim,
            aspect,
            self.settings.strength,
            tol,
            0.125,
            0.85,
        );
        if !centered || r.waiting || r.stable < 2 {
            r.aligned = 0;
        } else if r.aligned == 0 {
            r.aligned = now;
        }
        if r.aligned != 0 && ms(r.aligned) >= 65. && (r.last_shot == 0 || ms(r.last_shot) >= 320.) {
            if r.request == r.ack {
                r.request += 1;
            }
            r.before = Some(mag);
            d.pulse = r.request;
        }
        let status = if r.waiting {
            "Checking ammunition"
        } else if centered {
            "On target"
        } else {
            "Aiming"
        };
        d.message.put(&format!(
            "{status} · Target {} · {}/{} rounds · {} complete",
            idx + 1,
            t.shots,
            self.settings.count,
            r.completed
        ))
    }
}
export_policy!(Legs);
