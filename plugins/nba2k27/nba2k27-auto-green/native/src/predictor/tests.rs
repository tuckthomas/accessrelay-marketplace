use super::*;
use std::sync::{Arc, Mutex};
fn init() -> Value {
    json!({"settings":{"minimumConfidence":0.65,"maximumUncertaintyMs":12,"maximumShotDurationMs":5000},
 "profile":{"usesShotMeter":true},"meter":{"inputMode":"rhythm","shotMeterGraphic":"Curve","targetProgress":1},
 "action":{"kind":1,"holdQualificationMs":0,"continueAfterTriggerRelease":true,"configurationKey":"test"}})
}
fn predictor() -> Predictor {
    Predictor::new(&init(), Arc::new(Mutex::new(json!({})))).unwrap()
}
#[test]
fn typed_and_json_observations_share_attempt_and_timing_semantics() {
    let mut active = predictor();
    let mut reference = predictor();
    let pixels = vec![0_u8; 640 * 360 * 4];
    let f = Frame::bgra(640, 360, 2560, &pixels);
    for (sequence, input, token) in [(1, 10_000_000, 0), (2, 10_150_000, 1), (3, 1, 1)] {
        let at = 10_000_000 + (sequence - 1) * 160_000;
        let started = if token == 0 { 0 } else { 10_150_000 };
        let r = v3::Request {
            generation: 2,
            sequence,
            capture: at,
            op: v3::PREDICT,
            width: 640,
            height: 360,
            stride: 2560,
            pixels: v3::Span::of(&pixels),
            context: v3::Context {
                input,
                token,
                started,
                held_since: started,
                flags: v3::ARMED | v3::CONNECTED,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut reply = v3::Reply::for_request(&r);
        let view = unsafe { r.view() }.unwrap();
        active.live(&view, &f, &mut reply).unwrap();
        reply.validate(&r, &[], &[]).unwrap();
        let json=reference.call("observe",&json!({"captureTicks":at,"sequence":sequence,"generation":2,
            "context":{"inputTimestamp":input,"shotToken":token,"sessionGeneration":2,"shotStartedTimestamp":started,
              "holdStartedTimestamp":started,"physical":{},"armed":true}}),Some(&f)).unwrap();
        assert_eq!(json["invalidateAttempt"], reply.flags & v3::INVALIDATE != 0);
        assert_eq!(json["acquired"], reply.flags & v3::ACQUIRED != 0);
        assert_eq!(
            json["timeToTargetMs"].as_f64(),
            (reply.flags & v3::FORECAST != 0).then_some(reply.estimate.time_ms)
        );
        assert_eq!(json["confidence"].as_f64(), Some(reply.estimate.confidence));
        assert_eq!(json["message"], reply.message.read().unwrap());
    }
}

#[test]
fn stale_input_never_submits() {
    let mut p = predictor();
    let image = vec![0; 640 * 360 * 4];
    let f = Frame::bgra(640, 360, 2560, &image);
    let request = json!({"captureTicks":10000000,"sequence":5,"generation":1,"context":{"inputTimestamp":1,"shotToken":1,"armed":true}});
    let obs = p.call("observe", &request, Some(&f)).unwrap();
    assert_eq!(obs["invalidateAttempt"], true);
    assert!(obs["timeToTargetMs"].is_null());
    assert!(obs["backupAnchorTimestamp"].is_null());
    p.call("reset", &Value::Null, None).unwrap();
    assert_eq!(p.info()["canArm"], false);
}
#[test]
fn missing_marker_preserves_the_scan_interval() {
    let mut p = predictor();
    let image = vec![0; 640 * 360 * 4];
    let frame = Frame::bgra(640, 360, 2560, &image);
    let im = Image::new(&frame, Color::new(&Value::Null));
    let now = 10_000_000;
    p.last_mark = now - (200. / p.ms) as i64;
    p.mark = Some((0.5, 0.5));
    p.scan(&im, now, false);
    assert!(p.mark.is_none());
    p.scan(&im, now + (16. / p.ms) as i64, false);
    assert_eq!(p.last_scan, now);
    p.scan(&im, now + (50. / p.ms) as i64, false);
    assert!(p.last_scan > now);
}

#[test]
fn indicator_scan_reuses_storage() {
    let (w, h) = (2560, 1440);
    let mut frame = vec![0; w * h * 4];
    for x in [600, 1200] {
        for i in x..x + 150 {
            for y in 796..=804 {
                let q = 4 * (w * y + i);
                frame[q..q + 3].copy_from_slice(&[40, 180, 215]);
            }
        }
    }
    let f = Frame::bgra(w, h, 4 * w, &frame);
    let im = Image::new(&f, Color::new(&Value::Null));
    let mut found = Vec::with_capacity(12);
    let ptr = found.as_ptr();
    for _ in 0..8 {
        im.bars(&mut found);
        assert_eq!(found.len(), 2);
        assert_eq!(ptr, found.as_ptr());
    }
}

#[test]
fn arrow_origin_ignores_tick_and_cap_crop() {
    let (w, h) = (1280usize, 720usize);
    let c = Color::new(&json!({"shotMeterGraphic":"Arrow 2"}));
    for missing in [0, 8, 60] {
        let mut data = vec![30u8; w * h * 4];
        for y in 200..410 {
            for x in 621usize..=659 {
                let side = x.abs_diff(640);
                let value = if side >= 18 {
                    [175; 3]
                } else if y >= 305 && side <= 14 {
                    [215; 3]
                } else if y >= 200 + missing && y < 260 {
                    [50, 215, 60]
                } else {
                    [85; 3]
                };
                let k = 4 * (y * w + x);
                data[k..k + 3].copy_from_slice(&value);
            }
        }
        for y in 275..278 {
            for x in 610..=670 {
                let k = 4 * (y * w + x);
                data[k..k + 3].fill(235);
            }
        }
        let f = Frame::bgra(w, h, 4 * w, &data);
        let im = Image::new(&f, c);
        let mut mask = vec![0u32; w.div_ceil(8) * h];
        for y in 0..h {
            for x in 0..w {
                let p = im.raw(x, y);
                let flags = p.colored(c, false) as u32 | ((p.white(true) as u32) << 1);
                mask[y * w.div_ceil(8) + (x >> 3)] |= flags << ((x & 7) * 4);
            }
        }
        let mut g = Frame::bgra(w, h, 4 * w, &data);
        g.mask = &mask;
        let mut previous = None;
        for image in [im, Image::new(&g, c)] {
            let hit = Detector::default()
                .detect(&image, image.viewport(), None, 12345, 0.0001)
                .expect("shaft absent");
            assert_eq!((hit.y, hit.bar, hit.height), (200., 37., 210.));
            assert!((0.42..=0.56).contains(&hit.progress));
            if let Some(p) = previous {
                assert_eq!(p, hit.progress);
            }
            previous = Some(hit.progress);
        }
    }
}

fn indicator_fixture(h: usize, centers: &[usize], noisy: bool) -> Vec<u8> {
    let w = h * 16 / 9;
    let mut pixels = vec![0; w * h * 4];
    let mut gold = |x, y| {
        let q: usize = 4 * (w * y + x);
        pixels[q..q + 3].copy_from_slice(&[40, 180, 215]);
    };
    if noisy {
        // More than twelve unrelated gold runs above the player that
        // pass the old single-column test. Their edges do not line up.
        for k in 0..20 {
            let l = w / 12 + k % 5 * w / 6;
            let top = h / 3 + k / 5 * h / 16;
            for x in l..l + h / 9 {
                let tall = if x - l < h / 36 || x - l > h / 12 {
                    h / 40
                } else {
                    h / 180
                };
                for y in top..top + tall {
                    gold(x, y);
                }
            }
        }
    }
    for &center in centers {
        let l = w * center / 100 - h / 18;
        for x in l..l + h / 9 {
            let y = h * 7 / 10;
            let extra = if x < l + h / 20 { (h / 640).min(2) } else { 0 };
            for row in y..y + h / 180 + extra {
                gold(x, row);
            }
        }
    }
    pixels
}

#[test]
fn indicator_rejects_crowd_before_limit_in_raw_and_classified_frames() {
    for h in [360, 540, 720, 1080, 1440] {
        let w = h * 16 / 9;
        let pixels = indicator_fixture(h, &[61], true);
        let mut f = Frame::bgra(w, h, 4 * w, &pixels);
        let mut bars = Vec::with_capacity(12);
        Image::new(&f, Color::new(&Value::Null)).bars(&mut bars);
        assert_eq!(bars.len(), 1, "{h}: {bars:?}");
        assert!((bars[0].0 - 0.61).abs() < 0.01 && (bars[0].1 - 0.70).abs() < 0.01);
        let mut mask = vec![0; w.div_ceil(8) * h];
        for (p, pixel) in pixels.chunks_exact(4).enumerate() {
            if pixel[0] != 0 {
                mask[(p / w) * w.div_ceil(8) + p % w / 8] |= 4 << ((p % w % 8) * 4);
            }
        }
        f.pixels = &[];
        f.mask = &mask;
        let expected = bars.clone();
        Image::new(&f, Color::new(&Value::Null)).bars(&mut bars);
        assert_eq!(bars, expected);
    }
}

fn scan_fixture(p: &mut Predictor, pixels: &[u8], millis: i64) {
    let f = Frame::bgra(640, 360, 2560, pixels);
    p.scan(
        &Image::new(&f, Color::new(&Value::Null)),
        10_000_000 + (millis as f64 / p.ms) as i64,
        true,
    );
}

#[test]
fn ambiguous_markers_never_identify_a_player_or_extend_the_search_window() {
    let mut p = predictor();
    let single = indicator_fixture(360, &[50], false);
    let pair = indicator_fixture(360, &[50, 74], false);
    let blank = indicator_fixture(360, &[], false);
    scan_fixture(&mut p, &pair, 0);
    scan_fixture(&mut p, &pair, 50);
    assert!(p.hint.is_none() && p.mark.is_none());
    scan_fixture(&mut p, &single, 100);
    assert!(p.hint.is_none());
    scan_fixture(&mut p, &single, 150);
    let before = p.hint.unwrap();
    let last = p.last_mark;
    scan_fixture(&mut p, &pair, 200);
    assert!(p.mark.is_none());
    assert_eq!(before.l, p.hint.unwrap().l);
    scan_fixture(&mut p, &blank, 250);
    assert_eq!(p.last_mark, last);
    assert!(p.mark.is_none() && p.hint.is_some());
    scan_fixture(&mut p, &pair, 301);
    assert!(p.hint.is_none() && p.mark.is_none());
}

#[test]
fn camera_cut_and_clock_regression_cancel_the_hint_even_between_scans() {
    let mut p = predictor();
    let single = indicator_fixture(360, &[50], false);
    for (before, after) in [(100, 110), (300, 290)] {
        scan_fixture(&mut p, &single, before - 50);
        scan_fixture(&mut p, &single, before);
        assert!(p.hint.is_some());
        if after > before {
            scan_fixture(&mut p, &vec![230; single.len()], after);
        } else {
            scan_fixture(&mut p, &single, after);
        }
        assert!(p.hint.is_none());
    }
}

#[test]
fn search_window_stays_in_configured_viewport() {
    let mut p = predictor();
    p.meter["viewport"] = json!({"left":0.45,"top":0.4,"width":0.3,"height":0.25});
    let single = indicator_fixture(360, &[50], false);
    scan_fixture(&mut p, &single, 0);
    scan_fixture(&mut p, &single, 50);
    let hint = p.hint.unwrap();
    assert_eq!((hint.l, hint.t, hint.r, hint.b), (288., 144., 416., 234.));
    let outside = indicator_fixture(360, &[30], false);
    scan_fixture(&mut p, &outside, 100);
    scan_fixture(&mut p, &outside, 150);
    assert!(p.hint.is_none());
}

#[test]
fn setup_checks_all_rows_and_rejects_two_equal_name_images() {
    let store = Evidence::default();
    let mut t = Tracker::default();
    let init = json!({"label":{"text":"TEST","isLastName":true}});
    let roi = [
        json!({"text":"TEST","confidence":0.95,"bounds":{"left":280./640.,"top":275./360.,"width":80./640.,"height":19./360.}}),
    ];
    let mut pixels = vec![30; 640 * 360 * 4];
    let letters = |pixels: &mut [u8], left: usize| {
        for y in 0..19 {
            for x in 0..80 {
                if x % 20 < 4 || !(4..15).contains(&y) {
                    let i = ((275 + y) * 640 + left + x) * 4;
                    pixels[i..i + 3].fill(220);
                }
            }
        }
    };
    letters(&mut pixels, 280);
    let f = Frame::bgra(640, 360, 2560, &pixels);
    assert!(!t.observe_text(&init, &store, &f, &roi));
    assert!(t.observe_text(&init, &store, &f, &roi));
    t.find_anywhere(&store, &f);
    assert!(t.matched().is_some_and(|(_, y, _, _, _)| y > 0.7));
    letters(&mut pixels, 430);
    t.find_anywhere(&store, &Frame::bgra(640, 360, 2560, &pixels));
    assert!(t.matched().is_none());
}
#[test]
fn capture_gap_only_aligns_to_real_crossing() {
    let mut p = predictor();
    let s = &mut p.shot;
    s.generation = 13;
    s.token = 7;
    s.started = 1_000_000;
    s.timing = json!({"backupGeneration":13,"backupKey":"test","backupMidMs":180,"backupEarlyMs":260,"backupAnchorMs":570,"backupStreamDelayMs":22,"backupScale":2,"backupAdjustmentMs":3});
    let c = json!({"sessionGeneration":13,"shotToken":7,"streamDelayAdjustmentMs":12});
    assert_eq!(p.backup(&c), Some((6_700_000, false)));
    p.shot.landmarks[0] = 3_000_000;
    assert_eq!(p.backup(&c), Some((5_700_000, false)));
    p.shot.landmarks[1] = 3_850_000;
    assert_eq!(p.backup(&c), Some((5_880_000, true)));
    p.shot.reversed = true;
    assert_eq!(p.backup(&c), None);
}
