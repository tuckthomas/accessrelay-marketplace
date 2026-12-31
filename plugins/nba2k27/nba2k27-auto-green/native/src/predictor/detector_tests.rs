use super::super::pixels::Color;
use super::*;
use crate::Frame;
use serde_json::json;

fn arrow_frame(centers: &[usize], gap: usize, tick: Option<usize>) -> Vec<u8> {
    let mut data = vec![30u8; 1280 * 720 * 4];
    for &center in centers {
        for y in 200..410 {
            for x in center - 19..=center + 19 {
                let side = x.abs_diff(center);
                let color = if side >= 18 {
                    [175; 3]
                } else if y >= 200 + gap && side <= 14 {
                    [215; 3]
                } else if y < 260 {
                    [50, 215, 60]
                } else {
                    [80; 3]
                };
                let p = 4 * (y * 1280 + x);
                data[p..p + 3].copy_from_slice(&color);
            }
        }
        if let Some(d) = tick {
            for y in 200 + d..203 + d {
                for x in center - 30..=center + 30 {
                    let p = 4 * (y * 1280 + x);
                    data[p..p + 3].fill(235);
                }
            }
        }
    }
    data
}
#[test]
fn hud_only_first_acquisition_rejects_a_second_shooter() {
    let hint = Some(Rect::new(175., 90., 430., 490.));
    let color = Color::new(&json!({"shotMeterGraphic":"Arrow 2"}));
    let data = arrow_frame(&[300, 950], 105, None);
    let frame = Frame::bgra(1280, 720, 5120, &data);
    let im = Image::new(&frame, color);
    let mut d = Detector::default();
    d.set_acquisition_hint(hint);
    assert!(
        d.detect(&im, im.viewport(), hint, 10_000_000, 0.0001)
            .is_none()
    );
    assert!(d.ambiguous);
    let data = arrow_frame(&[300], 105, None);
    let frame = Frame::bgra(1280, 720, 5120, &data);
    let one = Image::new(&frame, color);
    assert!(
        d.detect(&one, one.viewport(), hint, 10_160_000, 0.0001)
            .is_some()
    );
    // After rail identity is established the second meter is outside the
    // tracked region and must not cause another global search.
    assert!(
        d.detect(&im, im.viewport(), hint, 10_320_000, 0.0001)
            .is_some()
    );
}
#[test]
fn arrow_endpoint_uses_the_true_tip_and_excludes_a_covering_tick() {
    let color = Color::new(&json!({"shotMeterGraphic":"Arrow 2"}));
    let m = Meter {
        x: 300.,
        y: 200.,
        side: 0.,
        ..Default::default()
    };
    for (gap, tick, expected) in [
        (105, None, Some(105.)),
        (4, Some(60), Some(4.)),
        (4, Some(1), None),
    ] {
        let data = arrow_frame(&[300], gap, tick);
        let f = Frame::bgra(1280, 720, 5120, &data);
        let im = Image::new(&f, color);
        let result =
            super::super::endpoint::arrow_end(&im, m).map(|v| ((1. - v.progress) * v.span).round());
        assert_eq!(result, expected);
    }
}
#[test]
fn curved_endpoint_needs_independent_near_rim_confirmation() {
    use super::super::{endpoint, trace};
    let meter = Meter {
        side: 1.,
        bar: 20.,
        ..Default::default()
    };
    let mut edge = trace::edge(&[1; 65], 20.);
    assert!(endpoint::accepted(0., &mut edge, None, 0., meter, 3, 0));
    assert!(!endpoint::accepted(
        0.,
        &mut edge,
        Some(2.),
        2.,
        meter,
        3,
        0
    ));
    assert!(edge.masked && edge.gap.is_none());
    let mut edge = trace::edge(&[1; 65], 20.);
    assert!(!endpoint::accepted(0., &mut edge, None, 0., meter, 0, 5));
    assert!(edge.gap.is_none());
    let mut edge = trace::edge(&[1; 65], 20.);
    assert!(endpoint::accepted(11., &mut edge, None, 0., meter, 0, 0));
    assert!(edge.gap.is_none());
}

/// Optional fixture from the 30-trigger diagnostic. Full viewport, the two
/// observed stamina bar crops, and odd-pixel crop jitter must all recover
/// the same opening frame through the CPU and classified-mask paths.
#[test]
#[ignore = "Requires the 410f25 diagnostic and FFmpeg"]
fn recorded_opening_survives_moving_player_crop() {
    use std::{env, fs, path::PathBuf, process::Command};
    let dir = PathBuf::from(env::var_os("AUTO_GREEN_REPLAY").unwrap());
    let read = |filename: &str| {
        serde_json::from_slice::<Value>(&fs::read(dir.join(filename)).unwrap()).unwrap()
    };
    let report = read("shot-00030.json");
    let r = report["frames"]
        .as_array()
        .unwrap()
        .iter()
        .find(|f| f["sequence"] == 127446)
        .unwrap();
    let (w, h) = (
        r["width"].as_u64().unwrap() as usize,
        r["height"].as_u64().unwrap() as usize,
    );
    let clock = (r["captureTicks"].as_i64().unwrap() - report["videoStartTicks"].as_i64().unwrap())
        as f64
        / report["stopwatchFrequency"].as_f64().unwrap();
    let video = Command::new("ffmpeg")
        .args([
            "-nostdin",
            "-v",
            "error",
            "-protocol_whitelist",
            "file",
            "-f",
            "mov",
            "-i",
        ])
        .arg(dir.join("shot-00030.mp4"))
        .args([
            "-ss",
            &format!("{:0.6}", clock - 0.0001),
            "-frames:v",
            "1",
            "-pix_fmt",
            "bgra",
            "-f",
            "rawvideo",
            "pipe:1",
        ])
        .output()
        .unwrap();
    assert!(video.status.success());
    assert_eq!(video.stdout.len(), w * h * 4);
    let color = Color::new(&read("diagnostic.json")["context"]["settings"]["pluginAssistance"]);
    let cpu = Frame::bgra(w, h, 4 * w, &video.stdout);
    let image = Image::new(&cpu, color);
    let mut packed = vec![0u32; w.div_ceil(8) * h];
    for y in 0..h {
        for x in 0..w {
            let bits = image.seed(x, y, false) as u32 | ((image.seed(x, y, true) as u32) << 1);
            packed[y * w.div_ceil(8) + x / 8] |= bits << ((x % 8) * 4);
        }
    }
    let mut classified = Frame::bgra(w, h, 4 * w, &video.stdout);
    classified.mask = &packed;
    classified.mock_bands = Some(|_, _, _, scores| {
        scores.fill([28, 28 * 4096, 9, 24]);
        true
    });
    let mut expected = None;
    for src in [image, Image::new(&classified, color)] {
        for (x, y) in [
            (0., 0.),
            (1305., 1011.),
            (1280., 999.),
            (1281., 1000.),
            (1279., 998.),
        ] {
            let area = (x != 0.).then(|| {
                Rect::new(
                    x - 0.1 * src.w(),
                    y - 0.39 * src.h(),
                    x + 0.1 * src.w(),
                    y - 0.11 * src.h(),
                )
            });
            let mut d = Detector::default();
            d.set_acquisition_hint(area);
            let found = d
                .detect(&src, src.viewport(), area, 10_000_000, 0.0001)
                .expect("opening frame lost");
            assert!((0.12..=0.14).contains(&found.progress));
            assert!((*expected.get_or_insert(found.progress) - found.progress).abs() < 1e-12);
        }
    }
}

#[test]
fn vector_and_classified_rows_are_scalar_exact_with_padded_stride() {
    let w = 527usize;
    let stride = w * 4 + 19;
    let mut pixels = vec![0u8; stride * 3];
    let mut rng = 191u32;
    for byte in &mut pixels {
        rng = rng.wrapping_mul(1664525).wrapping_add(1013904223);
        *byte = (rng >> 24) as u8;
    }
    // Exact peak/chroma, sector boundaries, and both neutral cutoffs.
    for (i, p) in [
        [60, 100, 100],
        [100, 100, 60],
        [0, 99, 0],
        [61, 100, 80],
        [148, 148, 148],
        [170, 148, 148],
        [171, 148, 148],
        [172, 148, 148],
    ]
    .into_iter()
    .enumerate()
    {
        pixels[stride + 4 * i..stride + 4 * i + 3].copy_from_slice(&p);
    }
    for color in [
        Color {
            hue: 120.,
            tolerance: 60.,
            arrow: false,
        },
        Color {
            hue: 126.,
            tolerance: 24.,
            arrow: true,
        },
        Color {
            hue: 359.,
            tolerance: 12.,
            arrow: false,
        },
    ] {
        let frame = Frame::bgra(w, 3, stride, &pixels);
        let im = Image::new(&frame, color);
        let mut packed = vec![0u32; w.div_ceil(8) * 3];
        for x in 0..w {
            let flags = if x % 11 == 0 {
                9
            } else if x % 5 == 0 {
                8
            } else {
                im.seed(x, 1, false) as u32
            } | ((im.seed(x, 1, true) as u32) << 1);
            packed[w.div_ceil(8) + x / 8] |= flags << ((x % 8) * 4);
        }
        let mut gpu = Frame::bgra(w, 3, stride, &pixels);
        gpu.mask = &packed;
        let classified = Image::new(&gpu, color);
        for gray in [false, true] {
            for left in 0..10 {
                for step in 1..=6 {
                    let count = (w - left) / step;
                    for image in [&im, &classified] {
                        let mut row = vec![u64::MAX; count.div_ceil(64)];
                        image.seeds(&mut row, left, 1, count, step, gray);
                        for i in 0..row.len() * 64 {
                            let expected = i < count && im.seed(left + i * step, 1, gray);
                            assert_eq!(
                                (row[i / 64] >> (i % 64)) & 1 != 0,
                                expected,
                                "left={left} step={step} gray={gray} i={i}"
                            );
                        }
                    }
                }
            }
        }
    }
}
#[test]
fn wide_flashes_are_removed_across_word_edges() {
    for left in [0, 3, 58, 63, 64, 95, 127] {
        for len in [1, 7, 8, 9, 63, 64, 127, 129] {
            let mut words = [0u64; 4];
            for i in left..left + len {
                words[i / 64] |= 1 << (i % 64);
            }
            let saved = words;
            trim_runs(&mut words, 8);
            assert_eq!(words, if len > 8 { [0; 4] } else { saved });
        }
    }
}
#[test]
fn moving_crop_does_not_move_sample_grid_or_split_components() {
    let w = 360usize;
    let h = 240;
    let mut pixels = vec![0u8; w * h * 4];
    // Exactly two sites on the viewport lattice. A crop with either
    // odd or even left/top should still see a single connected cap.
    for (x, y) in [(129, 41), (131, 43)] {
        pixels[(y * w + x) * 4 + 1] = 210;
    }
    let f = Frame::bgra(w, h, w * 4, &pixels);
    let im = Image::new(&f, Color::new(&Value::Null));
    let mut detector = Detector::default();
    detector.grid = (1, 1);
    for x in [1., 2., 3., 18.] {
        for y in [1., 2., 13.] {
            detector.components(&im, Rect::new(x, y, 300., 85.), false, 2);
            assert_eq!(detector.blobs.len(), 1);
            let b = detector.blobs[0];
            assert_eq!((b.l, b.t, b.r, b.b, b.n), (129, 41, 131, 43, 2));
        }
    }
}
#[test]
fn band_batches_are_bounded_and_fall_back_as_a_unit() {
    let mut f = Frame::bgra(2560, 1440, 2560 * 4, &[]);
    f.mock_bands = Some(|bands, rows, opts, scores| {
        if let Some(edges) = opts.edges {
            assert_eq!(edges, [0.48, 0.72, 12., 16.]);
            assert!(rows.is_empty());
            assert_eq!(bands.len(), 2);
            scores[0] = [292, 330, 0, 0];
            scores[1] = [3, 330, 0, 0];
        } else if opts.fill.is_some() {
            assert_eq!(rows, &[0.24, 0.39, 0.55, 0.71, 0.84]);
            assert_eq!(opts.filter, [0.38, 62., 168., 15., 52., 3., 0.]);
            assert!(opts.border.is_some());
            assert_eq!(bands.len(), 20);
            scores.fill([3, 0, 4, 1]);
            scores[9] = [3, 0, 5, 23];
        } else {
            assert_eq!(rows.len(), 28);
            assert!(opts.contrast.is_some());
            assert_eq!(bands.len(), 12);
            scores.fill([11, 4096 * 28, 0, 0]);
            scores[2] = [12, 4096 * 11, 0, 0];
        }
        true
    });
    let mut screen = Screen::default();
    let blobs = [Blob {
        l: 450,
        r: 480,
        t: 250,
        b: 660,
        cx: 465.,
        cy: 250.,
        foot: 430.,
        ..Blob::default()
    }; 2];
    for arrow in [false, true] {
        let color = Color::new(&json!({"shotMeterGraphic":if arrow{"Arrow 2"}else{"Curve"}}));
        for gray in [true, false] {
            let image = Image::new(&f, color);
            screen.prepare(&image, &blobs, gray);
            assert!(screen.active && screen.any(0, gray, arrow));
            assert!(!screen.any(1, gray, arrow));
        }
    }
    f.mock_bands = Some(|_, _, _, scores| {
        scores.fill([0; 4]);
        false
    });
    let image = Image::new(&f, Color::new(&Value::Null));
    screen.prepare(&image, &blobs, true);
    assert!(!screen.active && screen.allows(1, 5, true, false));
    screen.prepare(&image, &vec![blobs[0]; 410], true);
    assert!(!screen.active && screen.any(409, true, false));
}
