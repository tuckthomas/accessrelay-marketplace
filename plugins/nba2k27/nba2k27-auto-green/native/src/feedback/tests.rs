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
    // A stable 11 px stop with no rise speed uses the cap-width estimate and normal step limit.
    assert_eq!(d["proposedCorrectionMs"], -8.0);
    let entry = describe(&mut session, &d, -8.0, s(&d, "message"));
    assert_eq!(entry["adjustmentMethod"], "proportional");
    assert_eq!(entry["saveOutcome"], "persisted");
    assert_eq!(entry["teamSize"], 1);
    assert_eq!(entry["feedbackEligible"], true);
    let (p, d) = measured(&mut session, 3, "early", "none", -8.0);
    assert!(d["proposedCorrectionMs"].is_null());
    let d = session.call("review", &p, None).unwrap();
    assert_eq!(d["proposedCorrectionMs"], 6.625);
    let entry = describe(&mut session, &d, 6.625, s(&d, "message"));
    assert_eq!(entry["manualReview"], true);
    assert_eq!(entry["feedbackEligible"], false);
    assert_eq!(entry["adjustmentMethod"], "manualReview");
    assert_eq!(entry["sharedDeltaMs"], 14.625);
    assert!(
        session
            .call(
                "notify",
                &json!({"id":d["id"],"applied":6.625,"status":d["message"]}),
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
        let active = if saved { -8.0 } else { 0.0 };
        let entry = describe(&mut session, &d, active, &status);
        assert_eq!(
            entry["nextTempoCorrectionMs"],
            if saved { -4.0 } else { 0.0 }
        );
        assert_eq!(entry["nextCorrectionMs"], active);
        assert_eq!(
            entry["saveOutcome"],
            if saved { "saveFailed" } else { "rejected" }
        );
        if saved {
            let mut p = sample(3, "excellent", "excellent", active);
            p["settings"]["feedbackTimingCorrections"]["key"] = json!(0.0);
            p["settings"]["tempoCorrectionMs"] = json!(-4.0);
            p["receipt"]["tempoCorrectionMs"] = json!(-4.0);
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
fn excellent_has_no_timing_direction_even_after_two_short_finishes() {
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
        assert!(d["proposedCorrectionMs"].is_null());
        let review = session.call("review", &p, None).unwrap();
        assert!(review["proposedCorrectionMs"].is_null());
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
    assert_eq!(d["proposedCorrectionMs"], -8.0);
    assert_eq!(timing(&session.shared)["backupAnchorMs"], 492.0);
    assert_eq!(timing(&session.shared)["backupMidMs"], 172.0);
    assert_eq!(timing(&session.shared)["backupEarlyMs"], 252.0);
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

fn one_miss() -> Feedback {
    let mut session = setup();
    session.init["meter"]["consecutiveMissesRequired"] = json!(1);
    session
}

fn evaluate_finish(session: &mut Feedback, p: &Value, mut finish: Value) -> Value {
    let receipt = &p["receipt"];
    finish["anchor"] = receipt["anchorTimestamp"].clone();
    publish(
        &session.shared,
        1,
        i(receipt, "shotToken"),
        json!({"opening":{"visibleGreen":true},"finish":finish}),
    );
    session.call("evaluate", p, None).unwrap()
}

#[test]
fn theater_fast_early_replays_use_the_settled_gap_after_one_frame_of_contact() {
    // Four previously rejected Theater receipts. Each starts at its recorded
    // settings so one simulated correction cannot invalidate the next input.
    for (id, cap, strip, closest, stop, speed, samples, jitter, tempo_jitter, expected) in [
        (
            10,
            "unresolved",
            "reversed",
            0.0,
            5.804975,
            0.315525,
            35,
            -0.13375,
            0.21918,
            13.75,
        ),
        (
            12, "reversed", "reversed", 0.5, 7.0, 0.395363, 18, 0.19035, -0.11852, 13.375,
        ),
        (
            13,
            "reversed",
            "unresolved",
            0.65158,
            7.0,
            0.379617,
            20,
            0.10615,
            -0.15397,
            13.875,
        ),
        (
            15, "reversed", "reversed", 0.5, 6.292285, 0.448430, 18, -0.47455, 0.26337, 10.125,
        ),
    ] {
        let mut session = one_miss();
        let current = -51.59375;
        let mut p = sample(id, "early", "fast", current);
        p["result"]["coverage"] = json!("Wide Open");
        p["settings"]["tempoCorrectionMs"] = json!(6);
        p["receipt"]["tempoCorrectionMs"] = json!(6);
        p["receipt"]["appliedTimingJitterMs"] = json!(jitter);
        p["receipt"]["appliedTempoJitterMs"] = json!(tempo_jitter);
        let d = evaluate_finish(
            &mut session,
            &p,
            json!({
                "position":cap,"closestPx":closest,"stoppedPx":stop,"capWidthPx":17.5,
                "samples":samples,"fillSpeedPxPerMs":speed,"capContactSamples":1,
                "settledCapContacts":0,"capRetreat":id!=10,"lastWhiteLinePx":7,
                "fill":{"position":strip,"reliable":strip!="unresolved","visibleSamples":14,
                "peakGapPx":if id==12{1}else{0},"settledGapPx":7,"retreatPx":if id==12{6}else{7}}
            }),
        );
        let applied = current + expected;
        assert_eq!(d["proposedCorrectionMs"], applied, "{d}");
        assert_eq!(d["proposedTempoCorrectionMs"], 10.0, "{d}");
        let entry = describe(&mut session, &d, applied, s(&d, "message"));
        assert_eq!(entry["effectiveTiming"], "early");
        assert_eq!(entry["feedbackEligible"], true);
        assert_eq!(entry["adjustmentMethod"], "travel");
        assert_eq!(entry["fillErrorPx"], stop);
        assert!((n(&entry, "fillTravelMs") - stop / speed).abs() < 1e-6);
        assert_eq!(entry["adjustedTempo"], true);
        assert_eq!(entry["meterFinish"], "short");
        assert_eq!(entry["ribbonFinish"], cap);
        let notice = session
            .call(
                "notify",
                &json!({"id":d["id"],"applied":applied,"status":d["message"]}),
                None,
            )
            .unwrap();
        let message = notice.as_str().unwrap();
        assert!(
            message.contains("later") && message.contains("Tempo") && !message.contains("disagree"),
            "{message}"
        );
        let review = session.call("review", &p, None).unwrap();
        assert_eq!(
            review["proposedCorrectionMs"],
            current + timing::rounded(stop / speed + jitter)
        );
        println!(
            "Theater {id}: {stop:.2} px at {speed:.3} px/ms, timing +{expected} ms, tempo +4 ms"
        );
    }
}

#[test]
fn half_fill_scales_with_rise_speed_and_survives_prior_excellents() {
    let run = |gap: f64, speed: Option<f64>| {
        let mut session = one_miss();
        for id in 1..=2 {
            let p = sample(id, "excellent", "none", 0.0);
            evaluate_finish(
                &mut session,
                &p,
                json!({"position":"top","closestPx":0,"stoppedPx":0,
                "capWidthPx":17.5,"samples":17,"settledCapContacts":5}),
            );
        }
        let p = sample(3, "early", "fast", 0.0);
        let d = evaluate_finish(
            &mut session,
            &p,
            json!({"position":"short","closestPx":gap,
            "stoppedPx":gap,"capWidthPx":17.5,"samples":18,"fillSpeedPxPerMs":speed,
            "strokeShell":{"rim":614,"foot":785}}),
        );
        let delta = n(&d, "proposedCorrectionMs");
        assert_eq!(d["proposedTempoCorrectionMs"], 4.0, "{d}");
        let e = describe(&mut session, &d, delta, s(&d, "message"));
        assert_eq!(e["fillErrorPx"], gap);
        if let Some(v) = speed {
            assert!((n(&e, "fillTravelMs") - gap / v).abs() < 1e-6);
        }
        println!("{gap} px at {speed:?} px/ms: +{delta} ms");
        delta
    };
    let small = run(5.0, Some(0.4));
    let medium = run(35.0, Some(0.4));
    let half = run(85.5, Some(0.4));
    let faster = run(85.5, Some(0.8));
    let no_speed = run(85.5, None);
    assert!(small > 0.0 && small < medium && medium < half && half > 40.0 && half <= 100.0);
    assert!(faster > small && faster < half && no_speed > small);
}

#[test]
fn opposing_grades_unclear_scans_and_missing_meter_cannot_choose_the_sign() {
    for (grade, tempo, sign) in [
        ("early", "slow", 1.0),
        ("late", "fast", -1.0),
        ("slightlyEarly", "slightlySlow", 1.0),
        ("slightlyLate", "slightlyFast", -1.0),
    ] {
        for finish in [
            json!({}),
            json!({"position":"top","samples":15,"closestPx":0,"stoppedPx":0,"capWidthPx":18}),
            json!({"position":"short","samples":18,"closestPx":8,"stoppedPx":8,"capWidthPx":18,
                "fillSpeedPxPerMs":0.35,"fill":{"reliable":true,"position":"reversed","settledGapPx":15,"peakGapPx":0,"visibleSamples":12}}),
        ] {
            let mut session = one_miss();
            let p = sample(1, grade, tempo, 0.0);
            let d = evaluate_finish(&mut session, &p, finish);
            let magnitude = sign * n(&d, "proposedCorrectionMs");
            assert!(magnitude > 0.0 && magnitude <= 4.0, "{d}");
            assert!(sign * n(&d, "proposedTempoCorrectionMs") < 0.0, "{d}");
            let review = session.call("review", &p, None).unwrap();
            assert_eq!(review["proposedCorrectionMs"], d["proposedCorrectionMs"]);
        }
    }
}

#[test]
fn tempo_streak_survives_different_timing_grades_and_unclear_finishes() {
    let mut session = setup();
    let p = sample(1, "early", "fast", 0.0);
    let d = session.call("evaluate", &p, None).unwrap();
    assert!(d["proposedTempoCorrectionMs"].is_null());
    let p = sample(2, "excellent", "fast", 0.0);
    let d = evaluate_finish(
        &mut session,
        &p,
        json!({"position":"unresolved","samples":15,"closestPx":0,"stoppedPx":6,"capWidthPx":18}),
    );
    assert_eq!(d["proposedTempoCorrectionMs"], 4.0, "{d}");
    assert!(d["proposedCorrectionMs"].is_null());
    let notice = session
        .call(
            "notify",
            &json!({"id":d["id"],"applied":0.0,"status":d["message"]}),
            None,
        )
        .unwrap();
    assert!(notice.as_str().unwrap().contains("Tempo"));
    let duplicate = session.call("evaluate", &p, None).unwrap();
    assert!(duplicate["proposedTempoCorrectionMs"].is_null());
}

#[test]
fn late_short_and_early_reversal_still_count_toward_confirmation() {
    for (grade, shape, sign) in [("late", "short", -1.0), ("early", "reversed", 1.0)] {
        let mut session = setup();
        for id in 1..=2 {
            let p = sample(id, grade, "slow", 0.0);
            let d = evaluate_finish(
                &mut session,
                &p,
                json!({"position":shape,"samples":16,
                "closestPx":if shape=="short"{7}else{0},"stoppedPx":7,"capWidthPx":18,"fillSpeedPxPerMs":0.5}),
            );
            if id == 1 {
                assert!(d["proposedCorrectionMs"].is_null());
            } else {
                assert_eq!(d["proposedCorrectionMs"], sign * 10.5, "{d}");
                assert_eq!(d["proposedTempoCorrectionMs"], -4.0);
            }
        }
    }
}

#[test]
fn equal_end_positions_and_rise_speeds_ignore_the_entire_previous_path() {
    for (grade, sign) in [("early", 1.0), ("late", -1.0)] {
        for stop in [7.0, 85.5] {
            let mut reference = None;
            for (shape, closest, contacts, fall) in [
                ("short", stop, 0, 0.0),
                ("reversed", 0.0, 1, 0.35),
                ("unresolved", 2.0, 5, 2.0),
                ("reversed", 0.5, 9, 0.9),
            ] {
                let mut session = one_miss();
                let p = sample(1, grade, "fast", 0.0);
                let d = evaluate_finish(
                    &mut session,
                    &p,
                    json!({"position":shape,
                    "closestPx":closest,"stoppedPx":stop,"capWidthPx":17.5,"samples":18,
                    "capContactSamples":contacts,"capRetreat":contacts>0,
                    "retractionSpeedPxPerMs":fall,"fillSpeedPxPerMs":0.5,
                    "fill":{"reliable":true,"position":"short","peakGapPx":closest,
                        "settledGapPx":stop,"visibleSamples":12}}),
                );
                let delta = n(&d, "proposedCorrectionMs");
                let e = describe(&mut session, &d, delta, s(&d, "message"));
                assert_eq!(e["fillErrorPx"], stop);
                assert_eq!(e["fillTravelMs"], stop / 0.5);
                assert_eq!(e["adjustmentSpeedSource"], "endpoint");
                assert_eq!(delta, *reference.get_or_insert(delta));
                assert!(delta * sign > if stop > 80.0 { 40.0 } else { 4.0 });
                assert_eq!(d["proposedTempoCorrectionMs"], 4.0);
            }
        }
    }
}

#[test]
fn live_policy_rejects_wrong_identity_and_repeated_or_orphaned_receipts() {
    use crate::live_v3 as v;
    let mut f = setup();
    let mut cfg = f.init.clone();
    cfg["id"] = json!("current");
    cfg["engine"] = json!({"runId":"r","profileId":"another","actionKey":"key"});
    assert!(LivePolicy::new(&cfg).is_err());
    cfg["engine"]["profileId"] = cfg["id"].clone();
    let mut policy = LivePolicy::new(&cfg).unwrap();
    let mut q = v::PolicyInput {
        op: v::GRADE_SEARCH,
        sequence: 1,
        generation: 1,
        capture: 500,
        ..Default::default()
    };
    let mut r = v::PolicyResult::default();
    assert!(
        policy
            .dispatch(&mut f, &q, &[], &[], &mut r, &mut [])
            .is_ok()
    );
    assert!(r.flags & v::GRADING != 0 && r.region.valid());
    assert_eq!(
        policy.dispatch(&mut f, &q, &[], &[], &mut r, &mut []),
        Err(v::STALE)
    );
    q.sequence = 2;
    q.op = v::REVIEW;
    q.completed = 300;
    q.token = 1;
    assert_eq!(
        policy.dispatch(&mut f, &q, &[], &[], &mut r, &mut []),
        Err(v::STALE)
    );
    q.sequence = 3;
    q.op = v::EVALUATE;
    q.flags = v::COMPLETED | v::RECOGNIZED;
    assert_eq!(
        policy.dispatch(&mut f, &q, &[], &[], &mut r, &mut []),
        Err(v::STALE)
    );
    q.sequence = 4;
    q.op = v::COMMIT;
    q.decision = 1;
    assert_eq!(
        policy.dispatch(&mut f, &q, &[], &[], &mut r, &mut []),
        Err(v::STALE)
    );
}

#[test]
fn live_preferences_match_run_profile_and_action() {
    use crate::live_v3 as v;
    let mut f = setup();
    let mut cfg = f.init.clone();
    cfg["id"] = json!("A");
    cfg["engine"] = json!({"runId":"session","profileId":"A","actionKey":"release"});
    let mut policy = LivePolicy::new(&cfg).unwrap();
    let mut update = json!({"runId":"old","profileId":"A","actionKey":"release",
        "pluginAssistance":{"autoOcrTiming":false,"consecutiveMissesRequired":4}});
    let mut q = v::PolicyInput {
        op: v::GRADE_CHANGE,
        generation: 8,
        sequence: 1,
        capture: 900,
        ..Default::default()
    };
    let mut r = v::PolicyResult::default();
    assert_eq!(
        policy.dispatch(
            &mut f,
            &q,
            &serde_json::to_vec(&update).unwrap(),
            &[],
            &mut r,
            &mut []
        ),
        Err(v::STALE)
    );
    assert_eq!(f.init["meter"]["autoOcrTiming"], true);
    update["runId"] = json!("session");
    q.sequence += 1;
    let bytes = serde_json::to_vec(&update).unwrap();
    q.preferences = v::Span::of(&bytes);
    assert!(unsafe { q.view() }.is_ok());
    policy
        .dispatch(&mut f, &q, &bytes, &[], &mut r, &mut [])
        .unwrap();
    assert_eq!(f.init["meter"]["autoOcrTiming"], false);
    assert_eq!(f.init["meter"]["consecutiveMissesRequired"], 4);
    q.op = v::GRADE_READ;
    assert!(unsafe { q.view() }.is_err());
}
