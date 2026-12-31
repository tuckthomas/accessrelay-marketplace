// Short-target timing references are scoped to one exact profile, meter,
// mode, camera, and capture size. Only a confirmed shot can teach a sweep.
use super::{forecast::Estimate, i, pixels::Meter};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{fs, path::PathBuf};
const LEVELS: [f64; 6] = [0.20, 0.32, 0.46, 0.64, 0.80, 1.];
#[derive(Serialize, Deserialize)]
pub(super) struct Reference {
    pub levels: Vec<f64>,
    pub times: Vec<f64>,
}
impl Reference {
    fn valid(&self) -> bool {
        (4..=6).contains(&self.levels.len())
            && self.levels.len() == self.times.len()
            && self.levels.last() == Some(&1.)
            && self.times[0] == 0.
            && self
                .times
                .last()
                .is_some_and(|v| (75.0..=3000.).contains(v))
            && self.levels[0] >= 0.2
            && self.levels.windows(2).all(|w| w[1] > w[0])
            && self.times.windows(2).all(|w| w[1] - w[0] >= 2.)
    }
    pub fn at(&self, q: f64) -> Option<(f64, f64)> {
        let end = *self.times.last()?;
        for j in 1..self.levels.len() {
            let a = self.levels[j - 1];
            let b = self.levels[j];
            if q < a || q > b {
                continue;
            }
            let v = (b - a) / (self.times[j] - self.times[j - 1]);
            return Some((end - self.times[j - 1] - (q - a) / v, v));
        }
        None
    }
}
#[derive(Default)]
pub(super) struct Sweeps {
    refs: Vec<Reference>,
    gray_refs: Vec<Reference>,
    pending: Vec<(i64, i64, Reference, bool)>,
    doc: Value,
    path: Option<PathBuf>,
    dirty: bool,
    previous: Option<(f64, Meter)>,
    opening: Option<f64>,
    initial: Option<(f64, f64)>,
    can_learn: bool,
    high: Option<(f64, f64)>,
    cross: [Option<f64>; 6],
    readings: Vec<(f64, f64)>,
    done: bool,
    gray: bool,
}
impl Sweeps {
    pub fn begin(&mut self) {
        self.high = None;
        self.cross = [None; 6];
        self.readings.clear();
        self.done = false;
        self.gray = false;
        self.opening = None;
        self.previous = None;
        self.initial = None;
        self.can_learn = true;
    }
    pub fn open(&mut self, init: &Value, dims: (usize, usize)) {
        *self = Self::default();
        let Some(dir) = init["directory"].as_str().filter(|s| !s.is_empty()) else {
            return;
        };
        let id = init["profile"]["id"]
            .as_str()
            .unwrap_or("")
            .replace('-', "");
        let key = init["tuningContextKey"].as_str().unwrap_or("");
        if id.len() != 32
            || key.len() != 64
            || !id.bytes().chain(key.bytes()).all(|c| c.is_ascii_hexdigit())
        {
            return;
        }
        let (w, h) = dims;
        let path = PathBuf::from(dir)
            .join("MeterTiming")
            .join(format!("{id}.{key}.{w}x{h}.json"));
        let meter = &init["meter"];
        self.doc = json!({"version":5,"contextKey":key,"width":w,"height":h,"graphic":meter["shotMeterGraphic"],"size":meter["shotMeterSize"],"placement":meter["shotMeterPlacement"],"camera":init["profile"]["cameraView"]});
        self.path = Some(path.clone());
        if let Some(doc) = fs::metadata(&path)
            .ok()
            .filter(|m| m.len() <= 256 * 1024)
            .and_then(|_| fs::read(path).ok())
            .and_then(|bytes| serde_json::from_slice::<Value>(&bytes).ok())
        {
            if doc["contextKey"] != key
                || doc["width"] != w
                || doc["height"] != h
                || doc["version"] != 5
            {
                self.path = None;
                return;
            }
            if let Ok(items) = serde_json::from_value::<Vec<Reference>>(doc["references"].clone()) {
                if items.len() <= 5 && items.iter().all(Reference::valid) {
                    self.refs = items;
                    self.doc = doc;
                } else {
                    self.path = None;
                }
            }
        }
    }
    pub fn confirm(&mut self, t: &Value) {
        let generation = i(t, "confirmedGeneration");
        let token = i(t, "confirmedToken");
        if let Some(k) = self
            .pending
            .iter()
            .position(|(g, n, _, _)| *g == generation && *n == token)
        {
            let (_, _, r, gray) = self.pending.remove(k);
            let refs = if gray {
                &mut self.gray_refs
            } else {
                &mut self.refs
            };
            if refs.len() == 5 {
                refs.remove(0);
            }
            refs.push(r);
            self.dirty |= !gray;
        }
    }
    pub fn save(&mut self) {
        if let Some(path) = self.path.as_ref().filter(|_| self.dirty) {
            let Some(dir) = path.parent() else { return };
            let tmp = path.with_extension(format!("{}.{:p}.tmp", std::process::id(), self));
            self.doc["references"] = json!(self.refs);
            if fs::create_dir_all(dir)
                .and_then(|_| fs::write(&tmp, self.doc.to_string()))
                .and_then(|_| fs::rename(&tmp, path))
                .is_ok()
            {
                self.dirty = false;
            } else {
                let _ = fs::remove_file(tmp);
            }
        }
    }
    pub fn post_fade(&self) -> bool {
        let [a, Some(b), Some(c), ..] = self.cross else {
            return false;
        };
        self.readings.len() >= 5
            && a.is_none_or(|v| (79.67..=95.58).contains(&(b - v)))
            && (70.28..=86.08).contains(&(c - b))
    }
    pub fn observe(
        &mut self,
        t: f64,
        m: Meter,
        target: f64,
        generation: i64,
        token: i64,
    ) -> Option<Estimate> {
        if self.done || target > 0.85 {
            return None;
        }
        let q = m.progress / target;
        let gray = m.inferred && !m.verified;
        if let Some((last, before)) = self.previous.replace((t, m)) {
            if t <= last || t - last > 70. || !(0.8..=1.25).contains(&(m.height / before.height)) {
                self.done = true;
                return None;
            }
            self.can_learn &= gray == self.gray;
            if let Some((old, prior)) = self.high {
                let pixel = 1. / m.span;
                if prior < 0.2
                    && q >= 0.2
                    && before.score >= 0.65
                    && m.score >= 0.65
                    && (0.2 - prior) * target >= pixel
                    && (q - 0.2) * target >= pixel
                {
                    self.opening = Some(old + (t - old) * (0.2 - prior) / (q - prior));
                }
            }
        }
        if let Some((old, prior)) = self.high {
            if m.progress < prior * target - 0.07 {
                self.done = true;
                return None;
            }
            if q > prior {
                for (j, &level) in LEVELS.iter().enumerate() {
                    if prior < level && q >= level {
                        self.cross[j] = Some(old + (t - old) * (level - prior) / (q - prior));
                    }
                }
                self.high = Some((t, q));
            }
        } else {
            self.high = Some((t, q));
            self.gray = gray;
            if (0.2..1.).contains(&q) {
                self.initial = Some((q, t));
                if let Some(k) = LEVELS.iter().position(|&v| v == q) {
                    self.cross[k] = Some(t);
                }
            }
        }
        if q >= 1. {
            self.done = true;
            if self.can_learn && self.readings.len() >= 4 && token > 0 {
                let mut r = Reference {
                    levels: Vec::new(),
                    times: Vec::new(),
                };
                if let Some(first) = self
                    .initial
                    .map(|v| v.1)
                    .or_else(|| self.cross.iter().flatten().next().copied())
                {
                    if let Some((level, _)) = self.initial {
                        r.levels.push(level);
                        r.times.push(0.);
                    }
                    for (j, v) in self.cross.iter().enumerate() {
                        if let Some(at) =
                            v.filter(|at| r.times.last().is_none_or(|prev| at - first - prev >= 2.))
                        {
                            r.levels.push(LEVELS[j]);
                            r.times.push(at - first);
                        }
                    }
                }
                if r.valid() {
                    if self.pending.len() == 8 {
                        self.pending.remove(0);
                    }
                    self.pending.push((generation, token, r, self.gray));
                }
            }
            return None;
        }
        if q < 0.20 || m.score < 0.65 {
            return None;
        }
        if self.readings.len() == 12 {
            self.readings.remove(0);
        }
        self.readings.push((t, q));
        let refs = if self.gray && self.gray_refs.len() >= 2 {
            &self.gray_refs
        } else {
            &self.refs
        };
        if refs.len() < 2 {
            return None;
        }
        let sparse =
            self.gray && self.readings.len() == 3 && self.opening.is_some_and(|v| t - v >= 90.);
        if !sparse
            && (self.readings.len() < 4
                || t - self.readings[0].0 < 48.
                || q - self.readings[0].1 < 0.12)
        {
            return None;
        }
        let align = |curves: &[Reference]| {
            super::alignment::align(
                curves,
                &self.readings,
                m,
                t,
                target,
                self.opening,
                self.gray,
            )
        };
        let mut aligned = align(refs);
        if self.gray
            && self.readings.len() <= 4
            && self.gray_refs.len() >= 2
            && self.refs.len() >= 2
            && aligned.is_none_or(|v| v.uncertainty > 8.5)
        {
            if let Some(v) = align(&self.refs).filter(|v| {
                aligned
                    .is_none_or(|a| v.uncertainty < a.uncertainty && (v.tau - a.tau).abs() <= 12.)
            }) {
                aligned = Some(v);
            }
        }
        if sparse {
            return aligned;
        }
        let mut lo = f64::INFINITY;
        let mut hi = f64::NEG_INFINITY;
        let mut sum = 0.;
        let mut hits = 0;
        for r in refs {
            let mut readings = [(0., 0., 0.); 12];
            let mut n = 0;
            let mut velocity = 0.;
            for &(time, progress) in &self.readings {
                if let Some((remaining, v)) = r.at(progress) {
                    velocity = target * v;
                    readings[n] = (time, remaining, (1.08 / (m.span * velocity)).max(1.5));
                    n += 1;
                }
            }
            if n < 4
                || t - readings[0].0 < 48.
                || q - self.readings[self.readings.len() - n].1 < 0.12
                || !(0.00015..=0.03).contains(&velocity)
            {
                continue;
            }
            let (mut low, mut high) = (0.7f64, 1.4f64);
            for j in 1..n {
                let (t1, r1, e1) = readings[j];
                for &(t0, r0, e0) in &readings[..j] {
                    let d = r0 - r1;
                    let dt = t1 - t0;
                    let noise = e1 + e0;
                    if d.abs() < 1e-8 {
                        if dt > noise {
                            low = f64::INFINITY;
                        }
                        continue;
                    }
                    let a = (dt - noise) / d;
                    let b = (dt + noise) / d;
                    low = low.max(a.min(b));
                    high = high.min(a.max(b));
                }
            }
            let pace = (low + high) * 0.5;
            if low > high || !(0.92..=1.08).contains(&pace) {
                continue;
            }
            let (mut start, mut end) = (f64::NEG_INFINITY, f64::INFINITY);
            for &(time, remaining, tol) in &readings[..n] {
                start = start.max(time + low.max(0.88) * remaining - tol);
                end = end.min(time + high.min(1.12) * remaining + tol);
            }
            if end < start {
                continue;
            }
            lo = lo.min(start);
            hi = hi.max(end);
            sum += velocity / pace;
            hits += 1;
        }
        let radius = 0.5 * (hi - lo);
        if hits < 2 || hits * 2 <= refs.len() || radius > 8.5 {
            return aligned;
        }
        let tau = 0.5 * (hi + lo) - t;
        let velocity = sum / hits as f64;
        Some(Estimate {
            tau,
            rate: 0.,
            velocity,
            uncertainty: radius.max(aligned.map_or(0., |a| a.uncertainty)),
        })
    }
}
