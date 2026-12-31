use super::response::Response;
use super::timing::{Q, Samples, Step, Track, direction, measure, review, rounded, streak};
use super::*;

pub(super) fn completed(r: &Value) -> bool {
    r["outcome"] == 0 || r["outcome"] == "completed"
}
pub(super) fn stream_hold(r: &Value, hz: f64) -> Option<String> {
    let t = &r["streamTelemetry"];
    if !b(t, "canAdapt") {
        let gap = &t["videoGap"];
        let (start, end, press) = (
            i(gap, "startedTimestamp"),
            i(gap, "recoveredTimestamp"),
            i(&r["triggerSample"], "timestamp"),
        );
        if t["executionBlockReason"].is_null() && start < end && end <= press {
            return Some(format!(
                "Auto-Tune skipped this result. A {:.0} ms video gap ended {:.0} ms before the trigger.",
                ms(start, end, hz),
                ms(end, press, hz)
            ));
        }
        return Some(
            t["message"]
                .as_str()
                .unwrap_or("No stream-health evidence for this shot. Automatic tuning is paused.")
                .to_string(),
        );
    }
    b(r, "streamDelayChanging").then(|| {
        "Auto-Tune skipped this result. The delay estimate was unsettled at the trigger.".into()
    })
}
pub(super) fn backup_ok(p: &Value) -> bool {
    let r = &p["receipt"];
    let (start, anchor, end) = (
        i(r, "actualStartedTimestamp"),
        i(r, "actualAnchorTimestamp"),
        i(r, "completedTimestamp"),
    );
    b(r, "usedTimingBackup")
        && !b(r, "usedCaptureGapTiming")
        && completed(r)
        && start > 0
        && start <= anchor
        && anchor <= end
        && end <= i(p, "captureTicks")
        && r["anchorLatenessMs"]
            .as_f64()
            .is_some_and(|v| v.abs() <= n(&p["settings"], "maximumLatenessMs"))
}
pub(super) fn can_adjust(p: &Value) -> bool {
    let r = &p["receipt"];
    b(p, "current")
        && b(p, "assignedTrigger")
        && p["result"].is_object()
        && p["disposition"].is_null()
        && i(r, "id") > 0
        && i(r, "shotToken") > 0
        && !s(r, "runId").is_empty()
        && i(p, "captureTicks") >= i(r, "completedTimestamp")
        && i(r, "completedTimestamp") > 0
        && completed(r)
        && b(r, "eligibleForFeedback")
        && b(&r["streamTelemetry"], "canAdapt")
        && !b(r, "streamDelayChanging")
        && n(r, "correctionMs") == n(p, "currentCorrectionMs")
        && n(r, "tempoCorrectionMs") == n(&p["settings"], "tempoCorrectionMs")
}
fn valid(p: &Value, next: f64, hz: f64) -> bool {
    can_adjust(p)
        && if s(&p["receipt"], "configurationKey").is_empty() {
            next.abs() <= 1000.0
        } else {
            next.abs() * hz / 1000.0 < i64::MAX as f64
        }
}
pub(super) fn no_meter(reason: &str) -> bool {
    reason.starts_with("No shot meter detected within")
}
fn cancelled(reason: &str) -> String {
    if no_meter(reason) {
        format!("{reason} No stroke started. HUD feedback excluded.")
    } else if reason.is_empty() {
        "Attempt cancelled. Feedback is diagnostic only.".into()
    } else {
        let end = if reason.ends_with(['.', '!', '?']) {
            ""
        } else {
            "."
        };
        format!("Attempt cancelled. {reason}{end} Feedback is diagnostic only.")
    }
}
pub(super) fn grade_name(grade: &str) -> Option<&'static str> {
    Some(match grade {
        "early" => "Early",
        "slightlyEarly" => "Slightly early",
        "late" => "Late",
        "slightlyLate" => "Slightly late",
        "excellent" => "Excellent",
        _ => return None,
    })
}
pub(super) fn held(current: f64) -> String {
    format!("Timing held at {} ms.", signed(current))
}

#[derive(Default)]
struct Guard {
    session: i64,
    key: String,
    starts: [Option<f64>; 2],
    window: VecDeque<(bool, f64, f64)>,
    pending: Option<(f64, f64)>,
}
impl Guard {
    fn start(&mut self, r: &Value) {
        let key = s(r, "configurationKey");
        let session = i(r, "sessionGeneration");
        if self.session != session || self.key != key {
            *self = Self {
                session,
                key: key.to_string(),
                ..Default::default()
            };
        }
    }
    fn limit(
        &mut self,
        policy: &Value,
        lane: usize,
        current: f64,
        target: Option<f64>,
    ) -> Option<f64> {
        let target = target?;
        let start = *self.starts[lane].get_or_insert(current);
        let cap = policy["profileMs"].as_f64().unwrap_or(80.0);
        let step = policy["stepMs"].as_f64().unwrap_or(4.0);
        let session = policy["sessionMs"].as_f64().unwrap_or(12.0);
        let lo = (-cap).max(current - step).max(start - session);
        let hi = cap.min(current + step).min(start + session);
        if lo > hi || current < lo || current > hi {
            return None;
        }
        let bounded = target.clamp(lo, hi);
        (bounded != current || target == current).then_some(bounded)
    }
    fn observe(&mut self, green: bool, current: f64, tempo: f64) -> Option<(f64, f64)> {
        if let Some((x, y)) = self.pending {
            if (x - current).abs() > 0.001 || (y - tempo).abs() > 0.001 {
                return self.pending;
            }
            self.pending = None;
        }
        self.window.push_back((green, current, tempo));
        if self.window.len() < 20 {
            return None;
        }
        let mut first: Vec<_> = self
            .window
            .iter()
            .take(10)
            .copied()
            .filter(|v| v.0)
            .collect();
        let recent = self.window.iter().skip(10).filter(|v| v.0).count();
        self.window.pop_front();
        if first.len() < 8 || recent > 4 {
            return None;
        }
        first.sort_by(|x, y| x.1.total_cmp(&y.1));
        let (_, timing, pace) = first[first.len() / 2];
        self.window.clear();
        self.pending = (timing != current || pace != tempo).then_some((timing, pace));
        self.pending
    }
}
#[derive(Clone, Copy, Default)]
pub(super) struct Variation {
    pub timing: f64,
    pub tempo: Option<f64>,
    pub shift: f64,
    pub uncertainty: f64,
    pub outlier: bool,
}
fn inverse(meter: &Value, y: f64) -> f64 {
    let curve = meter["strokeCurve"]
        .as_str()
        .unwrap_or(if b(meter, "smoothStroke") {
            "smoothstep"
        } else {
            "linear"
        });
    if curve == "linear" || y <= 0.0 || y >= 1.0 {
        return y.clamp(0.0, 1.0);
    }
    let (mut left, mut right) = (0.0_f64, 1.0_f64);
    for _ in 0..28 {
        let x = (left + right) * 0.5;
        let v = match curve {
            "smootherstep" => x * x * x * (x * (x * 6.0 - 15.0) + 10.0),
            "cubicEaseInOut" => {
                if x < 0.5 {
                    4.0 * x * x * x
                } else {
                    1.0 - 4.0 * (1.0 - x).powi(3)
                }
            }
            _ => x * x * (3.0 - 2.0 * x),
        };
        if v < y { left = x } else { right = x }
    }
    let x = (left + right) * 0.5;
    if curve == "cubicBezier" {
        3.0 * (1.0 - x).powi(2) * x * 0.42 + 3.0 * (1.0 - x) * x * x * 0.22 + x.powi(3)
    } else {
        x
    }
}
fn varied(meter: &Value) -> bool {
    b(meter, "humanizationEnabled") && meter["inputMode"] != "button"
}
impl Variation {
    fn from(p: &Value, meter: &Value, evidence: &Value, hz: f64) -> Self {
        let r = &p["receipt"];
        let settings = &p["settings"];
        if b(r, "usedTimingBackup") || b(r, "usedCaptureGapTiming") || !completed(r) {
            return Self {
                tempo: Some(0.0),
                ..Default::default()
            };
        }
        let anchor = i(r, "anchorTimestamp");
        let mut timing = n(r, "appliedTimingJitterMs");
        if let Some(forecast) = r["forecastTargetTimestamp"].as_i64().filter(|_| anchor > 0) {
            let video = (n(settings, "estimatedVideoDelayMs") - n(r, "decoderRecoveryMs")
                + n(r, "streamDelayAdjustmentMs"))
            .max(0.0);
            timing = ms(forecast, anchor, hz) + video + n(settings, "estimatedInputDelayMs")
                - n(r, "correctionMs");
            if timing.abs() < 2000.0 / hz {
                timing = 0.0;
            }
        }
        let duration = n(r, "strokeDurationMs");
        let mut tempo = Some(n(r, "appliedTempoJitterMs"));
        if (duration == 8.0 || duration == 500.0) && tempo != Some(0.0) {
            let nominal = if b(meter, "dynamicTempoScaling") {
                evidence["strokeDurationMs"].as_f64()
            } else {
                meter["strokeDurationMs"].as_f64()
            };
            tempo = nominal.map(|v| duration - (v + n(r, "tempoCorrectionMs")).clamp(8.0, 500.0));
        }
        let late = n(r, "anchorLatenessMs");
        let shift = timing + if late.abs() >= Q { late } else { 0.0 };
        let uncertainty = if varied(meter) {
            let lead = ms(i(r, "startedTimestamp"), anchor, hz);
            let wobble = if r["appliedTemplateId"].is_null() {
                n(meter, "microTremorPercent") / 100.0
            } else {
                0.0
            };
            (lead - inverse(meter, n(r, "anchorFraction")) * duration).abs()
                + duration * (wobble + n(r, "appliedAxisDrift").abs())
        } else {
            0.0
        };
        Self {
            timing,
            tempo,
            shift,
            uncertainty,
            outlier: b(r, "isJitterOutlier"),
        }
    }
    fn clean(self) -> bool {
        !self.outlier && self.shift.abs() < Q
    }
    fn noisy(self) -> bool {
        self.timing != 0.0 || self.shift != 0.0 || self.uncertainty > 0.0
    }
    fn hold(self, grade: &str, f: &Value, r: &Value) -> Option<String> {
        if !self.noisy() || grade == "excellent" {
            return None;
        }
        let d = direction(grade) as f64;
        let explains = d * self.shift < 0.0;
        if self.outlier && explains {
            return Some("Timing jitter outlier in the direction of the miss. Timing held.".into());
        }
        if let Some(m) = measure(grade, f)
            .filter(|m| m.travel.is_some() && b(r, "reliableFinish"))
            .map(|m| m.scale(r, 0.0))
        {
            let residual = d * (m.delta + self.shift);
            let error = n(r, "uncertaintyPx") * m.delta.abs() / m.gap;
            return (residual <= Q.max(error + self.uncertainty)).then(|| {
                "The miss is within release variation and meter uncertainty. Timing held.".into()
            });
        }
        if !explains || self.shift.abs() < Q {
            return None;
        }
        let (c, z, w) = (n(f, "closestPx"), n(f, "stoppedPx"), n(f, "capWidthPx"));
        if matches!(grade, "early" | "late")
            && i(f, "samples") >= 6
            && w >= 5.0
            && z >= c
            && c >= 0.0
        {
            let gap = if d > 0.0 { c } else { z - c };
            if gap > 0.5 * w && 24.0 * gap / w > self.shift.abs() + self.uncertainty + 4.0 {
                return None;
            }
        }
        let issue = if b(r, "reliableFinish") {
            "The fill speed was unclear.".to_string()
        } else {
            timing::issue(grade, f)
        };
        Some(format!(
            "{issue} Release variation could explain the grade. Timing held."
        ))
    }
}
#[derive(Default)]
struct Backup {
    direction: i32,
    samples: Samples,
    response: Response,
}
impl Backup {
    fn remember(&mut self, store: &Evidence, p: &Value, f: &Value, hz: f64, meter: &Value) {
        let r = &p["receipt"];
        let press = i(&r["triggerSample"], "timestamp");
        let anchor = i(r, "anchorTimestamp");
        if press <= 0
            || anchor <= press
            || !completed(r)
            || !b(r, "eligibleForFeedback")
            || b(r, "usedTimingBackup")
            || b(r, "usedCaptureGapTiming")
            || !b(f, "verifiedTop")
            || i(f, "anchor") != anchor
        {
            return;
        }
        let remaining = |key: &str| {
            let x = i(f, key);
            if x > press && x < anchor {
                ms(x, anchor, hz)
            } else {
                0.0
            }
        };
        let target = meter["targetProgress"].as_f64().unwrap_or(1.0);
        let phase = |p: f64| {
            if meter["shotMeterGraphic"] != "Arrow 2" {
                ((p * target - 0.01) / 0.99).max(1e-6).powf(0.65)
            } else {
                p * target
            }
        };
        let scale = (phase(1.0) - phase(0.4)) / (phase(0.4) - phase(0.2));
        patch_timing(
            store,
            json!({"backupAnchorMs":ms(press,anchor,hz),"backupMidMs":remaining("landmark"),"backupEarlyMs":remaining("earlyLandmark"),
            "backupGeneration":r["sessionGeneration"],"backupKey":r["configurationKey"],"backupScale":scale,"backupStreamDelayMs":r["streamDelayAdjustmentMs"],
            "backupCorrectionMs":r["correctionMs"],"backupAdjustmentMs":0.0}),
        );
        *self = Self::default();
    }
    fn refine(&mut self, store: &Evidence, d: &mut Decision, hz: f64) {
        let prior = timing(store);
        let r = &d.p["receipt"];
        let f = &d.finish;
        let mid = n(&prior, "backupMidMs");
        if prior["backupGeneration"] != r["sessionGeneration"]
            || prior["backupKey"] != r["configurationKey"]
            || mid <= 0.0
        {
            return;
        }
        let a = i(f, "landmark");
        let e = i(f, "earlyLandmark");
        let span = n(&prior, "backupEarlyMs") - mid;
        let shift = if e > 0 && e < a && span > 0.0 {
            (ms(e, a, hz) - span) * n(&prior, "backupScale")
        } else {
            0.0
        };
        let adjust = n(&prior, "backupAdjustmentMs");
        let expected = mid + shift + adjust + n(&prior, "backupStreamDelayMs")
            - n(r, "streamDelayAdjustmentMs");
        let mut dir = 0;
        if a > 0
            && !b(f, "conflicting")
            && (ms(a, i(r, "anchorTimestamp"), hz) - expected).abs() <= 500.0 / hz
        {
            let grade = d.effective.as_str();
            let pos = s(f, "measuredPosition");
            dir = match (pos, direction(grade)) {
                ("short", 0 | 1) => 1,
                ("reversed", 0 | -1) => -1,
                ("unresolved", x) if measure(grade, f).is_some_and(|m| m.resolved) => x,
                _ => 0,
            };
            if n(f, "capWidthPx") >= 5.0
                && (dir != 0 || grade == "excellent" && b(f, "verifiedTop"))
            {
                d.response = self.response.observe(
                    adjust,
                    r["anchorLatenessMs"].as_f64(),
                    grade,
                    f,
                    false,
                    true,
                );
                if b(&d.response, "withinUncertainty") || !b(&d.response, "reliableFinish") {
                    dir = 0;
                }
            }
        }
        let calc = if dir == 0 {
            None
        } else {
            measure(if dir > 0 { "early" } else { "late" }, f).map(|v| v.scale(&d.response, 0.0))
        };
        self.direction = streak(self.direction, if calc.is_some() { dir } else { 0 });
        let count = self.direction.abs();
        let mut pending = Samples::default();
        if let Some(mut m) = calc {
            m.resolved = true;
            d.step.calc = Some(m);
            d.step.samples = if count > 1 {
                self.samples
            } else {
                Samples::default()
            }
            .add(Some(m));
            if count < d.required {
                pending = d.step.samples;
                d.step.method = Some("pending");
            } else {
                let (measured, method) = d.step.samples.select(d.required, count);
                d.step.method = Some(method);
                d.step.magnitude = measured;
                if let Some(v) = measured {
                    d.backup_delta = dir as f64 * rounded(v);
                } else if let Some(target) = d.response["recoveryMs"].as_f64() {
                    d.step.method = Some("recovery");
                    d.backup_delta = target - adjust;
                }
                patch_timing(store, json!({"backupAdjustmentMs":adjust+d.backup_delta}));
            }
        }
        self.samples = pending;
    }
}

#[derive(Default)]
pub(super) struct Calibrator {
    guard: Guard,
    tracks: [Track; 4],
    active: Option<usize>,
    last_run: String,
    last_id: i64,
    changed: i64,
    prior: Option<(String, i64, f64, Value, Variation, Value)>,
    coverage: Option<bool>,
    identity: Option<(String, String, i64, String)>,
    delay: f64,
    session_miss: i32,
    backup: Backup,
}
#[derive(Default)]
pub(super) struct Decision {
    pub id: u64,
    pub p: Value,
    pub opening: Value,
    pub finish: Value,
    pub backup: Value,
    pub variation: Variation,
    pub response: Value,
    pub step: Step,
    pub proposed: Option<f64>,
    pub proposed_tempo: Option<f64>,
    pub suggestion: Option<f64>,
    pub message: String,
    pub effective: String,
    pub blocked: Option<String>,
    pub held: Option<String>,
    pub auto: bool,
    pub manual: bool,
    pub clamped: bool,
    pub expected: Option<f64>,
    pub actual: Option<f64>,
    pub backup_delta: f64,
    pub backup_adjust: f64,
    pub required: i32,
    pub saved: f64,
    pub verified: i32,
    pub baselines: i32,
    pub streak: i32,
    pub mode: String,
    pub accepted: bool,
    pub entry: Option<Value>,
}
impl Decision {
    pub fn plan(&self) -> Value {
        json!({"id":self.id,"proposedCorrectionMs":self.proposed,"proposedTempoCorrectionMs":self.proposed_tempo,
            "sessionOnly":self.proposed.is_none()&&self.proposed_tempo.is_none(),"message":self.message})
    }
    pub fn accept(&mut self, init: &Value, shared: &Evidence) -> Result<Value, String> {
        if self.accepted {
            return Ok(Value::Null);
        }
        self.accepted = true;
        let Some(next) = self.proposed else {
            return Ok(Value::Null);
        };
        let r = &self.p["receipt"];
        let mut t = timing(shared);
        if t["backupGeneration"] == r["sessionGeneration"]
            && t["backupKey"] == r["configurationKey"]
            && n(&t, "backupCorrectionMs") != next
        {
            let shift = next - n(&t, "backupCorrectionMs");
            for k in ["backupAnchorMs", "backupEarlyMs", "backupMidMs"] {
                if n(&t, k) > 0.0 {
                    t[k] = json!((n(&t, k) + shift).max(0.0));
                }
            }
            if n(&t, "backupAnchorMs") <= 0.0 {
                t["backupGeneration"] = Value::Null;
            }
            t["backupCorrectionMs"] = json!(next);
            t["backupAdjustmentMs"] = json!(0.0);
            patch_timing(shared, t);
        }
        let dir = s(init, "directory");
        let key = s(init, "shotGroupKey");
        if !varied(&init["meter"]) && !self.mode.is_empty() && !dir.is_empty() && !key.is_empty() {
            crate::profiles::record_mode_timing(dir, &self.mode, key, next)?;
        }
        Ok(Value::Null)
    }
    fn review(&mut self, previous: Option<f64>, hz: f64, rhythm: bool) -> String {
        let p = &self.p;
        let r = &p["receipt"];
        let current = n(p, "currentCorrectionMs");
        if !self.auto {
            return "Auto-tuning is off, so timing was held.".into();
        }
        if previous.is_none()
            || !p["result"].is_object()
            || !b(p, "current")
            || !b(p, "assignedTrigger")
        {
            return "It has no result to correct from. Timing held.".into();
        }
        if b(r, "usedTimingBackup") {
            return "Live timing held.".into();
        }
        if self.clamped {
            return "The stroke started behind schedule. Timing held.".into();
        }
        if rhythm && p["result"]["shotType"] == "timing" {
            return "Button timing cannot tune a rhythm shot. Timing held.".into();
        }
        if b(r, "usedCaptureGapTiming") {
            return "Video paused during the release. Timing held.".into();
        }
        if !b(r, "eligibleForFeedback") {
            return "Controller output timing was not verified. Timing held.".into();
        }
        if let Some(reason) = stream_hold(r, hz) {
            return reason;
        }
        if !can_adjust(p) {
            return "The current timing failed validation. Timing held.".into();
        }
        let variation = self.variation;
        if variation.outlier {
            return "That shot used a deliberate jitter outlier. Timing held.".into();
        }
        let (gap, detail) = match review(&self.effective, &self.finish) {
            Ok(value) => value,
            Err(e) => return e,
        };
        let adjusted = gap + variation.shift;
        if variation.noisy() && gap.signum() * adjusted <= Q.max(variation.uncertainty) {
            return "The miss is within release variation and motion uncertainty. Timing held."
                .into();
        }
        let delta = if variation.shift == 0.0 {
            gap
        } else {
            gap.signum() * rounded(adjusted.abs().min(100.0))
        };
        let target = previous.unwrap_or(current) + delta;
        if (target - current).abs() < Q {
            return format!(
                "Timing is already corrected for it, at {} ms.",
                signed(current)
            );
        }
        if !valid(p, target, hz) {
            return "The new timing is outside the allowed range. Timing held.".into();
        }
        self.proposed = Some(target);
        self.step.method = Some("manualReview");
        self.step.magnitude = Some(delta.abs());
        format!(
            "The fill {detail}. Timing changed from {} to {} ms.",
            signed(current),
            signed(target)
        )
    }
}
impl Calibrator {
    pub fn change(&mut self, ticks: i64) {
        self.changed = ticks;
        self.reset();
        self.active = None;
        self.backup.direction = 0;
        self.backup.samples = Samples::default();
    }
    fn reset(&mut self) {
        if let Some(idx) = self.active {
            self.tracks[idx].reset();
        }
        self.session_miss = 0;
    }
    fn block(&mut self, p: &Value, rhythm: bool, hz: f64) -> Option<String> {
        let r = &p["receipt"];
        if let Some(reason) = p["disposition"].as_str() {
            return Some(reason.into());
        }
        if !b(p, "current") {
            return Some("A newer attempt or session superseded this grade.".into());
        }
        if rhythm && p["result"]["shotType"] == "timing" {
            return Some("Plain TIMING feedback cannot tune a rhythm shot.".into());
        }
        if self.last_run == s(r, "runId") && i(r, "id") <= self.last_id {
            return Some("Duplicate or superseded feedback cannot change timing.".into());
        }
        self.last_run = s(r, "runId").into();
        self.last_id = i(r, "id");
        if !completed(r) {
            return Some("The action was cancelled. Feedback is diagnostic only.".into());
        }
        if b(r, "usedCaptureGapTiming") {
            return Some("Video paused during this shot. Timing unchanged.".into());
        }
        if if b(r, "usedTimingBackup") {
            !backup_ok(p)
        } else {
            !b(r, "eligibleForFeedback")
        } {
            return Some("Local output timing was not validated. Timing unchanged.".into());
        }
        if matches!(s(&p["result"], "shotType"), "" | "unrecognized") {
            return Some("Feedback was not recognized reliably. Timing unchanged.".into());
        }
        if let Some(reason) = stream_hold(r, hz) {
            return Some(reason);
        }
        if n(r, "correctionMs") != n(p, "currentCorrectionMs")
            || n(r, "tempoCorrectionMs") != n(&p["settings"], "tempoCorrectionMs")
        {
            return Some("This shot used an earlier correction. Waiting for feedback from the current setting.".into());
        }
        if self.changed > 0
            && r["triggerSample"]["timestamp"]
                .as_i64()
                .unwrap_or(i(r, "startedTimestamp"))
                <= self.changed
        {
            return Some(
                "This shot started before the tuning setting changed. Timing held.".into(),
            );
        }
        None
    }
    pub fn evaluate(
        &mut self,
        id: u64,
        init: &Value,
        store: &Evidence,
        p: &Value,
        manual: bool,
    ) -> Decision {
        let settings = &p["settings"];
        let raw = &settings["pluginAssistance"];
        let meter = &init["meter"];
        let policy = &meter["policy"];
        let hz = tick_freq(init);
        let result = &p["result"];
        let r = &p["receipt"];
        let rhythm =
            raw.is_object() && (raw["inputMode"].is_null() || raw["inputMode"] == "rhythm");
        let grade = result["timing"].as_str().unwrap_or("none");
        let current = n(p, "currentCorrectionMs");
        let tempo = n(settings, "tempoCorrectionMs");
        let saved = settings["feedbackTimingCorrections"][s(r, "configurationKey")]
            .as_f64()
            .unwrap_or(n(settings, "correctionMs"));
        let mut evidence = snapshot(store, r);
        if i(&evidence["finish"], "anchor") != i(r, "anchorTimestamp") {
            evidence["finish"] = Value::Null;
        }
        let mut finish = evidence["finish"].clone();
        timing::classify(&mut finish);
        let mut variation = Variation::from(p, meter, &evidence, hz);
        let mut backup = if b(r, "usedTimingBackup") && completed(r) {
            if b(r, "usedCaptureGapTiming") {
                json!({"description":"Video paused before the live release."})
            } else if evidence["backup"].is_object()
                && evidence["backup"]["anchor"]
                    .as_i64()
                    .is_none_or(|x| x == i(r, "anchorTimestamp"))
            {
                evidence["backup"].clone()
            } else {
                json!({"description":"No live forecast was accepted before stroke start."})
            }
        } else {
            Value::Null
        };
        let prior = self
            .prior
            .as_ref()
            .filter(|v| v.0 == s(r, "runId") && v.1 == i(r, "id"));
        let previous = prior.map(|v| v.2);
        if manual {
            if let Some(orig) = prior {
                finish = orig.3.clone();
                variation = orig.4;
                backup = orig.5.clone();
            }
        } else if completed(r) {
            self.prior = Some((
                s(r, "runId").into(),
                i(r, "id"),
                n(r, "correctionMs"),
                finish.clone(),
                variation,
                backup.clone(),
            ));
        }
        let span = |x: &str, y: &str| {
            (i(r, x) > 0 && i(r, y) >= i(r, x)).then(|| ms(i(r, x), i(r, y), hz))
        };
        let expected = span("startedTimestamp", "anchorTimestamp");
        let actual = span("actualStartedTimestamp", "actualAnchorTimestamp");
        let clamped = expected
            .zip(actual)
            .is_some_and(|(x, y)| x > 0.0 && y + 2.5 < x);
        let coverage = result["coverage"].is_string() || s(result, "rawText").contains("COVERAGE");
        let distance = result["distance"].is_string() || s(result, "rawText").contains("DISTANCE");
        let active = raw.is_object() && meter["autoOcrTiming"] != false && !b(policy, "locked");
        let required = meter["consecutiveMissesRequired"]
            .as_i64()
            .unwrap_or(2)
            .clamp(1, i32::MAX as i64) as i32;
        self.guard.start(r);
        if b(p, "current")
            && b(p, "assignedTrigger")
            && result.is_object()
            && p["disposition"].is_null()
            && (coverage || distance)
        {
            if init["online"] != false {
                patch_timing(
                    store,
                    json!({"coverage":coverage,"coverageGeneration":r["sessionGeneration"],"coverageKey":r["configurationKey"]}),
                );
            }
            if self.coverage.is_some_and(|old| old != coverage) {
                self.reset();
                self.active = None;
            }
            self.coverage = Some(coverage);
        }
        let mut d = Decision {
            id,
            p: p.clone(),
            opening: evidence["opening"].clone(),
            finish,
            variation,
            backup,
            auto: active,
            clamped,
            expected,
            actual,
            manual,
            required,
            saved,
            mode: s(init, "modeId").into(),
            effective: grade.into(),
            ..Default::default()
        };
        if manual {
            d.message = format!(
                "Re-examined the last shot. {}",
                d.review(previous, hz, rhythm)
            );
            if d.proposed.is_some() {
                self.reset();
            }
        } else {
            d.blocked = self.block(p, rhythm, hz);
            d.message = self.auto(init, store, p, &mut d, &evidence, coverage, distance);
        }
        if d.backup.is_object() {
            d.message = format!(
                "Backup timing used. {} {}",
                s(&d.backup, "description"),
                d.message
            );
        }
        if b(policy, "limits") {
            let before = (d.proposed, d.proposed_tempo);
            d.proposed = self.guard.limit(policy, 0, current, d.proposed);
            d.proposed_tempo = self.guard.limit(policy, 1, tempo, d.proposed_tempo);
            if before != (d.proposed, d.proposed_tempo) {
                d.message = "Auto-Tune adjustment limited by the shot profile.".into();
                d.held = Some(d.message.clone());
            }
        }
        if d.proposed.is_some_and(|v| !valid(p, v, hz)) {
            d.proposed = None;
            d.message = "The timing could not be stored. Timing held.".into();
            d.held = Some(d.message.clone());
        }
        if let Some(idx) = self.active {
            let track = &self.tracks[idx];
            d.verified = track.verified;
            d.baselines = track.baselines;
            d.streak = if track.last > 0
                && track
                    .expected
                    .is_none_or(|x| x == d.proposed.unwrap_or(current))
            {
                track.direction
            } else {
                0
            };
        }
        d.backup_adjust = n(&timing(store), "backupAdjustmentMs");
        d
    }
    #[allow(clippy::too_many_arguments)]
    fn auto(
        &mut self,
        init: &Value,
        store: &Evidence,
        p: &Value,
        d: &mut Decision,
        evidence: &Value,
        coverage: bool,
        distance: bool,
    ) -> String {
        let hz = tick_freq(init);
        let result = &p["result"];
        let r = &p["receipt"];
        let meter = &init["meter"];
        let policy = &meter["policy"];
        let current = n(p, "currentCorrectionMs");
        let tempo = n(&p["settings"], "tempoCorrectionMs");
        let grade = s(result, "timing");
        let pace = result["tempo"].as_str().unwrap_or("none");
        let excellent = grade == "excellent";
        let rhythm = result["shotType"] == "rhythm";
        let assigned = b(p, "assignedTrigger");
        let backup = b(r, "usedTimingBackup");
        let clean = d.blocked.is_none()
            && assigned
            && !d.clamped
            && !backup
            && !b(r, "usedCaptureGapTiming")
            && b(&r["streamTelemetry"], "canAdapt")
            && !b(r, "streamDelayChanging")
            && b(r, "eligibleForFeedback")
            && completed(r)
            && !b(&d.opening["gather"], "contest")
            && matches!(s(result, "coverage"), "" | "Open" | "Wide Open")
            && (!rhythm
                || matches!(
                    pace,
                    "none" | "excellent" | "fast" | "slow" | "slightlyFast" | "slightlySlow"
                ))
            && grade_name(grade).is_some();
        if b(policy, "filter") && !clean {
            return d
                .blocked
                .get_or_insert_with(|| "Sample excluded by the clean-shot filter.".into())
                .clone();
        }
        if d.auto && b(policy, "rollback") && clean {
            if let Some((timing, tempo)) = self.guard.observe(
                excellent && matches!(pace, "excellent" | "none"),
                current,
                tempo,
            ) {
                d.step.method = Some("rollback");
                d.proposed = Some(timing);
                if can_adjust(p) && tempo.abs() <= 200.0 {
                    d.proposed_tempo = Some(tempo);
                }
                return "Regression across two sets of ten clean shots. Restoring the earlier timing.".into();
            }
        }
        let cancelled = || cancelled(s(r, "cancellationReason").trim());
        if !d.auto {
            if d.blocked.is_none()
                && assigned
                && !d.clamped
                && !backup
                && d.variation.clean()
                && rhythm
                && excellent
            {
                self.backup.remember(store, p, &d.finish, hz, meter);
            }
            if let Some(v) = p["disposition"].as_str() {
                return v.into();
            }
            if !completed(r) {
                return cancelled();
            }
            return format!(
                "{}. Auto-tuning is off. {}",
                grade_name(grade).unwrap_or("Feedback unavailable"),
                held(current)
            );
        }
        if d.blocked.is_none() && assigned && rhythm {
            patch_timing(
                store,
                json!({"confirmedGeneration":r["sessionGeneration"],"confirmedToken":r["shotToken"]}),
            );
        }
        if backup {
            if b(r, "usedCaptureGapTiming") {
                return "Live timing unchanged.".into();
            }
            if b(policy, "limits") {
                return "Timing held while correction limits are active.".into();
            }
            if d.blocked.is_none() && assigned && !d.clamped && rhythm {
                self.backup.refine(store, d, hz);
            }
            if let Some(v) = &d.blocked {
                return v.clone();
            }
            if d.backup_delta != 0.0 {
                return format!(
                    "Backup adjusted by {} ms. Live timing unchanged.",
                    signed(d.backup_delta)
                );
            }
            return "Live timing unchanged.".into();
        }
        if !completed(r) {
            return p["disposition"]
                .as_str()
                .map(str::to_owned)
                .unwrap_or_else(cancelled);
        }
        if let Some(v) = &d.blocked {
            return v.clone();
        }
        if !assigned {
            return "Feedback captured. Timing held for an unassigned trigger.".into();
        }
        let competitive = init["online"] != false && (b(&d.opening, "competitive") || coverage);
        let idx = if coverage {
            0
        } else if !distance {
            1
        } else if competitive {
            2
        } else {
            3
        };
        let layout = ["coverage", "unlabeled", "matchDistance", "distance"][idx];
        let identity = (
            s(r, "runId").to_string(),
            s(r, "configurationKey").to_string(),
            i(r, "sessionGeneration"),
            s(p, "profileId").to_string(),
        );
        let delay = n(r, "decoderRecoveryMs") - n(r, "streamDelayAdjustmentMs");
        if self.active != Some(idx) || self.tracks[idx].expected.is_some_and(|v| v != current) {
            if self.active.is_some() {
                patch_timing(
                    store,
                    json!({"backupGeneration":null,"backupAnchorMs":null,"backupMidMs":null,"backupEarlyMs":null,"backupAdjustmentMs":0.0}),
                );
            }
            self.active = Some(idx);
            self.tracks[idx].reset();
        }
        if self.identity.as_ref() != Some(&identity) {
            self.reset();
            self.identity = Some(identity);
        }
        let track = &mut self.tracks[idx];
        let ticks = i(p, "captureTicks");
        if track.last != 0 && (track.last >= ticks || (self.delay - delay).abs() >= 1.0) {
            track.reset();
        }
        if track.last == 0 {
            self.delay = delay;
        }
        let f = &d.finish;
        let dir = direction(grade);
        let pos = s(f, "measuredPosition");
        let visible = b(&d.opening, "visibleGreen")
            || d.opening["greenEvidence"] == "Visible"
            || d.opening["greenEvidence"] == 3;
        let mut settled = visible && rhythm && excellent && b(f, "settledNearRim");
        if b(f, "conflicting") && !settled
            || pos == "short" && dir < 0
            || pos == "reversed" && dir > 0
        {
            track.reset();
            self.session_miss = 0;
            d.effective = "unresolved".into();
            return if b(f, "conflicting") {
                "The meter and fill measurements disagree. Timing held."
            } else {
                "The measured finish and timing grade disagree. Timing held."
            }
            .into();
        }
        if rhythm && !d.clamped && can_adjust(p) && n(f, "capWidthPx") >= 5.0 {
            if track.response.bind(init, p, layout, f) {
                track.reset();
            }
            d.response = track.response.observe(
                current,
                r["anchorLatenessMs"].as_f64(),
                grade,
                f,
                d.variation.clean() && visible && n(r, "streamDelayAdjustmentMs") == 0.0,
                d.variation.clean(),
            );
        }
        settled = settled
            && d.response.is_object()
            && n(f, "stoppedPx").min(n(&f["fill"], "settledGapPx"))
                <= n(&d.response, "uncertaintyPx");
        let mut method = None;
        if rhythm && excellent {
            if b(f, "verifiedTop") && !d.clamped {
                if d.variation.clean() {
                    self.backup.remember(store, p, f, hz, meter);
                }
            } else if settled {
                method = Some("settled");
            } else if b(&d.response, "withinUncertainty") {
                method = Some("uncertainty");
            } else if d.response["reliableFinish"] == false {
                track.unclear();
                d.effective = "unresolved".into();
                d.held = Some(held(current));
                return "Excellent. Finish position could not be verified for Auto-Tune. Timing unchanged.".into();
            } else {
                method = Some("gameGrade");
            }
        }
        if d.variation.clean() && !b(&d.opening["gather"], "contest") {
            let rate = n(evidence, "rate");
            if (0.0005..=0.01).contains(&rate) {
                let old = n(&timing(store), "referenceRate");
                patch_timing(
                    store,
                    json!({"referenceRate":if old>0.0{0.25*rate+0.75*old}else{rate}}),
                );
            }
        }
        let session_run =
            if !d.clamped && matches!(grade, "early" | "late") && self.session_miss.signum() == dir
            {
                self.session_miss.abs() + 1
            } else {
                0
            };
        let open = !b(&d.opening["gather"], "contest")
            && matches!(
                s(result, "coverage"),
                "" | "Wide Open" | "Open" | "Semi Open"
            );
        let trim = d.variation.clean()
            && visible
            && n(r, "streamDelayAdjustmentMs") == 0.0
            && !b(r, "streamDelayChanging");
        if let Some(hold) = (!d.clamped)
            .then(|| d.variation.hold(grade, f, &d.response))
            .flatten()
        {
            track.skip(current);
            d.step.reason = hold;
            d.step.method = Some("variationHeld");
        } else {
            d.step = track.refine(
                current,
                grade,
                d.required,
                d.clamped,
                f,
                &d.response,
                session_run,
                d.variation.shift,
                open,
                trim,
            );
        }
        if d.step.method != Some("apexTrim") {
            d.step.method = method.or(d.step.method);
        }
        let mut message = d.step.reason.clone();
        let timing_changed = d.step.delta != 0.0;
        if !timing_changed {
            d.held = Some(if excellent {
                held(current)
            } else {
                message.clone()
            });
        }
        let td = direction(pace);
        if !rhythm || td == 0 {
            track.tempo = 0;
        } else if d.step.delta.abs() >= 8.0 && td == dir && matches!(grade, "early" | "late") {
            track.tempo = 0;
            message.push_str(" Tempo held while resolving a large timing miss.");
        } else if !d.clamped && d.variation.tempo.is_none_or(|x| x * (td as f64) < 0.0) {
            track.tempo = 0;
            message.push_str(" Tempo variation could explain this grade. Tempo held.");
        } else {
            track.tempo = streak(track.tempo, td);
            if track.tempo.abs() < 2 {
                message.push_str(" Waiting for a second matching tempo grade.");
            } else {
                let step = if pace.starts_with("slightly") {
                    2.0
                } else {
                    4.0
                };
                let next = (((tempo + td as f64 * step) * 2.0).round_ties_even() / 2.0)
                    .clamp(tempo.min(-30.0), tempo.max(40.0));
                if next != tempo {
                    d.suggestion = Some(next);
                    track.tempo = 0;
                    if !d.clamped && can_adjust(p) && next.abs() <= 200.0 {
                        d.proposed_tempo = Some(next);
                        message.push_str(&format!(
                            " Tempo changed from {} to {} ms.",
                            signed(tempo),
                            signed(next)
                        ));
                    }
                }
            }
        }
        if excellent || d.clamped {
            self.session_miss = 0;
        }
        let baseline = d.variation.clean()
            && rhythm
            && !d.clamped
            && !timing_changed
            && d.suggestion.is_none()
            && excellent
            && i(f, "samples") >= 6
            && n(r, "streamDelayAdjustmentMs") == 0.0
            && can_adjust(p);
        track.last = ticks;
        track.unclear = false;
        track.verified = if baseline && b(f, "verifiedTop") {
            track.verified + 1
        } else {
            0
        };
        track.baselines = if baseline && (settled || b(f, "verifiedTop")) {
            track.baselines + 1
        } else {
            0
        };
        if timing_changed {
            d.proposed = Some(current + d.step.delta);
        } else if !d.clamped && current != d.saved && can_adjust(p) {
            d.proposed = Some(current);
        }
        let note = match d.step.method {
            Some("settled") => "The fill settled near the top. ",
            Some("uncertainty") => "The gap is within the meter's measurement uncertainty. ",
            Some("recovery") => "Returning to a previously successful release. ",
            _ => "",
        };
        format!("{note}{message}")
    }
    pub fn applied(&mut self, d: &Decision, applied: f64) {
        if applied != n(&d.p, "currentCorrectionMs") && !d.manual && d.step.delta != 0.0 {
            self.session_miss = streak(self.session_miss, d.step.delta.signum() as i32);
        }
    }
}
