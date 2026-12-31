//! Independent narrow-strip observations. Occlusion is evidence of a hidden
//! edge, never a zero gap or a continuation across a missing video frame.
use serde_json::{Value, json};
#[derive(Clone, Copy, Default)]
pub(super) struct Edge {
    pub gap: Option<f64>,
    pub masked: bool,
    clear: usize,
}
pub(super) fn edge(rows: &[u8], bar: f64) -> Edge {
    let hidden = Edge {
        masked: true,
        ..Edge::default()
    };
    let mut first = None;
    let mut mask = None;
    let (mut above, mut support) = (0, 0);
    for d in (0..rows.len()).rev() {
        if rows[d] == 2 {
            let Some(start) = first else { return hidden };
            if mask.is_none()
                && (start - d) as f64 > 4f64.max(0.24 * bar)
                && rows[d + 1..start].iter().all(|v| *v == 0)
            {
                break;
            }
            if (start - d) as f64 > 0.65 * bar {
                return hidden;
            }
            mask = Some(d);
            above = 0;
            continue;
        }
        if rows[d] != 1 || (d == 0 || rows[d - 1] != 1) && rows.get(d + 1) != Some(&1) {
            continue;
        }
        if let Some(start) = first {
            let bridge = mask.is_some_and(|m| m >= d && m < start);
            if (start - d) as f64 > if bridge { 0.65 * bar } else { 2. } {
                break;
            }
        } else if (d as f64) < 1.18 * bar {
            return Edge::default();
        }
        above = if first == Some(d + 1) { above + 1 } else { 1 };
        first = Some(d);
        support += 1;
    }
    let enough = support as f64 >= 4f64.max(0.42 * bar);
    if let Some(last) = mask.filter(|last| above < 2 || first.is_none_or(|v| v >= *last)) {
        let clear = if enough {
            rows[..last].iter().take_while(|&&v| v == 0).count()
        } else {
            0
        };
        return Edge { clear, ..hidden };
    }
    Edge {
        gap: first
            .map(|v| v as f64)
            .filter(|v| enough && *v <= 1.24 * bar),
        ..Edge::default()
    }
}
#[derive(Default)]
pub(super) struct Trace {
    tail: [(f64, f64); 5],
    masked: usize,
    n: usize,
    peak: f64,
    at: f64,
    high: f64,
    confirmed: bool,
    rose: bool,
    regular: bool,
    covered: bool,
    bounded: bool,
    bridged: bool,
    before: f64,
    after: Option<f64>,
    frames: Vec<(f64, f64, bool)>,
}
impl Trace {
    pub fn observe(
        &mut self,
        ms: f64,
        ribbon: Option<f64>,
        edge: Edge,
        marker: Option<f64>,
        bar: f64,
    ) {
        if self.frames.len() >= 128 || self.frames.last().is_some_and(|v| v.0 >= ms) || bar < 5. {
            return;
        }
        let tol = 1.5f64.max(0.09 * bar);
        let missing = self.frames.last().is_none_or(|v| ms - v.0 > 42.);
        let gap = ribbon.unwrap_or(f64::NAN);
        let agree = edge.gap.is_some_and(|tip| (gap - tip).abs() <= tol);
        let obscure = edge.masked
            || !agree
                && (edge.gap.is_some() || marker.is_some_and(|v| (gap - v).abs() <= 0.35 * bar));
        self.frames
            .push((ms, if obscure || gap < 0. { f64::NAN } else { gap }, agree));
        let (last, prior) = self.tail[(self.n + 4) % 5];
        if missing {
            self.bounded = false;
            self.covered = false;
            if self.peak > tol {
                self.confirmed = false;
                self.bridged = false;
            }
        }
        let Some(gap) = edge.gap else {
            self.masked += usize::from(edge.masked);
            if !edge.masked {
                self.covered = false;
            } else if !missing
                && last == self.at
                && ms - self.at <= 42.
                && self.bounded
                && self.regular
            {
                self.covered = true;
            }
            self.bounded &= edge.masked
                && edge.clear as f64 > tol
                && edge.clear as f64 >= self.peak - tol - 0.5;
            if !self.bounded && self.peak > tol {
                self.confirmed = false;
                self.bridged = false;
            }
            return;
        };
        let continuous = self.n > 0 && ms - last <= 42.;
        self.high = if continuous { self.high.max(gap) } else { gap };
        if self.n == 0 || gap < self.peak {
            let same = self.n > 0 && self.peak - gap <= tol;
            self.rose = same && self.rose || continuous && self.high - gap >= 0.30 * bar;
            self.confirmed = same && (self.confirmed || self.bounded && prior - gap <= tol);
            self.bounded = true;
            self.bridged = false;
            self.covered = false;
            self.before = prior;
            self.after = None;
            self.regular = false;
            if self.n >= 2 && continuous && prior - gap > tol {
                let (t, g) = self.tail[(self.n + 3) % 5];
                self.regular = last - t <= 42.
                    && g - prior > tol
                    && prior - gap <= (g - prior) * (ms - last) / (last - t) + tol;
            }
            self.peak = gap;
            self.at = ms;
        } else if last == self.at && self.bounded {
            self.confirmed |= continuous && gap - self.peak <= tol;
            self.bridged |= self.peak > tol && gap - self.peak <= tol + 0.5;
            if continuous && self.regular && gap - self.peak > tol {
                self.after = Some(gap);
            }
        }
        self.tail[self.n % 5] = (ms, gap);
        self.n += 1;
    }
    pub fn measure(&self, ms: f64, bar: f64, closest: f64, peak_ms: f64, stop: f64) -> Value {
        if self.n == 0 && self.masked == 0 {
            return Value::Null;
        }
        let tol = 1.5f64.max(0.09 * bar);
        let mut gaps = [0.; 5];
        let mut n = 0;
        for &(t, g) in &self.tail[..self.n.min(5)] {
            if ms - t <= 100. {
                gaps[n] = g;
                n += 1;
            }
        }
        gaps[..n].sort_unstable_by(f64::total_cmp);
        let settled =
            (n >= 3 && gaps[n - 2] - gaps[1] <= tol && (n > 3 || gaps[2] - gaps[0] <= tol))
                .then(|| gaps[n / 2]);
        let retreat = settled.map(|end| (end - self.peak).max(0.));
        let position = if let Some(end) = settled.filter(|_| self.n >= 5 && self.rose) {
            let turn = self
                .after
                .is_some_and(|g| g <= end + tol && (end > g + tol || end > self.before + tol));
            let covered = self.covered
                && self.peak <= tol + 0.5
                && (closest - self.peak).abs() <= tol
                && (peak_ms - self.at).abs() < 0.001
                && (end - stop).abs() <= tol;
            if self.confirmed && end <= tol {
                "top"
            } else if (self.confirmed || turn || covered)
                && self.peak <= tol + 0.5
                && ms - self.at >= 50.
                && end - self.peak >= 2.5f64.max(0.14 * bar)
            {
                "reversed"
            } else if (self.confirmed || self.bridged)
                && self.peak > tol
                && end - self.peak <= tol + if self.bridged { 0.5 } else { 0. }
            {
                "short"
            } else {
                "unresolved"
            }
        } else {
            "unresolved"
        };
        json!({"reliable":position!="unresolved","position":position,"visibleSamples":self.n,"maskedSamples":self.masked,
       "peakGapPx":(self.n>0).then_some(self.peak),"peakFromAnchorMs":(self.n>0).then_some(self.at),"settledGapPx":settled,"retreatPx":retreat})
    }
    pub fn turn(
        &self,
        bar: f64,
        closest: f64,
        stop: f64,
        pos: &str,
        strip: &Value,
        continuous: bool,
    ) -> Option<Value> {
        let f = &self.frames;
        let (peak, &(time, gap, agree)) = f
            .iter()
            .enumerate()
            .filter(|(_, v)| v.1.is_finite())
            .min_by(|a, b| a.1.1.total_cmp(&b.1.1))?;
        let tol = 1.5f64.max(0.09 * bar);
        let noise = 1f64.max(0.06 * bar);
        if gap > tol + 0.5 || (closest - gap).abs() > tol || stop - gap < 2.5f64.max(0.14 * bar) {
            return None;
        }
        let (mut a, mut b) = (peak, peak);
        while a > 0 && f[a - 1].1 <= gap + noise {
            a -= 1;
        }
        while b + 1 < f.len() && f[b + 1].1 <= gap + noise {
            b += 1;
        }
        if a == 0 || b + 1 >= f.len() || f[a - 1..=b + 1].windows(2).any(|p| p[1].0 - p[0].0 > 42.)
        {
            return None;
        }
        let (l, r) = (f[a - 1], f[b + 1]);
        if !(l.1 + r.1).is_finite() {
            return None;
        }
        let (at, rev, method) = if a == b {
            let approach = (l.1 - gap) / (time - l.0);
            let departure = (r.1 - gap) / (r.0 - time);
            let t = time + 0.5 * (approach * (r.0 - l.0) / (approach + departure) - (time - l.0));
            if t <= l.0 || t >= r.0 {
                return None;
            }
            (t, t, "quadratic")
        } else {
            ((l.0 + f[a].0) * 0.5, (r.0 + f[b].0) * 0.5, "plateau")
        };
        let rising = a >= 2 && l.0 - f[a - 2].0 <= 42. && f[a - 2].1 - l.1 > noise;
        let returning = b + 2 < f.len()
            && f[b + 2].0 - r.0 <= 42.
            && f[b + 2].1 >= r.1 - noise
            && r.1 <= stop + tol;
        let bracket = returning
            && agree
            && gap <= tol
            && (r.2 || f[b + 2].2)
            && strip["settledGapPx"]
                .as_f64()
                .is_some_and(|g| (g - stop).abs() <= tol);
        let supported = (pos == "reversed"
            || strip["reliable"] == true && strip["position"] == "reversed"
            || bracket)
            && matches!(pos, "reversed" | "unresolved")
            && (strip["reliable"] != true || strip["position"] == "reversed");
        Some(
            json!({"peakFromAnchorMs":at,"reversalFromAnchorMs":rev,"uncertaintyMs":(at-l.0).max(r.0-rev),
      "reliable":continuous&&supported&&rising&&returning,"source":if agree{"ribbon+strip"}else{"ribbon"},
      "peakGapPx":gap,"peakSamples":b-a+1,"method":method}),
        )
    }
}
