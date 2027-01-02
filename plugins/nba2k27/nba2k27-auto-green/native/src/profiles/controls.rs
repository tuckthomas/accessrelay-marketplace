use super::*;

pub fn menu(profiles: &[Value], selected: &Value, m: &Value, armed: bool) -> Value {
    let options = profiles
        .iter()
        .map(|p| json!({"id":p["id"],"label":p["name"]}))
        .collect::<Vec<_>>();
    let modes = MODES
        .iter()
        .map(|(id, label, name)| json!({"id":id,"label":label,"iconGeometry":icon(name)}))
        .collect::<Vec<_>>();
    let setup = selected.is_object();
    let uses = b(&selected["usesShotMeter"]);
    let pose = b(&m["poseDetection"]);
    let assistance_hint = if !setup {
        Some("Choose or create a shot profile on the Shot Profile tab.")
    } else if !uses {
        Some("Enable Visibility for Shots (shot meter on) on the Shot Stick tab.")
    } else {
        None
    };
    let auto_tune_hint = if !setup {
        Some("Choose or create a shot profile on the Shot Profile tab.")
    } else if !uses {
        Some("Requires Visibility for Shots (shot meter on) on the Shot Stick tab.")
    } else if b(&m["policy"]["locked"]) {
        Some("Unlock profile timing in Game Settings.")
    } else if !armed {
        Some("Turn on Auto-assistance first.")
    } else {
        None
    };
    json!({"title":"Auto-Green","iconGeometry":"M12,2 A10,10 0 1 1 11.99,2 Z M2,12 H22 M12,2 V22 M5.2,4.7 A11,11 0 0 1 5.2,19.3 M18.8,4.7 A11,11 0 0 0 18.8,19.3",
 "quickChoiceControlId":"gameMode","controls":[
 {"id":"profile","label":"Shot profile","kind":1,"enabled":!options.is_empty(),"selectedOptionId":selected["id"],"options":options},
 {"id":"gameMode","label":"Game mode","kind":1,"enabled":setup,"selectedOptionId":mode_id(selected,m),"options":modes},
 {"id":"assistance","label":"Auto-assistance","kind":0,"enabled":uses,"boolValue":armed,"hint":assistance_hint},
 {"id":"autoTune","label":"Auto-tune shot timing","kind":0,"enabled":uses&&armed&&!b(&m["policy"]["locked"]),"boolValue":uses&&armed&&b(&m["autoOcrTiming"]),"hint":auto_tune_hint},
 {"id":"poseMeterSearch","label":"Use pose to find meter","kind":0,"enabled":setup,"boolValue":pose&&b(&m["poseMeterSearch"])},
 {"id":"poseShotGrouping","label":"Identify shot type from pose","kind":0,"enabled":setup,"boolValue":pose&&b(&m["poseShotGrouping"])},
 {"id":"consecutiveMisses","label":"Consecutive misses required","kind":2,"enabled":setup,"intValue":m["consecutiveMissesRequired"],"minValue":1,"maxValue":i32::MAX}]})
}
pub fn prepare(id: &str, v: &Value) -> Res<Value> {
    Ok(match id {
        "detectedMode" | "gameMode" => {
            json!({(id):mode(s(v)).ok_or("Choose a supported NBA 2K27 game mode.")?})
        }
        "poseMeterSearch" | "poseShotGrouping" => {
            if b(v) {
                json!({"poseDetection":true,(id):true})
            } else {
                json!({(id):false})
            }
        }
        "consecutiveMisses" => json!({"consecutiveMissesRequired":i(v).clamp(1,i32::MAX as i64)}),
        _ => Value::Null,
    })
}
fn resize(frames: &mut [Value], total: &mut i64, start: usize, end: usize, delta: i64) -> Res<()> {
    if start == end || delta == 0 {
        return Ok(());
    }
    let base = i(&frames[start]["timeMs"]);
    let old = i(&frames[end]["timeMs"]) - base;
    let min = (end - start) as i64;
    if old < min || *total > 15000 {
        return Err("Invalid recording duration.".into());
    }
    let duration = (old + delta).clamp(min, old + 15000 - *total);
    let mut prev = base;
    for (index, frame) in frames.iter_mut().enumerate().skip(start + 1) {
        let time = i(&frame["timeMs"]);
        let next = if index < end {
            (base + ((time - base) * duration + old / 2) / old)
                .clamp(prev + 1, base + duration - (end - index) as i64)
        } else {
            time + duration - old
        };
        frame["timeMs"] = json!(next);
        prev = next
    }
    *total += duration - old;
    Ok(())
}
fn edit(rec: &mut Value, hold: i64, sweep: i64) -> Res<()> {
    if i(&rec["channels"]) & 0x20_0000 == 0 {
        return Ok(());
    }
    let mut total = i(&rec["durationMs"]);
    let frames = rec["frames"].as_array_mut().ok_or("Invalid sequence.")?;
    let ys: Vec<_> = frames.iter().map(|v| i(&v["state"]["rightY"])).collect();
    let Some(down) = ys.iter().position(|&v| v <= -24576) else {
        return Ok(());
    };
    let release = down + ys[down..].iter().take_while(|&&v| v <= -24576).count();
    let up = release
        + ys[release..]
            .iter()
            .take_while(|&&v| v.abs() < 24576)
            .count();
    if up == ys.len() || ys[up..].iter().any(|&v| v <= -24576) {
        return Ok(());
    }
    let mut pairs = [(down, release, hold), (release, up, sweep)];
    if hold > 0 && sweep < 0 {
        pairs.reverse()
    }
    for (a, b, d) in pairs {
        resize(frames, &mut total, a, b, d)?
    }
    rec["durationMs"] = json!(total);
    Ok(())
}
pub fn apply(p: &Value) -> Res<Value> {
    let mut profile = p["profile"].clone();
    if profile["gamePack"]["id"] != "nba2k27-auto-green" || p["action"] != "feedback" {
        return Err("This action requires an NBA 2K27 pack setup.".into());
    }
    let args = &p["args"];
    let choice = |key: &str, values: &[&str]| {
        values
            .iter()
            .position(|item| item.eq_ignore_ascii_case(s(&args[key])))
            .ok_or_else(|| format!("Choose a supported {key}."))
    };
    let hold = [0, 16, 8, 0, -8, -16][choice(
        "timingFeedback",
        &[
            "none",
            "early",
            "slightlyEarly",
            "excellent",
            "slightlyLate",
            "late",
        ],
    )?];
    let sweep = [0, 8, 4, 0, -4, -8][choice(
        "tempoFeedback",
        &[
            "none",
            "fast",
            "slightlyFast",
            "excellent",
            "slightlySlow",
            "slow",
        ],
    )?];
    if let Ok(id) = guid(s(&args["id"])) {
        edit(
            profile["recordings"]
                .get_mut(&id)
                .ok_or("That sequence no longer exists.")?,
            hold,
            sweep,
        )?;
    } else {
        let variants = ["Rhythm", "MissEarly", "MissLate", "Moving", "Stepback"];
        let index = choice("variant", &variants)?;
        let timings = profile["timings"]
            .as_object_mut()
            .ok_or("Invalid timing table.")?;
        if timings.is_empty() {
            for (v, (delay, down, up)) in variants.iter().zip([
                (0, 512, 80),
                (0, 300, 96),
                (0, 660, 96),
                (32, 430, 80),
                (0, 464, 112),
            ]) {
                timings.insert(v.to_string(),json!({"startDelay":delay,"downSweep":0,"downHold":down,"upSweep":up,"upHold":48,"centerHold":120,"flick":64,"settle":240,"flickX":0,"flickY":-32767}));
            }
        }
        let (_, t) = timings
            .iter_mut()
            .find(|(k, _)| k.eq_ignore_ascii_case(variants[index]) || **k == index.to_string())
            .ok_or("Missing shot timing.")?;
        t["downHold"] = json!((i(&t["downHold"]) + hold).clamp(1, 10000));
        t["upSweep"] = json!((i(&t["upSweep"]) + sweep).clamp(4, 10000));
    }
    Ok(json!({"profile":profile,"result":{"downHoldDeltaMs":hold,"upSweepDeltaMs":sweep}}))
}
