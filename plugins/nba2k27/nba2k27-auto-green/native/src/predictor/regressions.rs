use super::*;
#[test]
fn remaining_meter_budget_applies_stream_component_once() {
    let threshold = meter_budget(12., 9.6);
    assert!((threshold - 7.2).abs() < 1e-10);
    assert!(10.77 > threshold);
    assert!(11.88 > meter_budget(12., 2.5));
    assert_eq!(meter_budget(12., 14.), 0.);
    assert_eq!(meter_budget(12., 0.), 12.);
}
#[test]
fn physical_mask_precedes_hold_timestamp() {
    let mut c = json!({"physical":{"buttons":16384,"leftTrigger":29,"rightTrigger":30},"assignedTriggerMask":65536,"heldPaddles":2,"shotToken":42,"holdStartedTimestamp":1});
    assert!(!motion::held(&c, false, true, 0));
    assert!(motion::held(&c, true, true, 0));
    for mask in [0x4000, 0x20000, 0x80000] {
        c["assignedTriggerMask"] = json!(mask);
        assert!(motion::held(&c, false, true, 0));
    }
    c["heldPaddles"] = json!(0);
    assert!(!motion::held(&c, false, true, 0));
    c["virtualTriggerHeld"] = json!(true);
    assert!(motion::held(&c, false, true, 0));
    assert!(motion::held(&c, false, false, 0x4000));
    assert!(!motion::held(&c, false, false, 0x1000));
}
#[test]
fn quick_stop_requires_sustained_travel_before_zero() {
    let mut p = json!({"timestamp":100,"movementHistory":[
       {"timestamp":34,"composedLeftX":30000,"composedRightTrigger":190},
       {"timestamp":57,"composedLeftX":30000,"composedRightTrigger":190},
       {"timestamp":78},{"timestamp":100}
    ]});
    let stop = motion::read(&p, false, 1.);
    assert_eq!(stop["quickStop"], true);
    assert_eq!(stop["sprintReleaseMs"], 43.);
    assert_eq!(motion::read(&p, true, 1.)["quickStop"], false);
    p["movementHistory"][0]["timestamp"] = json!(12);
    let out = motion::read(&p, false, 1.);
    assert_eq!(out["quickStop"], false);
    assert!(out["sprintReleaseMs"].is_null());
    p["timestamp"] = json!(101);
    assert!(motion::read(&p, false, 1.).is_null());
}
#[test]
fn agreeing_pan_patches_only_when_camera_moved() {
    let (w, h) = (640, 360);
    let mut frame = vec![0u8; w * h * 4];
    let mut state = 1u32;
    for px in frame.chunks_exact_mut(4) {
        state = state.wrapping_mul(1664525).wrapping_add(1013904223);
        px.fill((state >> 24) as u8);
    }
    let mut moved = vec![0u8; w * h * 4];
    for y in 0..h - 4 {
        moved[4 * ((y + 4) * w + 12)..4 * ((y + 5) * w)]
            .copy_from_slice(&frame[4 * y * w..4 * ((y + 1) * w - 12)]);
    }
    let c = Color::new(&Value::Null);
    let mut pan = motion::Pan::default();
    let frame = Frame::bgra(w, h, w * 4, &frame);
    let src = Image::new(&frame, c);
    pan.capture(&src, Rect::new(289., 110., 351., 250.));
    assert_eq!(pan.displacement(&src), None);
    let shifted = Frame::bgra(w, h, w * 4, &moved);
    assert_eq!(pan.displacement(&Image::new(&shifted, c)), Some((12., 4.)));
}
#[test]
fn shoulders_hide_the_edge_until_both_sides_are_visible() {
    let mut rows = [0u8; 65];
    rows[14..].fill(1);
    rows[10..13].fill(2);
    let hidden = trace::edge(&rows, 20.);
    assert!(hidden.masked && hidden.gap.is_none());
    rows[5..10].fill(1);
    assert_eq!(trace::edge(&rows, 20.).gap, Some(5.));
    rows[5..10].fill(0);
    rows[8] = 1;
    assert!(trace::edge(&rows, 20.).masked);
}
#[test]
fn masked_neighbor_cannot_bracket_turn() {
    for hidden in [true, false] {
        let mut trace = trace::Trace::default();
        for (j, gap) in [14., 8., 3., 0., 0., 4., 7., 7., 7., 7., 7.]
            .into_iter()
            .enumerate()
        {
            let mut rows = [1u8; 65];
            rows[..gap as usize].fill(0);
            if hidden && j == 5 {
                rows[..4].fill(2);
            }
            trace.observe(
                16. * j as f64,
                Some(gap),
                trace::edge(&rows, 20.),
                None,
                20.,
            );
        }
        let fill = trace.measure(160., 20., 0., 48., 7.);
        let turn = trace.turn(20., 0., 7., "reversed", &fill, true);
        if hidden {
            assert!(turn.is_none());
            assert_eq!(fill["maskedSamples"], 1);
        } else {
            let turn = turn.unwrap();
            assert_eq!(turn["method"], "plateau");
            assert_eq!(turn["reliable"], true);
            assert_eq!(turn["peakFromAnchorMs"], 40.);
            assert_eq!(turn["reversalFromAnchorMs"], 72.);
        }
    }
}
#[test]
fn short_target_needs_two_confirmed_sweeps() {
    let mut sweeps = sweeps::Sweeps::default();
    let mut meter = Meter {
        score: 0.95,
        span: 180.,
        height: 180.,
        ..Default::default()
    };
    for token in 1..=3 {
        sweeps.begin();
        for j in 0..=20 {
            meter.progress = 0.75 * j as f64 / 20.;
            let estimate = sweeps.observe(25. * j as f64, meter, 0.75, 1, token);
            if token < 3 {
                assert!(estimate.is_none());
            }
            if token == 3 && j == 14 {
                let e = estimate.unwrap();
                assert!((e.tau - 150.).abs() < 0.1);
                assert!(e.uncertainty > 0.);
            }
        }
        sweeps.confirm(&json!({"confirmedGeneration":1,"confirmedToken":token}));
    }
}

#[test]
fn half_filled_curve_reads_the_full_rail_beyond_the_tip_scan() {
    // 171 px Curve at 1440p. Rise by 7 px per 16 ms frame, then stop
    // halfway up. No synthetic finish or forecast is fed to the scanner.
    let (w, h) = (2560, 1440);
    let mut frame_bytes = vec![30u8; 4 * w * h];
    let mut scanner = endpoint::Endpoint::default();
    let mut result = None;
    for frame in 0..32 {
        let gap = 85.5 + 7.0 * (6 - frame).max(0) as f64;
        for y in 595..805 {
            for x in 1210..1300 {
                let dx = x as f64 - 1158.0;
                let dy = y as f64 - 691.25;
                let radius = dx.hypot(dy);
                let t = 79.25 + 122.0 * dy / radius;
                let q = (radius - 122.0).abs();
                let color = if !(0.0..=171.0).contains(&t) || q > 10.5 {
                    [30; 3]
                } else if t < 12.0 {
                    [45, 205, 70]
                } else if q >= 9.0 {
                    [125; 3]
                } else if q < 3.8 && t >= gap {
                    [190; 3]
                } else {
                    [99; 3]
                };
                let offset = 4 * (y * w + x);
                frame_bytes[offset..offset + 3].copy_from_slice(&color);
            }
        }
        let buf = Frame::bgra(w, h, w * 4, &frame_bytes);
        let image = Image::new(&buf, Color::new(&Value::Null));
        if frame == 0 {
            let meter =
                shell::refine(&image, 1252.0, 783.0 - 0.96 * image.height(), 1.0, 1.0).unwrap();
            scanner.start(1, 1, 1000, meter, &[], [0; 3]);
        }
        if let Some(f) = scanner.tick(&image, 1000 + 16 * frame, 1.0, None) {
            result = Some(f);
            break;
        }
    }
    let finish = result.expect("no settled meter");
    assert_eq!(finish["position"], "short", "{finish}");
    assert!(
        (num(&finish, "stoppedPx", 0.0) - 85.5).abs() < 1.5,
        "{finish}"
    );
    assert!(
        (num(&finish, "fillSpeedPxPerMs", 0.0) - 7.0 / 16.0).abs() < 0.04,
        "{finish}"
    );
}
