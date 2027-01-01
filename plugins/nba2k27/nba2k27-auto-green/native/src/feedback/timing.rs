use super::response::Response;
use super::*;
pub(super) const Q: f64 = 0.125;
pub(super) fn rounded(v: f64) -> f64 {
    Q.max((v / Q).round_ties_even() * Q)
}
pub(super) fn direction(grade: &str) -> i32 {
    match grade {
        "early" | "slightlyEarly" => 1,
        "late" | "slightlyLate" => -1,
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
#[derive(Clone, Copy, Debug, Default)]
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
        // A small humanization shift may account for some or all of a miss.
        // Reduce confidence in the size without discarding the grade.
        if self.resolved
            && self.travel.is_some()
            && shift * sign < 0.0
            && shift.abs() >= self.delta.abs()
        {
            self.resolved = false;
        }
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
    resolved: i32,
    resolved_travel: i32,
    travel: Option<f64>,
    width: Option<f64>,
    learned_travel: bool,
    learned_width: bool,
}
impl Samples {
    pub fn add(mut self, m: Option<Measurement>) -> Self {
        let Some(m) = m else { return self };
        self.gaps += 1;
        self.timed += i32::from(m.travel.is_some());
        if !m.resolved {
            return self;
        }
        self.resolved += 1;
        if m.travel.is_some() {
            self.resolved_travel += 1;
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
        if self.resolved < needed {
            (None, "grade")
        } else if self.resolved_travel >= needed {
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
/// The endpoint scanner emits stoppedPx only after the final five rail
/// readings settle. The narrow scan can confirm or dispute that distance.
/// Peak, reversal and contact history are retained only as diagnostics.
pub(super) fn classify(f: &mut Value) {
    if !f.is_object() {
        return;
    }
    let w = n(f, "capWidthPx");
    let tol = 1.5_f64.max(0.09 * w);
    let stop = f["stoppedPx"].as_f64().filter(|z| *z >= 0.0);
    let strip = f["fill"]["settledGapPx"].as_f64().filter(|v| *v >= 0.0);
    let valid = w >= 5.0 && i(f, "samples") >= 6 && stop.is_some();
    let conflict = stop.zip(strip).is_some_and(|(a, b)| (a - b).abs() > tol);
    let clear = valid && !conflict && !b(f, "inferredCap");
    let top = clear
        && stop.is_some_and(|z| z <= tol)
        && strip.is_none_or(|v| v <= tol + 0.5)
        && f["settledCapContacts"].as_i64().is_none_or(|v| v >= 3);
    let near = clear
        && stop.is_some_and(|z| z <= 2.0 * tol)
        && strip.is_some_and(|v| v <= 2.0 * tol + 0.5);
    let position = if top {
        "top"
    } else if clear && stop.is_some_and(|z| z > tol) {
        "short"
    } else {
        "unresolved"
    };
    merge(
        f,
        &json!({"measuredPosition":position,"conflicting":conflict,
        "verifiedTop":top,"settledNearRim":near}),
    );
}

/// 2K decides the direction. Both grades use the same final gap and rise
/// speed, including when the white fill previously reached the rim.
pub(super) fn measure(grade: &str, f: &Value) -> Option<Measurement> {
    let dir = direction(grade);
    let bar = n(f, "capWidthPx");
    if dir == 0 || bar < 5.0 || i(f, "samples") < 6 {
        return None;
    }
    let gap = f["stoppedPx"].as_f64().filter(|z| *z > 0.0)?;
    let endpoint = f["fillSpeedPxPerMs"]
        .as_f64()
        .filter(|v| *v > 0.0 && !b(f, "discontinuousRise"));
    let speed = endpoint.unwrap_or_else(|| n(f, "approachSpeedPxPerMs"));
    let travel = (speed > 0.0).then(|| gap / speed).filter(|v| v.is_finite());
    let width_ms = 24.0 * gap / bar;
    let delta = travel.unwrap_or(width_ms) * dir as f64;
    Some(Measurement {
        gap,
        bar,
        delta,
        width_ms,
        travel,
        source: travel.map(|_| {
            if endpoint.is_some() {
                "endpoint"
            } else {
                "approach"
            }
        }),
        resolved: f["measuredPosition"] == "short",
        learned_width: false,
        learned_travel: false,
    })
}

/// Bound the step when the final position is uncertain.
pub(super) fn conservative(grade: &str, m: Option<Measurement>) -> f64 {
    let slight = grade.starts_with("slightly");
    match m {
        Some(v) => rounded((v.delta.abs() * 0.25).clamp(0.5, if slight { 2.0 } else { 4.0 })),
        None if slight => 1.5,
        None => 2.5,
    }
}

// Gradually approach the 100 ms single-shot review limit. A fixed 8 ms
// ceiling would make a half-filled meter behave like a small miss.
fn large_step(ms: f64) -> f64 {
    rounded(100.0 * (ms / (100.0 + ms)))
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
    fn clear_misses(&mut self, bounds: bool) {
        if !bounds {
            self.early = None;
            self.late = None;
        }
        self.direction = 0;
        self.slight = false;
        self.pending = Samples::default();
        self.expected = None;
        self.last_move = 0;
        self.same = 0;
        self.fine = 0.0;
        self.mixed = false;
    }
    #[allow(clippy::too_many_arguments)]
    pub fn refine(
        &mut self,
        current: f64,
        grade: &str,
        required: i32,
        clamped: bool,
        measurement: Option<Measurement>,
        response: &Value,
        session_run: i32,
        shift: f64,
        open: bool,
        uncertain: bool,
    ) -> Step {
        let dir = direction(grade);
        let d = dir as f64;
        if clamped {
            self.clear_misses(false);
            self.excellent_run = 0;
            return Step {
                reason: "Timing correction unchanged (stroke started behind schedule).".into(),
                ..Default::default()
            };
        }
        if grade == "excellent" {
            self.excellent_run += 1;
            self.excellent += 1;
            self.clear_misses(self.excellent_run < 2);
            self.expected = Some(current);
            return Step {
                reason: "Excellent timing confirmed. Correction unchanged.".into(),
                ..Default::default()
            };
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
        let count = self.direction.abs();
        if count == 1 {
            self.pending = Samples::default();
            self.slight = false;
        }
        step.calc = measurement.map(|m| {
            let mut scaled = m.scale(response, shift);
            scaled.resolved &= !uncertain;
            scaled
        });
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
        // Stable, large misses must use the current shot's travel time even
        // when an older, successful setting or a small bracket is nearby.
        let distant = step.calc.filter(|m| full && m.resolved && m.gap >= m.bar);
        let large = distant.is_some();
        let measured = if let Some(m) = distant {
            method = if m.travel.is_some() {
                "largeTravel"
            } else {
                "largeProportional"
            };
            Some(m.delta.abs())
        } else {
            measured
        };
        step.method = Some(method);
        step.magnitude = measured;
        if earlier {
            self.late = Some(current)
        } else {
            self.early = Some(current)
        }
        let forget = large || opposite.is_some_and(|edge| d * (edge - current) <= 0.0);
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
        let mut magnitude = if let Some(amount) = measured {
            if large { large_step(amount) } else { amount }
        } else {
            if step.calc.is_some() {
                method = "conservative";
                step.method = Some(method);
            }
            let mut fallback = conservative(grade, step.calc);
            if slight {
                fallback = fallback.min(2.0);
            }
            if self.fine > 0.0 {
                fallback = fallback.min(self.fine);
            }
            fallback
        };
        if measured.is_some() {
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
        if let Some(edge) = opposite {
            let gap = (edge - current).abs();
            let limit = gap.min(rounded(gap / 2.0));
            if limit < magnitude {
                step.bracket = Some("narrowed");
            }
            magnitude = magnitude.min(limit);
        }
        let travel = matches!(method, "travel" | "learnedTravel");
        let same = if travel && magnitude >= 16.0 && session_run >= 3 {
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
        if large {
            cap = 100.0;
        } else if measured.is_none() {
            cap = 4.0;
        } else if scale && unproven && (travel || method == "learned") {
            if same == 1 {
                if magnitude > 8.0 {
                    magnitude = 8.0f64.max(rounded(magnitude * 0.75));
                }
                cap = if travel { 40.0 } else { 24.0 };
            } else {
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
            cap = if travel && same >= 3 { 48.0 } else { limit };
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
