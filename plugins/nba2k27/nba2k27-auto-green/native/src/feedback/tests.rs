use super::*;
fn setup() -> Feedback {
    Feedback::new(&json!({"profile":{},"modeId":"theater","settings":{"pluginAssistance":{"inputMode":"rhythm"}},
        "meter":{"autoOcrTiming":true,"consecutiveMissesRequired":2,"shotMeterGraphic":"Curve"},
        "context":{"ticksPerSecond":10000000}}),Evidence::default()).unwrap()
}
fn sample(id: i64, timing: &str, tempo: &str, current: f64) -> Value {
    let ticks = id * 20_000_000;
    json!({"current":true,"assignedTrigger":true,"currentCorrectionMs":current,"captureTicks":ticks+10_000_000,
        "result":{"timing":timing,"tempo":tempo,"shotType":"rhythm","distance":"25'0","rawText":"RHYTHM TIMING"},
        "settings":{"tempoCorrectionMs":0,"pluginAssistance":{"inputMode":"rhythm"},"maximumLatenessMs":5.0,"correctionMs":0.0,
            "feedbackTimingCorrections":{"key":current}},
        "receipt":{"id":id,"sessionGeneration":1,"shotToken":id,"configurationKey":"key","runId":"run","outcome":0,
            "correctionMs":current,"tempoCorrectionMs":0,"eligibleForFeedback":true,"anchorLatenessMs":0.0,
            "streamTelemetry":{"canAdapt":true},"triggerSample":{"timestamp":ticks-5_000_000},
            "startedTimestamp":ticks,"actualStartedTimestamp":ticks,"anchorTimestamp":ticks+460_000,"actualAnchorTimestamp":ticks+460_000,
            "completedTimestamp":ticks+650_000}})
}
fn measured(
    session: &mut Feedback,
    id: i64,
    grade: &str,
    tempo: &str,
    current: f64,
) -> (Value, Value) {
    let p = sample(id, grade, tempo, current);
    let late = grade == "late";
    publish(
        &session.shared,
        1,
        id,
        json!({"finish":{"anchor":p["receipt"]["anchorTimestamp"],"position":if late{"reversed"}else{"short"},
        "closestPx":if late{0}else{11},"stoppedPx":11,"capWidthPx":18,"samples":25}}),
    );
    let d = session.call("evaluate", &p, None).unwrap();
    (p, d)
}
fn describe(session: &mut Feedback, d: &Value, applied: f64, status: &str) -> Value {
    session
        .call(
            "describe",
            &json!({"id":d["id"],"applied":applied,"status":status}),
            None,
        )
        .unwrap()
}
#[test]
fn history_examples_hold_apply_review() {
    let mut session = setup();
    let (_, d) = measured(&mut session, 1, "late", "none", 0.0);
    assert!(d["proposedCorrectionMs"].is_null());
    let entry = describe(&mut session, &d, 0.0, s(&d, "message"));
    assert_eq!(entry["adjustmentMethod"], "pending");
    assert_eq!(entry["normalTiming"]["pendingCount"], 1);
    let (_, d) = measured(&mut session, 2, "late", "none", 0.0);
    assert_eq!(d["proposedCorrectionMs"], -4.0);
    let entry = describe(&mut session, &d, -4.0, s(&d, "message"));
    assert_eq!(entry["adjustmentMethod"], "grade");
    assert_eq!(entry["saveOutcome"], "persisted");
    assert_eq!(entry["teamSize"], 1);
    assert_eq!(entry["feedbackEligible"], true);
    let (p, d) = measured(&mut session, 3, "early", "none", -4.0);
    assert!(d["proposedCorrectionMs"].is_null());
    let d = session.call("review", &p, None).unwrap();
    assert_eq!(d["proposedCorrectionMs"], 10.625);
    let entry = describe(&mut session, &d, 10.625, s(&d, "message"));
    assert_eq!(entry["manualReview"], true);
    assert_eq!(entry["feedbackEligible"], false);
    assert_eq!(entry["adjustmentMethod"], "manualReview");
    assert_eq!(entry["sharedDeltaMs"], 14.625);
    assert!(
        session
            .call(
                "notify",
                &json!({"id":d["id"],"applied":10.625,"status":d["message"]}),
                None
            )
            .unwrap()
            .is_null()
    );
}
#[test]
fn rejected_and_session_only_corrections_record_host_outcome() {
    for saved in [false, true] {
        let mut session = setup();
        measured(&mut session, 1, "late", "slow", 0.0);
        let (_, d) = measured(&mut session, 2, "late", "slow", 0.0);
        assert_eq!(d["proposedTempoCorrectionMs"], -4.0);
        let status = if saved {
            format!("{} Saving failed.", s(&d, "message"))
        } else {
            "Rejected.".into()
        };
        let active = if saved { -4.0 } else { 0.0 };
        let entry = describe(&mut session, &d, active, &status);
        assert_eq!(entry["nextTempoCorrectionMs"], active);
        assert_eq!(entry["nextCorrectionMs"], active);
        assert_eq!(
            entry["saveOutcome"],
            if saved { "saveFailed" } else { "rejected" }
        );
        if saved {
            let mut p = sample(3, "excellent", "excellent", active);
            p["settings"]["feedbackTimingCorrections"]["key"] = json!(0.0);
            p["settings"]["tempoCorrectionMs"] = json!(active);
            p["receipt"]["tempoCorrectionMs"] = json!(active);
            let retry = session.call("evaluate", &p, None).unwrap();
            assert_eq!(retry["proposedCorrectionMs"], active);
            let entry = describe(&mut session, &retry, active, s(&retry, "message"));
            assert_eq!(entry["adjusted"], false);
            assert_eq!(entry["saveOutcome"], "persisted");
        }
    }
}
#[test]
fn recovered_video_gap_is_historical_exclusion_not_a_release_failure() {
    let mut session = setup();
    let mut p = sample(1, "excellent", "excellent", 0.0);
    p["receipt"]["streamTelemetry"] = json!({"canAdapt":false,"videoGap":{"startedTimestamp":11_560_000,"recoveredTimestamp":13_100_000}});
    let d = session.call("evaluate", &p, None).unwrap();
    assert_eq!(
        d["message"],
        "Auto-Tune skipped this result. A 154 ms video gap ended 190 ms before the trigger."
    );
    let entry = describe(&mut session, &d, 0.0, s(&d, "message"));
    assert_eq!(entry["feedbackEligible"], false);
    assert_eq!(entry["outcome"], "completed");
    assert_eq!(entry["timing"], "excellent");
    assert!(entry["cancellationReason"].is_null());
    let blocked = session.call("evaluate", &p, None).unwrap();
    assert!(s(&blocked, "message").contains("Duplicate"));
}
#[test]
fn grading_rejects_contradictions_and_requires_fresh_banner() {
    let mut session = setup();
    let crop = session.call("search", &json!({}), None).unwrap();
    let mut p = json!({"crop":crop,"lastClearTicks":1,"captureTicks":2,"regions":[
        {"text":"RHYTHM TIMING Slightly Early Tempo Excellent","confidence":0.95,"bounds":{"left":0.2,"top":0.2,"width":0.6,"height":0.1}},
        {"text":"Wide Open DISTANCE 26'1","confidence":0.97,"bounds":{"left":0.3,"top":0.31,"width":0.4,"height":0.1}}
    ]});
    assert!(session.call("observe", &p, None).unwrap()["result"].is_null());
    p["captureTicks"] = json!(3);
    let read = session.call("observe", &p, None).unwrap();
    assert_eq!(read["startedAt"], 2);
    assert_eq!(read["result"]["timing"], "slightlyEarly");
    assert_eq!(read["result"]["tempo"], "excellent");
    assert_eq!(read["result"]["distance"], "26'1");
    assert_eq!(read["result"]["coverage"], "Wide Open");
    for tick in 4..6 {
        p["captureTicks"] = json!(tick);
        assert!(session.call("observe", &p, None).unwrap()["result"].is_null());
    }
    p["regions"][0]["text"] = json!("TIMING EARLY LATE");
    for tick in 6..9 {
        p["captureTicks"] = json!(tick);
        let read = session.call("observe", &p, None).unwrap();
        assert!(read["result"].is_null() && read["heading"].is_null());
    }
}
#[test]
fn venue_identification_requires_one_unambiguous_size() {
    let mut session = setup();
    let crop = session
        .call("envSearch", &json!({"ticks":1}), None)
        .unwrap();
    for (line, expected) in [
        ("The Theater", None),
        ("The Theater 2v2", Some("theater-2v2")),
        ("THE THEATRE 3 V 3 2VS2", None),
        ("Proving Grounds 1 ON 1", Some("proving-grounds")),
        ("THE REC", Some("rec")),
        ("PARK 3V3", None),
        ("PARK 2VS2 14", Some("park-2v2")),
    ] {
        let p = json!({"crop":crop,"ticks":2,"text":[{"text":line,"bounds":{"left":0.15,"top":0.2,"width":0.1,"height":0.15}}]});
        let got = session.call("envObserve", &p, None).unwrap();
        assert_eq!(got["optionId"].as_str(), expected, "{line}");
    }
}
#[test]
fn multiple_short_excellents_trim_only_when_visible() {
    let mut session = setup();
    for id in 1..=2 {
        let p = sample(id, "excellent", "excellent", 0.0);
        publish(
            &session.shared,
            1,
            id,
            json!({"opening":{"visibleGreen":true},"finish":{"anchor":p["receipt"]["anchorTimestamp"],
            "position":"short","closestPx":6,"stoppedPx":6,"capWidthPx":18,"samples":25,"fillSpeedPxPerMs":1.0}}),
        );
        let d = session.call("evaluate", &p, None).unwrap();
        if id == 1 {
            assert!(d["proposedCorrectionMs"].is_null());
        } else {
            assert_eq!(d["proposedCorrectionMs"], 1.75);
        }
    }
}
#[test]
fn verified_backup_reference_uses_generation_and_anchor() {
    let mut session = setup();
    let p = sample(1, "excellent", "excellent", 0.0);
    publish(
        &session.shared,
        1,
        1,
        json!({"finish":{"anchor":p["receipt"]["anchorTimestamp"],
        "position":"top","closestPx":0,"stoppedPx":0,"capWidthPx":18,"samples":25,"landmark":19_000_000,"earlyLandmark":18_000_000}}),
    );
    session.call("evaluate", &p, None).unwrap();
    let saved = timing(&session.shared);
    assert_eq!(saved["backupAnchorMs"], 546.0);
    assert_eq!(saved["backupMidMs"], 146.0);
    assert_eq!(saved["backupEarlyMs"], 246.0);
    assert_eq!(saved["confirmedToken"], 1);
    assert_eq!(saved["backupGeneration"], 1);
}
#[test]
fn profile_limits_pending_and_locked() {
    let mut session = setup();
    session.init["meter"]["policy"] =
        json!({"limits":true,"stepMs":1.5,"sessionMs":5.0,"profileMs":8.0});
    measured(&mut session, 1, "late", "none", 0.0);
    let (_, d) = measured(&mut session, 2, "late", "none", 0.0);
    assert_eq!(d["proposedCorrectionMs"], -1.5);
    session.init["meter"]["policy"]["locked"] = json!(true);
    let (_, d) = measured(&mut session, 3, "late", "none", -1.5);
    assert!(d["proposedCorrectionMs"].is_null());
    assert!(s(&d, "message").contains("Auto-tuning is off"));
}

#[test]
fn rollback_requires_two_groups_of_ten_clean_shots() {
    let mut session = setup();
    session.init["meter"]["policy"] = json!({"rollback":true});
    for id in 1..=20 {
        let p = sample(
            id,
            if id <= 10 { "excellent" } else { "late" },
            "none",
            if id <= 10 { 2.0 } else { 7.0 },
        );
        let d = session.call("evaluate", &p, None).unwrap();
        if id == 20 {
            assert_eq!(d["proposedCorrectionMs"], 2.0);
            assert_eq!(d["proposedTempoCorrectionMs"], 0.0);
            let e = describe(&mut session, &d, 2.0, s(&d, "message"));
            assert_eq!(e["adjustmentMethod"], "rollback");
        }
    }
}
#[test]
fn live_tuning_change_discards_inflight_grade_and_keeps_pose_options() {
    let mut session = setup();
    session.call("change",&json!({"settings":{"pluginAssistance":{"consecutiveMissesRequired":1,"poseDetection":false}},"ticks":16_000_000}),None).unwrap();
    let (_, d) = measured(&mut session, 1, "late", "none", 0.0);
    assert!(d["proposedCorrectionMs"].is_null());
    assert!(s(&d, "message").contains("before the tuning setting changed"));
    let (_, d) = measured(&mut session, 2, "late", "none", 0.0);
    assert!(n(&d, "proposedCorrectionMs") < 0.0);
    assert_eq!(
        timing(&session.shared)["poseOptions"],
        json!({"enabled":false,"meterSearch":false,"shotGrouping":false})
    );
}
#[test]
fn accepted_correction_only_shifts_own_reference_once() {
    let mut session = setup();
    patch_timing(
        &session.shared,
        json!({"backupGeneration":1,"backupKey":"key","backupAnchorMs":500.0,"backupMidMs":180.0,"backupEarlyMs":260.0,"backupCorrectionMs":0.0}),
    );
    measured(&mut session, 1, "late", "none", 0.0);
    let (_, d) = measured(&mut session, 2, "late", "none", 0.0);
    for _ in 0..2 {
        session
            .call("accept", &json!({"id":d["id"]}), None)
            .unwrap();
    }
    assert_eq!(timing(&session.shared)["backupAnchorMs"], 496.0);
    assert_eq!(timing(&session.shared)["backupMidMs"], 176.0);
    assert_eq!(timing(&session.shared)["backupEarlyMs"], 256.0);
}
#[test]
fn one_ocr_hit_does_not_replace_player_identity() {
    let store = Evidence::default();
    let init = json!({"label":{"text":"TEST","isLastName":false}});
    let mut tracker = Tracker::default();
    let mut pixels = vec![30; 640 * 360 * 4];
    for x in 0..80 {
        for y in 0..19 {
            if x % 20 < 4 || y < 4 || y >= 15 {
                let offset = ((240 + y) * 640 + 280 + x) * 4;
                pixels[offset..offset + 3].fill(220);
            }
        }
    }
    let regions = [
        json!({"text":"TEST","confidence":0.91,"bounds":{"left":280.0/640.0,"top":240.0/360.0,"width":80.0/640.0,"height":19.0/360.0}}),
    ];
    let f = Frame::bgra(640, 360, 2560, &pixels);
    assert!(!tracker.observe_text(&init, &store, &f, &regions));
    assert!(tracker.observe_text(&init, &store, &f, &regions));
    let bars = [(0.5, 0.63), (0.9, 0.25)];
    let mut bar = None;
    for j in 0..500 {
        bar = tracker.locate(&store, &f, &bars, j * 100_000, false);
        if tracker.matched().is_some() {
            break;
        }
        std::thread::sleep(std::time::Duration::from_millis(2));
    }
    assert_eq!(bar, Some(bars[0]));
    assert!(
        tracker
            .matched()
            .is_some_and(|(_, _, _, _, score)| score >= 0.55)
    );
}
