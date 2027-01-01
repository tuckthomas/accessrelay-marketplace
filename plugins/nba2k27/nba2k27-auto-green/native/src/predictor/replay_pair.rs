//! Replay one decoded picture through both interfaces. The predictor itself is
//! shared. This checks the JSON/typed boundary and deadlines, not equivalence
//! of a lossy recording to the original capture or Studio controller output.
use super::*;
use crate::live_v3::*;

struct Clock(Option<f64>);
impl Drop for Clock {
    fn drop(&mut self) {
        PROCESSING_MS.set(self.0);
    }
}

#[test]
fn replay_clock_restores_even_on_unwind() {
    assert!(processing_ms().is_none());
    {
        let _guard = Clock(PROCESSING_MS.replace(Some(3.)));
        assert!(processing_ms() == Some(3.));
        assert!(std::thread::spawn(processing_ms).join().unwrap().is_none());
        let unwind = std::panic::catch_unwind(|| {
            let _nested = Clock(PROCESSING_MS.replace(Some(5.)));
            panic!("simulate an interrupted replay");
        });
        assert!(unwind.is_err() && processing_ms() == Some(3.));
    }
    assert!(processing_ms().is_none());
}

pub(super) struct Pair {
    json: Predictor,
    typed: Predictor,
    hz: f64,
    frames: usize,
    active: usize,
    acquired: usize,
    deadlines: usize,
    recorded_acquired: usize,
    overlap_acquired: usize,
    close_progress: usize,
    recorded: usize,
    overlap: usize,
    within_ms: usize,
    resets: usize,
}

fn tick(predictor: &mut Predictor, q: &Request) -> Reply {
    // All spans borrow the decoded frame or the archive adapter's local
    // arrays until the synchronous call and reply checks finish.
    let view = unsafe { q.view() }.expect("invalid archived predictor input");
    let frame = Frame::bgra(
        q.width as usize,
        q.height as usize,
        q.stride as usize,
        view.pixels,
    );
    let mut result = Reply::for_request(q);
    predictor
        .live(&view, &frame, &mut result)
        .expect("typed observation failed");
    result.validate(q, &[], &[]).expect("invalid typed reply");
    result
}

impl Pair {
    pub(super) fn new(init: &Value, hz: f64) -> Self {
        assert!((1.0..=1e12).contains(&hz));
        let mut config = init.clone();
        config["ticksPerSecond"] = json!(hz);
        assert!(config.get("directory").is_none());
        let make = || Predictor::new(&config, Arc::new(Mutex::new(json!({"hz":hz})))).unwrap();
        Self {
            json: make(),
            typed: make(),
            hz,
            frames: 0,
            active: 0,
            acquired: 0,
            deadlines: 0,
            recorded_acquired: 0,
            overlap_acquired: 0,
            close_progress: 0,
            recorded: 0,
            overlap: 0,
            within_ms: 0,
            resets: 0,
        }
    }

    pub(super) fn observe(&mut self, row: &Value, p: &Value, f: &Frame<'_>, hz: f64, last: bool) {
        assert!(self.hz == hz, "clock changed in replay");
        // The outer row includes the rest of Studio's frame processing.
        // Replay only the predictor time observed on this frame.
        let elapsed = row["signal"]["processingMs"]
            .as_f64()
            .filter(|n| n.is_finite() && *n >= 0.)
            .expect("missing recorded processing time");
        let _clock = Clock(PROCESSING_MS.replace(Some(elapsed)));
        let old = self
            .json
            .call("observe", p, Some(f))
            .expect("JSON observation failed");
        legacy(&p["context"], &p["pose"], |s| {
            let mut q = Request {
                op: PREDICT,
                generation: s.generation,
                sequence: i(p, "sequence"),
                capture: i(p, "captureTicks"),
                context: s.c,
                width: f.width as u32,
                height: f.height as u32,
                stride: f.stride as u32,
                source_width: f.width as u32,
                source_height: f.height as u32,
                pixels: Span::of(f.pixels),
                history: Span::of(s.polls),
                people: Span::of(s.people),
                pose_token: s.c.token,
                pose_capture: s.pose_capture,
                pose_ms: s.pose_ms,
                ..Default::default()
            };
            q.provider.put(s.provider).unwrap();
            let result = tick(&mut self.typed, &q);
            let e = &result.estimate;
            let has = |flag| result.flags & flag != 0;
            self.frames += 1;
            self.active += usize::from(s.c.token > 0);
            self.acquired += usize::from(has(ACQUIRED));
            for (name, flag) in [
                ("acquired", ACQUIRED),
                ("invalidateAttempt", INVALIDATE),
                ("withdrawPendingForecast", WITHDRAW),
                ("continueCommittedAction", CONTINUE),
                ("canArm", CAN_ARM),
                ("poseDetectionEnabled", POSE_ENABLED),
            ] {
                assert!(old[name] == has(flag), "decision mismatch: {name}");
            }
            for (name, value) in [
                ("progress", e.progress),
                ("target", e.target),
                ("confidence", e.confidence),
                ("velocityPerMs", e.velocity),
                ("uncertaintyMs", e.uncertainty_ms),
                ("maximumGapMs", e.max_gap_ms),
                ("contextLoad", e.context_load),
            ] {
                assert!(
                    old[name].as_f64() == Some(value),
                    "estimate mismatch: {name}"
                );
            }
            assert!(
                old["message"] == result.message.read().unwrap(),
                "reason mismatch"
            );
            assert!(old["samples"].as_u64() == Some(u64::from(e.samples)));
            assert!(old["poseRequest"] == focus_json(has(REQUEST_POSE).then_some(e.pose)));
            assert!(old["sceneFocus"] == focus_json(has(REQUEST_FOCUS).then_some(e.focus)));
            let region = result.region;
            assert!(
                old["region"]
                    == if has(ACQUIRED) {
                        json!({"left":region.left, "top":region.top, "width":region.width, "height":region.height})
                    } else {
                        Value::Null
                    }
            );
            assert!(old["strokeDurationMs"].as_f64() == has(STROKE).then_some(e.stroke_ms));
            assert!(old["backupAnchorTimestamp"].as_i64() == has(BACKUP).then_some(e.backup));
            assert!(old["timeToTargetMs"].as_f64() == has(FORECAST).then_some(e.time_ms));
            let deadline = |ms: f64| {
                q.capture
                    .checked_add((ms * hz / 1000.).round_ties_even() as i64)
                    .unwrap()
            };
            let actual = has(FORECAST).then(|| deadline(e.time_ms));
            let expected = old["timeToTargetMs"].as_f64().map(deadline);
            assert!(actual == expected, "forecast deadline mismatch");
            if let Some(at) = actual {
                assert!(at >= q.capture && q.context.token > 0 && has(ACQUIRED));
                self.deadlines += 1;
            }
            let recorded = row["signal"]["timeToTargetMs"].as_f64().map(deadline);
            self.recorded += usize::from(recorded.is_some());
            if row["signal"]["acquired"] == true {
                self.recorded_acquired += 1;
                if has(ACQUIRED) {
                    self.overlap_acquired += 1;
                    let progress = row["signal"]["progress"]
                        .as_f64()
                        .expect("missing measured progress");
                    self.close_progress += usize::from((progress - e.progress).abs() <= 0.01);
                }
            }
            if let (Some(a), Some(b)) = (actual, recorded) {
                self.overlap += 1;
                self.within_ms += usize::from(a.abs_diff(b) as f64 <= hz / 1000.);
            }
            if last {
                self.boundary(q, p, f);
            }
        });
    }

    fn boundary(&mut self, mut q: Request, p: &Value, f: &Frame<'_>) {
        // Inject an expired poll only after the clip's authentic samples.
        q.sequence += 1;
        q.capture += 1;
        q.context.input = q.capture - (self.hz * 0.101).ceil() as i64;
        assert!(q.context.input > 0);
        let mut expired = p.clone();
        expired["sequence"] = json!(q.sequence);
        expired["captureTicks"] = json!(q.capture);
        expired["context"]["inputTimestamp"] = json!(q.context.input);
        let old = self.json.call("observe", &expired, Some(f)).unwrap();
        let r = tick(&mut self.typed, &q);
        assert!(old["invalidateAttempt"] == true && old["timeToTargetMs"].is_null());
        assert!(r.flags & INVALIDATE != 0 && r.flags & (FORECAST | BACKUP) == 0);

        q.pixels = Span::default();
        q.op = GAP;
        q.sequence += 1;
        q.capture += 1;
        expired["sequence"] = json!(q.sequence);
        expired["captureTicks"] = json!(q.capture);
        let old = self.json.call("gap", &expired, None).unwrap();
        let gap = tick(&mut self.typed, &q);
        assert!(old.as_i64() == (gap.flags & BACKUP != 0).then_some(gap.estimate.backup));
        q.op = RESET;
        self.json.call("reset", &Value::Null, None).unwrap();
        assert!(tick(&mut self.typed, &q).flags == 0);
        for state in [&self.json, &self.typed] {
            assert!(!state.can_arm() && state.shot.token == 0 && !state.shot.scheduled);
        }
        self.resets += 1;
    }

    pub(super) fn report(&self) {
        println!(
            "PARITY frames={} active={} acquired={} forecast_deadlines={} gaps_resets_stale_probes={}",
            self.frames, self.active, self.acquired, self.deadlines, self.resets
        );
        println!(
            "REPLAY recorded_forecasts={} overlapping_forecasts={} within_one_ms={}",
            self.recorded, self.overlap, self.within_ms
        );
        println!(
            "REPLAY recorded_acquisitions={} overlapping_acquisitions={} within_one_percentage_point={}",
            self.recorded_acquired, self.overlap_acquired, self.close_progress
        );
        assert!(
            self.resets > 0 && self.active > 0 && self.acquired > 0 && self.deadlines > 0,
            "insufficient real forecast coverage"
        );
    }
}
