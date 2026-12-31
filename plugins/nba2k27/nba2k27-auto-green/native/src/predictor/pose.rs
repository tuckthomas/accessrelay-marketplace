// Causal, identity-scoped pose gathering. Discard a competing subject rather
// than mixing their joints into the selected player's velocity.
use super::{i, num, pixels::Rect};
use serde::Serialize;
use serde_json::{Value, json};
#[derive(Default)]
pub(super) struct Gather {
    samples: Vec<Sample>,
    last: i64,
    complete: i64,
    provider: String,
    mark: Option<(f64, f64)>,
    torso: Option<Rect>,
    pub locked: bool,
}
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Sample {
    ms: f64,
    confidence: f64,
    hip_x: f64,
    foot_x: f64,
    height: f64,
    stance: f64,
    lean: f64,
    knee_bend_degrees: f64,
    elbow_to_wrist: f64,
    wrist_height: f64,
    nearby: bool,
    separation: Option<f64>,
    analysis_ms: f64,
    head_lean: Option<f64>,
}
pub(super) fn request(mark: Option<(f64, f64)>, until: i64) -> Value {
    let (l, t, w, h) = mark
        .map(|(x, y)| {
            (
                (x - 0.20).clamp(0., 0.60),
                (y - 0.56).clamp(0., 0.36),
                0.40,
                0.64,
            )
        })
        .unwrap_or((0., 0., 1., 1.));
    json!({"region":{"left":l,"top":t,"width":w,"height":h},"untilTicks":until,"subject":mark.map(|(x,y)|json!({"x":x,"y":y}))})
}
fn point(k: &Value, j: usize) -> Option<(f64, f64)> {
    let p = &k[j];
    let x = p["x"].as_f64()?;
    let y = p["y"].as_f64()?;
    ((0.38..=1.).contains(&p["confidence"].as_f64()?)
        && (0.0..=1.).contains(&x)
        && (0.0..=1.).contains(&y))
    .then_some((x, y))
}
fn mid(k: &Value, j: usize) -> Option<(f64, f64)> {
    let a = point(k, j)?;
    let b = point(k, j + 1)?;
    Some((0.5 * (a.0 + b.0), 0.5 * (a.1 + b.1)))
}
impl Gather {
    pub fn region(&self, t: i64, mark: Option<(f64, f64)>, ms: f64) -> Option<Rect> {
        if t < self.last || (t - self.last) as f64 * ms > 220. {
            return None;
        }
        let b = self.torso?;
        let w = b.r - b.l;
        let h = b.b - b.t;
        if let (Some(old), Some(cur)) = (self.mark, mark) {
            let dx = cur.0 - old.0;
            let dy = cur.1 - old.1;
            if dx.abs() > 0.70 * w || dy.abs() > 0.65 * h {
                return None;
            }
            let x = (b.l + dx).clamp(0., 1. - w);
            let y = (b.t + dy).clamp(0., 1. - h);
            return Some(Rect::new(x, y, x + w, y + h));
        }
        Some(b)
    }
    pub fn observe(
        &mut self,
        p: &Value,
        c: &Value,
        now: i64,
        mark: Option<(f64, f64)>,
        aspect: f64,
        ms: f64,
    ) {
        let sample = if p["pose"].is_object() {
            &p["pose"]
        } else {
            &c["pose"]
        };
        let Some(people) = sample["people"].as_array() else {
            return;
        };
        let stamp = i(sample, "captureTicks");
        let press = i(c, "shotStartedTimestamp");
        if self.locked
            || stamp <= self.last
            || stamp < press
            || stamp > now
            || (now - stamp) as f64 * ms > 110.
            || (now - press) as f64 * ms > 350.
            || sample["shotToken"] != c["shotToken"]
            || sample["sessionGeneration"] != c["sessionGeneration"]
        {
            return;
        }
        let prior = self.region(now, mark, ms);
        if people.is_empty() && prior.is_some() && (stamp - self.last) as f64 * ms <= 110. {
            return;
        }
        let (mut first, mut second, mut best) = (f64::INFINITY, f64::INFINITY, None);
        for person in people {
            let confidence = num(person, "confidence", 0.);
            let b = &person["bounds"];
            let height = num(b, "height", 0.);
            let k = &person["keypoints"];
            if !(0.52..=1.).contains(&confidence)
                || !(0.085..=0.75).contains(&height)
                || !k.as_array().is_some_and(|a| a.len() == 17)
            {
                continue;
            }
            let (Some(hips), Some(shoulders)) = (mid(k, 11), mid(k, 5)) else {
                continue;
            };
            let y = mid(k, 15)
                .map(|a| a.1)
                .unwrap_or(num(b, "top", 0.) + height);
            let mut score = 1. - confidence;
            if let Some((x0, y0)) = mark {
                let dx = (hips.0 - x0) * aspect / height;
                let dy = (y - y0) / height + 0.21;
                if dx.abs() > 0.65 || dy.abs() > 0.50 {
                    continue;
                }
                score += dx.hypot(dy);
            } else if prior.is_none() && (people.len() != 1 || confidence < 0.75) {
                continue;
            }
            if let Some(area) = prior {
                let dx = (hips.0 - area.l) / (area.r - area.l) - 0.5;
                let dy = (shoulders.1 - area.t) / (area.b - area.t) - 0.45;
                if dx.abs() > 0.65 || dy.abs() > 0.65 {
                    continue;
                }
                score += dx.hypot(dy);
            }
            if score < first {
                second = first;
                first = score;
                best = Some((person, shoulders, hips, height, confidence));
            } else {
                second = second.min(score);
            }
        }
        let Some((person, shoulders, hips, scale, confidence)) =
            best.filter(|_| second - first >= 0.17)
        else {
            self.samples.clear();
            self.torso = None;
            return;
        };
        if self.complete > 0 && (stamp - self.complete) as f64 * ms > 135. {
            self.samples.clear();
        }
        self.mark = mark;
        self.last = stamp;
        self.provider = sample["provider"].as_str().unwrap_or_default().to_owned();
        let k = &person["keypoints"];
        let width = |j: usize| (num(&k[j], "x", 0.) - num(&k[j + 1], "x", 0.)).abs();
        let profile = (1. - width(5).max(width(11)) * aspect / (0.18 * scale)).clamp(0., 1.);
        let w = ((1.35 + 0.65 * profile) * scale / aspect)
            .max(2. * width(5))
            .clamp(0.115 + 0.045 * profile, 0.43);
        let h = (scale * 1.16).clamp(0.22, 0.50);
        let x = ((shoulders.0 + hips.0 - w) * 0.5).clamp(0., 1. - w);
        let y = (shoulders.1 - h * 0.49).clamp(0., 1. - h);
        self.torso = Some(Rect::new(x, y, x + w, y + h));
        if self.samples.len() >= 10 || (7..17).any(|j| point(k, j).is_none()) {
            return;
        }
        let (mut head, mut weight) = (0., 0.);
        for j in 0..5 {
            if let Some((x, y)) = point(k, j).filter(|(_, y)| *y < shoulders.1) {
                let _ = y;
                let c = num(&k[j], "confidence", 0.);
                head += x * c;
                weight += c;
            }
        }
        let mut closest = f64::INFINITY;
        let mut nearby = false;
        for other in people {
            if std::ptr::eq(person, other)
                || num(other, "confidence", 0.) < 0.55
                || !(0.55..=1.6).contains(&(num(&other["bounds"], "height", 0.) / scale))
            {
                continue;
            }
            let q = &other["keypoints"];
            let Some((x, y)) = mid(q, 5) else { continue };
            let d = ((x - shoulders.0) * aspect).hypot(y - shoulders.1) / scale;
            closest = closest.min(d);
            nearby |= d < 0.75
                && (d < 0.47
                    || [9, 10].into_iter().any(|j| {
                        point(q, j).is_some_and(|(x, y)| {
                            y < shoulders.1 + 0.12 * scale
                                && (x - shoulders.0).abs() * aspect < 0.4 * scale
                        })
                    }));
        }
        let bend = |j| {
            let a = point(k, j).unwrap();
            let b = point(k, j + 2).unwrap();
            let c = point(k, j + 4).unwrap();
            let x = (b.0 - a.0) * aspect;
            let y = b.1 - a.1;
            let u = (c.0 - b.0) * aspect;
            let v = c.1 - b.1;
            (x * v - y * u).atan2(x * u + y * v).abs().to_degrees()
        };
        self.complete = stamp;
        self.samples.push(Sample {
            ms: (stamp - press) as f64 * ms,
            confidence,
            hip_x: hips.0 * aspect,
            foot_x: mid(k, 15).unwrap().0 * aspect,
            height: scale,
            stance: width(15) * aspect / scale,
            lean: (shoulders.0 - hips.0) * aspect / scale,
            knee_bend_degrees: (bend(11) + bend(12)) * 0.5,
            elbow_to_wrist: (mid(k, 7).unwrap().1 - mid(k, 9).unwrap().1) / scale,
            wrist_height: (shoulders.1 - mid(k, 9).unwrap().1) / scale,
            nearby,
            separation: closest.is_finite().then_some(closest),
            analysis_ms: num(sample, "analysisMs", 0.),
            head_lean: (weight > 0.).then(|| (head / weight - hips.0) * aspect / scale),
        });
    }
    pub fn lock(&mut self, now: i64, mark: Option<(f64, f64)>, ms: f64, moving: bool) -> Value {
        self.locked = true;
        let v = &self.samples;
        let (Some(a), Some(b)) = (v.first(), v.last()) else {
            return Value::Null;
        };
        let n = v.len() as f64;
        let span = b.ms - a.ms;
        let area = self.region(now, mark, ms);
        let reliable = v.len() >= 3
            && span >= 160.
            && area.is_some()
            && (now - self.complete) as f64 * ms <= 135.
            && v.iter().map(|s| s.confidence).sum::<f64>() / n >= 0.67;
        let scale = v.iter().map(|s| s.height).sum::<f64>() / n;
        let mean = v.iter().map(|s| s.ms).sum::<f64>() / n;
        let variance = v.iter().map(|s| (s.ms - mean).powi(2)).sum::<f64>();
        let slope = |read: fn(&Sample) -> f64| {
            if variance > 0. {
                1000. * v.iter().map(|s| (s.ms - mean) * read(s)).sum::<f64>() / variance
            } else {
                0.
            }
        };
        let hip = slope(|s| s.hip_x) / scale;
        let foot = slope(|s| s.foot_x) / scale;
        let wrist = slope(|s| s.wrist_height);
        let lift = slope(|s| s.elbow_to_wrist);
        let bend = slope(|s| s.knee_bend_degrees) * span / 1000.;
        let shift = (hip - foot).abs() * span / 1000.;
        let moving = moving
            || ((b.stance - a.stance).abs() > 0.10
                && shift > 0.12
                && hip.abs().max(foot.abs()) > 0.55
                && (0.85..1.18).contains(&(b.height / a.height)));
        let fade = moving
            && b.lean.abs() > 0.135
            && (b.lean - a.lean).abs() > 0.09
            && shift > 0.06
            && b.head_lean.is_none_or(|h| h * b.lean > 0.);
        let motion = if !reliable {
            "unknown"
        } else if fade {
            "fadeaway"
        } else if moving {
            "pullUp"
        } else {
            "stationary"
        };
        let caught = a.wrist_height > -0.07
            && b.wrist_height < -0.14
            && wrist < -0.4
            && lift < -0.25
            && bend > 8.;
        let phase = if !reliable {
            "unknown"
        } else if caught {
            "catch"
        } else if wrist > 0.35 && lift > 0.15 {
            "rising"
        } else {
            "gather"
        };
        let contest = reliable
            && v.iter().rev().take(3).filter(|s| s.nearby).count() >= 2
            && (!a.nearby
                || b.separation
                    .is_some_and(|x| x < 0.47 || a.separation.is_some_and(|y| y - x > 0.12)));
        json!({"motion":motion,"phase":phase,"contest":contest,"reliable":reliable,"hipVelocity":hip,"footVelocity":foot,"wristVelocity":wrist,"elbowToWristVelocity":lift,"kneeBendChange":bend,"spanMs":span,"provider":self.provider,"searchArea":area.map(|b|b.normalized(1,1)),"samples":v})
    }
}
