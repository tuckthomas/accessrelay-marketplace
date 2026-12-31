use serde_json::{Value, json};
use std::{fs, path::PathBuf};
#[derive(Default, Copy, Clone, Debug)]
pub(super) struct Sample {
    pub t: f64,
    pub p: f64,
    pub offset: f64,
}
#[derive(Clone, Copy, Debug)]
pub(super) struct Estimate {
    pub tau: f64,
    pub velocity: f64,
    pub uncertainty: f64,
    pub rate: f64,
}
#[derive(Clone, Copy)]
pub(super) struct Learned {
    pub rate: f64,
    pub spread: f64,
}
#[derive(Default)]
pub(super) struct Pace {
    rates: Vec<f64>,
    key: String,
    path: Option<PathBuf>,
    dirty: bool,
}
impl Pace {
    pub fn open(init: &Value) -> Self {
        let Some(id) = init["profile"]["id"].as_str() else {
            return Self::default();
        };
        let Some(fp) = init["profile"]["configurationFingerprint"].as_str() else {
            return Self::default();
        };
        let Some(folder) = init["directory"].as_str().filter(|s| !s.is_empty()) else {
            return Self::default();
        };
        if id.replace('-', "").len() != 32
            || !id.bytes().all(|c| c.is_ascii_hexdigit() || c == b'-')
        {
            return Self::default();
        }
        let path = PathBuf::from(folder)
            .join("MeterTiming")
            .join(format!("{}.fill-pace.json", id.replace('-', "")));
        let key = format!(
            "{}:{}",
            fp,
            init["meter"]["shotMeterGraphic"]
                .as_str()
                .unwrap_or("Curve")
        );
        let doc = fs::metadata(&path)
            .ok()
            .filter(|m| m.len() <= 4096)
            .and_then(|_| fs::read(&path).ok())
            .and_then(|data| serde_json::from_slice::<Value>(&data).ok());
        let rates = doc
            .filter(|d| d["key"] == key)
            .and_then(|d| serde_json::from_value::<Vec<f64>>(d["rates"].clone()).ok())
            .filter(|v| v.len() <= 12 && v.iter().all(|n| (0.0005..=0.01).contains(n)))
            .unwrap_or_default();
        Self {
            path: Some(path),
            key,
            rates,
            dirty: false,
        }
    }
    pub fn add(&mut self, rate: f64) {
        if !(0.0005..=0.01).contains(&rate) {
            return;
        }
        if self.rates.len() == 12 {
            self.rates.remove(0);
        }
        self.rates.push(rate);
        self.dirty = true;
    }
    pub fn save(&mut self) {
        let Some(path) = self.path.as_ref().filter(|_| self.dirty) else {
            return;
        };
        let Some(parent) = path.parent() else { return };
        let tmp = path.with_extension(format!("{}.{:p}.tmp", std::process::id(), self));
        let data = json!({"key":self.key,"rates":self.rates}).to_string();
        if fs::create_dir_all(parent)
            .and_then(|_| fs::write(&tmp, data))
            .and_then(|_| fs::rename(&tmp, path))
            .is_ok()
        {
            self.dirty = false;
        } else {
            let _ = fs::remove_file(tmp);
        }
    }
    pub fn learned(&self) -> Option<Learned> {
        let n = self.rates.len();
        if n < 5 {
            return None;
        }
        let mut buf = [0.; 12];
        let sorted = &mut buf[..n];
        sorted.copy_from_slice(&self.rates);
        sorted.sort_unstable_by(f64::total_cmp);
        let rate = 0.5 * (sorted[(n - 1) / 2] + sorted[n / 2]);
        let spread = (sorted.iter().map(|r| (r / rate - 1.).powi(2)).sum::<f64>() / (n - 1) as f64)
            .sqrt()
            .max((self.rates[n - 1] / rate - 1.).abs())
            .max(0.015);
        Some(Learned { rate, spread })
    }
}
pub(super) fn limit(max: f64, remaining: f64) -> f64 {
    let early = max.min(8.5);
    early + (max - early) * ((70. - remaining) / 45.).clamp(0., 1.)
}
fn phase(p: f64) -> f64 {
    ((p - 0.01) / 0.99).max(1e-6)
}
fn transform(p: f64, curve: bool) -> f64 {
    if curve { phase(p).powf(0.65) } else { p }
}
fn derivative(p: f64, curve: bool) -> f64 {
    if curve {
        0.65 * phase(p).powf(-0.35) / 0.99
    } else {
        1.
    }
}
struct Fit {
    a: f64,
    b: f64,
    span: f64,
    rms: f64,
    cx: f64,
    cy: f64,
}
fn fit(data: &[Sample], curve: bool, decay: f64) -> Option<Fit> {
    let n = data.len();
    let last = data.last()?.t;
    let span = last - data[0].t;
    if !(4..=16).contains(&n) || span <= 0. || data.windows(2).any(|w| w[0].t >= w[1].t) {
        return None;
    }
    let mut points = [(0., 0., 0.); 16];
    for (i, s) in data.iter().enumerate() {
        points[i] = (
            (s.t - last) / span,
            transform(s.p, curve),
            decay.powi((n - i - 1) as i32),
        );
    }
    let line = |skip: usize| -> Option<Fit> {
        let (mut sw, mut sx, mut sxx, mut sy, mut sxy) = (0., 0., 0., 0., 0.);
        for (i, &(x, y, w)) in points[..n].iter().enumerate() {
            if i == skip {
                continue;
            }
            sw += w;
            sx += w * x;
            sxx += w * x * x;
            sy += w * y;
            sxy += w * x * y;
        }
        let det = sw * sxx - sx * sx;
        if !det.is_finite() || det < 1e-12 {
            return None;
        }
        let a = (sxx * sy - sx * sxy) / det;
        let b = (sw * sxy - sx * sy) / det;
        if !a.is_finite() || !b.is_finite() || b <= 0. {
            return None;
        }
        let mut error = 0.;
        for (i, &(x, y, w)) in points[..n].iter().enumerate() {
            if i != skip {
                let e = y - (a + b * x);
                error += w * e * e;
            }
        }
        Some(Fit {
            a,
            b,
            span,
            rms: (error / (sw - 2.).max(1.)).sqrt(),
            cx: sx / sw,
            cy: sy / sw,
        })
    };
    let f = line(n)?;
    if n >= 5 {
        let mut sorted = [0.; 16];
        let mut worst = 0;
        for (i, &(x, y, _)) in points[..n].iter().enumerate() {
            sorted[i] = (y - (f.a + f.b * x)).abs();
            if sorted[i] > sorted[worst] {
                worst = i;
            }
        }
        sorted[..n].sort_unstable_by(f64::total_cmp);
        if sorted[n - 1] > 0.015f64.max(3. * sorted[n / 2]) {
            return line(worst).or(Some(f));
        }
    }
    Some(f)
}
fn slope_error(f: &Fit, error: f64, pixel: f64) -> f64 {
    (3. * error * error + 0.08 * pixel * pixel).sqrt() / f.span
}
pub(super) fn measure_rate(data: &[Sample], height: f64) -> Option<f64> {
    if data.len() < 10 || data.last()?.t - data[0].t < 150. || height <= 0. {
        return None;
    }
    let f = fit(data, true, 1.)?;
    let rate = f.b / f.span;
    let pixel = 1.25 * derivative(data.last()?.p, true) / (height * rate);
    (slope_error(&f, f.rms / rate, pixel) <= 0.08).then_some(rate)
}
fn predict(
    data: &[Sample],
    target: f64,
    height: f64,
    curve: bool,
    decay: f64,
    pace: Option<Learned>,
) -> Option<Estimate> {
    let f = fit(data, curve, decay)?;
    let rate = f.b / f.span;
    let dp = derivative(data.last()?.p, curve);
    let velocity = rate / dp;
    if velocity <= 0.00015 || velocity > 0.03 || !velocity.is_finite() {
        return None;
    }
    let tau = (transform(target, curve) - f.a) / rate;
    if !(-100.0..=800.).contains(&tau) {
        return None;
    }
    let err = f.rms / rate;
    let horizon = tau.max(0.) / f.span;
    let pixel = 1.25 / (height.max(1.) * velocity);
    let p = pixel * (1. + 0.08 * horizon * horizon).sqrt();
    let q = err * (1. + 3. * horizon * horizon).sqrt();
    let uncertainty = (p * p + q * q).sqrt() * 1.15 + err * 1.2;
    let own = Estimate {
        tau,
        velocity,
        uncertainty,
        rate,
    };
    let Some(prior) = pace.filter(|_| curve) else {
        return Some(own);
    };
    let v = slope_error(&f, err, pixel).powi(2);
    let total = v + prior.spread.powi(2);
    if (rate / prior.rate - 1.).abs() > 2. * total.sqrt() {
        return Some(own);
    }
    let weight = v / total;
    let rate = rate + weight * (prior.rate - rate);
    let center = f.cx * f.span;
    let tau = center + (transform(target, curve) - f.cy) / rate;
    let projection = weight.sqrt() * prior.spread * (tau.max(0.) - center);
    let uncertainty =
        (pixel * pixel + err * err + projection * projection).sqrt() * 1.15 + err * 1.2;
    Some(if uncertainty < own.uncertainty {
        Estimate {
            tau,
            velocity: rate / dp,
            uncertainty,
            rate,
        }
    } else {
        own
    })
}
fn extend(mut data: &[Sample], recent: Estimate, target: f64, height: f64) -> Estimate {
    let last = data[data.len() - 1].t;
    while data.len() >= 12 && last - data[0].t > 250. {
        data = &data[1..];
    }
    if data.len() < 12 || last - data[0].t < 1.5 * (last - data[data.len() - 8].t) {
        return recent;
    }
    predict(data, target, height, true, 1., None)
        .filter(|v| {
            v.tau > 0.
                && v.uncertainty < recent.uncertainty
                && (v.tau - recent.tau).abs() <= v.uncertainty
        })
        .unwrap_or(recent)
}
fn recover(data: &[Sample], orig: Estimate, target: f64, height: f64, pace: Learned) -> Estimate {
    let n = data.len();
    if n < 8
        || orig.tau <= 0.
        || orig.tau > 200.
        || pace.spread > 0.05
        || data[n - 1].p < 0.5 * target
    {
        return orig;
    }
    let tail = &data[n - 4..];
    let span = tail[3].t - tail[0].t;
    let step = tail[0].t - data[n - 5].t;
    let gap = tail[1].t - tail[0].t;
    if !(45.0..=85.).contains(&span)
        || step <= 0.
        || step > 30.
        || (!(gap > 30. && gap <= 40.)
            && transform(tail[0].p, true) - transform(data[n - 5].p, true)
                < 1.75 * step * pace.rate)
    {
        return orig;
    }
    let mut targets = [0.; 4];
    for i in 0..4 {
        if i > 0
            && (tail[i].p <= tail[i - 1].p
                || tail[i].t - tail[i - 1].t > if i == 1 { 40. } else { 30. })
        {
            return orig;
        }
        targets[i] = (transform(target, true) - transform(tail[i].p, true)) / pace.rate
            - (tail[3].t - tail[i].t);
    }
    targets.sort_unstable_by(f64::total_cmp);
    let tau = 0.5 * (targets[1] + targets[2]);
    if tau <= 0. || (orig.tau - tau).abs() > orig.uncertainty {
        return orig;
    }
    let velocity = pace.rate / derivative(tail[3].p, true);
    let pixel = 1.25 / (height * velocity);
    let projection = pace.spread * (tau + 0.5 * span);
    let disagreement = (tau - targets[0]).max(targets[3] - tau);
    let uncertainty =
        1.15 * (pixel * pixel + projection * projection + disagreement * disagreement).sqrt();
    if uncertainty < orig.uncertainty {
        Estimate {
            tau,
            velocity,
            uncertainty,
            rate: pace.rate,
        }
    } else {
        orig
    }
}
#[derive(Default)]
pub(super) struct History {
    items: [Sample; 16],
    count: usize,
    using_pts: bool,
}
impl History {
    pub fn data(&self) -> &[Sample] {
        &self.items[..self.count]
    }
    pub fn push(&mut self, t: f64, p: f64, pts: Option<f64>) {
        if self.count == 0 {
            self.using_pts = pts.is_some();
        } else if self.using_pts {
            let last = self.items[self.count - 1];
            if !pts.is_some_and(|v| v > last.t && (v - t + last.offset).abs() <= 40.) {
                for s in &mut self.items[..self.count] {
                    s.t += s.offset;
                    s.offset = 0.;
                }
                self.using_pts = false;
            }
        }
        if self.count == 16 {
            self.items.copy_within(1.., 0);
            self.count -= 1;
        }
        let time = if self.using_pts { pts.unwrap_or(t) } else { t };
        self.items[self.count] = Sample {
            t: time,
            p,
            offset: t - time,
        };
        self.count += 1;
    }
    pub fn recent(&self) -> &[Sample] {
        &self.data()[self.count.saturating_sub(8)..]
    }
    pub fn ready(&self) -> bool {
        let d = self.recent();
        d.len() >= 4 && d[d.len() - 1].t - d[0].t >= 58.
    }
    pub fn estimate(
        &self,
        target: f64,
        height: f64,
        curve: bool,
        pace: Option<Learned>,
        max: f64,
        scheduled: bool,
        can_extend: bool,
        can_recover: bool,
    ) -> Option<Estimate> {
        let d = self.recent();
        let mut e = predict(d, target, height, curve, 0.88, pace)?;
        let lim = if scheduled && e.tau > 175. {
            max.min(8.5)
        } else {
            max
        };
        if can_extend && curve && e.tau > 0. && e.tau <= 550. && e.uncertainty > lim {
            e = extend(self.data(), e, target, height);
        }
        if let Some(learned) = pace.filter(|_| can_recover && curve && e.uncertainty > max) {
            e = recover(d, e, target, height, learned);
        }
        if self.using_pts && d.len() >= 3 {
            let n = d.len();
            let mut offsets = [0.; 8];
            for (i, s) in d.iter().enumerate() {
                offsets[i] = s.offset;
            }
            offsets[..n].sort_unstable_by(f64::total_cmp);
            e.tau -=
                (d[n - 1].offset - 0.5 * (offsets[(n - 1) / 2] + offsets[n / 2])).clamp(-12., 12.);
        }
        Some(e)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rise_discards_outlier() {
        let mut hist = History::default();
        for i in 0..8 {
            let t = i as f64 * 16.;
            let p = if i == 3 {
                0.8
            } else {
                0.01 + 0.99 * (0.3 + t * 0.0025).powf(1. / 0.65)
            };
            hist.push(t, p, Some(t + 150.));
        }
        let fit = hist
            .estimate(1., 171., true, None, 12., false, true, true)
            .unwrap();
        assert!((fit.tau - 168.).abs() < 1e-7);
        hist.push(128., 0.6, Some(0.));
        assert_eq!(hist.data()[0].t, 0.);
    }
    #[test]
    fn uncertainty_ramps_only_at_deadline() {
        assert_eq!(limit(12., 100.), 8.5);
        assert_eq!(limit(12., 20.), 12.);
        assert_eq!(limit(7., 30.), 7.);
    }
}
