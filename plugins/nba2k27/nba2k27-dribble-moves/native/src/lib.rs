use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    Image,
    ball::{self, Search},
    drives,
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
                    self.scratch.orange(image, p)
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
