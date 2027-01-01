//! Verified offline-only companion. The Studio arbiter retains exclusive
//! controller access and bounds the lifetime of every proposed input.
mod choice;
mod clock;
mod contact;
mod coverage;
mod creation;
mod defense;
mod events;
mod fit;
mod flight;
mod guides;
mod hud;
mod lines;
mod menu;
mod moves;
mod options;
mod planner;
mod player;
mod route;
mod screen;
mod screens;
mod session;
mod status;
mod tracker;
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::Image;
use options::{Options, Progress};
use session::Session;

struct Pilot {
    settings: Options,
    progress: Progress,
    moves: moves::Moves,
    notices: u8,
    session: Session,
    blocked: bool,
}
impl Policy for Pilot {
    const ID: &'static str = "nba2k27-autopilot";
    fn open(c: &Config, info: &mut Info) -> Result<Self, i32> {
        if c.role != PILOT {
            return Err(INVALID);
        }
        info.roles = PILOT;
        info.hud_count = hud::CROPS.len() as u32;
        info.hud[..hud::CROPS.len()].copy_from_slice(&hud::CROPS);
        let settings = Options::read(&c.settings)?;
        let moves = moves::Moves::new(c);
        Ok(Self {
            settings,
            progress: Progress::read(&c.settings)?,
            notices: status::notices(settings, &moves),
            moves,
            session: Session::new(),
            blocked: false,
        })
    }
    fn reset(&mut self) {
        self.session = Session::new();
        self.moves.reset();
        self.moves.event = None;
    }
    fn observe(&mut self, q: &Input, v: &View<'_>, d: &mut Decision) -> Result<(), i32> {
        let mut events = events::Events::default();
        if !self.blocked {
            self.session
                .observe_hud(q, v, &mut self.progress, &mut events);
        }
        self.blocked |= self.session.online;
        d.flags |= PROGRESS;
        d.progress = self.progress.snapshot();
        d.goal.put(self.progress.current().key())?;
        if self.blocked {
            d.flags |= STOP;
            return d
                .message
                .put("Online mode detected. Autopilot is restricted to offline modes.");
        }
        if self.progress.done() {
            d.flags |= STOP;
            d.message.put("Selected shooting goals completed.")?;
        } else if !Image::new(v).full() || q.frame.region != Region::FULL {
            d.flags |= STOP;
            d.message
                .put("Autopilot requires a full gameplay picture.")?;
        } else if !self.session.fresh(q) {
            if q.frame.capture - q.owner.since >= 2 * q.frequency {
                d.flags |= STOP;
                d.message
                    .put("The offline HUD reading expired. Check the capture and restart.")?;
            } else {
                // An idle decision can keep the explicitly requested run pending.
                // No axes, action, tap or trigger is set before the first OCR sample.
                d.flags |= OFFLINE;
                d.message.put("Waiting for offline HUD evidence.")?;
            }
        } else {
            match self.session.play(
                q,
                v,
                self.settings,
                &self.progress,
                &mut self.moves,
                d,
                &mut events,
            ) {
                Ok(result) => {
                    d.flags |= OFFLINE;
                    d.message.put(result.reason)?;
                    self.session
                        .display(q, result.kind, self.notices, &mut d.display);
                }
                Err(reason) => {
                    d.flags |= STOP;
                    d.message.put(reason)?;
                }
            }
        }
        events.write(d)
    }
}
export_policy!(Pilot);
accessrelay_engine_policy::export_guides!(guides::Observer);

#[cfg(test)]
mod cases {
    use super::*;
    use accessrelay_engine_policy::serde_json::json;
    use lines::{Lines, Release, Zone};
    use nba2k27_policy::court::ft;
    use tracker::{Make, Phase, Tracker};
    #[test]
    fn separate_progress_and_reject_wrong_zone() {
        let mut p =
            Progress::read(&json!({"shotSelection":"midRangeOnly","midRangeTarget":1})).unwrap();
        let mut score = Make {
            time: 3.,
            points: 2,
            feet: Some(18.),
            post: false,
        };
        p.record(&score, Some(ft(0., 6.)), Lines::default());
        assert_eq!(p.snapshot()[0], 0);
        score.post = true;
        p.record(&score, Some(ft(0., 18.)), Lines::default());
        assert!(!p.done());
        score.post = false;
        p.record(&score, Some(ft(0., 18.)), Lines::default());
        assert!(p.done());
    }
    #[test]
    fn stale_clock_cannot_restore_possession() {
        let mut t = Tracker::new();
        let c = clock::Clock {
            ours: true,
            seconds: 18,
            ..Default::default()
        };
        t.observe(2., c, None);
        t.observe(3., clock::Clock { ours: false, ..c }, None);
        t.observe(2.2, c, None);
        assert!(t.phase(3.) == Phase::Defend);
        assert!(t.phase(5.) == Phase::Unknown);
    }
    #[test]
    fn repeats_are_not_new_contact() {
        let mut t = Tracker::new();
        t.observe(
            2.,
            clock::Clock {
                ours: true,
                seconds: 12,
                ..Default::default()
            },
            None,
        );
        let names = contact::Names::default();
        let hit = contact::Read {
            player_contact: true,
            ..Default::default()
        };
        assert!(!t.control(2., names, hit, false));
        assert!(!t.control(2.12, names, contact::Read::default(), false));
        assert!(t.control(2.14, names, hit, false));
    }
    #[test]
    fn release_must_reacquire_after_a_cut() {
        let mut r = Release::default();
        let at = ft(0., 18.);
        let mut update = |t| r.confirm(t, Zone::Mid, at, Lines::default(), 0.6, 23.75);
        assert!(!update(1.));
        assert!(update(1.05));
        assert!(!update(2.));
    }
    #[test]
    fn menus_must_follow_the_observed_sequence() {
        let mut m = menu::Restart::default();
        use screens::Step::*;
        assert!(m.update(10., Start, true, None).unwrap().is_none());
        m.update(11., Unknown, true, Some(3)).unwrap();
        m.update(11.2, Unknown, true, Some(2)).unwrap();
        assert!(m.update(11.3, Loss, true, None).unwrap().unwrap().button == 0);
        assert_eq!(
            m.update(11.4, Loss, true, None).unwrap().unwrap().button,
            choice::A
        );
        assert_eq!(
            m.update(11.7, Start, true, None).unwrap().unwrap().button,
            0
        );
    }
}
