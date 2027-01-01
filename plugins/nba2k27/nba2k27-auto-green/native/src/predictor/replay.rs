// Opt-in local acceptance over diagnostic-2 shot clips. No controller or
// profile directory is opened. Seek with encoded PTS, never frame position.
use super::*;
use std::sync::{Arc, Mutex};
use std::{
    env, fs,
    io::Read,
    path::PathBuf,
    process::{Command, Stdio},
};

#[path = "replay_pair.rs"]
mod pair;
thread_local! {
    static PROCESSING_MS: std::cell::Cell<Option<f64>> = const { std::cell::Cell::new(None) };
}
pub(super) fn processing_ms() -> Option<f64> {
    PROCESSING_MS.get()
}

#[test]
#[ignore = "Requires a local diagnostic session plus ffmpeg and ffprobe"]
fn recorded_meter() {
    replay(false);
}

#[test]
#[ignore = "Requires recorded processing times, forecast clips, ffmpeg and ffprobe"]
fn recorded_native_parity() {
    replay(true);
}

fn replay(compare: bool) {
    let dir = PathBuf::from(
        env::var_os("AUTO_GREEN_REPLAY").expect("AUTO_GREEN_REPLAY=diagnostic directory"),
    );
    let read =
        |name: &str| serde_json::from_slice::<Value>(&fs::read(dir.join(name)).unwrap()).unwrap();
    let root = read("diagnostic.json");
    let settings = &root["context"]["settings"];
    let profile = &root["context"]["selection"]["profile"];
    let m = &settings["pluginAssistance"];
    let init = json!({"meter":m,"profile":profile,"settings":settings,"online":profile["isOnline"],
    "action":{"kind":if m["inputMode"]=="rhythm"{1}else{0},"strokeDurationMs":m["strokeDurationMs"],"anchorFraction":m["anchorFraction"],
    "holdQualificationMs":if m["activation"]=="tap"{0.}else{num(m,"holdMs",70.)},
    "curve":match m["strokeCurve"].as_str(){Some("smootherstep")=>4,Some("cubicBezier")=>3,Some("cubicEaseInOut")=>2,Some("smoothstep")=>1,_=>0},
    "continueAfterTriggerRelease":m["activation"]=="tap"}});
    let mut predictor = (!compare)
        .then(|| Predictor::new(&init, Arc::new(Mutex::new(json!({"hz":10000000})))).unwrap());
    let mut pair = None;
    let mut pixels = Vec::new();
    let mut count = 0;
    let (mut clips, mut readings, mut predictions) = (0, 0, 0);
    let filter = env::var("AUTO_GREEN_SHOTS").ok();
    for shot in root["clips"].as_array().unwrap() {
        let id = shot["number"].as_u64().unwrap();
        if filter
            .as_ref()
            .is_some_and(|v| !v.split(',').any(|s| s.parse::<u64>().ok() == Some(id)))
        {
            continue;
        }
        let stem = format!("shot-{id:05}");
        let path = dir.join(format!("{stem}.mp4"));
        let report = read(&format!("{stem}.json"));
        let press = i(shot, "pressTicks");
        let start = i(&report, "videoStartTicks");
        let hz = i(&report, "stopwatchFrequency") as f64;
        let probe = Command::new("ffprobe")
            .args([
                "-v",
                "error",
                "-protocol_whitelist",
                "file",
                "-f",
                "mov",
                "-select_streams",
                "v:0",
                "-show_entries",
                "packet=pts_time",
                "-of",
                "csv=p=0",
            ])
            .arg(&path)
            .output()
            .unwrap();
        assert!(probe.status.success());
        let mut pts: Vec<f64> = String::from_utf8(probe.stdout)
            .unwrap()
            .lines()
            .filter_map(|s| s.parse().ok())
            .collect();
        pts.sort_unstable_by(f64::total_cmp);
        let mut frames = Vec::new();
        let mut positions = Vec::new();
        for r in report["frames"].as_array().unwrap() {
            if r["imageStatus"] != "encoded" {
                continue;
            }
            let at = i(r, "captureTicks");
            let elapsed = (at - press) as f64 / hz;
            if !(-0.10..=1.2).contains(&elapsed) {
                continue;
            }
            let t = (at - start) as f64 / hz;
            let n = pts.partition_point(|&v| v < t - 0.0001);
            assert!((pts[n] - t).abs() < 0.0001);
            frames.push(r);
            positions.push(format!("eq(n,{n})"));
        }
        if frames.is_empty() {
            assert!(!compare, "missing encoded samples for selected clip");
            continue;
        }
        let select = format!("select='{}'", positions.join("+"));
        let mut video = Command::new("ffmpeg")
            .args([
                "-nostdin",
                "-v",
                "error",
                "-xerror",
                "-protocol_whitelist",
                "file",
                "-f",
                "mov",
                "-threads",
                "2",
                "-filter_threads",
                "1",
                "-i",
            ])
            .arg(&path)
            .args([
                "-map",
                "0:v:0",
                "-vf",
                &select,
                "-fps_mode",
                "passthrough",
                "-enc_time_base",
                "1:1000000",
                "-pix_fmt",
                "bgra",
                "-threads",
                "1",
                "-f",
                "rawvideo",
                "pipe:1",
            ])
            .stderr(Stdio::null())
            .stdout(Stdio::piped())
            .spawn()
            .unwrap();
        let mut input = video.stdout.take().unwrap();
        let (mut acquired, mut forecasts, mut first) = (0, 0, None);
        let mut last_error = String::new();
        let selected = frames.len();
        for (index, r) in frames.into_iter().enumerate() {
            let w = i(r, "width") as usize;
            let h = i(r, "height") as usize;
            assert!(w <= 8192 && h <= 8192);
            pixels.resize(w * h * 4, 0);
            input.read_exact(&mut pixels).unwrap();
            let frame = Frame::bgra(w, h, w * 4, &pixels);
            let p = json!({"context":r["physicalContext"],"generation":r["sourceGeneration"],"sequence":r["sequence"],"captureTicks":r["captureTicks"]});
            count += 1;
            if compare {
                pair.get_or_insert_with(|| pair::Pair::new(&init, hz))
                    .observe(r, &p, &frame, hz, index + 1 == selected);
                continue;
            }
            let signal = predictor
                .as_mut()
                .unwrap()
                .call("observe", &p, Some(&frame))
                .unwrap();
            let time = (i(r, "captureTicks") - press) as f64 * 1000. / hz;
            if signal["acquired"] == true {
                acquired += 1;
            }
            if let Some(tau) = signal["timeToTargetMs"].as_f64() {
                forecasts += 1;
                first.get_or_insert((time, tau));
            }
            if signal["invalidateAttempt"] == true
                && last_error.is_empty()
                && signal["acquired"] == true
            {
                last_error = signal["message"].to_string();
            }
            if env::var_os("AUTO_GREEN_TRACE").is_some()
                && (signal["acquired"] == true || r["signal"]["acquired"] == true)
            {
                println!(
                    "Frame {id} {} {:0.1} {:0.4} {:0.4} {:0.1} {:0.1} {:0.2} {}",
                    r["sequence"],
                    time,
                    num(&r["signal"], "progress", 0.),
                    num(&signal, "progress", 0.),
                    num(&signal, "timeToTargetMs", -1.),
                    num(&signal, "uncertaintyMs", 0.),
                    num(&signal, "processingMs", 0.),
                    signal["message"]
                );
            }
        }
        assert!(video.wait().unwrap().success());
        clips += 1;
        readings += acquired;
        predictions += forecasts;
        if !compare && env::var_os("AUTO_GREEN_TRACE").is_some() {
            println!(
                "Clip {id}: measured={acquired}, forecasts={forecasts}, first={first:?}, issue={last_error}"
            );
        }
    }
    assert!(count > 0);
    if let Some(pair) = pair {
        pair.report();
    } else {
        println!("REPLAY clips={clips} frames={count} acquired={readings} forecasts={predictions}");
    }
}
