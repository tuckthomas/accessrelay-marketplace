//! The frame entry point is a pure observer. Only Studio's arbiter may
//! reserve, replace or execute an output using a returned forecast.
mod alignment;
mod detector;
mod endpoint;
mod forecast;
mod motion;
mod pixels;
mod pose;
mod shell;
mod speed;
mod sweeps;
mod trace;
use crate::live_v3 as v3;
use crate::signal::{Signal, focus_json, legacy};
use crate::{
    Evidence, Frame,
    feedback::{Tracker, publish, timing},
};
use detector::Detector;
use forecast::{History, Pace};
use pixels::{Color, Image, Meter, Rect};
use serde_json::{Value, json};
use std::time::Instant;

fn i(v: &Value, key: &str) -> i64 {
    v[key].as_i64().unwrap_or_default()
}
fn num(v: &Value, key: &str, d: f64) -> f64 {
    v[key].as_f64().filter(|n| n.is_finite()).unwrap_or(d)
}
fn enabled(v: &Value, key: &str) -> bool {
    v[key].as_bool().unwrap_or(true)
}
// Studio combines independent timing errors in quadrature when accepting
// a reservation. Apply that budget before handing off the raw meter error.
fn meter_budget(max: f64, stream: f64) -> f64 {
    (max * max - stream * stream).max(0.).sqrt()
}
fn anchor_fraction(a: &Value) -> f64 {
    let target = num(a, "anchorFraction", 0.5).clamp(0., 1.);
    let kind = i(a, "curve");
    if kind == 0 || target == 0. || target == 1. {
        return target;
    }
    let (mut lo, mut hi) = (0., 1.);
    for _ in 0..28 {
        let t: f64 = 0.5 * (lo + hi);
        let v = match kind {
            1 | 3 => t * t * (3. - 2. * t),
            2 if t < 0.5 => 4. * t.powi(3),
            2 => 1. - 4. * (1. - t).powi(3),
            4 => t * t * t * (t * (t * 6. - 15.) + 10.),
            _ => t,
        };
        if v < target {
            lo = t;
        } else {
            hi = t;
        }
    }
    let u = 0.5 * (lo + hi);
    if kind == 3 {
        3. * (1. - u).powi(2) * u * 0.42 + 3. * (1. - u) * u * u * 0.22 + u.powi(3)
    } else {
        u
    }
}
#[derive(Default)]
struct Attempt {
    token: i64,
    generation: i64,
    hold: i64,
    physical: i64,
    started: i64,
    last_capture: i64,
    last_read: i64,
    last_seq: i64,
    last_forecast: i64,
    last: Option<Meter>,
    samples: History,
    learn: Option<f64>,
    landmarks: [i64; 3],
    clear: bool,
    scheduled: bool,
    backup: bool,
    reversed: bool,
    started_motion: bool,
    awaiting: bool,
    moving: bool,
    lt: bool,
    grouped: bool,
    minimal: bool,
    fade: bool,
    contest: bool,
    sprint: bool,
    failed: Option<String>,
    limit: Option<String>,
    short: Option<String>,
    best: Option<(f64, f64)>,
    confidence: f64,
    opening: Value,
    green: Vec<f64>,
    timing: Value,
    gather: pose::Gather,
}
impl Attempt {
    fn restart(&mut self) {
        self.landmarks = [0; 3];
        self.samples = History::default();
        self.last = None;
        self.last_read = 0;
        self.learn = None;
        self.best = None;
        self.confidence = 0.;
        self.limit = None;
        self.short = None;
        if self.green.len() < 3 {
            self.green.clear();
        }
    }
    fn context_load(&self) -> f64 {
        (if self.moving { 0.28f64 } else { 0. }
            + if self.fade { 0.22 } else { 0. }
            + if self.minimal { 0.25 } else { 0. }
            + if self.contest { 0.35 } else { 0. }
            + if self.sprint { 0.2 } else { 0. })
        .min(1.)
    }
    fn group(&self) -> &'static str {
        if self.fade {
            "postFade"
        } else if self.minimal {
            "minimalGreen"
        } else if self.grouped {
            "pose"
        } else if self.moving {
            "moving"
        } else {
            "stationary"
        }
    }
    fn publish(&mut self, store: &Evidence) {
        if self.token <= 0 {
            return;
        }
        self.opening["forecastGroup"] = json!(self.group());
        self.opening["moving"] = json!(self.moving);
        self.opening["postFade"] = json!(self.fade);
        publish(
            store,
            self.generation,
            self.token,
            json!({"opening":self.opening}),
        );
    }
    fn lock_pose(&mut self, now: i64, mark: Option<(f64, f64)>, ms: f64, store: &Evidence) {
        let sample = self.gather.lock(now, mark, ms, self.moving);
        if sample.is_null() || self.token <= 0 {
            return;
        }
        if self.opening["pose"]["shotGrouping"] == true && sample["reliable"] == true {
            self.contest = sample["contest"] == true;
            self.moving |= matches!(sample["motion"].as_str(), Some("pullUp" | "fadeaway"));
            self.grouped = self.contest
                || sample["phase"] == "catch"
                || sample["motion"] == "fadeaway"
                || self.moving && self.minimal;
        }
        self.opening["gather"] = sample;
        self.publish(store);
    }
}
#[derive(Default)]
struct Decision {
    msg: String,
    measurement: Option<Meter>,
    velocity: f64,
    tau: Option<f64>,
    uncertainty: f64,
    confidence: Option<f64>,
    invalidate: bool,
    finish: bool,
    withdraw: bool,
    stroke: Option<f64>,
    max_uncertainty: Option<f64>,
}
impl Decision {
    fn new(msg: impl Into<String>, measurement: Option<Meter>) -> Self {
        Self {
            msg: msg.into(),
            measurement,
            ..Self::default()
        }
    }
    fn wait(msg: impl Into<String>) -> Self {
        Self::new(msg, None)
    }
    fn committed(msg: &str, m: Option<Meter>) -> Self {
        Self {
            finish: true,
            uncertainty: 1000.,
            ..Self::new(msg, m)
        }
    }
    fn fail(shot: &mut Attempt, msg: impl Into<String>, m: Option<Meter>) -> Self {
        let mut text = msg.into();
        if let Some(limit) = shot.limit.as_ref().filter(|_| !shot.scheduled) {
            text = format!("{limit} {text}");
        }
        shot.failed = Some(text.clone());
        shot.scheduled = false;
        shot.samples = History::default();
        Self {
            invalidate: true,
            ..Self::new(text, m)
        }
    }
}
pub struct Predictor {
    init: Value,
    settings: Value,
    meter: Value,
    action: Value,
    evidence: Evidence,
    ms: f64,
    anchor: f64,
    target: f64,
    color: Color,
    det: Detector,
    shot: Attempt,
    endpoint: endpoint::Endpoint,
    pace: Pace,
    sweeps: sweeps::Sweeps,
    tracker: Tracker,
    dims: (usize, usize),
    generation: i64,
    gap: f64,
    mark: Option<(f64, f64)>,
    last_position: Option<(f64, f64)>,
    scene: Option<[u64; 4]>,
    last_scan: i64,
    last_mark: i64,
    bars: Vec<(f64, f64)>,
    hint: Option<Rect>,
    request: Option<v3::Focus>,
    focus: Option<v3::Focus>,
}
impl Predictor {
    pub fn new(init: &Value, evidence: Evidence) -> Result<Self, String> {
        let settings = init["settings"].clone();
        let meter = init
            .get("meter")
            .unwrap_or(&settings["pluginAssistance"])
            .clone();
        let action = init["action"].clone();
        if !action.is_object() || !meter.is_object() {
            return Err("A configured shot meter and controller action are required.".into());
        }
        let frequency = num(
            init,
            "ticksPerSecond",
            num(&init["context"], "ticksPerSecond", 10_000_000.),
        );
        let target = num(&meter, "targetProgress", 1.);
        if !(1.0..=1e12).contains(&frequency) || !(0.7..=1.1).contains(&target) {
            return Err("Invalid meter clock or target.".into());
        }
        let anchor = anchor_fraction(&action);
        let color = Color::new(&meter);
        Ok(Self {
            init: init.clone(),
            settings,
            meter,
            action,
            evidence,
            ms: 1000. / frequency,
            anchor,
            target,
            color,
            det: Detector::default(),
            shot: Attempt::default(),
            endpoint: endpoint::Endpoint::default(),
            pace: Pace::open(init),
            sweeps: sweeps::Sweeps::default(),
            tracker: Tracker::default(),
            dims: (0, 0),
            generation: -1,
            gap: 70.,
            mark: None,
            last_position: None,
            scene: None,
            last_scan: 0,
            last_mark: 0,
            bars: Vec::with_capacity(12),
            hint: None,
            request: None,
            focus: None,
        })
    }
    fn can_arm(&self) -> bool {
        self.dims.0 > 0 && self.dims.1 > 0 && enabled(&self.init["profile"], "usesShotMeter")
    }
    fn status(&self) -> &'static str {
        if self.can_arm() {
            "Meter detection is ready."
        } else {
            "Waiting for a live frame."
        }
    }
    fn pose_enabled(&self) -> bool {
        self.shot.opening["pose"]["enabled"]
            .as_bool()
            .unwrap_or_else(|| enabled(&self.meter, "poseDetection"))
    }
    fn rhythm(&self) -> bool {
        self.meter["inputMode"] != "button"
    }
    fn info(&self) -> Value {
        json!({"name":"Meter geometry","action":self.action,"colorRules":self.color.rules(),"poseDetectionEnabled":self.pose_enabled(),
      "poseModels":{"id":"nba2k27-automatic-v1","poseSha256":"20aad6e2e42359cac1c5b4a0b2da00e29bfe91a72a782fdcf287d273a04c1b24","textDetectorSha256":"ea07c15d38ac40cd69da3c493444ec75b44ff23840553ff8ba102c1219ed39c2","textRecognizerSha256":"e8770c967605983d1570cdf5352041dfb68fa0c21664f49f47b155abd3e0e318","handSha256":"9fcea307b52350eec3366cd6ad4eb11f89cff58f2a482a60ec8704d0e012e63a"},
      "canArm":self.can_arm(),"status":self.status(),"maximumGapMs":self.gap})
    }
    fn clear(&mut self) {
        if let Some(r) = self.shot.learn.take() {
            self.pace.add(r);
        }
        self.shot = Attempt::default();
        self.det.reset();
        self.gap = 70.;
        self.request = None;
        self.sweeps.begin();
    }
    fn reset(&mut self) {
        if self.target <= 0.85 {
            self.sweeps.confirm(&timing(&self.evidence));
        }
        self.clear();
        self.pace.save();
        self.endpoint = endpoint::Endpoint::default();
        self.sweeps.save();
        self.dims = (0, 0);
        self.generation = -1;
        self.forget_marker();
    }
    fn forget_marker(&mut self) {
        self.tracker.forget_position();
        self.scene = None;
        self.last_position = None;
        self.mark = None;
        self.hint = None;
        self.focus = None;
        self.last_scan = 0;
        self.last_mark = 0;
    }
    pub fn call(
        &mut self,
        op: &str,
        p: &Value,
        frame: Option<&Frame<'_>>,
    ) -> Result<Value, String> {
        match op {
            "info" => Ok(self.info()),
            "observe" => {
                let f = frame.ok_or("Missing meter pixels.")?;
                if f.width == 0
                    || f.height == 0
                    || f.width > 16384
                    || f.height > 16384
                    || (!f.mask.is_empty() && f.mask.len() != f.width.div_ceil(8) * f.height)
                    || f.mask.is_empty()
                        && (f.stride < f.width * 4
                            || f.pixels.len() < f.stride.saturating_mul(f.height))
                {
                    return Err("Invalid live meter plane.".into());
                }
                let t = i(p, "captureTicks");
                let seq = i(p, "sequence");
                let generation = i(p, "generation");
                if t <= 0 || !p["context"].is_object() {
                    return Err("Missing live capture clock or input sample.".into());
                }
                let start = Instant::now();
                Ok(legacy(&p["context"], &p["pose"], |s| {
                    let (d, backup) = self.process(f, s, generation, seq, t, start);
                    self.output(d, backup, seq, t, start)
                }))
            }
            "pose" => Ok(
                json!({"poseRequest":focus_json(self.request),"sceneFocus":focus_json(self.focus)}),
            ),
            "reset" => {
                self.reset();
                Ok(Value::Null)
            }
            "gap" => {
                let anchor = self.backup(p.get("context").unwrap_or(p)).map(|x| x.0);
                self.clear();
                self.forget_marker();
                self.endpoint = endpoint::Endpoint::default();
                Ok(json!(anchor))
            }
            _ => Err(format!("Unknown predictor operation {op}")),
        }
    }
    // Sample only the two already-classified colors so checking for a cut
    // never causes a GPU tile read. The time limit still applies on a
    // featureless court where both masks are nearly empty.
    fn scene_signature(f: &Image<'_>) -> [u64; 4] {
        let mut signature = [0u64; 4];
        for row in 0..8 {
            let y = (2 * row + 1) * f.f.height / 16;
            for col in 0..16 {
                let x = (2 * col + 1) * f.f.width / 32;
                let flags = if f.f.mask.is_empty() {
                    let p = f.raw(x, y);
                    p.white(f.color.arrow) as u64 | (p.gold() as u64) << 1
                } else {
                    ((f.flags(x, y) >> 1) & 3) as u64
                };
                signature[row / 2] |= flags << ((row % 2 * 16 + col) * 2);
            }
        }
        signature
    }
    fn scan(&mut self, f: &Image<'_>, now: i64, during: bool) {
        let scene = Self::scene_signature(f);
        let cut = self.scene.is_some_and(|prior| {
            let changed = prior
                .iter()
                .zip(scene)
                .map(|(a, b)| (a ^ b).count_ones())
                .sum::<u32>();
            changed >= 24
                && changed * 3
                    > prior
                        .iter()
                        .zip(scene)
                        .map(|(a, b)| (a | b).count_ones())
                        .sum::<u32>()
                        * 2
        });
        if now < self.last_scan
            || (self.last_mark > 0 && (now - self.last_mark) as f64 * self.ms > 150.)
            || cut
        {
            self.forget_marker();
        }
        if self.last_scan > 0 && (now - self.last_scan) as f64 * self.ms < 40. {
            return;
        }
        self.last_scan = now;
        self.scene = Some(scene);
        f.bars(&mut self.bars);
        let found = self
            .tracker
            .locate(&self.evidence, f.f, &self.bars, now, during);
        self.mark = found;
        let close = |p: &(f64, f64)| {
            self.last_position
                .is_some_and(|last| (last.0 - p.0).abs() < 0.08 && (last.1 - p.1).abs() < 0.08)
        };
        let Some((x, y)) = found else {
            // A brief occlusion may retain a previously confirmed search
            // window. Do not feed a guessed player into pose tracking, move
            // the hint, or renew the 150 ms clock on an ambiguous frame.
            if self.hint.is_none() || (!self.bars.is_empty() && !self.bars.iter().any(close)) {
                self.hint = None;
                self.last_position = None;
            }
            return;
        };
        let consistent = close(&(x, y));
        self.last_position = found;
        self.last_mark = now;
        self.hint = None;
        let view = detector::viewport(&self.meter["viewport"], f);
        let cx = x * f.w();
        if consistent && cx >= view.l && cx <= view.r {
            let width = (0.20 * f.w()).min(view.r - view.l);
            let height = (0.28 * f.h()).min(view.b - view.t);
            let left = (cx - 0.5 * width).clamp(view.l, (view.r - width).max(view.l));
            let top =
                ((y - 0.25) * f.h() - 0.5 * height).clamp(view.t, (view.b - height).max(view.t));
            self.hint = Some(Rect::new(left, top, left + width, top + height));
        }
    }
    fn begin(&mut self, c: &Signal<'_>, f: &Image<'_>) {
        let rhythm = self.rhythm();
        let s = &mut self.shot;
        s.token = c.c.token;
        s.generation = c.generation;
        s.started = c.c.started;
        s.timing = timing(&self.evidence);
        self.sweeps.confirm(&s.timing);
        let x = f64::from(c.c.trigger_lx);
        let y = f64::from(c.c.trigger_ly);
        let valid = c.c.trigger_at > 0 && c.c.trigger_at == s.started;
        let moving = rhythm && valid && x.hypot(y) >= 16384.;
        s.lt = valid
            && c.polls
                .last()
                .is_some_and(|v| v.at == s.started && v.lt >= 128);
        let competitive = self.init["online"] == true
            && !self.color.arrow
            && (s.timing["coverage"] == true
                && i(&s.timing, "coverageGeneration") == s.generation
                && s.timing["coverageKey"] == self.action["configurationKey"]
                || motion::scoreboard(f));
        let movement = if competitive && valid {
            motion::movement(c.c.trigger_at, c.polls, moving, self.ms)
        } else {
            Value::Null
        };
        s.sprint = movement["sprintReleaseMs"]
            .as_f64()
            .is_some_and(|v| v <= 250.);
        s.moving = moving || movement["quickStop"] == true;
        let opts = &s.timing["poseOptions"];
        s.opening = json!({"generation":s.generation,"token":s.token,"measureGreen":!self.color.arrow,"ratios":[],"leftTriggerHeld":s.lt,"movingAtPress":moving,"competitive":competitive,"movement":movement,
       "pose":{"enabled":opts["enabled"].as_bool().unwrap_or_else(||enabled(&self.meter,"poseDetection")),"meterSearch":opts["meterSearch"].as_bool().unwrap_or_else(||enabled(&self.meter,"poseMeterSearch")),"shotGrouping":opts["shotGrouping"].as_bool().unwrap_or_else(||enabled(&self.meter,"poseShotGrouping"))}});
        s.publish(&self.evidence);
    }
    fn observe(
        &mut self,
        f: &Image<'_>,
        c: &Signal<'_>,
        seq: i64,
        now: i64,
        start: Instant,
    ) -> Decision {
        let input = c.c.input;
        let token = c.c.token;
        let generation = c.generation;
        let anchor = c.c.anchor;
        let armed = c.c.flags & v3::ARMED != 0;
        if input <= 0 || now.abs_diff(input) as f64 * self.ms >= 100. {
            return Decision::fail(
                &mut self.shot,
                "Physical input timing is stale or unavailable. Return to neutral.",
                None,
            );
        }
        if !armed
            || self.endpoint.generation != generation
            || token != 0 && token != self.endpoint.token
        {
            self.endpoint = endpoint::Endpoint::default();
        }
        if anchor > 0 && token > 0 && token == self.shot.token && !self.shot.started_motion {
            if let Some(m) = self.shot.last {
                self.endpoint.start(
                    token,
                    generation,
                    anchor,
                    m,
                    self.shot.samples.recent(),
                    self.shot.landmarks,
                );
            }
            self.shot.started_motion = true;
            if let Some(rate) = self.shot.learn.take() {
                self.pace.add(rate);
            }
        }
        if self.endpoint.anchor > 0 {
            if let Some(finish) = self.endpoint.tick(f, now, self.ms, None) {
                publish(
                    &self.evidence,
                    self.endpoint.generation,
                    self.endpoint.token,
                    json!({"finish":finish,"sourceWidth":f.f.width,"sourceHeight":f.f.height}),
                );
            }
        }
        let tap = armed && self.action["continueAfterTriggerRelease"] == true;
        let physical = c.c.flags & v3::CONNECTED != 0;
        let held = motion::trigger_held(c, tap, self.rhythm(), i(&self.settings, "shootButton"));
        if !held {
            let invalid = self.shot.scheduled;
            if self.shot.hold > 0 || self.shot.failed.is_some() {
                self.clear();
            }
            if armed && physical {
                self.scan(f, now, false);
            } else if self.last_scan != 0 {
                self.forget_marker();
            }
            if let Some((x, y)) = self.mark {
                self.focus = Some(v3::Focus {
                    region: v3::Region {
                        left: (x - 0.26).clamp(0., 0.48),
                        top: (y - 0.62).clamp(0., 0.26),
                        width: 0.52,
                        height: 0.74,
                    },
                    until: now,
                    subject: v3::Point { x, y },
                    has_subject: 1,
                    reserved: 0,
                });
            }
            return Decision {
                invalidate: invalid,
                ..Decision::wait("Waiting for your assigned shot control.")
            };
        }
        let press = if tap { c.c.started } else { c.c.held_since };
        let physical = if press > 0 && press <= input {
            press
        } else {
            0
        };
        if self.shot.hold == 0
            || physical != 0 && self.shot.physical != 0 && physical != self.shot.physical
            || token > 0 && self.shot.token > 0 && token != self.shot.token
        {
            self.clear();
            self.shot.hold = if physical > 0 { physical } else { now };
            self.shot.physical = physical;
        } else if physical > 0 && self.shot.physical == 0 {
            self.shot.hold = physical;
            self.shot.physical = physical;
        }
        if armed && physical == 0 {
            return Decision::fail(
                &mut self.shot,
                "Shot trigger timing is unavailable. Release the trigger before the next attempt.",
                None,
            );
        }
        if token > 0 && token != self.shot.token {
            self.begin(c, f);
        }
        if self.shot.last_capture > 0
            && (now <= self.shot.last_capture
                || (now - self.shot.last_capture) as f64 * self.ms > 70.)
        {
            return Decision::fail(
                &mut self.shot,
                "Frame cadence broke. Return to neutral before the next attempt.",
                None,
            );
        }
        let adjacent = self.shot.last_capture == self.shot.last_read
            && self.shot.last_seq.checked_add(1) == Some(seq);
        self.shot.last_capture = now;
        self.shot.last_seq = seq;
        let elapsed = (now - self.shot.hold) as f64 * self.ms;
        if let Some(msg) = &self.shot.failed {
            return Decision {
                invalidate: true,
                ..Decision::wait(msg.clone())
            };
        }
        if elapsed > num(&self.settings, "maximumShotDurationMs", 5000.) {
            return Decision::fail(
                &mut self.shot,
                "Shot expired. Release the shot trigger before the next shot.",
                None,
            );
        }
        let mut hint = self.hint;
        if self.shot.last.is_none() && armed {
            self.scan(f, now, true);
            hint = self.hint;
            if elapsed >= 0. && self.pose_enabled() && self.rhythm() && anchor == 0 && token > 0 {
                let s = &mut self.shot;
                if !s.gather.locked {
                    s.gather.observe(c, now, self.mark, f.w() / f.h(), self.ms);
                    if elapsed >= 350. {
                        s.lock_pose(now, self.mark, self.ms, &self.evidence);
                    } else {
                        self.request = pose::request(
                            self.mark,
                            s.hold.saturating_add((350. / self.ms) as i64),
                        );
                    }
                }
                if s.opening["pose"]["meterSearch"] == true {
                    if let Some(r) = s.gather.region(now, self.mark, self.ms) {
                        hint = Some(Rect::new(
                            r.l * f.w(),
                            r.t * f.h(),
                            r.r * f.w(),
                            r.b * f.h(),
                        ));
                    }
                }
            }
        }
        if elapsed < num(&self.action, "holdQualificationMs", 0.) {
            return Decision::wait(if tap {
                "Waiting for a frame captured after the shot started."
            } else {
                "Qualifying the shot trigger hold."
            });
        }
        let view = detector::viewport(&self.meter["viewport"], f);
        self.det.set_acquisition_hint(self.hint);
        let found = self.det.detect(f, view, hint, now, self.ms);
        if self.shot.token > 0 && token == 0 {
            return Decision::wait(
                "Controller action ended. Check controller status and return to neutral.",
            );
        }
        if self.shot.awaiting && anchor == 0 {
            return Decision::fail(
                &mut self.shot,
                "Meter tracking was lost before the stroke started. Return to neutral.",
                None,
            );
        }
        self.shot.awaiting = false;
        let acq = num(&self.meter, "acquisitionWindowMs", 800.).max(
            if self.shot.moving || self.shot.lt {
                1500.
            } else {
                0.
            },
        ) + num(&self.settings, "estimatedVideoDelayMs", 0.);
        if self.shot.last.is_none() && elapsed > acq {
            return Decision::fail(
                &mut self.shot,
                format!("No shot meter detected within {acq:0.0} ms of the trigger."),
                None,
            );
        }
        let missed = self.target.min(0.82);
        let confidence = num(&self.settings, "minimumConfidence", 0.65);
        let age = (now - self.shot.last_read) as f64 * self.ms;
        if self.det.ambiguous {
            if self.shot.scheduled && self.rhythm() && anchor > 0 && now >= anchor {
                return Decision::committed(
                    "Meter temporarily unclear after stroke start. Finishing the committed stroke.",
                    None,
                );
            }
            if let Some(v) = self.shot.last {
                if self.shot.scheduled || self.shot.backup || v.progress >= missed {
                    return Decision::fail(
                        &mut self.shot,
                        "Could not confirm the shot meter's position. Return to neutral.",
                        None,
                    );
                }
                if age > 70. || v.score < 0.78 && self.shot.samples.data().len() <= 2 {
                    self.shot.restart();
                    self.det.reset();
                    self.sweeps.begin();
                }
            }
            return Decision::wait("Waiting for a clearer view of the shot meter.");
        }
        let Some(m) = found else {
            if self.shot.scheduled {
                if !self.rhythm() {
                    return Decision::fail(
                        &mut self.shot,
                        "Meter tracking was lost before the timing anchor. Return to neutral.",
                        None,
                    );
                }
                let d = self.shot.samples.data();
                if anchor == 0
                    && !self.shot.reversed
                    && d.len() >= 2
                    && self.shot.last.is_some_and(|v| {
                        v.score >= confidence && v.progress - d[d.len() - 2].p >= 1. / v.height
                    })
                    && (now - self.shot.last_forecast) as f64 * self.ms
                        <= 70f64.min(num(&self.settings, "maximumFrameAgeMs", 80.))
                {
                    return Decision::wait(
                        "Waiting for the rising meter. Keeping the existing stroke deadline.",
                    );
                }
                self.shot.awaiting = anchor == 0;
                return Decision::committed(
                    "Meter temporarily missing. Only an already-started stroke may finish.",
                    None,
                );
            }
            if self.shot.last.is_none() {
                self.shot.clear = true;
            }
            if self.shot.last.is_some() && age > 70. {
                if self.shot.backup || self.shot.last.is_some_and(|v| v.progress >= missed) {
                    return Decision::fail(
                        &mut self.shot,
                        "Meter identity expired while detection was missing. Return to neutral.",
                        None,
                    );
                }
                self.shot.restart();
                self.det.reset();
                self.sweeps.begin();
            }
            return Decision::wait(if self.shot.last.is_some() {
                "No fill edge measured on this frame. Retaining the tracked meter."
            } else {
                "Searching for the shot meter."
            });
        };
        if let Some(last) = self.shot.last {
            let jump = (last.x - m.x).abs() > f.w() * 0.12
                || (last.y - m.y).abs() > f.h() * 0.15
                || last.side != m.side;
            let backward = last.progress - m.progress > 0.12;
            let data = self.shot.samples.data();
            if backward
                && !jump
                && adjacent
                && !self.shot.scheduled
                && !self.shot.backup
                && anchor == 0
                && m.side != 0.
                && data.len() >= 4
                && last.progress >= 0.25
                && last.progress < missed
                && m.progress <= 0.10f64.min(last.progress * 0.25)
                && last.progress > data[data.len() - 2].p
                && (last.x - m.x).abs() <= 0.1 * last.height
                && (last.y - m.y).abs() <= 0.1 * last.height
            {
                return Decision::wait(
                    "Fill reading dropped to empty. Waiting for the next edge on the same meter.",
                );
            }
            if (self.shot.scheduled || self.shot.backup)
                && anchor == 0
                && !jump
                && !backward
                && last.progress - m.progress > 0.015f64.max(2. / m.span)
            {
                self.shot.scheduled = false;
                self.shot.backup = false;
                self.shot.reversed = true;
                self.shot.learn = None;
                self.shot.samples = History::default();
                self.shot.last = Some(m);
                self.shot.last_read = now;
                self.shot.landmarks[2] = 0;
                self.sweeps.begin();
                let msg = "The measured fill reversed before stroke start. The pending forecast was withdrawn.";
                self.shot.limit = Some(msg.into());
                return Decision {
                    withdraw: true,
                    ..Decision::new(msg, Some(m))
                };
            }
            if jump || backward || age > 70. {
                if self.shot.scheduled || self.shot.backup || last.progress >= missed {
                    return Decision::fail(
                        &mut self.shot,
                        if jump {
                            "Meter position jumped outside the tracked region. Return to neutral."
                        } else if backward {
                            "Meter fill reversed. Return to neutral."
                        } else {
                            "Meter identity expired before reacquisition. Return to neutral."
                        },
                        Some(m),
                    );
                }
                self.shot.restart();
                self.det.reset();
                self.sweeps.begin();
                if m.score < 0.8 {
                    return Decision::wait("Searching for the shot meter.");
                }
            }
        }
        if self.shot.last.is_none()
            && (m.progress >= 0.70
                || m.progress > 0.5 && !self.shot.clear
                || elapsed < 250. && m.progress + 1. / m.span >= 0.5f64.min(self.target * 0.5))
        {
            self.det.reset();
            return Decision::wait("Waiting for a new meter after the previous shot.");
        }
        if self.shot.last.is_none() && m.progress <= 0.03 {
            self.shot.clear = true;
            return Decision::new(
                "Meter outline seen. Waiting for the interior fill to advance.",
                Some(m),
            );
        }
        if !self.shot.gather.locked && self.pose_enabled() {
            self.request = None;
            self.shot.lock_pose(now, self.mark, self.ms, &self.evidence);
        }
        if token > 0
            && !self.shot.scheduled
            && !self.shot.backup
            && m.progress >= 0.08
            && m.score >= confidence.max(0.65)
            && self.shot.green.len() < 3
        {
            if let Some(r) = m.ratio(f) {
                let s = &mut self.shot;
                if s.green.is_empty() {
                    s.opening["openingProgress"] = json!(m.progress);
                }
                s.green.push(r);
                s.opening["ratios"] = json!(s.green);
                if s.green.len() == 3 {
                    let mut values = [s.green[0], s.green[1], s.green[2]];
                    values.sort_unstable_by(f64::total_cmp);
                    let ratio = values[1];
                    let margin = (2. / (483. * f.scale * f.scale)).min(15. / 483.);
                    let ev = if ratio <= 15. / 483. - margin {
                        1
                    } else if ratio > 15. / 483. + margin {
                        3
                    } else {
                        2
                    };
                    s.minimal = ev == 1 && !(s.moving && s.opening["competitive"] == true);
                    s.opening["greenRatio"] = json!(ratio);
                    s.opening["greenMargin"] = json!(margin);
                    s.opening["greenEvidence"] = json!(ev);
                    s.opening["minimalGreen"] = json!(s.minimal);
                    s.opening["visibleGreen"] = json!(ev == 3);
                }
                s.publish(&self.evidence);
            }
        }
        if self.shot.last.is_none() {
            if let Some((first, t)) = self.det.opening.filter(|(v, t)| {
                *t >= self.shot.hold
                    && *t < now
                    && v.progress > 0.03
                    && v.progress < m.progress
                    && v.score >= confidence
            }) {
                self.shot
                    .samples
                    .push(t as f64 * self.ms, first.progress, None);
                self.sweeps.observe(
                    t as f64 * self.ms,
                    first,
                    self.target,
                    self.shot.generation,
                    self.shot.token,
                );
                self.shot.last = Some(first);
                self.shot.last_read = t;
            }
        }
        let rising = self.shot.last.is_some_and(|v| {
            v.score >= confidence && m.score >= confidence && m.progress > v.progress
        });
        if let Some(prior) = self.shot.last.filter(|_| rising) {
            let dt = now - self.shot.last_read;
            for (idx, level) in [0.20 * self.target, 0.40 * self.target, 0.50]
                .into_iter()
                .enumerate()
            {
                if self.shot.landmarks[idx] == 0
                    && prior.progress < level
                    && m.progress >= level
                    && (idx < 2 || adjacent && dt as f64 * self.ms <= 42.)
                {
                    self.shot.landmarks[idx] = self.shot.last_read
                        + ((dt as f64) * (level - prior.progress) / (m.progress - prior.progress))
                            .round_ties_even() as i64;
                }
            }
            if self.endpoint.token == token && self.endpoint.anchor > 0 {
                self.endpoint.half = self.shot.landmarks[2];
            }
        }
        if tap
            && self.rhythm()
            && !self.shot.scheduled
            && anchor == 0
            && self.shot.samples.data().len() >= 4
            && self
                .shot
                .last
                .is_some_and(|v| v.progress >= missed && v.score >= confidence)
            && m.progress >= missed
            && m.score >= confidence
        {
            self.shot.limit.get_or_insert_with(||self.shot.short.clone().unwrap_or_else(||self.shot.best.map(|(best,limit)|format!("Best fill timing uncertainty was {best:0.2} ms (limit {limit:0.2} ms).")).unwrap_or_else(||"No usable fill forecast arrived in time to start the full stroke.".into())));
            return Decision::fail(
                &mut self.shot,
                format!("Last measured fill {:0.1}%.", m.progress * 100.),
                Some(m),
            );
        }
        self.shot.last = Some(m);
        self.shot.last_read = now;
        // Continue to observe a short target after stroke start. The grade only
        // teaches a timing reference if the actual target crossing was visible.
        let sweep = self.sweeps.observe(
            now as f64 * self.ms,
            m,
            self.target,
            self.shot.generation,
            self.shot.token,
        );
        if m.progress <= 0.03 {
            return Decision::new(
                "Meter acquired. Waiting for the interior fill to advance.",
                Some(m),
            );
        }
        if self.shot.backup && !self.shot.scheduled && anchor > 0 {
            return Decision::new("Backup stroke started. Tracking the finish.", Some(m));
        }
        if self.shot.scheduled && rising && self.rhythm() && anchor > now {
            return Decision::new("Tracking the rising meter during the upstroke.", Some(m));
        }
        if self.shot.scheduled && anchor > 0 && now >= anchor && m.progress >= 0.5 {
            return Decision::committed(
                "Meter fill saturated after the timing anchor. Finishing the committed stroke.",
                Some(m),
            );
        }
        self.forecast(m, c, now, rising, adjacent, start, sweep)
    }

    fn forecast(
        &mut self,
        m: Meter,
        c: &Signal<'_>,
        now: i64,
        rising: bool,
        adjacent: bool,
        start: Instant,
        sweep: Option<forecast::Estimate>,
    ) -> Decision {
        let clock = now as f64 * self.ms;
        let pts = (c.c.flags & v3::HAS_PTS != 0)
            .then_some(c.c.pts_ns as f64)
            .filter(|v| *v >= 0.)
            .map(|v| v / 1e6);
        self.shot.samples.push(clock, m.progress, pts);
        let curve = m.side != 0.;
        let templates = self.target <= 0.85;
        let elapsed = || start.elapsed().as_secs_f64() * 1000.;
        #[cfg(test)]
        let elapsed = || replay::processing_ms().unwrap_or_else(elapsed);
        if curve && !templates && !self.shot.started_motion && m.progress <= 0.85 {
            self.shot.learn =
                forecast::measure_rate(self.shot.samples.data(), m.span).or(self.shot.learn);
        }
        if self.shot.lt && self.target == 0.75 && self.sweeps.post_fade() && !self.shot.fade {
            self.shot.fade = true;
            self.shot.moving = false;
            self.shot.publish(&self.evidence);
        }
        let ready = self.shot.samples.ready();
        if !ready && sweep.is_none() {
            return Decision::new("Measuring the meter's fill velocity.", Some(m));
        }
        let before = self.rhythm() && c.c.anchor == 0;
        let unscheduled = before && !self.shot.scheduled;
        let max = num(&self.settings, "maximumUncertaintyMs", 12.);
        let pace = if templates { None } else { self.pace.learned() };
        let mut estimate = if ready {
            self.shot.samples.estimate(
                self.target,
                if curve { m.span } else { m.height },
                curve,
                pace,
                max,
                self.shot.scheduled,
                before && (unscheduled || adjacent) && !templates && rising,
                unscheduled && adjacent && rising,
            )
        } else {
            None
        };
        if let Some(s) = sweep.filter(|s| {
            templates && s.tau >= 0. && estimate.is_none_or(|e| e.uncertainty > s.uncertainty)
        }) {
            estimate = Some(s);
        }
        let Some(e) = estimate else {
            if self.shot.scheduled {
                return Decision::fail(
                    &mut self.shot,
                    "Fill velocity became unreliable before a validated completion. Return to neutral.",
                    Some(m),
                );
            }
            return Decision::new("Fill velocity is not yet reliable.", Some(m));
        };
        let mut d = Decision {
            measurement: Some(m),
            velocity: e.velocity,
            confidence: Some(m.score),
            uncertainty: e.uncertainty,
            ..Decision::default()
        };
        if e.tau < 0. {
            if self.shot.scheduled {
                return Decision::fail(
                    &mut self.shot,
                    "The forecast target passed without a validated completion. Return to neutral.",
                    Some(m),
                );
            }
            d.msg = "The observed target has passed. Return to neutral.".into();
            return d;
        }
        let base = num(&self.meter, "strokeDurationMs", 80.);
        let scaled =
            if enabled(&self.meter, "dynamicTempoScaling") && curve && self.rhythm() && e.rate > 0.
            {
                let rate = num(&self.shot.timing, "referenceRate", 0.0018687675431223922);
                Some((base * rate / e.rate).clamp(
                    (base * 0.65).max(base.min(20.)),
                    (base * 1.75).min(base.max(180.)),
                ))
            } else {
                None
            };
        let mut lead = if !unscheduled {
            0.
        } else if let Some(host) = (c.c.flags & v3::HAS_LEAD != 0).then_some(c.c.minimum_lead_ms) {
            host + self.anchor * (scaled.unwrap_or(base) - base)
        } else {
            num(&self.settings, "estimatedVideoDelayMs", 0.)
                + num(&self.settings, "estimatedInputDelayMs", 0.)
                - num(&self.settings, "correctionMs", 0.)
                + self.anchor
                    * (scaled.unwrap_or(base) + num(&self.settings, "tempoCorrectionMs", 0.))
                        .clamp(8., 500.)
                - num(&self.settings, "maximumLatenessMs", 0.)
        };
        let mut limit = max;
        if e.tau > 175. {
            let mut remaining = e.tau - lead;
            if unscheduled && self.shot.landmarks[1] > 0 {
                if let Some((anchor, true)) = self.reserve_for(c) {
                    let to = self.to_start(anchor, now);
                    if self.reserve(m, to) {
                        remaining = remaining.min(to);
                    }
                }
            }
            limit = if unscheduled {
                forecast::limit(max, remaining - elapsed())
            } else {
                max.min(8.5)
            };
        }
        let stream = c.c.uncertainty_ms.max(0.);
        let budget = meter_budget(max, stream);
        let stream_limited = budget < limit;
        limit = limit.min(budget);
        if e.tau <= 550. && e.uncertainty.is_finite() {
            if self.shot.best.is_none_or(|(v, _)| e.uncertainty < v) {
                self.shot.best = Some((e.uncertainty, limit));
            }
            self.shot.confidence = self.shot.confidence.max(m.score);
        }
        let confidence = num(&self.settings, "minimumConfidence", 0.65);
        if e.tau > 550.
            || !e.uncertainty.is_finite()
            || e.uncertainty > limit
            || m.score < confidence
        {
            d.max_uncertainty = Some(limit);
            d.msg = if !e.uncertainty.is_finite() {
                "Live uncertainty could not be measured.".into()
            } else if stream_limited && e.uncertainty > limit {
                format!(
                    "Meter uncertainty {:0.2} ms and stream uncertainty {stream:0.2} ms combine to {:0.2} ms, above the {max:0.2} ms limit.",
                    e.uncertainty,
                    e.uncertainty.hypot(stream)
                )
            } else if e.uncertainty > limit {
                format!(
                    "Meter uncertainty {:0.2} ms exceeded the {limit:0.2} ms limit.",
                    e.uncertainty
                )
            } else if e.tau > 550. {
                "The live forecast was too far ahead.".into()
            } else {
                format!(
                    "Meter confidence was {:0.0}% (minimum {:0.0}%).",
                    100. * m.score,
                    100. * confidence
                )
            };
            if !self.shot.scheduled && m.progress >= 0.88 {
                d.msg = self
                    .shot
                    .limit
                    .get_or_insert_with(|| {
                        self.shot.short.clone().unwrap_or_else(|| {
                            format!(
                                "No usable forecast at {:0.0}% fill. {}",
                                m.progress * 100.,
                                d.msg
                            )
                        })
                    })
                    .clone();
            }
            return d;
        }
        if unscheduled {
            lead += elapsed();
            if e.tau < lead.max(0.) {
                let short = lead - e.tau;
                let deficit = if short < 0.1 {
                    "less than 0.1".into()
                } else {
                    format!("{short:0.1}")
                };
                let msg=self.shot.short.get_or_insert_with(||format!("The first reliable forecast missed the full-stroke deadline by {deficit} ms at {:0.0}% fill.",m.progress*100.));
                if m.progress >= (0.8 * self.target).min(0.68) {
                    self.shot.limit.get_or_insert_with(|| msg.clone());
                }
                d.msg=self.shot.limit.clone().unwrap_or_else(||"The meter is still filling. Waiting for a prediction with time for the full upstroke.".into());
                d.max_uncertainty = Some(limit);
                return d;
            }
        }
        self.shot.scheduled = true;
        self.shot.last_forecast = now;
        d.msg = if self.shot.fade {
            "Post fade forecast ready."
        } else {
            "Meter fill forecast ready."
        }
        .into();
        d.stroke = scaled;
        d.tau = Some(e.tau);
        if self.shot.token > 0 {
            publish(
                &self.evidence,
                self.shot.generation,
                self.shot.token,
                json!({"rate":e.rate,"sourceWidth":self.dims.0,"sourceHeight":self.dims.1,"strokeDurationMs":scaled.unwrap_or(base),"forecastTimestamp":now.saturating_add((e.tau/self.ms).round_ties_even()as i64)}),
            );
        }
        d
    }
    fn backup(&self, c: &Value) -> Option<(i64, bool)> {
        legacy(c, &Value::Null, |s| self.reserve_for(s))
    }
    fn reserve_for(&self, c: &Signal<'_>) -> Option<(i64, bool)> {
        let s = &self.shot;
        let t = &s.timing;
        if !self.rhythm()
            || s.failed.is_some()
            || s.reversed
            || s.token <= 0
            || s.token != c.c.token
            || s.generation != c.generation
            || s.started <= 0
            || i(t, "backupGeneration") != s.generation
            || t["backupKey"] != self.action["configurationKey"]
            || !t["backupKey"].is_string()
        {
            return None;
        }
        let early = s.landmarks[0];
        let mid = s.landmarks[1];
        let prior_early = num(t, "backupEarlyMs", 0.);
        let prior_mid = num(t, "backupMidMs", 0.);
        let shift = num(t, "backupStreamDelayMs", 0.) - c.c.adjustment_ms;
        // Only a confirmed 40% crossing can reserve an anchor on fresh video.
        // Press or early-only estimates are advisory during a real capture gap.
        let (origin, delay, aligned) = if mid >= s.started && prior_mid > 0. {
            let pace_shift = if early > 0 && early < mid && prior_early > prior_mid {
                ((mid - early) as f64 * self.ms - (prior_early - prior_mid))
                    * num(t, "backupScale", 0.)
            } else {
                0.
            };
            (
                mid,
                prior_mid + num(t, "backupAdjustmentMs", 0.) + shift + pace_shift,
                true,
            )
        } else if early >= s.started && prior_early > 0. {
            (early, prior_early + shift, false)
        } else {
            (s.started, t["backupAnchorMs"].as_f64()?, false)
        };
        if !delay.is_finite()
            || delay <= 0.
            || delay > num(&self.settings, "maximumShotDurationMs", 5000.)
        {
            return None;
        }
        Some((
            origin.checked_add((delay / self.ms).round_ties_even() as i64)?,
            aligned,
        ))
    }
    fn to_start(&self, anchor: i64, now: i64) -> f64 {
        (anchor - now) as f64 * self.ms
            - self.anchor
                * (num(&self.action, "strokeDurationMs", 80.)
                    + num(&self.settings, "tempoCorrectionMs", 0.))
                .clamp(8., 500.)
    }
    fn reserve(&self, m: Meter, to: f64) -> bool {
        let d = self.shot.samples.data();
        to > 0.
            && to <= 70.
            && self.shot.last.is_some()
            && d.len() >= 2
            && m.score >= num(&self.settings, "minimumConfidence", 0.65)
            && m.progress < self.target.min(0.82)
            && m.progress - d[d.len() - 2].p >= 1. / m.span
    }
    fn process(
        &mut self,
        f: &Frame<'_>,
        c: &Signal<'_>,
        generation: i64,
        seq: i64,
        now: i64,
        began: Instant,
    ) -> (Decision, Option<i64>) {
        if self.generation != generation || self.dims != (f.width, f.height) {
            self.reset();
            self.generation = generation;
            self.dims = (f.width, f.height);
            self.sweeps.open(&self.init, self.dims);
        }
        self.request = None;
        self.focus = None;
        let image = Image::new(f, self.color);
        let mut d = self.observe(&image, c, seq, now, began);
        self.gap = 70.;
        let mut backup = None;
        if !self.shot.scheduled && !d.invalidate && !d.withdraw && c.c.anchor == 0 {
            if let Some((anchor, aligned)) = self.reserve_for(c) {
                let to = self.to_start(anchor, now);
                if to > 0. {
                    self.gap = (to - 8.).clamp(35., 70.);
                }
                if aligned && d.measurement.is_some_and(|m| self.reserve(m, to)) {
                    self.shot.backup = true;
                    backup = Some(anchor);
                    publish(
                        &self.evidence,
                        self.shot.generation,
                        self.shot.token,
                        json!({"backup":{"anchor":anchor,"description":d.msg,"uncertaintyMs":d.max_uncertainty.map(|_|d.uncertainty),"limitMs":d.max_uncertainty}}),
                    );
                    d.msg = format!("Backup timing aligned to the current fill. {}", d.msg);
                }
            }
        }
        (d, backup)
    }
    fn output(
        &self,
        d: Decision,
        backup: Option<i64>,
        seq: i64,
        now: i64,
        began: Instant,
    ) -> Value {
        let (w, h) = self.dims;
        json!({"sequence":seq,"captureTimestamp":now,"acquired":d.measurement.is_some(),"region":d.measurement.map(|m|m.bounds.normalized(w,h)),
     "progress":d.measurement.map(|m|m.progress).unwrap_or_default(),"target":self.target,"velocityPerMs":d.velocity,
     "timeToTargetMs":d.tau,"confidence":d.confidence.or(d.measurement.map(|m|m.score)).unwrap_or_default().clamp(0.,1.),
     "uncertaintyMs":if d.uncertainty.is_finite(){d.uncertainty}else{1000.},"message":d.msg,"samples":self.shot.samples.data().len(),
     "processingMs":began.elapsed().as_secs_f64()*1000.,"captureWidth":w,"captureHeight":h,"invalidateAttempt":d.invalidate,
     "continueCommittedAction":d.finish,"withdrawPendingForecast":d.withdraw,"backupAnchorTimestamp":backup,"forecastLimit":self.shot.limit,
     "contextLoad":self.shot.context_load(),"strokeDurationMs":d.stroke,"poseRequest":focus_json(self.request),"sceneFocus":focus_json(self.focus),
     "maximumGapMs":self.gap,"canArm":self.can_arm(),"status":self.status(),"poseDetectionEnabled":self.pose_enabled()})
    }
}
impl Predictor {
    pub(crate) fn live(
        &mut self,
        v: &v3::View<'_>,
        f: &Frame<'_>,
        out: &mut v3::Reply,
    ) -> Result<(), i32> {
        use v3::*;
        let r = v.request;
        let signal = Signal::live(v)?;
        match r.op {
            RESET => {
                self.reset();
                return Ok(());
            }
            GAP => {
                if let Some((anchor, _)) = self.reserve_for(&signal) {
                    out.flags = BACKUP;
                    out.estimate.backup = anchor;
                }
                self.clear();
                self.forget_marker();
                self.endpoint = endpoint::Endpoint::default();
                return Ok(());
            }
            PREDICT => {}
            _ => return Err(INVALID),
        }
        let (d, backup) = self.process(
            f,
            &signal,
            r.generation,
            r.sequence,
            r.capture,
            Instant::now(),
        );
        let e = &mut out.estimate;
        out.message.put(&d.msg)?;
        e.limit
            .put(self.shot.limit.as_deref().unwrap_or_default())?;
        e.status.put(self.status())?;
        if let Some(m) = d.measurement {
            let (a, b) = (f.width as f64, f.height as f64);
            let p = m.bounds;
            out.region = Region {
                left: p.l / a,
                top: p.t / b,
                width: (p.r - p.l) / a,
                height: (p.b - p.t) / b,
            };
            out.flags |= ACQUIRED;
            e.progress = m.progress;
        }
        e.target = self.target;
        e.velocity = d.velocity;
        e.confidence = d
            .confidence
            .or(d.measurement.map(|m| m.score))
            .unwrap_or_default()
            .clamp(0., 1.);
        e.uncertainty_ms = if d.uncertainty.is_finite() {
            d.uncertainty
        } else {
            1000.
        };
        e.samples = self.shot.samples.data().len() as u32;
        e.context_load = self.shot.context_load();
        e.max_gap_ms = self.gap;
        if self.can_arm() {
            out.flags |= CAN_ARM;
        }
        if self.pose_enabled() {
            out.flags |= POSE_ENABLED;
        }
        if let Some(q) = self.request {
            e.pose = q;
            out.flags |= REQUEST_POSE;
        }
        if let Some(q) = self.focus {
            e.focus = q;
            out.flags |= REQUEST_FOCUS;
        }
        if let Some(stroke) = d.stroke {
            e.stroke_ms = stroke;
            out.flags |= STROKE;
        }
        if d.invalidate {
            out.flags |= INVALIDATE;
        } else if d.finish {
            out.flags |= CONTINUE;
        } else if d.withdraw {
            out.flags |= WITHDRAW;
        } else if let Some(anchor) = backup {
            out.flags |= BACKUP;
            e.backup = anchor;
        } else if let Some(ms) = d.tau {
            out.flags |= FORECAST;
            e.time_ms = ms;
        }
        Ok(())
    }
}
impl Drop for Predictor {
    fn drop(&mut self) {
        self.reset();
    }
}
#[cfg(test)]
mod regressions;
#[cfg(test)]
mod replay;
#[cfg(test)]
mod tests;
