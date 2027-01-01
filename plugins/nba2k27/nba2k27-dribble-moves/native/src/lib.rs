use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    Image,
    ball::{self, Search},
    compare, compares, drives,
};
#[derive(Default)]
struct Signal {
    scratch: Search,
    subject: Option<i64>,
    last: i64,
    pending: i32,
    ball: Option<Point>,
    frame: Option<i64>,
    confirmed: Option<(i32, i64)>,
}
impl Signal {
    fn read(&self, now: i64, hz: i64) -> Option<(i32, i64)> {
        self.confirmed
            .filter(|&(_, at)| now >= at && (now - at) as f64 <= hz as f64 * 0.320)
    }
}
impl Policy for Signal {
    const ID: &'static str = "nba2k27-dribble-moves";
    fn open(_: &Config, info: &mut Info) -> Result<Self, i32> {
        info.roles = SIGNAL;
        Ok(Self::default())
    }
    fn reset(&mut self) {
        self.last = 0;
        self.subject = None;
        self.pending = 0;
        self.ball = None;
        self.frame = None;
        self.confirmed = None;
    }
    fn observe(&mut self, q: &Input, v: &View<'_>, d: &mut Decision) -> Result<(), i32> {
        if q.subject_index != 0 {
            if Some(q.subject_id) != self.subject {
                self.reset();
                self.subject = Some(q.subject_id);
            }
            let p = &v.people[q.subject_index as usize - 1];
            let detected = drives(q);
            let now = if detected {
                q.frame.object_capture
            } else {
                q.frame.capture
            };
            if now > self.last && (!detected || self.frame != Some(q.frame.object_sequence)) {
                if (now - self.last) as f64 > 0.22 * q.frequency as f64 {
                    self.pending = 0;
                    self.ball = None;
                }
                self.last = now;
                self.frame = detected.then_some(q.frame.object_sequence);
                let image = Image::new(v);
                let hand = if detected {
                    self.ball = ball::center(v.objects, self.ball, image.aspect());
                    ball::hand(self.ball, p, image.aspect(), false)
                } else {
                    let hand = self.scratch.orange(image, p);
                    if compares(q) {
                        let ball = ball::center(v.objects, None, image.aspect());
                        d.comparison = compare(hand, ball::hand(ball, p, image.aspect(), false));
                    }
                    hand
                };
                if hand != 0
                    && (hand == self.pending
                        || self.read(now, q.frequency).is_some_and(|h| h.0 == hand))
                {
                    self.confirmed = Some((hand, now));
                }
                self.pending = hand;
            }
        }
        if let Some((hand, at)) = self.read(q.frame.capture, q.frequency) {
            d.signal = hand as f64;
            d.signal_at = at;
            d.flags = HAS_SIGNAL;
        }
        Ok(())
    }
}
export_policy!(Signal);

#[cfg(test)]
mod comparison_tests {
    use super::*;
    use accessrelay_engine_policy::live_v3::Request;

    const W: usize = 640;
    const H: usize = 360;
    const LEFT: (f64, f64) = (0.4, 0.5);
    const RIGHT: (f64, f64) = (0.6, 0.5);

    fn player() -> Person {
        let mut p = Person {
            confidence: 0.9,
            bounds: Region {
                left: 0.35,
                top: 0.3,
                width: 0.3,
                height: 0.5,
            },
            ..Default::default()
        };
        for (i, (x, y)) in [(9, LEFT), (10, RIGHT)] {
            p.keypoints[i].x = x;
            p.keypoints[i].y = y;
            p.keypoints[i].confidence = 0.9;
        }
        p
    }
    fn picture(ball: Option<(f64, f64)>) -> Vec<u8> {
        let mut pixels = vec![0; W * H * 4];
        if let Some((x, y)) = ball {
            let (cx, cy) = ((x * W as f64) as usize, (y * H as f64) as usize);
            for y in cy - 10..cy + 10 {
                for x in cx - 10..cx + 10 {
                    pixels[(y * W + x) * 4..][..4].copy_from_slice(&[30, 90, 200, 255]);
                }
            }
        }
        pixels
    }
    fn found(at: (f64, f64)) -> Detection {
        let mut d = Detection {
            confidence: 0.9,
            bounds: Region {
                left: at.0 - 0.02,
                top: at.1 - 0.02,
                width: 0.04,
                height: 0.04,
            },
            ..Default::default()
        };
        d.label.put("ball").unwrap();
        d
    }
    /// Two looks at the same ball, as the confirmation needs.
    fn watch(
        mode: u32,
        state: u32,
        ball: Option<(f64, f64)>,
        detector: Option<(f64, f64)>,
    ) -> (u32, f64) {
        let (people, pixels) = ([player()], picture(ball));
        let objects: Vec<_> = detector.map(found).into_iter().collect();
        let mut signal = Signal::default();
        let mut d = Decision::default();
        for look in 1..=2 {
            d = Decision::default();
            let q = Input {
                frequency: 1000,
                subject_id: 1,
                subject_index: 1,
                frame: Request {
                    capture: 1000 + look * 50,
                    width: W as u32,
                    height: H as u32,
                    stride: W as u32 * 4,
                    object_mode: mode,
                    object_state: state,
                    object_capture: 1000 + look * 50,
                    object_sequence: look,
                    ..Default::default()
                },
                ..Default::default()
            };
            let v = View {
                request: &q.frame,
                pixels: &pixels,
                mask: &[],
                history: &[],
                people: &people,
                objects: &objects,
                lines: &[],
            };
            signal.observe(&q, &v, &mut d).unwrap();
        }
        (d.comparison, d.signal)
    }

    #[test]
    fn compare_mode_counts_the_detector_and_lets_the_colors_decide() {
        let (left, right) = (Some(LEFT), Some(RIGHT));
        assert_eq!(watch(1, 5, left, left), (AGREED, -1.));
        assert_eq!(watch(1, 5, None, None), (AGREED, 0.));
        assert_eq!(watch(1, 5, None, left), (DETECTOR_ONLY, 0.));
        assert_eq!(watch(1, 5, left, None), (SEARCH_ONLY, -1.));
        assert_eq!(watch(1, 5, left, right), (DIFFERENT, -1.));
        assert_eq!(watch(1, 4, left, None), (0, -1.), "no current detection");
        assert_eq!(watch(0, 0, left, None), (0, -1.), "the detector is off");
        assert_eq!(watch(2, 5, left, right), (0, 1.), "the detector decides");
    }
}
