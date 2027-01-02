use super::*;
use std::fs;

struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let p = std::env::temp_dir().join(format!("auto-green-test-{}", new_id().unwrap()));
        fs::create_dir(&p).unwrap();
        Self(p)
    }
    fn open(&self) -> Profiles {
        Profiles::new(&json!({"profileDirectory":self.0})).unwrap()
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
fn fake() -> Value {
    json!({"heightInches":78,"wingspanInches":82,"shotSpeed":3,"release1Percent":60,"usesShotMeter":true,"threePointRating":85,"nickname":"Guard","position":"PG","gamertag":"Player","meterReleaseType":"Push","base":"A","upperRelease1":"B","upperRelease2":"C"})
}
#[test]
fn profile_lifecycle_and_conflict() {
    let temp = Temp::new();
    let mut plugin = temp.open();
    let info = plugin
        .call("saveProfile", &json!({"profile":fake()}), None)
        .unwrap();
    let p = &info["profiles"][0];
    let id = s(&p["id"]);
    assert_eq!(info["selectedId"], id);
    assert_eq!(p["effectiveWingspanInches"], 82);
    let fp = s(&p["configurationFingerprint"]);
    assert_eq!(fp.len(), 64);
    let mut plugin = temp.open();
    assert!(
        plugin
            .call(
                "saveProfile",
                &json!({"profile":p,"expectedFingerprint":"stale"}),
                None
            )
            .is_err()
    );
    let mut edited = p.clone();
    edited["lastName"] = json!("Smith");
    let updated = plugin
        .call(
            "saveProfile",
            &json!({"profile":edited,"expectedFingerprint":fp}),
            None,
        )
        .unwrap();
    assert_eq!(updated["profiles"][0]["configurationFingerprint"], fp);
    let dupe = plugin
        .call("duplicateProfile", &json!({"id":id}), None)
        .unwrap();
    assert_eq!(dupe["profiles"].as_array().unwrap().len(), 2);
    assert_ne!(dupe["selectedId"], id);
    assert!(
        plugin
            .call("deleteProfile", &json!({"id":"../config"}), None)
            .is_err()
    );
    plugin
        .call("deleteProfile", &json!({"id":dupe["selectedId"]}), None)
        .unwrap();
    assert!(temp.open().selected.is_none());
    assert_eq!(temp.open().profiles.len(), 1);
}
#[test]
fn shot_notices_persist_and_refresh_the_open_feedback_session() {
    use crate::feedback::{Feedback, LivePolicy};
    use crate::live_v3 as v;

    let temp = Temp::new();
    let mut plugin = temp.open();
    let info = plugin
        .call("saveProfile", &json!({"profile":fake()}), None)
        .unwrap();
    let id = &info["selectedId"];
    let configure = |plugin: &mut Profiles, settings: &Value, changes: Value| {
        plugin.call(
            "configureFeedbackPreferences",
            &json!({"id":id,"current":settings,"preferences":{"shotNotices":changes}}),
            None,
        )
    };
    let initial = plugin.session(id.as_str(), &json!({})).unwrap();
    assert_eq!(initial["shotNotices"]["missHeld"], true);
    assert_eq!(initial["shotNotices"]["ungraded"], false);
    let before_setup = configure(&mut plugin, &json!({}), json!({"ungraded":true})).unwrap();
    assert_eq!(before_setup["enabled"], false);
    let settings = json!({"pluginAssistance":{"enabled":true,"gameMode":"rec"}});
    let mut init = plugin.session(id.as_str(), &settings).unwrap();
    let key = init["action"]["configurationKey"].clone();
    init["id"] = id.clone();
    init["engine"] = json!({"runId":"run","profileId":id,"actionKey":key});
    let mut policy = LivePolicy::new(&init).unwrap();
    let mut feedback = Feedback::new(&init, Default::default()).unwrap();
    let mut q = v::PolicyInput {
        op: v::GRADE_CHANGE,
        generation: 1,
        sequence: 0,
        capture: 100,
        ..Default::default()
    };
    for (index, show) in [false, true, false].into_iter().enumerate() {
        let meter = configure(&mut plugin, &settings, json!({"missHeld":show})).unwrap();
        let saved = temp.open().session(id.as_str(), &settings).unwrap();
        assert_eq!(saved["shotNotices"]["missHeld"], show);
        assert_eq!(saved["shotNotices"]["ungraded"], true);
        assert_eq!(saved["action"]["configurationKey"], key);
        let payload = serde_json::to_vec(&json!({
            "runId":"run","profileId":id,"actionKey":key,"pluginAssistance":meter
        }))
        .unwrap();
        q.sequence += 1;
        q.preferences = v::Span::of(&payload);
        policy
            .dispatch(
                &mut feedback,
                &q,
                &payload,
                &[],
                &mut v::PolicyResult::default(),
                &mut [],
            )
            .unwrap();
        let p = json!({
            "current":true,"assignedTrigger":true,"currentCorrectionMs":0.,
            "receipt":{"id":index+1,"outcome":0,"eligibleForFeedback":false,"runId":"run"},
            "result":{"shotType":"rhythm","timing":"late"},"settings":settings
        });
        let d = feedback.call("evaluate", &p, None).unwrap();
        let args = json!({"id":d["id"],"status":d["message"],"applied":0.});
        assert_eq!(
            feedback.call("notify", &args, None).unwrap().is_string(),
            show
        );
    }
    assert!(
        configure(
            &mut plugin,
            &settings,
            json!({"missHeld":true,"bogus":false})
        )
        .is_err()
    );
    assert!(configure(&mut plugin, &settings, json!({"missHeld":"on"})).is_err());
    assert_eq!(
        temp.open().session(id.as_str(), &settings).unwrap()["shotNotices"]["missHeld"],
        false
    );
}

#[test]
fn settings_and_baseline_copy() {
    let temp = Temp::new();
    let mut plugin = temp.open();
    let info = plugin
        .call("saveProfile", &json!({"profile":fake()}), None)
        .unwrap();
    let id = &info["selectedId"];
    let mut settings = json!({"pluginAssistance":{"enabled":true,"gameMode":"rec"}});
    let data = plugin.session(id.as_str(), &settings).unwrap();
    let key = s(&data["action"]["configurationKey"]);
    settings["feedbackTimingCorrections"][key] = json!(-14.25);
    settings["feedbackTempoCorrections"][key] = json!(4);
    let copy=plugin.call("configureLiveAssistance",&json!({"id":id,"current":settings,"proposed":{"copyCalibration":{"from":"rec","to":"theater","tempo":true,"timing":true}}}),None).unwrap();
    assert_eq!(f(&copy["baselines"]["theater"]["timingMs"]), -14.25);
    assert_eq!(f(&copy["baselines"]["theater"]["tempoMs"]), 4.);
    settings["pluginAssistance"] = copy;
    let changed = plugin
        .call(
            "configureFeedbackPreferences",
            &json!({"id":id,"current":settings,"preferences":{"gameMode":"theater"}}),
            None,
        )
        .unwrap();
    settings["pluginAssistance"] = changed;
    let next = plugin.session(id.as_str(), &settings).unwrap();
    assert_ne!(next["action"]["configurationKey"], key);
    assert_eq!(f(&next["action"]["strokeDurationMs"]), 84.);
    let group = s(&next["shotGroupKey"]);
    for (k, val) in [("a", 18.), ("b", 12.), ("c", 20.)] {
        record_mode_timing(&temp.0.to_string_lossy(), "rec", k, val).unwrap();
    }
    record_mode_timing(&temp.0.to_string_lossy(), "theater", group, -5.).unwrap();
    let game = plugin.store.game();
    assert_eq!(f(&game["modeTimingOffsets"]["rec"]), 18.);
    assert_eq!(store::starting(&game, "theater", group), Some(-5.));
    assert!(
        plugin
            .call(
                "configureFeedbackPreferences",
                &json!({"id":id,"current":settings,"preferences":{"consecutiveMissesRequired":0}}),
                None
            )
            .is_err()
    );
}
#[test]
fn controls_maintain_monotonic_recording() {
    let frames = [
        (0, 0),
        (100, -28000),
        (500, -30000),
        (612, 0),
        (680, 32000),
        (728, 0),
    ]
    .map(|(t, y)| json!({"timeMs":t,"state":{"rightY":y}}));
    let id = new_id().unwrap();
    let payload = json!({"profile":{"gamePack":{"id":"nba2k27-auto-green"},"recordings":{(&id):{"frames":frames,"channels":0x200000,"durationMs":800}}},"action":"feedback","args":{"id":id,"timingFeedback":"slightlyEarly","tempoFeedback":"slow"}});
    let result = controls::apply(&payload).unwrap();
    let rec = &result["profile"]["recordings"][&id];
    assert_eq!(rec["durationMs"], 800);
    assert_eq!(rec["frames"][3]["timeMs"], 620);
    assert_eq!(rec["frames"][4]["timeMs"], 680);
    let mut preset = payload;
    preset["args"]["id"] = Value::Null;
    preset["args"]["variant"] = json!("rhythm");
    preset["profile"]["timings"] = json!({});
    assert_eq!(
        controls::apply(&preset).unwrap()["profile"]["timings"]["Rhythm"]["downHold"],
        520
    );
}
#[test]
fn capture_trigger_and_regions() {
    let temp = Temp::new();
    let mut plugin = temp.open();
    let created = plugin
        .call("saveProfile", &json!({"profile":fake()}), None)
        .unwrap();
    let id = created["selectedId"].clone();
    assert_eq!(
        plugin
            .call(
                "referenceTriggered",
                &json!({"id":id,"input":{"buttons":16384}}),
                None
            )
            .unwrap(),
        true
    );
    let cfg =
        json!({"id":id,"settings":{"trainingCapture":{},"pluginAssistance":{"gameMode":"rec"}}});
    let prepared = plugin.call("prepareAutomaticCapture", &cfg, None).unwrap();
    let full = capture::FULL.data();
    let valid = json!({"id":id,"settings":prepared,"observation":{"identity":{"expectedTag":"Player"},"valid":true,"acquisitionComplete":true,"bodyBounds":full,"player":full,"feedback":full,"meter":full},"width":2560,"height":1440});
    let completed = plugin
        .call("completeAutomaticCapture", &valid, None)
        .unwrap();
    let regions = plugin
        .call(
            "evidenceRegions",
            &json!({"id":id,"settings":completed}),
            None,
        )
        .unwrap();
    assert_eq!(regions.as_array().unwrap().len(), 4);
    assert_eq!(regions[1]["width"], 1280);
    assert_eq!(regions[1]["height"], 720);
}
#[test]
fn menu_and_mode_identity() {
    assert_eq!(mode("theater-1v1"), Some("theater"));
    assert_eq!(mode("The Park"), Some("park-2v2"));
    assert_eq!(mode("The Theater 3v3"), Some("theater-3v3"));
    let menu = controls::menu(&[], &Value::Null, &meter::defaults(), false);
    let icons = menu["controls"][1]["options"].as_array().unwrap();
    assert_eq!(icons.len(), 17);
    assert!(
        icons
            .iter()
            .all(|v| s(&v["iconGeometry"]).starts_with("data:image/png;base64,iVBOR"))
    );
}
// Optional local comparison. The input is a read-only snapshot with C# identities.
// Mutating operations take place only in the generated temporary directory.
#[test]
#[ignore = "requires exported profile parity fixtures"]
fn compare_managed_snapshot() {
    let base = PathBuf::from(
        std::env::var_os("AUTO_GREEN_ORACLE").expect("supply an isolated fixture directory"),
    );
    let oracle: Value =
        serde_json::from_slice(&fs::read(base.join("oracle.test")).unwrap()).unwrap();
    let temp = Temp::new();
    for file in fs::read_dir(base).unwrap().flatten() {
        let path = file.path();
        if path
            .extension()
            .is_some_and(|s| s == "json" || s == "txt" || s == "config")
        {
            fs::copy(path, temp.0.join(file.file_name())).unwrap();
        }
    }
    let mut plugin = temp.open();
    let count = oracle.as_array().unwrap().len();
    assert_eq!(plugin.profiles.len(), count);
    let orig = plugin.selected.clone();
    let game = plugin.store.game();
    let mut failures = 0;
    for (j, item) in oracle.as_array().unwrap().iter().enumerate() {
        let id = s(&item["id"]);
        let cfg: Value = serde_json::from_str(s(&item["settings"])).unwrap();
        let data = plugin.session(Some(id), &cfg).unwrap();
        for (label, actual) in [
            ("fingerprint", &data["profile"]["configurationFingerprint"]),
            ("action", &data["action"]["configurationKey"]),
            ("group", &data["shotGroupKey"]),
            ("tuning", &data["tuningContextKey"]),
        ] {
            if &item[label] != actual {
                eprintln!(
                    "row {j} {label} parity mismatch. expected {} observed {actual}",
                    item[label]
                );
                failures += 1;
            }
        }
        let profile = plugin
            .call("exportProfile", &json!({"id":id}), None)
            .unwrap();
        plugin.call("saveProfile",&json!({"profile":profile,"expectedFingerprint":data["profile"]["configurationFingerprint"]}),None).unwrap();
        let reopened = temp.open().session(Some(id), &cfg).unwrap();
        assert_eq!(reopened["profile"]["id"], id);
        assert_eq!(
            reopened["profile"]["configurationFingerprint"],
            data["profile"]["configurationFingerprint"]
        );
        assert_eq!(reopened["action"], data["action"]);
        assert_eq!(
            reopened["settings"]["feedbackTimingCorrections"],
            cfg["feedbackTimingCorrections"]
        );
    }
    if let Some(id) = orig {
        plugin
            .call("selectProfile", &json!({"id":id}), None)
            .unwrap();
        assert_eq!(temp.open().selected.as_deref(), Some(id.as_str()))
    }
    assert_eq!(temp.open().store.game(), game);
    assert_eq!(failures, 0);
    println!("Matched {count} profiles across four persisted identities and save/reopen.");
}

fn person() -> Value {
    let mut keypoints = vec![json!({"x":0.5,"y":0.5,"confidence":0.9}); 17];
    for k in [15, 16] {
        keypoints[k]["y"] = json!(0.7)
    }
    json!({"bounds":{"left":0.43,"top":0.3,"width":0.14,"height":0.4},"keypoints":keypoints,"confidence":0.9})
}
#[test]
fn scene_tracks_temporary_missing_poses() {
    let mut scene = Scene::new(&json!({"ticksPerSecond":1000})).unwrap();
    let mut args = json!({"sourceWidth":1920,"sourceHeight":1080,"region":capture::FULL.data(),
 "subject":{"x":0.5,"y":0.78},"sample":{"captureTicks":1000,"people":[person()]}});
    let first = scene.call("analyze", &args, None).unwrap();
    assert_eq!(first["people"][0]["role"], 1);
    assert!(first["people"][0]["priorPose"].is_null());
    args["sample"]["people"] = json!([]);
    args["sample"]["captureTicks"] = json!(1180);
    let prior = scene.call("analyze", &args, None).unwrap();
    assert_eq!(prior["people"][0]["priorPose"], person());
    args["sample"]["captureTicks"] = json!(1220);
    let stale = scene.call("analyze", &args, None).unwrap();
    assert_eq!(stale["people"], json!([]));
    scene.call("reset", &json!({}), None).unwrap();
}
#[test]
fn automatic_tracker_rechecks_labels_and_generation() {
    let temp = Temp::new();
    let profile=checked_profile(json!({"id":new_id().unwrap(),"heightInches":78,"position":"PG","gamertag":"Player","name":"Profile"}),&Value::Null,false).unwrap();
    let settings = capture::call(
        &profile,
        &Value::Null,
        "prepareAutomaticCapture",
        &json!({"settings":{"trainingCapture":{},"pluginAssistance":{"gameMode":"rec"}}}),
    )
    .unwrap();
    let init = json!({"profile":profile,"settings":settings,"label":{"text":"Player","isLastName":false},"directory":temp.0,"ticksPerSecond":1000});
    let mut tracker = Tracker::with_evidence(&init, Default::default()).unwrap();
    let pixels = vec![0; 320 * 180 * 4];
    let frame = Frame::bgra(320, 180, 320 * 4, &pixels);
    let mut p = json!({"sequence":1,"generation":1,"width":320,"height":180,"captureTicks":1000,"people":[person()],
 "text":[{"text":"Player","confidence":0.95,"bounds":{"left":0.46,"top":0.74,"width":0.08,"height":0.02}}]});
    assert_eq!(
        tracker.call("prepareTrack", &p, None).unwrap()["readText"],
        true
    );
    assert!(capture::valid_rect(
        &tracker.call("searchRegion", &p, None).unwrap()
    ));
    assert_eq!(
        tracker.call("track", &p, Some(&frame)).unwrap()["valid"],
        false
    );
    p["sequence"] = json!(2);
    p["captureTicks"] = json!(1100);
    assert_eq!(
        tracker.call("prepareTrack", &p, None).unwrap()["readText"],
        false
    );
    p["captureTicks"] = json!(1350);
    assert_eq!(
        tracker.call("prepareTrack", &p, None).unwrap()["readText"],
        true
    );
    let confirmed = tracker.call("track", &p, Some(&frame)).unwrap();
    assert_eq!(confirmed["valid"], true);
    assert_eq!(confirmed["acquisitionComplete"], false);
    p["generation"] = json!(2);
    p["sequence"] = json!(3);
    p["captureTicks"] = json!(1351);
    assert_eq!(
        tracker.call("prepareTrack", &p, None).unwrap()["readText"],
        true
    );
    assert_eq!(
        tracker.call("track", &p, Some(&frame)).unwrap()["valid"],
        false
    );
}

#[test]
fn player_menu_reports_disabled_reason_hints_without_requiring_visual_cue() {
    let temp = Temp::new();
    let mut plugin = temp.open();
    let mut p = fake();
    p["usesShotMeter"] = json!(false);
    p["meterReleaseType"] = json!("");
    let saved = plugin
        .call("saveProfile", &json!({"profile":p}), None)
        .unwrap();
    let id = saved["selectedId"].as_str().unwrap().to_owned();

    let menu_off = plugin
        .call(
            "describePlayerMenu",
            &json!({"id":id,"settings":{},"outputArmed":false}),
            None,
        )
        .unwrap();
    let controls_off = menu_off["controls"].as_array().unwrap();
    let assist_off = controls_off.iter().find(|c| c["id"] == "assistance").unwrap();
    let tune_off = controls_off.iter().find(|c| c["id"] == "autoTune").unwrap();
    assert_eq!(assist_off["enabled"], false);
    assert!(s(&assist_off["hint"]).contains("Visibility for Shots (shot meter on)"));
    assert_eq!(tune_off["enabled"], false);
    assert!(s(&tune_off["hint"]).contains("Visibility for Shots (shot meter on)"));

    let mut on_profile = saved["profiles"][0].clone();
    on_profile["usesShotMeter"] = json!(true);
    on_profile["meterReleaseType"] = json!("");
    plugin
        .call("saveProfile", &json!({"profile":on_profile}), None)
        .unwrap();
    let menu_on = plugin
        .call(
            "describePlayerMenu",
            &json!({"id":id,"settings":{},"outputArmed":false}),
            None,
        )
        .unwrap();
    let controls_on = menu_on["controls"].as_array().unwrap();
    let assist_on = controls_on.iter().find(|c| c["id"] == "assistance").unwrap();
    let tune_on = controls_on.iter().find(|c| c["id"] == "autoTune").unwrap();
    assert_eq!(assist_on["enabled"], true);
    assert!(assist_on["hint"].is_null());
    assert_eq!(tune_on["enabled"], false);
    assert_eq!(tune_on["hint"], "Turn on Auto-assistance first.");
}
