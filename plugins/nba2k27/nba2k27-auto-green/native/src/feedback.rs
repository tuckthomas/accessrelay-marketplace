//! The host controls input and durable corrections. This session consumes HUD evidence,
//! proposes a decision, and records the values the host actually applied.
use crate::{Evidence, Frame};
use serde_json::{Value, json};
use std::collections::VecDeque;

mod decision;
mod environment;
mod history;
mod live;
pub(crate) use live::LivePolicy;
mod names;
mod ocr;
mod response;
mod timing;
pub use names::Tracker;
pub use response::release_response_starting_correction;

fn s<'a>(v: &'a Value, key: &str) -> &'a str {
    v[key].as_str().unwrap_or_default()
}
fn n(v: &Value, key: &str) -> f64 {
    v[key].as_f64().unwrap_or_default()
}
fn i(v: &Value, key: &str) -> i64 {
    v[key].as_i64().unwrap_or_default()
}
fn b(v: &Value, key: &str) -> bool {
    v[key].as_bool().unwrap_or_default()
}
fn arr(v: &Value) -> &[Value] {
    v.as_array().map(Vec::as_slice).unwrap_or_default()
}
fn merge(base: &mut Value, update: &Value) {
    if let Some(fields) = update.as_object() {
        for (key, value) in fields {
            base[key] = value.clone();
        }
    }
}
fn ms(a: i64, z: i64, hz: f64) -> f64 {
    z.saturating_sub(a) as f64 * 1000.0 / hz
}
fn num(value: f64) -> String {
    let rounded = format!("{value:.3}");
    rounded
        .trim_end_matches('0')
        .trim_end_matches('.')
        .to_string()
}
fn signed(value: f64) -> String {
    if value > 0.0 {
        format!("+{}", num(value))
    } else {
        num(value)
    }
}
fn tick_freq(init: &Value) -> f64 {
    init["context"]["ticksPerSecond"]
        .as_f64()
        .or_else(|| init["ticksPerSecond"].as_f64())
        .filter(|v| *v > 0.0)
        .unwrap_or(10_000_000.0)
}
fn slot(token: i64) -> String {
    format!("grade{}", token.rem_euclid(8))
}
/// Single immutable snapshot per shot, protected only while exchanging evidence.
/// No access to recording buffers, the controller or the filesystem under this lock.
pub fn publish(store: &Evidence, generation: i64, token: i64, evidence: Value) {
    let Ok(mut state) = store.lock() else { return };
    if let Some(bar) = evidence.get("indicator") {
        state["bar"] = bar.clone()
    }
    let name = slot(token);
    let prior = &mut state[&name];
    if i(prior, "generation") != generation || i(prior, "token") != token {
        *prior = json!({"generation":generation,"token":token});
    }
    merge(prior, &evidence);
}
pub fn timing(store: &Evidence) -> Value {
    store
        .lock()
        .map(|v| v["timing"].clone())
        .unwrap_or_default()
}
fn patch_timing(store: &Evidence, patch: Value) {
    if let Ok(mut state) = store.lock() {
        merge(&mut state["timing"], &patch);
    }
}
fn snapshot(store: &Evidence, r: &Value) -> Value {
    let token = i(r, "shotToken");
    let Ok(state) = store.lock() else {
        return Value::Null;
    };
    let v = &state[slot(token)];
    if i(v, "generation") == i(r, "sessionGeneration") && i(v, "token") == token && token > 0 {
        v.clone()
    } else {
        Value::Null
    }
}

pub struct Feedback {
    init: Value,
    shared: Evidence,
    hud: ocr::Hud,
    monitor: environment::Monitor,
    calibrator: decision::Calibrator,
    decisions: VecDeque<decision::Decision>,
    next_id: u64,
}
impl Feedback {
    pub fn new(init: &Value, evidence: Evidence) -> Result<Self, String> {
        let hud = ocr::Hud::new(&init["settings"]["trainingCapture"]["feedbackRegion"]);
        let monitor = environment::Monitor::new(init, &evidence);
        Ok(Self {
            init: init.clone(),
            shared: evidence,
            hud,
            monitor,
            calibrator: Default::default(),
            decisions: VecDeque::new(),
            next_id: 0,
        })
    }

    pub fn call(
        &mut self,
        op: &str,
        p: &Value,
        frame: Option<&Frame<'_>>,
    ) -> Result<Value, String> {
        let hz = tick_freq(&self.init);
        match op {
            "info" => Ok(
                json!({"enabled":!self.init["settings"]["pluginAssistance"].is_null(),"readWindowMs":3000}),
            ),
            "history" => serde_json::from_str(include_str!("feedback/schema.json"))
                .map_err(|e| e.to_string()),
            "historyMode" => Ok(self.init["modeId"].clone()),
            "envInfo" | "envSearch" | "envObserve" => {
                self.monitor.handle(op, p, frame, &self.shared, hz)
            }
            "search" => Ok(self.hud.search(p["elapsedMs"].as_f64())),
            "observe" => Ok(self.hud.observe(p)),
            "verdict" => Ok(ocr::verdict(&p["result"])),
            "change" => {
                // Studio sends meter preferences here. Notice choices are shared across
                // profiles and saved separately. Refresh only on changes, never per shot.
                let dir = s(&self.init, "directory");
                if !dir.is_empty()
                    && let Some(notices) = crate::profiles::read_notices(std::path::Path::new(dir))
                {
                    self.init["shotNotices"] = notices;
                }
                let prefs = &p["settings"]["pluginAssistance"];
                if prefs.is_object() {
                    if prefs["autoOcrTiming"] != self.init["meter"]["autoOcrTiming"]
                        || prefs["consecutiveMissesRequired"]
                            != self.init["meter"]["consecutiveMissesRequired"]
                    {
                        self.calibrator.change(i(p, "ticks"));
                    }
                    merge(&mut self.init["meter"], prefs);
                    let meter = &self.init["meter"];
                    let enabled = meter["poseDetection"] != false;
                    patch_timing(
                        &self.shared,
                        json!({"poseOptions":{
                            "enabled":enabled,
                            "meterSearch":enabled&&meter["poseMeterSearch"]!=false,
                            "shotGrouping":enabled&&meter["poseShotGrouping"]!=false
                        }}),
                    );
                }
                self.init["settings"] = p["settings"].clone();
                Ok(Value::Null)
            }
            "evaluate" | "review" => {
                self.next_id += 1;
                let d = self.calibrator.evaluate(
                    self.next_id,
                    &self.init,
                    &self.shared,
                    p,
                    op == "review",
                );
                let plan = d.plan();
                self.decisions.push_back(d);
                if self.decisions.len() > 16 {
                    self.decisions.pop_front();
                }
                Ok(plan)
            }
            "describe" | "notify" | "accept" => {
                let id = p["id"].as_u64().ok_or("Missing feedback decision id")?;
                let d = self
                    .decisions
                    .iter_mut()
                    .find(|d| d.id == id)
                    .ok_or("Expired feedback decision")?;
                match op {
                    "describe" => Ok(d.describe(
                        &mut self.calibrator,
                        &self.init,
                        n(p, "applied"),
                        s(p, "status"),
                    )),
                    "notify" => Ok(d.notify(&self.init, n(p, "applied"), s(p, "status"))),
                    _ => d.accept(&self.init, &self.shared),
                }
            }
            _ => Err(format!("Unknown feedback operation {op}")),
        }
    }
}

#[cfg(test)]
mod tests;
