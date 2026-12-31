//! Decode the archived v2 representation once. Live observation uses borrowed v3 fields directly.
use crate::live_v3::*;
use serde_json::{Value, json};

fn i(v: &Value, k: &str) -> i64 {
    v[k].as_i64().unwrap_or_default()
}
fn n(v: &Value, k: &str) -> f64 {
    v[k].as_f64().unwrap_or_default()
}
pub fn region(v: &Value) -> Region {
    Region {
        left: n(v, "left"),
        top: n(v, "top"),
        width: n(v, "width"),
        height: n(v, "height"),
    }
}
pub fn person(v: &Value) -> Option<Person> {
    let keys = v["keypoints"].as_array()?;
    if keys.len() != 17 {
        return None;
    }
    let mut p = Person {
        bounds: region(&v["bounds"]),
        confidence: n(v, "confidence"),
        ..Default::default()
    };
    for (j, k) in p.keypoints.iter_mut().zip(keys) {
        *j = Joint {
            x: n(k, "x"),
            y: n(k, "y"),
            confidence: if k["x"].is_number() && k["y"].is_number() {
                n(k, "confidence")
            } else {
                0.
            },
            z: n(k, "z"),
        };
    }
    Some(p)
}
pub fn person_json(p: &Person) -> Value {
    let b = p.bounds;
    let keys: Vec<_> = p
        .keypoints
        .iter()
        .map(|k| {
            if k.z == 0. {
                json!({"x":k.x,"y":k.y,"confidence":k.confidence})
            } else {
                json!({"x":k.x,"y":k.y,"confidence":k.confidence,"z":k.z})
            }
        })
        .collect();
    json!({"bounds":{"left":b.left,"top":b.top,"width":b.width,"height":b.height},"confidence":p.confidence,"keypoints":keys})
}
pub fn focus_json(opt: Option<Focus>) -> Value {
    let Some(p) = opt else {
        return Value::Null;
    };
    let b = p.region;
    json!({"region":{"left":b.left,"top":b.top,"width":b.width,"height":b.height},"untilTicks":p.until,
        "subject":(p.has_subject==1).then(||json!({"x":p.subject.x,"y":p.subject.y}))})
}

pub struct Signal<'a> {
    pub c: Context,
    pub generation: i64,
    pub polls: &'a [Poll],
    pub people: &'a [Person],
    pub pose_capture: i64,
    pub pose_ms: f64,
    pub provider: &'a str,
}
impl<'a> Signal<'a> {
    pub fn live(v: &'a View<'_>) -> Result<Self, i32> {
        let r = v.request;
        Ok(Self {
            c: r.context,
            generation: r.generation,
            polls: v.history,
            people: v.people,
            pose_capture: r.pose_capture,
            pose_ms: r.pose_ms,
            provider: r.provider.read()?,
        })
    }
}
pub fn history(t: &Value) -> Vec<Poll> {
    t["movementHistory"]
        .as_array()
        .into_iter()
        .flatten()
        .map(|p| Poll {
            at: i(p, "timestamp"),
            x: i(p, "composedLeftX") as i16,
            y: i(p, "composedLeftY") as i16,
            lt: i(p, "composedLeftTrigger") as u8,
            rt: i(p, "composedRightTrigger") as u8,
            reserved: 0,
        })
        .collect()
}
pub fn legacy<T>(c: &Value, pose: &Value, action: impl FnOnce(&Signal<'_>) -> T) -> T {
    let t = &c["triggerSample"];
    let polls = history(t);
    let pose = if pose.is_object() { pose } else { &c["pose"] };
    let pose_ok = pose["people"].is_array()
        && pose["shotToken"] == c["shotToken"]
        && pose["sessionGeneration"] == c["sessionGeneration"];
    let people: Vec<_> = pose["people"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(person)
        .collect();
    let p = &c["physical"];
    let mut flags = 0;
    for (flag, ok) in [
        (ARMED, c["armed"] == true),
        (CONNECTED, p.is_object()),
        (VIRTUAL, c["virtualTriggerHeld"] == true),
        (HAS_POSE, pose_ok),
        (HAS_PTS, c["sourcePtsNs"].is_number()),
        (HAS_LEAD, c["minimumStrokeLeadMs"].is_number()),
    ] {
        if ok {
            flags |= flag;
        }
    }
    let ctx = Context {
        input: i(c, "inputTimestamp"),
        token: i(c, "shotToken"),
        started: i(c, "shotStartedTimestamp"),
        held_since: i(c, "holdStartedTimestamp"),
        anchor: i(c, "strokeAnchorTimestamp"),
        pts_ns: i(c, "sourcePtsNs"),
        trigger_at: i(t, "timestamp"),
        minimum_lead_ms: n(c, "minimumStrokeLeadMs"),
        adjustment_ms: n(c, "streamDelayAdjustmentMs"),
        uncertainty_ms: n(c, "streamUncertaintyMs"),
        flags,
        assigned: i(c, "assignedTriggerMask") as u32,
        buttons: i(p, "buttons") as u16,
        lt: i(p, "leftTrigger") as u8,
        rt: i(p, "rightTrigger") as u8,
        lx: i(p, "leftX") as i16,
        ly: i(p, "leftY") as i16,
        rx: i(p, "rightX") as i16,
        ry: i(p, "rightY") as i16,
        paddles: i(c, "heldPaddles") as u32,
        trigger_lx: i(t, "composedLeftX") as i16,
        trigger_ly: i(t, "composedLeftY") as i16,
        trigger_raw_lx: i(t, "leftX") as i16,
        trigger_raw_ly: i(t, "leftY") as i16,
    };
    action(&Signal {
        c: ctx,
        generation: i(c, "sessionGeneration"),
        polls: &polls,
        people: &people,
        pose_capture: i(pose, "captureTicks"),
        pose_ms: n(pose, "analysisMs"),
        provider: pose["provider"].as_str().unwrap_or_default(),
    })
}
