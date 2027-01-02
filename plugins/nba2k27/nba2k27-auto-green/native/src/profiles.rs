//! Host-independent profile storage and game configuration.
//! No controller handles or capture devices cross this boundary.
use crate::Frame;
use base64::Engine as _;
use serde_json::{Value, json};
use std::path::{Path, PathBuf};
use unicode_normalization::UnicodeNormalization as _;
mod capture;
mod catalog;
mod controls;
mod meter;
mod scene;
mod store;
mod tracker;
use catalog::*;
pub use scene::Scene;
pub use store::record_mode_timing;
use store::{Store, guid, new_id};
pub(crate) use store::{notice_enabled, read_notices};
pub use tracker::Tracker;

type Res<T> = Result<T, String>;
fn s(v: &Value) -> &str {
    v.as_str().unwrap_or_default()
}
fn i(v: &Value) -> i64 {
    v.as_i64().unwrap_or_default()
}
fn b(v: &Value) -> bool {
    v.as_bool().unwrap_or(false)
}
fn f(v: &Value) -> f64 {
    v.as_f64().unwrap_or_default()
}
fn norm(v: &Value) -> String {
    s(v).trim().nfc().collect()
}
fn check_text(v: &Value, n: usize, name: &str) -> Res<()> {
    if !v.is_string() || s(v).encode_utf16().count() > n || s(v).chars().any(char::is_control) {
        return Err(format!("{name} must be at most {n} readable characters."));
    }
    Ok(())
}

pub struct Profiles {
    store: Store,
    profiles: Vec<Value>,
    selected: Option<String>,
    ticks: u64,
}
impl Profiles {
    pub fn new(init: &Value) -> Res<Self> {
        let store = Store::new(init)?;
        let profiles = store.all()?;
        let selected = store
            .selected()
            .filter(|id| profiles.iter().any(|p| p["id"] == *id));
        Ok(Self {
            store,
            profiles,
            selected,
            ticks: init["ticksPerSecond"].as_u64().unwrap_or(10_000_000),
        })
    }
    fn get(&self, id: Option<&str>) -> Res<&Value> {
        let Some(id) = id.or(self.selected.as_deref()) else {
            return Ok(&Value::Null);
        };
        self.profiles
            .iter()
            .find(|v| s(&v["id"]).eq_ignore_ascii_case(id))
            .ok_or_else(|| "Choose an existing shot profile.".into())
    }
    fn info(&self) -> Value {
        json!({"id":"nba2k27-auto-green","name":"Auto-Green","controllerActions":[{"id":"auto-green-shot","label":"Auto-Green Shot","kind":1,"description":"Triggers Auto-Green shot meter timing while Auto-assistance is on."}],"useSavedFeedback":true,
 "cameraViews":["2K","2K Low","2K Legacy"],"outputContract":"temporal-release-v1","trainingWorkflowFile":"Run-NbaTraining.py",
 "acquisitionInstructions":"Return to gameplay and take one manual shot. Its full gameplay clip is saved when controller input or a raised-hands pose triggers capture.",
 "reviewInstructions":"Review the detected player, meter, court and feedback areas.",
 "referenceInstructions":"Return to gameplay and take one manual shot. Waiting for fresh physical input to capture the meter reference.",
 "profiles":self.profiles.iter().map(export).collect::<Vec<_>>(),"selectedId":self.selected})
    }
    fn reload(&mut self) -> Res<Value> {
        self.profiles = self.store.all()?;
        self.selected = self
            .store
            .selected()
            .filter(|id| self.profiles.iter().any(|v| v["id"] == *id));
        Ok(self.info())
    }
    pub fn session(&self, id: Option<&str>, settings: &Value) -> Res<Value> {
        let game = self.store.game();
        let mut profile = self.get(id)?.clone();
        if !profile.is_null() && game["gamertag"].is_string() {
            profile["gamertag"] = game["gamertag"].clone();
        }
        let m = meter::resolve(&profile, settings, &game)?;
        let mode = mode_id(&profile, &m);
        let locked = m["modeLocked"].as_bool().unwrap_or(
            !s(&game["gameMode"]).is_empty()
                || !s(&settings["pluginAssistance"]["gameMode"]).is_empty(),
        );
        Ok(
            json!({"profile":if profile.is_null(){Value::Null}else{export(&profile)},"settings":settings,"meter":m,
 "action":meter::action(&profile,&m,settings),"shotGroupKey":meter::key(&profile,&m,settings,true),"tuningContextKey":meter::tuning_key(&profile,&m,settings),
 "directory":self.store.dir,"ticksPerSecond":self.ticks,"modeId":mode,"online":is_online(mode),"detectMode":!locked,
 "label":label(&profile,&m),"shotNotices":store::notices(&self.store.dir)}),
        )
    }
    fn initial(
        &self,
        profile: &Value,
        settings: &Value,
        game: &Value,
        m: &Value,
        key: &str,
    ) -> Option<f64> {
        if profile.is_null() {
            return None;
        }
        if let Some(ms) = settings["feedbackTimingCorrections"][key].as_f64() {
            return Some(ms);
        }
        if let Some(ms) = meter::baseline(m)["timingMs"].as_f64() {
            return Some(ms);
        }
        if meter::varied(m) {
            let mut clean = m.clone();
            clean["humanizationEnabled"] = json!(false);
            return self.initial(
                profile,
                settings,
                game,
                &clean,
                &meter::key(profile, &clean, settings, false),
            );
        }
        if let Some(mode) = mode(s(&m["gameMode"]))
            && let Some(ms) = store::starting(game, mode, &meter::key(profile, m, settings, true))
                .filter(|v| v.abs() <= 1000.)
        {
            return Some(ms);
        }
        if !b(&m["autoOcrTiming"])
            || m["inputMode"] != "rhythm"
            || f(&settings["correctionMs"]) != 0.
        {
            return None;
        }
        crate::feedback::release_response_starting_correction(
            profile,
            key,
            if is_online(mode_id(profile, m)) {
                "coverage"
            } else {
                "distance"
            },
            i(&m["calibratedWidth"]) as u64,
            i(&m["calibratedHeight"]) as u64,
            &self.store.dir.to_string_lossy(),
        )
    }
    fn mode_report(&self, selected: &Value, settings: &Value, game: &Value) -> Value {
        let mut rows = vec![];
        for p in std::iter::once(selected)
            .chain(self.profiles.iter().filter(|v| v["id"] != selected["id"]))
        {
            let other;
            let cfg = if p["id"] == selected["id"] {
                settings
            } else {
                other = self.store.settings(s(&p["id"]));
                let Some(ref val) = other else { continue };
                val
            };
            let Ok(mut meter) = meter::resolve(p, cfg, game) else {
                continue;
            };
            let mut clean = meter.clone();
            clean["humanizationEnabled"] = json!(false);
            let group = meter::key(p, &clean, cfg, true);
            let mut modes = vec![];
            for &(id, _, _) in MODES {
                meter["gameMode"] = json!(id);
                let key = meter::key(p, &meter, cfg, false);
                let bl = meter::baseline(&meter);
                let tempo = cfg["feedbackTempoCorrections"][&key]
                    .as_f64()
                    .unwrap_or(f(&cfg["tempoCorrectionMs"]))
                    + f(&bl["tempoMs"]);
                modes.push(json!({"id":id,"correction":cfg["feedbackTimingCorrections"][&key],"tempo":tempo,"measured":game["modeShotTimings"][id][&group],"start":self.initial(p,cfg,game,&meter,&key),"baseline":bl["timingMs"],"copied":!bl["copyId"].is_null()}));
            }
            rows.push(json!({"id":p["id"],"inputMode":meter["inputMode"],"variedStroke":meter::varied(&meter),"modes":modes}));
        }
        Value::Array(rows)
    }
    fn describe(&self, p: &Value, cfg: &Value, game: &Value, m: &Value) -> Value {
        let act = meter::action(p, m, cfg);
        let key = s(&act["configurationKey"]);
        let mode = mode_id(p, m);
        let variation = if b(&m["humanizationEnabled"]) {
            json!({"distribution":m["jitterDistribution"],"timingJitterMs":m["timingJitterMs"],"tempoJitterMs":m["tempoJitterMs"],"fatTailProbability":m["fatTailProbability"],"axisDriftMinPercent":m["axisDriftMinPercent"],"axisDriftMaxPercent":m["axisDriftMaxPercent"],"microTremorPercent":m["microTremorPercent"],"contextualDrift":m["contextualDrift"]})
        } else {
            Value::Null
        };
        let stick = if b(&m["enabled"]) && act["kind"] == 1 {
            json!({"durationMs":(f(&act["strokeDurationMs"])+f(&cfg["tempoCorrectionMs"])).clamp(8.,500.),"fullUpHoldMs":f(&act["endHoldMs"]).max(2.),"anchorFraction":act["anchorFraction"],"anchorTimeFraction":act["anchorTimeFraction"],"smooth":act["curve"]!=0,"curve":meter::curve_name(m),"variation":variation,"automaticDown":true})
        } else {
            Value::Null
        };
        json!({"key":key,"startingCorrectionMs":self.initial(p,cfg,game,m,key),"gameSettings":{"gamertag":m["gamertag"],"shotMeterGraphic":m["shotMeterGraphic"],
 "shotMeterSize":m["shotMeterSize"],"shotMeterPlacement":m["shotMeterPlacement"],"gameMode":mode,"modeLocked":m["modeLocked"].as_bool().unwrap_or(!s(&game["gameMode"]).is_empty()||!s(&m["gameMode"]).is_empty()),
 "modeTimingOffsets":game["modeTimingOffsets"],"modeProfiles":self.mode_report(p,cfg,game),"shotNotices":store::notices(&self.store.dir)},"stickTrajectory":stick})
    }
    fn copy(&self, p: &Value, cfg: &Value, game: &Value, r: &Value) -> Res<Value> {
        let from = mode(s(&r["from"])).ok_or("Choose the source game mode.")?;
        let to = mode(s(&r["to"])).ok_or("Choose the destination game mode.")?;
        let timing = b(&r["timing"]);
        let tempo = b(&r["tempo"]);
        if from == to || !(timing || tempo) {
            return Err("Choose two different modes and a setting to copy.".into());
        }
        let mut m = meter::resolve(p, cfg, game)?;
        let mut source = m.clone();
        source["gameMode"] = json!(from);
        let mut dest = m.clone();
        dest["gameMode"] = json!(to);
        let skey = meter::key(p, &source, cfg, false);
        let dkey = meter::key(p, &dest, cfg, false);
        let saved = cfg["feedbackTimingCorrections"][&skey]
            .as_f64()
            .or_else(|| meter::baseline(&source)["timingMs"].as_f64())
            .or_else(|| {
                if meter::varied(&source) {
                    None
                } else {
                    game["modeShotTimings"][from][meter::key(p, &source, cfg, true)].as_f64()
                }
            })
            .ok_or("Choose a mode calibrated for this shot profile.")?;
        let release = if timing {
            saved
        } else {
            self.initial(p, cfg, game, &dest, &dkey)
                .unwrap_or(f(&cfg["correctionMs"]))
        };
        let base = f(&cfg["tempoCorrectionMs"]);
        let offset = cfg["feedbackTempoCorrections"][if tempo { &skey } else { &dkey }]
            .as_f64()
            .unwrap_or(base)
            - base
            + f(&meter::baseline(if tempo { &source } else { &dest })["tempoMs"]);
        m["baselines"][to] = json!({"timingMs":release,"tempoMs":offset,"copyId":new_id()?});
        meter::validate(&m)?;
        Ok(m)
    }
    fn configure(&mut self, p: &Value, cfg: &Value, proposal: &Value) -> Res<Value> {
        if let Some(copy) = proposal.get("copyCalibration") {
            return self.copy(p, cfg, &self.store.game(), copy);
        }
        let before = meter::read(&cfg["pluginAssistance"])?;
        let mut edited = meter::read(proposal)?;
        for k in [
            "policy",
            "baselines",
            "modeLocked",
            "consecutiveMissesRequired",
            "poseDetection",
            "poseMeterSearch",
            "poseShotGrouping",
            "strokeCurve",
            "humanizationEnabled",
            "jitterDistribution",
            "timingJitterMs",
            "tempoJitterMs",
            "fatTailProbability",
            "axisDriftMinPercent",
            "axisDriftMaxPercent",
            "microTremorPercent",
            "contextualDrift",
            "controlPointJitter",
            "endHoldMinMs",
            "endHoldMaxMs",
            "useRecordedFlicks",
            "recordedFlicks",
            "gameMode",
            "results",
            "confirmed",
            "calibratedWidth",
            "calibratedHeight",
        ] {
            if (matches!(
                k,
                "results" | "confirmed" | "calibratedWidth" | "calibratedHeight"
            ) || proposal.get(k).is_none())
                && before.get(k).is_some()
            {
                edited[k] = before[k].clone()
            }
        }
        edited["modeDetected"] =
            json!(b(&before["modeDetected"]) && edited["gameMode"] == before["gameMode"]);
        edited["gameMode"] = json!(mode(s(&edited["gameMode"])).unwrap_or_default());
        if b(&edited["policy"]["locked"]) {
            edited["autoOcrTiming"] = json!(false)
        }
        meter::validate(&edited)?;
        self.store.update_game(&edited)?;
        self.profiles = self.store.all()?;
        meter::log_changes(&mut edited, &before, false);
        Ok(edited)
    }
    fn preferences(&self, p: &Value, cfg: &Value, preferences: &Value) -> Res<Value> {
        let mut before = meter::read(&cfg["pluginAssistance"])?;
        let mut m = before.clone();
        let game = self.store.game();
        let mut detected = false;
        let mut new_mode = None;
        let mut notices = None;
        for (name, v) in preferences
            .as_object()
            .filter(|v| !v.is_empty())
            .ok_or("Choose a plugin setting to change.")?
        {
            match name.as_str() {
                "poseDetection" | "poseMeterSearch" | "poseShotGrouping" if v.is_boolean() => {
                    m[name] = v.clone()
                }
                "consecutiveMissesRequired" if (1..=i32::MAX as i64).contains(&i(v)) => {
                    m[name] = v.clone()
                }
                "gameMode" | "detectedMode" => {
                    detected = name == "detectedMode";
                    if detected
                        && m["modeLocked"].as_bool().unwrap_or(
                            !s(&game["gameMode"]).is_empty() || !s(&m["gameMode"]).is_empty(),
                        )
                    {
                        return Err("Game mode is locked.".into());
                    }
                    let target = mode(s(v)).ok_or("Choose a supported NBA 2K27 game mode.")?;
                    new_mode = Some(target);
                    m["gameMode"] = json!(target);
                    m["modeDetected"] = json!(detected)
                }
                "shotNotices" => notices = Some(v),
                _ => return Err("Invalid plugin setting.".into()),
            }
        }
        meter::validate(&m)?;
        if let Some(n) = notices {
            self.store.update_notices(n)?;
        }
        if let Some(id) = new_mode {
            let mut fields = json!({"gameMode":id});
            if game.is_null() {
                for key in ["shotMeterGraphic", "shotMeterSize", "shotMeterPlacement"] {
                    fields[key] = m[key].clone()
                }
                fields["gamertag"] = p["gamertag"].clone();
            }
            before["gameMode"] = json!(s(&game["gameMode"]));
            self.store.update_game(&fields)?;
        }
        meter::log_changes(&mut m, &before, detected);
        Ok(m)
    }
    pub fn call(&mut self, op: &str, p: &Value, _frame: Option<&Frame<'_>>) -> Res<Value> {
        let id = s(&p["id"]);
        let cfg = &p["settings"];
        match op {
            "info" => return Ok(self.info()),
            "referenceTriggered" | "calibrationTriggered" | "evidenceRegions" => {
                return capture::call(self.get(p["id"].as_str())?, &Value::Null, op, p);
            }
            "applyLiveCalibration" => {
                return Err("This add-on has no live calibration workflow.".into());
            }
            "selectProfile" => {
                self.store.select(id)?;
                return self.reload();
            }
            "saveProfile" => {
                self.store
                    .save(p["profile"].clone(), s(&p["expectedFingerprint"]))?;
                return self.reload();
            }
            "duplicateProfile" => {
                self.store.duplicate(id)?;
                return self.reload();
            }
            "deleteProfile" => {
                self.store.delete(id)?;
                return self.reload();
            }
            "resolveLegacyControllerAction" => {
                return Ok(if p["command"] == "nbaFeedback" {
                    json!("feedback")
                } else {
                    Value::Null
                });
            }
            "applyControllerAction" => return controls::apply(p),
            "playerControlRequiresRestart" => {
                return Ok(json!(matches!(
                    s(&p["controlId"]),
                    "gameMode" | "detectedMode"
                )));
            }
            "preparePlayerControlPreferences" => {
                return controls::prepare(s(&p["controlId"]), &p["value"]);
            }
            "enablePlayerAssistance" => {
                let mut m = meter::read(&cfg["pluginAssistance"])?;
                m["enabled"] = json!(true);
                meter::validate(&m)?;
                return Ok(m);
            }
            _ => {}
        }
        let profile = self.get(p["id"].as_str())?.clone();
        let game = self.store.game();
        let resolve = || meter::resolve(&profile, cfg, &game);
        match op {
            "historyMode" => Ok(json!(mode_id(&profile, &resolve()?))),
            "describePlayerMenu" => Ok(controls::menu(
                &self.profiles,
                &profile,
                &resolve()?,
                b(&p["outputArmed"]),
            )),
            "initialFeedbackCorrection" => Ok(json!(self.initial(
                &profile,
                cfg,
                &game,
                &resolve()?,
                s(&p["actionKey"])
            ))),
            "exportProfile" => Ok(profile),
            "validate" => {
                checked_profile(profile, &game, false)?;
                Ok(Value::Null)
            }
            "validateLiveAssistance" => {
                resolve()?;
                Ok(Value::Null)
            }
            "describeLiveAssistance" => Ok(self.describe(&profile, cfg, &game, &resolve()?)),
            "isPoseDetectionEnabled" => {
                Ok(meter::read(&cfg["pluginAssistance"])?["poseDetection"].clone())
            }
            "predictorEnabled" => {
                let enabled = b(&resolve()?["enabled"]);
                if enabled && !b(&profile["usesShotMeter"]) {
                    return Err(
                        "Choose a meter-on shot profile and enable the shot meter in NBA 2K27."
                            .into(),
                    );
                }
                Ok(json!(enabled))
            }
            "configureLiveAssistance" => self.configure(&profile, &p["current"], &p["proposed"]),
            "configurePoseDetection" => self.preferences(
                &profile,
                &p["current"],
                &json!({"poseDetection":p["enabled"]}),
            ),
            "configureFeedbackPreferences" => {
                self.preferences(&profile, &p["current"], &p["preferences"])
            }
            "configureFeedbackTuning" => {
                let mut m = meter::resolve(&profile, &p["current"], &game)?;
                if b(&p["enabled"]) && b(&m["policy"]["locked"]) {
                    return Err("Unlock this shot profile before enabling Auto-Tune.".into());
                }
                let before = m.clone();
                m["autoOcrTiming"] = json!(b(&p["enabled"]));
                meter::log_changes(&mut m, &before, false);
                Ok(m)
            }
            _ => capture::call(&profile, &game, op, p),
        }
    }
}
mod anchor;

mod court;
#[cfg(test)]
mod tests;
