use super::*;
use sha2::{Digest, Sha256};
use std::fmt::Write as _;
use time::{OffsetDateTime, format_description::well_known::Rfc3339};

pub fn defaults() -> Value {
    json!({"version":1,"enabled":false,"inputMode":"rhythm","trigger":"largeRight","activation":"hold",
 "shotMeterGraphic":"Curve","shotMeterSize":"Large","shotMeterPlacement":"To The Side","gamertag":"","controlChanges":[],"modeDetected":false,"modeLocked":null,
 "policy":{"locked":false,"filter":false,"rollback":false,"limits":false,"stepMs":4,"sessionMs":12,"profileMs":80},
 "baselines":null,"gameMode":"","viewport":{"left":0,"top":0,"width":1,"height":1},
 "targetRed":80,"targetGreen":210,"targetBlue":95,"colorToleranceDegrees":30,"holdMs":70,"acquisitionWindowMs":800,
 "strokeDurationMs":80,"anchorFraction":0.5,"upHoldMs":48,"targetProgress":1,"smoothStroke":false,"dynamicTempoScaling":true,"strokeCurve":"",
 "humanizationEnabled":false,"jitterDistribution":"gaussian","timingJitterMs":3,"tempoJitterMs":3,"fatTailProbability":0.05,
 "axisDriftMinPercent":2,"axisDriftMaxPercent":6,"microTremorPercent":0.8,"contextualDrift":0.5,"controlPointJitter":0.15,"endHoldMinMs":30,"endHoldMaxMs":90,
 "useRecordedFlicks":false,"autoOcrTiming":true,"consecutiveMissesRequired":2,"poseDetection":true,"poseMeterSearch":true,"poseShotGrouping":true,
 "confirmed":false,"gameBuild":"","calibratedWidth":0,"calibratedHeight":0,"results":[]})
}
pub fn read(src: &Value) -> Res<Value> {
    let mut m = defaults();
    if src.is_null() {
        return Ok(m);
    }
    for (name, v) in src
        .as_object()
        .ok_or("Meter settings must be a JSON object.")?
    {
        if name.eq_ignore_ascii_case("recordedFlicks") {
            if !v.is_null() {
                m["recordedFlicks"] = v.clone()
            }
            continue;
        }
        if let Some((key, field)) = m
            .as_object_mut()
            .unwrap()
            .iter_mut()
            .find(|(k, _)| k.eq_ignore_ascii_case(name))
        {
            if key == "policy" {
                for (k, x) in v.as_object().ok_or("Invalid tuning policy.")? {
                    if let Some(entry) = field.get_mut(k) {
                        if entry.is_boolean() != x.is_boolean() {
                            return Err("Invalid tuning policy.".into());
                        }
                        *entry = x.clone();
                    }
                }
            } else if (field.is_boolean() && !v.is_boolean())
                || (field.is_number() && !v.is_number())
                || (field.is_array() && !v.is_array())
                || (field.is_string() && !v.is_string())
                || (field.is_object() && !v.is_object())
            {
                return Err(format!("Invalid meter setting {name}."));
            } else {
                *field = v.clone()
            }
        }
    }
    m["gamertag"] = json!(norm(&m["gamertag"]));
    Ok(m)
}
pub fn resolve(profile: &Value, settings: &Value, game: &Value) -> Res<Value> {
    let mut m = read(&settings["pluginAssistance"])?;
    if game.is_object() {
        for key in [
            "gamertag",
            "shotMeterGraphic",
            "shotMeterSize",
            "shotMeterPlacement",
        ] {
            if !game[key].is_null() {
                m[key] = game[key].clone();
            }
        }
        m["gameMode"] = json!(mode(s(&game["gameMode"])).unwrap_or_else(|| mode_id(profile, &m)));
    } else if s(&m["gamertag"]).is_empty() {
        m["gamertag"] = json!(s(&profile["gamertag"]))
    }
    validate(&m)?;
    Ok(m)
}

fn range(v: &Value, l: f64, h: f64) -> bool {
    v.as_f64().is_some_and(|x| (l..=h).contains(&x))
}
pub fn validate(m: &Value) -> Res<()> {
    let policy = &m["policy"];
    if !range(&policy["stepMs"], 0.1, 100.)
        || !range(&policy["sessionMs"], f(&policy["stepMs"]), 1000.)
        || !range(&policy["profileMs"], f(&policy["sessionMs"]), 1000.)
    {
        return Err(
            "Set increasing shot, session and profile limits between 0.1 and 1000 ms.".into(),
        );
    }
    if !m["baselines"].is_null() {
        for (key, v) in m["baselines"]
            .as_object()
            .ok_or("Invalid game mode calibration.")?
        {
            if mode(key).is_none()
                || !range(&v["timingMs"], -1000., 1000.)
                || !range(&v["tempoMs"], -100., 100.)
            {
                return Err("Invalid game mode calibration.".into());
            }
            if !v["copyId"].is_null() {
                guid(s(&v["copyId"]))?;
            }
        }
    }
    if !s(&m["gameMode"]).is_empty() && mode(s(&m["gameMode"])).is_none() {
        return Err("Choose a supported NBA 2K27 game mode.".into());
    }
    let trigger = s(&m["trigger"]);
    if m["version"] != 1
        || !matches!(s(&m["inputMode"]), "button" | "rhythm")
        || !matches!(s(&m["activation"]), "hold" | "tap")
        || !matches!(s(&m["shotMeterGraphic"]), "Curve" | "Arrow 2")
        || m["shotMeterSize"] != "Large"
        || m["shotMeterPlacement"] != "To The Side"
        || !matches!(
            trigger,
            "physicalStick"
                | "dPadUp"
                | "dPadDown"
                | "dPadLeft"
                | "dPadRight"
                | "menu"
                | "view"
                | "leftStick"
                | "rightStick"
                | "leftBumper"
                | "rightBumper"
                | "a"
                | "b"
                | "x"
                | "y"
                | "leftTrigger"
                | "rightTrigger"
                | "smallLeft"
                | "smallRight"
                | "largeLeft"
                | "largeRight"
                | "leftUp"
                | "leftDown"
                | "leftLeft"
                | "leftRight"
                | "rightUp"
                | "rightDown"
                | "rightLeft"
                | "rightRight"
        )
        || !matches!(
            s(&m["strokeCurve"]),
            "" | "linear" | "smoothstep" | "cubicEaseInOut" | "cubicBezier" | "smootherstep"
        )
        || !matches!(s(&m["jitterDistribution"]), "uniform" | "gaussian")
        || (!m["modeLocked"].is_boolean() && !m["modeLocked"].is_null())
        || !(1..=i32::MAX as i64).contains(&i(&m["consecutiveMissesRequired"]))
        || !capture::valid_rect(&m["viewport"])
    {
        return Err("Choose supported input, meter, and calibration settings.".into());
    }
    check_text(&m["gamertag"], 32, "Gamertag")?;
    check_text(&m["gameBuild"], 80, "Game build")?;
    for (key, l, h) in [
        ("targetRed", 0., 255.),
        ("targetGreen", 0., 255.),
        ("targetBlue", 0., 255.),
        ("colorToleranceDegrees", 5., 60.),
        ("holdMs", 0., 250.),
        ("acquisitionWindowMs", 100., 3000.),
        ("strokeDurationMs", 8., 500.),
        ("anchorFraction", 0., 1.),
        ("upHoldMs", 0., 500.),
        ("targetProgress", 0.7, 1.1),
        ("timingJitterMs", 0., 15.),
        ("tempoJitterMs", 0., 15.),
        ("fatTailProbability", 0., 0.25),
        ("axisDriftMinPercent", 0., 20.),
        ("axisDriftMaxPercent", f(&m["axisDriftMinPercent"]), 20.),
        ("microTremorPercent", 0., 5.),
        ("contextualDrift", 0., 1.),
        ("controlPointJitter", 0., 0.35),
        ("endHoldMinMs", 0., 250.),
        ("endHoldMaxMs", f(&m["endHoldMinMs"]), 300.),
        ("calibratedWidth", 0., 16384.),
        ("calibratedHeight", 0., 16384.),
    ] {
        if !range(&m[key], l, h) {
            return Err(format!("Invalid {key}."));
        }
    }
    if f(&m["endHoldMaxMs"]) > 0. && f(&m["endHoldMaxMs"]) < 2. {
        return Err("Invalid stroke end hold.".into());
    }
    if !m["recordedFlicks"].is_null() {
        let flicks = m["recordedFlicks"]
            .as_array()
            .ok_or("Invalid stroke templates.")?;
        if flicks.len() > 32 {
            return Err("Too many stroke templates.".into());
        }
        for v in flicks {
            check_text(&v["id"], 64, "Stroke ID")?;
            let samples = v["samples"].as_array().ok_or("Missing stroke samples.")?;
            if s(&v["id"]).trim().is_empty()
                || !range(&v["durationMs"], 12., 400.)
                || !range(&v["endHoldMs"], 0., 300.)
                || !(4..=128).contains(&samples.len())
                || f(&samples[0]["t"]) != 0.
                || f(&samples.last().unwrap()["t"]) != 1.
                || f(&samples[0]["y"]) > 0.25
                || f(&samples.last().unwrap()["y"]) < 0.85
            {
                return Err("Invalid stroke template.".into());
            }
            let mut prev = 0.;
            for pt in samples {
                if !range(&pt["t"], prev, 1.)
                    || !range(&pt["x"], -1., 1.)
                    || !range(&pt["y"], 0., 1.)
                {
                    return Err("Invalid stroke sample.".into());
                }
                prev = f(&pt["t"]);
            }
        }
    }
    if let Some(results) = m["results"].as_array() {
        if results.len() > 64
            || results.iter().any(|r| {
                i(&r["receiptId"]) <= 0
                    || s(&r["key"]).len() != 64
                    || s(&r["runId"]).len() != 32
                    || !range(&r["width"], 1., 16384.)
                    || !range(&r["height"], 1., 16384.)
                    || !matches!(
                        s(&r["timing"]),
                        "early" | "slightlyEarly" | "excellent" | "slightlyLate" | "late"
                    )
                    || !matches!(
                        s(&r["tempo"]),
                        "fast" | "slightlyFast" | "excellent" | "slightlySlow" | "slow" | "none"
                    )
                    || r["shotType"] == "timing" && r["tempo"] != "none"
                    || (!r["tempoCorrectionMs"].is_null()
                        && !range(&r["tempoCorrectionMs"], -200., 200.))
                    || (!r["effectiveStrokeDurationMs"].is_null()
                        && !range(&r["effectiveStrokeDurationMs"], 8., 500.))
                    || !matches!(s(&r["shotType"]), "" | "timing" | "rhythm")
            })
        {
            return Err("Invalid shot calibration results.".into());
        }
    }
    Ok(())
}
pub fn log_changes(m: &mut Value, prev: &Value, detected: bool) {
    let mut changes = Vec::new();
    let time = OffsetDateTime::now_utc()
        .format(&Rfc3339)
        .unwrap_or_default();
    let format = |v: &Value| match v {
        Value::Null => "Default".to_owned(),
        Value::Bool(true) => "True".into(),
        Value::Bool(false) => "False".into(),
        Value::String(x) => x.clone(),
        x => x.to_string(),
    };
    for (field, name) in [
        ("gameMode", "Game mode"),
        ("autoOcrTiming", "Auto-Tune"),
        ("poseDetection", "Pose detection"),
        ("poseMeterSearch", "Meter search"),
        ("poseShotGrouping", "Pose grouping"),
        ("consecutiveMissesRequired", "Miss threshold"),
        ("modeLocked", "Game mode lock"),
        ("policy", "Profile lock"),
    ] {
        let value = |v: &Value| {
            if field == "policy" {
                format(&v["policy"]["locked"])
            } else {
                format(&v[field])
            }
        };
        let (before, after) = (value(prev), value(m));
        if before != after {
            changes.push(json!({"time":time,"source":if detected{"Automatic mode detection"}else{"Manual control"},"setting":name,"before":before,"after":after}));
        }
    }
    changes.extend(
        prev["controlChanges"]
            .as_array()
            .into_iter()
            .flatten()
            .take(60 - changes.len())
            .cloned(),
    );
    m["controlChanges"] = Value::Array(changes);
}

fn sha(s: &str) -> String {
    format!("{:x}", Sha256::digest(s.as_bytes()))
}
// Stable keys use the exact field order, escaping and number formatting of the persisted identity.
fn literal(v: &Value) -> String {
    match v {
        Value::String(x) => {
            let mut out = String::from("\"");
            for unit in x.encode_utf16() {
                match unit {
                    8 => out.push_str("\\b"),
                    9 => out.push_str("\\t"),
                    10 => out.push_str("\\n"),
                    12 => out.push_str("\\f"),
                    13 => out.push_str("\\r"),
                    92 => out.push_str("\\\\"),
                    32..=126 if !matches!(unit, 34 | 38 | 39 | 43 | 60 | 62 | 96) => {
                        out.push(unit as u8 as char)
                    }
                    _ => write!(out, "\\u{unit:04X}").unwrap(),
                }
            }
            out.push('"');
            out
        }
        Value::Number(n) if n.is_f64() => {
            let x = n.as_f64().unwrap();
            if x != 0. && (x.abs() < 1e-4 || x.abs() >= 1e17) {
                let part = format!("{x:e}");
                let (mantissa, exp) = part.split_once('e').unwrap();
                format!("{mantissa}E{:+03}", exp.parse::<i32>().unwrap())
            } else {
                x.to_string()
            }
        }
        Value::Object(m) => {
            let keys: &[&str] = if m.contains_key("left") {
                &["left", "top", "width", "height"]
            } else if m.contains_key("timingMs") {
                &["timingMs", "tempoMs", "copyId"]
            } else if m.contains_key("enabled") {
                &[
                    "enabled",
                    "distribution",
                    "timingJitterMs",
                    "tempoJitterMs",
                    "fatTailProbability",
                    "axisDriftMin",
                    "axisDriftMax",
                    "microTremor",
                    "contextualDrift",
                    "controlPointJitter",
                    "endHoldMinMs",
                    "endHoldMaxMs",
                    "preferRecordedTemplates",
                    "recordedTemplates",
                ]
            } else if m.contains_key("curve") {
                &["curve", "dynamicTempoScaling", "variation"]
            } else if m.contains_key("samples") {
                &["id", "durationMs", "endHoldMs", "samples"]
            } else {
                &["t", "x", "y"]
            };
            ordered(
                keys.iter()
                    .filter(|k| m.contains_key(**k) && (**k != "copyId" || !v[**k].is_null()))
                    .map(|k| (*k, v[*k].clone())),
            )
        }
        Value::Array(a) => format!("[{}]", a.iter().map(literal).collect::<Vec<_>>().join(",")),
        _ => v.to_string(),
    }
}
fn ordered<'a>(items: impl IntoIterator<Item = (&'a str, Value)>) -> String {
    format!(
        "{{{}}}",
        items
            .into_iter()
            .map(|(k, v)| format!("\"{k}\":{}", literal(&v)))
            .collect::<Vec<_>>()
            .join(",")
    )
}
fn original(p: &Value) -> bool {
    p["legacySetup"]["isOnline"].is_boolean() && p["legacySetup"]["isOnline"] == p["isOnline"]
}
pub fn fingerprint(p: &Value) -> String {
    let legacy = original(p) && p["legacySetup"]["heightInches"] == p["effectiveWingspanInches"];
    let mut parts = vec![
        ("version", json!(3)),
        ("heightInches", p["heightInches"].clone()),
    ];
    if !legacy {
        parts.push(("wingspanInches", p["effectiveWingspanInches"].clone()))
    }
    for k in [
        "threePointRating",
        "cameraView",
        "base",
        "upperRelease1",
        "upperRelease2",
        "usesShotMeter",
        "meterReleaseType",
        "shotSpeed",
        "release1Percent",
        "release2Percent",
    ] {
        parts.push((
            k,
            if matches!(
                k,
                "base" | "upperRelease1" | "upperRelease2" | "meterReleaseType"
            ) {
                json!(norm(&p[k]))
            } else {
                p[k].clone()
            },
        ));
    }
    if !legacy {
        parts.push(("isOnline", p["isOnline"].clone()))
    }
    if p["buildType"] == "goat" {
        parts.extend([
            ("buildType", json!("goat")),
            ("goatBuild", p["goatBuild"].clone()),
        ])
    }
    let mut payload = ordered(parts);
    if !s(&p["gamertag"]).is_empty() {
        payload.push_str("\nidentity-tag-v1:");
        payload.push_str(&norm(&p["gamertag"]))
    }
    sha(&payload)
}
pub fn baseline(m: &Value) -> &Value {
    &m["baselines"][s(&m["gameMode"])]
}
pub fn varied(m: &Value) -> bool {
    b(&m["humanizationEnabled"]) && m["inputMode"] == "rhythm"
}
const CURVES: &[&str] = &[
    "linear",
    "smoothstep",
    "cubicEaseInOut",
    "cubicBezier",
    "smootherstep",
];
pub fn curve(m: &Value) -> usize {
    CURVES
        .iter()
        .position(|name| m["strokeCurve"] == *name)
        .unwrap_or(b(&m["smoothStroke"]) as usize)
}
pub fn curve_name(m: &Value) -> &'static str {
    CURVES[curve(m)]
}
fn variation(m: &Value) -> Value {
    if !b(&m["humanizationEnabled"]) {
        return Value::Null;
    }
    json!({"enabled":true,"distribution":(m["jitterDistribution"]=="uniform") as u8,"timingJitterMs":m["timingJitterMs"],"tempoJitterMs":m["tempoJitterMs"],"fatTailProbability":m["fatTailProbability"],"axisDriftMin":f(&m["axisDriftMinPercent"])/100.,"axisDriftMax":f(&m["axisDriftMaxPercent"])/100.,"microTremor":f(&m["microTremorPercent"])/100.,"contextualDrift":m["contextualDrift"],"controlPointJitter":m["controlPointJitter"],"endHoldMinMs":m["endHoldMinMs"],"endHoldMaxMs":m["endHoldMaxMs"],"preferRecordedTemplates":b(&m["useRecordedFlicks"])&&m["recordedFlicks"].as_array().is_some_and(|v|!v.is_empty()),"recordedTemplates":m["recordedFlicks"]})
}
pub fn key(p: &Value, m: &Value, settings: &Value, group: bool) -> String {
    let active = mode(s(&m["gameMode"]));
    let mut parts = vec![
        (
            "policy",
            json!(if group {
                "shot-group-deltas-v1"
            } else {
                "direct-meter-fill-v7"
            }),
        ),
        ("profileId", p["id"].clone()),
    ];
    if !group && (!baseline(m).is_null() || !original(p)) {
        parts.push((
            "isOnline",
            json!(active.map(is_online).unwrap_or(b(&p["isOnline"]))),
        ))
    }
    parts.push(("cameraView", p["cameraView"].clone()));
    for k in [
        "inputMode",
        "trigger",
        "shotMeterGraphic",
        "shotMeterSize",
        "shotMeterPlacement",
        "viewport",
        "targetRed",
        "targetGreen",
        "targetBlue",
        "colorToleranceDegrees",
        "holdMs",
        "acquisitionWindowMs",
        "strokeDurationMs",
        "anchorFraction",
        "upHoldMs",
        "targetProgress",
        "smoothStroke",
        "gameBuild",
    ] {
        if !group
            || !matches!(
                k,
                "targetRed"
                    | "targetGreen"
                    | "targetBlue"
                    | "colorToleranceDegrees"
                    | "holdMs"
                    | "acquisitionWindowMs"
            )
        {
            parts.push((k, m[k].clone()))
        }
    }
    parts.push(("captureSourceKey", json!(s(&settings["captureSourceKey"]))));
    let button = match s(&settings["shootButton"]).to_lowercase().as_str() {
        "a" => 4096,
        "b" => 8192,
        "y" => 32768,
        _ => settings["shootButton"].as_i64().unwrap_or(16384),
    };
    parts.push(("shootButton", json!(button)));
    if !group {
        for (k, default) in [
            ("minimumConfidence", 0.9),
            ("maximumUncertaintyMs", 5.),
            ("maximumFrameAgeMs", 80.),
            ("maximumLatenessMs", 5.),
            ("estimatedVideoDelayMs", 0.),
            ("estimatedInputDelayMs", 0.),
            ("correctionMs", 0.),
            ("tempoCorrectionMs", 0.),
        ] {
            parts.push((k, json!(settings[k].as_f64().unwrap_or(default))))
        }
        parts.push((
            "shotCategory",
            json!(
                settings["trainingCapture"]["shotCategory"]
                    .as_str()
                    .unwrap_or("Mixed / unclassified")
            ),
        ));
        if let Some(mode) = active {
            parts.push(("gameMode", json!(mode)))
        }
        if !baseline(m).is_null() {
            parts.push(("baseline", baseline(m).clone()))
        }
    }
    if varied(m) {
        parts.push(("variation",json!({"curve":curve_name(m),"dynamicTempoScaling":m["dynamicTempoScaling"],"variation":variation(m)})))
    }
    sha(&ordered(parts))
}
pub fn tuning_key(p: &Value, m: &Value, settings: &Value) -> String {
    let mut m = m.clone();
    m["strokeDurationMs"] = json!(80);
    let mut cfg = settings.clone();
    cfg["correctionMs"] = json!(0);
    let id = key(p, &m, &cfg, false);
    if m["shotMeterGraphic"] == "Curve" {
        sha(&format!("physical-span-v1:{id}"))
    } else {
        id
    }
}
fn anchor(curve: usize, target: f64) -> f64 {
    if curve == 0 || target == 0. || target == 1. {
        return target;
    }
    let mut low = 0.;
    let mut high = 1.;
    for _ in 0..28 {
        let t = (low + high) * 0.5;
        let y = match curve {
            2 => {
                if t < 0.5 {
                    4. * t * t * t
                } else {
                    1. - 4. * (1. - t) * (1. - t) * (1. - t)
                }
            }
            4 => t * t * t * (t * (t * 6. - 15.) + 10.),
            _ => t * t * (3. - 2. * t),
        };
        if y < target { low = t } else { high = t }
    }
    let t = (low + high) * 0.5;
    if curve == 3 {
        3. * t * (1. - t) * (0.42 * (1. - t) + 0.22 * t) + t * t * t
    } else {
        t
    }
}
pub fn action(p: &Value, m: &Value, settings: &Value) -> Value {
    let tap = m["activation"] == "tap";
    let stroke = (f(&m["strokeDurationMs"]) + f(&baseline(m)["tempoMs"])).clamp(8., 500.);
    json!({"kind":(m["inputMode"]=="rhythm") as u8,"controllerActionPluginId":"nba2k27-auto-green","controllerActionId":"auto-green-shot","continueAfterTriggerRelease":tap,"holdQualificationMs":if tap{0.}else{f(&m["holdMs"])},"adaptStreamDelay":true,"strokeDurationMs":stroke,"anchorFraction":m["anchorFraction"],"anchorTimeFraction":anchor(curve(m),f(&m["anchorFraction"])),"endHoldMs":m["upHoldMs"],"curve":curve(m),"variation":variation(m),"configurationKey":key(p,m,settings,false),"usesAssignedTrigger":true})
}
