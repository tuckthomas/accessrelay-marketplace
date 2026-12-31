use super::response::Response;
use super::*;
pub(super) const Q: f64 = 0.125;
pub(super) fn rounded(v: f64) -> f64 {
    Q.max((v / Q).round_ties_even() * Q)
}
pub(super) fn direction(grade: &str) -> i32 {
    match grade {
        "early" | "slightlyEarly" | "fast" | "slightlyFast" => 1,
        "late" | "slightlyLate" | "slow" | "slightlySlow" => -1,
        _ => 0,
    }
}
pub(super) fn streak(prior: i32, dir: i32) -> i32 {
    if prior.signum() == dir && dir != 0 {
        prior.saturating_add(dir)
    } else {
        dir
    }
}
#[derive(Clone, Copy, Debug)]
pub(super) struct Measurement {
    pub gap: f64,
    pub bar: f64,
    pub travel: Option<f64>,
    pub delta: f64,
    pub width_ms: f64,
    pub source: Option<&'static str>,
    pub resolved: bool,
    pub learned_travel: bool,
    pub learned_width: bool,
}
impl Measurement {
    pub fn scale(mut self, response: &Value, shift: f64) -> Self {
        if response.is_null() {
            return self;
        }
        let a = if b(response, "excellentGrade") {
            (self.gap - n(response, "uncertaintyPx")).max(0.0)
        } else {
            self.gap
        };
        self.width_ms = a / self.bar * response["msPerWidth"].as_f64().unwrap_or(24.0);
        let sign = self.delta.signum();
        self.delta = sign
            * self
                .travel
                .map(|t| t * a / self.gap * response["travelGain"].as_f64().unwrap_or(1.0))
                .unwrap_or(self.width_ms);
        self.learned_width = response["msPerWidth"].is_number();
        self.learned_travel = response["travelGain"].is_number();
        self.resolved &= b(response, "reliableFinish");
        if self.resolved && self.travel.is_some() && shift != 0.0 {
            self.delta = sign * (self.delta.abs() + sign * shift).max(0.0);
            self.width_ms = (self.width_ms + sign * shift).max(0.0);
        }
        self
    }
}
#[derive(Clone, Copy, Default)]
pub(super) struct Samples {
    pub gaps: i32,
    pub timed: i32,
    resolved: bool,
    resolved_travel: bool,
    travel: Option<f64>,
    width: Option<f64>,
    learned_travel: bool,
    learned_width: bool,
}
impl Samples {
    pub fn add(mut self, m: Option<Measurement>) -> Self {
        let Some(m) = m else { return self };
        self.gaps += 1;
        self.resolved |= m.resolved;
        if m.travel.is_some() {
            self.timed += 1;
            self.resolved_travel |= m.resolved;
            if self.travel.is_none_or(|v| m.delta.abs() < v) {
                self.travel = Some(m.delta.abs());
                self.learned_travel = m.learned_travel;
            }
        }
        if self.width.is_none_or(|v| m.width_ms < v) {
            self.width = Some(m.width_ms);
            self.learned_width = m.learned_width;
        }
        self
    }
    pub fn select(self, required: i32, count: i32) -> (Option<f64>, &'static str) {
        let needed = if required > 1 && count == required {
            2
        } else {
            1
        };
        if !self.resolved || self.gaps < needed {
            (None, "grade")
        } else if self.resolved_travel && self.timed >= needed {
            (
                self.travel,
                if self.learned_travel {
                    "learnedTravel"
                } else {
                    "travel"
                },
            )
        } else {
            (
                self.width,
                if self.learned_width {
                    "learned"
                } else {
                    "proportional"
                },
            )
        }
    }
}
/// Recompute classifications from independent strip and rim measurements.
/// Hidden or ambiguous caps cannot turn into verified backup references.
pub(super) fn classify(f: &mut Value) {
    if !f.is_object() {
        return;
    }
    let c = n(f, "closestPx");
    let z = n(f, "stoppedPx");
    let w = n(f, "capWidthPx");
    let edge = 1.5_f64.max(0.09 * w);
    let limit = 2.5_f64.max(0.14 * w);
    let fill = &f["fill"];
    let cap = s(f, "position");
    let strip = s(fill, "position");
    let hidden = b(f, "inferredCap");
    let clear = !hidden
        && i(f, "samples") >= 6
        && w >= 5.0
        && !b(f, "capRetreat")
        && !b(&f["turn"], "reliable");
    let conflict = !hidden && cap != "unresolved" && b(fill, "reliable") && strip != cap;
    let measured = if conflict {
        "unresolved"
    } else if b(fill, "reliable") {
        strip
    } else if hidden {
        "unresolved"
    } else {
        cap
    };
    let peak = fill["peakGapPx"].as_f64();
    let end = fill["settledGapPx"].as_f64();
    let top = clear
        && cap == "top"
        && !conflict
        && z >= 0.0
        && z <= edge
        && f["settledCapContacts"].as_i64().is_none_or(|v| v >= 3)
        && end.is_none_or(|v| v >= 0.0 && v <= edge + 0.5);
    let plateau = clear
        && c >= 0.0
        && z >= c
        && i(fill, "visibleSamples") >= 6
        && n(f, "fillRetreatPx") < limit;
    let near = plateau
        && cap != "reversed"
        && strip != "reversed"
        && peak.zip(end).is_some_and(|(p, e)| {
            p >= 0.0
                && e >= p
                && c.min(p) <= edge + 0.5
                && (c - p).abs() <= edge + 0.5
                && z <= 2.0 * edge
                && e <= 2.0 * edge + 0.5
                && (z - e).abs() <= edge
                && z - c < limit
                && e - p < limit
        });
    let shortfall = if plateau
        && cap == "unresolved"
        && !b(f, "discontinuousRise")
        && i(f, "capContactSamples") == 0
        && matches!(strip, "short" | "unresolved")
    {
        end.filter(|&v| (z - v).abs() <= edge && z.min(v) > limit)
            .map(|v| v.min(z))
    } else {
        None
    };
    let data = json!({"measuredPosition":measured,"conflicting":conflict,"verifiedTop":top,"settledNearRim":near,"settledShortfallPx":shortfall});
    merge(f, &data);
}
fn calculate(f: &Value, late: bool, gap: f64, resolved: bool) -> Option<Measurement> {
    let bar = n(f, "capWidthPx");
    if bar < 5.0 || gap <= 0.0 {
        return None;
    }
    let rise = f["fillSpeedPxPerMs"]
        .as_f64()
        .or_else(|| f["approachSpeedPxPerMs"].as_f64())
        .unwrap_or_default();
    let ret = n(f, "retractionSpeedPxPerMs");
    let (speed, label) = if late && ret > 0.0 && ret >= 0.6 * rise {
        (ret, "retraction")
    } else if f["fillSpeedPxPerMs"].is_number() {
        (rise, "endpoint")
    } else {
        (rise, "approach")
    };
    let travel = (speed > 0.0 && !b(f, "discontinuousRise"))
        .then(|| gap / speed)
        .filter(|v| v.is_finite());
    let width_ms = 24.0 * gap / bar;
    let delta = travel.unwrap_or(width_ms) * if late { -1.0 } else { 1.0 };
    Some(Measurement {
        gap,
        bar,
        delta,
        width_ms,
        travel,
        source: travel.map(|_| label),
        resolved,
        learned_width: false,
        learned_travel: false,
    })
}
pub(super) fn measure(grade: &str, f: &Value) -> Option<Measurement> {
    let early = direction(grade) == 1;
    let c = n(f, "closestPx");
    let z = n(f, "stoppedPx");
    let w = n(f, "capWidthPx");
    if w < 5.0 || direction(grade) == 0 {
        return None;
    }
    let pos = s(f, "position");
    let fill = &f["fill"];
    let hidden = b(f, "inferredCap");
    let valid = i(f, "samples") >= 6 && c >= 0.0 && z >= c;
    let cap = if hidden || !valid {
        None
    } else {
        match (pos, early) {
            ("short", true) => Some(c),
            ("reversed", false) => Some(z - c),
            _ => None,
        }
    };
    let strip = if b(fill, "reliable") {
        match (s(fill, "position"), early) {
            ("short", true) => fill["peakGapPx"].as_f64(),
            ("reversed", false) => fill["retreatPx"].as_f64(),
            _ => None,
        }
        .filter(|x| *x > 0.0)
    } else {
        None
    };
    if let Some(gap) = cap.zip(strip).map(|(a, b)| a.min(b)).or(cap).or(strip) {
        return calculate(f, !early, gap, true);
    }
    if !valid {
        return None;
    }
    let tick = f["lastWhiteLinePx"].as_f64();
    if (hidden || pos == "unresolved") && i(fill, "visibleSamples") >= 6 {
        if let (Some(p), Some(e)) = (fill["peakGapPx"].as_f64(), fill["settledGapPx"].as_f64()) {
            let tol = 1.5_f64.max(0.09 * w);
            if p >= 0.0
                && e >= p
                && (c - p).abs() <= tol
                && (z - e).abs() <= tol
                && !(hidden && tick.is_some_and(|x| (x - e).abs() <= tol))
            {
                if early
                    && !(hidden
                        && (b(f, "capRetreat") || b(&f["turn"], "reliable") || pos == "reversed"))
                {
                    let gap = if c.min(p) > tol {
                        c.min(p)
                    } else {
                        n(f, "settledShortfallPx")
                    };
                    if gap > 0.0 {
                        return calculate(f, false, gap, true);
                    }
                } else if !early && p.max(c) <= tol && (e - p).min(z - c) > tol {
                    return calculate(f, true, (e - p).min(z - c), true);
                }
            }
        }
    }
    if early
        && !b(fill, "reliable")
        && matches!(pos, "short" | "unresolved")
        && c >= w
        && z - c <= 0.65 * w
        && !b(f, "capRetreat")
        && n(f, "fillRetreatPx") <= 0.0
        && tick.is_none_or(|x| (x - z).abs() > 0.35 * w)
        && fill["peakGapPx"].as_f64().is_none_or(|x| x >= w)
    {
        return calculate(f, false, c, pos == "short");
    }
    None
}
pub(super) fn issue(grade: &str, f: &Value) -> String {
    let dir = direction(grade);
    if f.is_null() {
        "No stable meter finish was captured."
    } else if b(f, "inferredCap") {
        "The top of the meter was hidden."
    } else if b(f, "conflicting") {
        "The meter and fill measurements disagree."
    } else if i(f, "samples") < 6 {
        return format!(
            "Only {} of 6 required meter samples were captured.",
            i(f, "samples")
        );
    } else if n(f, "capWidthPx") < 5.0 {
        "The meter was too narrow to measure."
    } else if b(f, "verifiedTop") {
        "The fill settled at the top."
    } else if dir < 0 && f["measuredPosition"] == "short" {
        "The fill stopped short despite the Late grade."
    } else if dir > 0 && f["measuredPosition"] == "reversed" {
        "The fill reversed despite the Early grade."
    } else if i(&f["fill"], "visibleSamples") == 0 && i(&f["fill"], "maskedSamples") > 0 {
        "The tempo marker hid the fill."
    } else if dir < 0 {
        "The meter did not show a clear reversal at the top."
    } else if f["fill"].is_object() && f["fill"]["settledGapPx"].is_null() {
        "The fill scan could not confirm the meter reading."
    } else if f["fill"]["settledGapPx"]
        .as_f64()
        .is_some_and(|z| (n(f, "stoppedPx") - z).abs() > 1.5f64.max(0.09 * n(f, "capWidthPx")))
    {
        "The two readings disagree on where the fill stopped."
    } else {
        "The fill's peak was unclear."
    }
    .to_string()
}
pub(super) fn review(grade: &str, f: &Value) -> Result<(f64, String), String> {
    let c = n(f, "closestPx");
    let z = n(f, "stoppedPx");
    let w = n(f, "capWidthPx");
    let strip = &f["fill"];
    let pos = s(f, "position");
    let invalid = || format!("{} Timing held.", issue(grade, f));
    let strip_reversed = b(strip, "reliable") && strip["position"] == "reversed";
    if b(f, "conflicting") || w < 5.0 || i(f, "samples") < 6 || c < 0.0 || z < c {
        return Err(invalid());
    }
    if b(f, "inferredCap")
        && !(direction(grade) < 0
            && pos == "unresolved"
            && f["strokeShell"].is_object()
            && !b(f, "discontinuousRise")
            && strip_reversed
            && i(strip, "visibleSamples") >= 6
            && f["closestFromAnchorMs"]
                .as_f64()
                .zip(strip["peakFromAnchorMs"].as_f64())
                .is_some_and(|(a, b)| (a - b).abs() < 0.001))
    {
        return Err(invalid());
    }
    if b(f, "verifiedTop") {
        return Err("The fill settled at the top. Nothing to change.".into());
    }
    let lim = 2.5f64.max(0.14 * w);
    let reversed = b(f, "capRetreat")
        || b(&f["turn"], "reliable")
        || n(f, "fillRetreatPx") >= lim
        || strip_reversed;
    let mut short =
        !reversed && c > 0.06 * w && z - c <= lim && matches!(pos, "short" | "unresolved");
    let mut past = pos == "reversed" && c <= lim && z - c > lim;
    let mut gap = if short { c } else { z - c };
    if pos == "unresolved" && strip_reversed {
        let (Some(peak), Some(end), Some(drop)) = (
            strip["peakGapPx"].as_f64(),
            strip["settledGapPx"].as_f64(),
            strip["retreatPx"].as_f64(),
        ) else {
            return Err(invalid());
        };
        let tol = 1.5f64.max(0.09 * w);
        if peak < 0.0 || end < peak || (c - peak).abs() > tol || (z - end).abs() > tol {
            return Err("The two readings disagree on the reversal. Timing held.".into());
        }
        gap = gap.min(drop);
        past = c <= lim && gap > lim;
    }
    if !short && !past && direction(grade) > 0 && f["settledShortfallPx"].is_number() {
        gap = n(f, "settledShortfallPx");
        short = true;
    }
    if !short && !past {
        return Err(invalid());
    }
    if direction(grade) == if short { -1 } else { 1 } {
        return Err("The measured finish and the game's grade disagree. Timing held.".into());
    }
    let amount = rounded(
        calculate(f, !short, gap, true)
            .ok_or_else(invalid)?
            .delta
            .abs()
            .min(100.0),
    );
    Ok(if short {
        (amount, format!("stopped {gap:.1} px short"))
    } else {
        (
            -amount,
            format!("went past the top and dropped {gap:.1} px"),
        )
    })
}

#[derive(Default)]
pub(super) struct Track {
    pub response: Response,
    pub direction: i32,
    pub tempo: i32,
    pub verified: i32,
    pub baselines: i32,
    pub last: i64,
    pub expected: Option<f64>,
    pub unclear: bool,
    pub full: i32,
    pending: Samples,
    slight: bool,
    mixed: bool,
    early: Option<f64>,
    late: Option<f64>,
    last_move: i32,
    same: i32,
    fine: f64,
    excellent: i32,
    excellent_run: i32,
    trim: Option<f64>,
}
#[derive(Default, Clone)]
pub(super) struct Step {
    pub method: Option<&'static str>,
    pub magnitude: Option<f64>,
    pub bracket: Option<&'static str>,
    pub samples: Samples,
    pub calc: Option<Measurement>,
    pub delta: f64,
    pub reason: String,
}
impl Track {
    pub fn reset(&mut self) {
        *self = Self {
            response: std::mem::take(&mut self.response),
            ..Default::default()
        };
    }
    pub fn unclear(&mut self) {
        self.verified = 0;
        self.baselines = 0;
        self.full = 0;
        if self.unclear || self.last == 0 {
            self.reset();
        } else {
            self.unclear = true;
            self.tempo = 0;
        }
    }
    pub fn skip(&mut self, current: f64) {
        self.direction = 0;
        self.same = 0;
        self.full = 0;
        self.trim = None;
        self.expected = Some(current);
        self.pending = Samples::default();
        self.slight = false;
    }
    fn clear_misses(&mut self, bounds: bool) {
        if !bounds {
            self.early = None;
            self.late = None;
        }
        self.direction = 0;
        self.full = 0;
        self.slight = false;
        self.pending = Samples::default();
        self.expected = None;
        self.last_move = 0;
        self.same = 0;
        self.fine = 0.0;
        self.mixed = false;
    }
    fn excellent(&mut self, current: f64, f: &Value, response: &Value, trim: bool) -> Step {
        let mut step = Step {
            reason: "Excellent timing confirmed. Correction unchanged.".into(),
            ..Default::default()
        };
        let upper = self.late;
        self.excellent_run += 1;
        self.excellent += 1;
        self.clear_misses(self.excellent_run < 2);
        self.expected = Some(current);
        let previous = self.trim.take();
        let c = n(f, "closestPx");
        let z = n(f, "stoppedPx");
        let w = n(f, "capWidthPx");
        if !trim
            || b(f, "inferredCap")
            || b(f, "conflicting")
            || b(f, "discontinuousRise")
            || b(f, "capRetreat")
            || i(f, "samples") < 6
            || w < 5.0
            || f["position"] != "short"
            || f["measuredPosition"] != "short"
            || b(&f["turn"], "reliable")
            || b(f, "verifiedTop")
            || b(f, "settledNearRim")
            || b(response, "withinUncertainty")
            || z < c
            || z - c > 2.5f64.max(0.14 * w)
            || c < 3.5f64.max(0.2 * w)
        {
            return step;
        }
        let excess = c - 0.75f64.max(0.05 * w);
        let speed = f["fillSpeedPxPerMs"]
            .as_f64()
            .unwrap_or(n(f, "approachSpeedPxPerMs"));
        let raw = if speed > 0.0 {
            excess / speed * response["travelGain"].as_f64().unwrap_or(1.0)
        } else {
            excess / w * response["msPerWidth"].as_f64().unwrap_or(24.0)
        };
        if !raw.is_finite() || raw < Q {
            return step;
        }
        let Some(first) = previous else {
            self.trim = Some(raw);
            return step;
        };
        let min = first.min(raw);
        let mut delta = rounded((min * 0.35).min(4.0));
        if let Some(late) = upper {
            if late - current <= 2.0 {
                return step;
            }
            delta = delta.min(((late - current) * 0.5 / Q).floor() * Q);
        }
        step.method = Some("apexTrim");
        step.magnitude = Some(min);
        step.delta = delta;
        step.reason = format!(
            "Repeated short Excellent finishes ({c:.1} px short). Timing moved from {} to {} ms toward the rim.",
            signed(current),
            signed(current + delta)
        );
        self.expected = Some(current + delta);
        step
    }
    #[allow(clippy::too_many_arguments)]
    pub fn refine(
        &mut self,
        current: f64,
        grade: &str,
        required: i32,
        clamped: bool,
        f: &Value,
        response: &Value,
        session_run: i32,
        shift: f64,
        open: bool,
        trim: bool,
    ) -> Step {
        let dir = direction(grade);
        let d = dir as f64;
        if clamped {
            self.clear_misses(false);
            self.excellent_run = 0;
            self.trim = None;
            return Step {
                reason: "Timing correction unchanged (stroke started behind schedule).".into(),
                ..Default::default()
            };
        }
        if grade == "excellent" {
            return self.excellent(current, f, response, trim && open);
        }
        if dir == 0 {
            self.direction = 0;
            return Step {
                reason: "Timing unchanged.".into(),
                ..Default::default()
            };
        }
        let mut step = Step::default();
        let earlier = dir < 0;
        let full = matches!(grade, "early" | "late");
        self.excellent_run = 0;
        self.trim = None;
        let mut opposite = if earlier { self.early } else { self.late };
        if (self.direction.signum() == -dir
            && self.expected == Some(current)
            && self.last_move == 0)
            || opposite == Some(current)
        {
            if !response.is_null() {
                self.early = None;
                self.late = None;
                opposite = None;
                self.last_move = 0;
                self.fine = 0.0;
                self.mixed = false;
                step.bracket = Some("contradictoryGrades");
            } else {
                self.mixed = true;
            }
        }
        self.direction = streak(self.direction, dir);
        self.full = streak(self.full, if full { dir } else { 0 });
        let count = self.direction.abs();
        if count == 1 {
            self.pending = Samples::default();
            self.slight = false;
        }
        step.calc = measure(grade, f).map(|m| m.scale(response, shift));
        step.samples = self.pending.add(step.calc);
        self.expected = Some(current);
        if count < required {
            self.pending = step.samples;
            self.slight = !full;
            step.method = Some("pending");
            step.reason = format!(
                "Holding timing at {} ms. {count} of {required} matching {} grades.",
                signed(current),
                if earlier { "Late" } else { "Early" }
            );
            return step;
        }
        let slight = !full || self.slight;
        self.slight = false;
        self.pending = Samples::default();
        let (measured, mut method) = step.samples.select(required, count);
        step.method = Some(method);
        step.magnitude = measured;
        if earlier {
            self.late = Some(current)
        } else {
            self.early = Some(current)
        }
        let mut forget = opposite.is_some_and(|edge| d * (edge - current) <= 0.0);
        if !forget && opposite.is_some_and(|edge| (edge - current).abs() <= Q) {
            if self.full.abs() < 2 {
                step.reason =
                    "Timing held between opposite grades at controller resolution.".into();
                step.bracket = Some("resolutionLimit");
                return step;
            }
            forget = true;
        }
        if forget {
            opposite = None;
            if earlier {
                self.early = None
            } else {
                self.late = None
            }
        }
        self.fine = if self.mixed || self.last_move == -dir {
            if self.fine == 0.0 {
                0.5
            } else {
                Q.max(self.fine / 2.0)
            }
        } else {
            0.0
        };
        self.same = if self.last_move == dir {
            self.same + 1
        } else {
            1
        };
        self.last_move = dir;
        let recovery = response["recoveryMs"].as_f64().filter(|t| {
            d * (*t - current) > 0.0
                && opposite.is_none_or(|o| d * (o - t) >= 0.0)
                && measured.is_none_or(|m| m >= 0.75 * (*t - current).abs())
        });
        let mut magnitude = if let Some(target) = recovery {
            method = "recovery";
            step.method = Some(method);
            step.magnitude = Some((target - current).abs());
            (target - current).abs()
        } else if let Some(amount) = measured {
            amount
        } else {
            let mut fallback = if f["position"] == "unresolved"
                && n(f, "capWidthPx") > 0.0
                && n(f, "stoppedPx") < 0.85 * n(f, "capWidthPx")
            {
                2.0f64
            } else if full {
                if count >= 2 { 4.0 } else { 2.5 }
            } else if count >= 2 {
                2.5
            } else {
                1.5
            };
            if slight {
                fallback = fallback.min(2.0);
            }
            if self.fine > 0.0 {
                fallback = fallback.min(self.fine);
            }
            fallback
        };
        if self.mixed || slight {
            self.full = 0;
        }
        if method != "recovery" && measured.is_some() {
            magnitude = rounded(magnitude);
        }
        if self.same >= 3
            && magnitude >= 8.0
            && opposite.is_some_and(|x| (x - current).abs() <= 2.0)
        {
            if earlier {
                self.early = None
            } else {
                self.late = None
            }
            opposite = None;
            self.fine = 0.0;
        }
        if let Some(edge) = opposite.filter(|_| method != "recovery") {
            let gap = (edge - current).abs();
            let limit = gap.min(rounded(gap / 2.0));
            if limit < magnitude {
                step.bracket = Some("narrowed");
            }
            magnitude = magnitude.min(limit);
        }
        let travel = matches!(method, "travel" | "learnedTravel");
        let same = if travel && !earlier && magnitude >= 16.0 && session_run >= 3 {
            session_run.max(self.same)
        } else {
            self.same
        };
        let near = response["successfulLowMs"]
            .as_f64()
            .zip(response["successfulHighMs"].as_f64())
            .is_some_and(|(low, high)| current >= low - 4.0 && current <= high + 4.0)
            || i(response, "nearbyCurrentEpochSuccesses") >= 2;
        let unproven = self.excellent < 2 && !near;
        let scale = !slight && !self.mixed && open && opposite.is_none();
        let searching = !slight
            && !self.mixed
            && opposite.is_none()
            && ((unproven && same > 1) || (!unproven && self.same >= 4 && travel));
        self.mixed = false;
        let mut cap = 8.0;
        if scale && unproven && (travel || matches!(method, "learned" | "recovery")) {
            if same == 1 {
                let success = self.excellent >= 1 || b(response, "hasNearbyCurrentEpochSuccess");
                let damping = if method == "recovery" {
                    1.0
                } else if !earlier {
                    0.75
                } else if success {
                    0.5
                } else {
                    0.6
                };
                if magnitude > 8.0 && damping < 1.0 {
                    magnitude = 8.0f64.max(rounded(magnitude * damping));
                }
                cap = if method == "recovery" {
                    32.0
                } else if earlier && success {
                    16.0
                } else if travel {
                    if earlier { 48.0 } else { 40.0 }
                } else if earlier {
                    32.0
                } else {
                    24.0
                };
            } else {
                if earlier {
                    magnitude = magnitude.max(if same == 2 { 8.0 } else { 16.0 });
                }
                cap = if travel { 48.0 } else { 32.0 };
            }
        } else if !slight
            && opposite.is_none()
            && unproven
            && same >= 2
            && travel
            && magnitude >= 24.0
        {
            magnitude = 8.0f64.max(rounded(magnitude * 0.5));
            cap = 32.0;
        } else if searching {
            let limit = if same == 2 { 16.0 } else { 32.0 };
            if earlier || matches!(method, "grade" | "proportional") {
                magnitude = magnitude.max(limit / 2.0);
            }
            cap = if !earlier && travel && same >= 3 {
                48.0
            } else {
                limit
            };
        } else if opposite.is_some() && !slight && open && travel {
            cap = 24.0;
        }
        if magnitude > cap {
            magnitude = cap;
            step.bracket = Some("stepLimited");
        }
        step.delta = d * magnitude;
        self.expected = Some(current + step.delta);
        step.reason = format!(
            "Timing moved from {} to {} ms.",
            signed(current),
            signed(current + step.delta)
        );
        step
    }
}
