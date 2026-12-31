use super::{
    choice::{A, Choice, Kind},
    clock::Clock,
    options::Options,
    screens::{
        Screen,
        Step::{self, *},
    },
};
use nba2k27_policy::Image;
#[derive(Default)]
pub struct Restart {
    last: Step,
    candidate: Step,
    since: f64,
    frame: f64,
    started: f64,
    sent: f64,
    play: f64,
    clock: Option<i32>,
    played: bool,
    retries: u32,
    pub recap: Option<&'static str>,
}
fn follows(a: Step, b: Step) -> bool {
    match b {
        Earnings => matches!(a, Loss | Experience),
        Board => matches!(a, Loss | Experience | Earnings),
        Champion => matches!(a, Board | Grid),
        King => matches!(a, Board | Grid | Champion),
        First => a == Unknown,
        Second => matches!(a, Unknown | First),
        OpenBoard => matches!(a, First | Second),
        Matchup => a == OpenBoard,
        _ => b as u8 == a as u8 + 1,
    }
}
impl Restart {
    pub fn observe(
        &mut self,
        t: f64,
        img: Image<'_>,
        o: Options,
        c: Option<Clock>,
    ) -> Result<Option<Choice>, &'static str> {
        if !o.king && !o.run {
            return Ok(None);
        }
        let view = Screen(img);
        let street = c.is_some_and(|c| c.street);
        if !o.king && street {
            *self = Self::default();
            return Ok(None);
        }
        let live = c
            .filter(|c| {
                (1..24).contains(&c.seconds)
                    && if o.king {
                        c.street && view.scoreboard()
                    } else {
                        !c.street
                    }
            })
            .map(|c| c.seconds);
        if live.is_none() && self.last == Unknown && (!self.played || t - self.play > 45.) {
            return Ok(None);
        }
        let screen = if live.is_some() {
            Unknown
        } else if o.king {
            view.king(self.last)
        } else {
            view.run()
        };
        self.update(t, screen, o.king, live)
    }
    pub(super) fn update(
        &mut self,
        t: f64,
        s: Step,
        king: bool,
        live: Option<i32>,
    ) -> Result<Option<Choice>, &'static str> {
        if t <= self.frame || t - self.frame > 0.35 {
            self.candidate = Unknown;
        }
        if t < self.frame {
            *self = Self::default();
        }
        self.frame = t;
        if let Some(n) = live {
            if self.last != Unknown || t - self.play > 45. {
                *self = Self {
                    frame: t,
                    sent: f64::NEG_INFINITY,
                    ..Default::default()
                };
            }
            self.played |= self.clock.is_some_and(|x| x != n);
            self.clock = live;
            self.play = t;
            self.candidate = Unknown;
            return Ok(None);
        }
        let recap = matches!(s, First | Second);
        if self.last == Unknown {
            if !self.played || t - self.play > 45. || if king { s != Loss } else { !recap } {
                self.candidate = Unknown;
                return Ok(None);
            }
        } else {
            if t - self.started > 120. {
                return Err("Restart timed out. Check the game screen.");
            }
            if self.last == Start {
                if s == Start && t - self.sent > 10. {
                    return Err("The lineup stayed open after Start. Check the game screen.");
                }
                return Ok(Some(Choice::wait(
                    "Start pressed. Waiting for the next game.",
                )));
            }
            if self.last == Matchup && s != Matchup {
                return Ok(Some(Choice::wait(
                    "Start pressed. Waiting for the next Open Run.",
                )));
            }
        }
        let wait = Ok(Some(Choice::wait("Waiting for the next court screen.")));
        if self.candidate != s {
            self.candidate = s;
            self.since = t;
        }
        let swap = matches!((self.last, s), (TopPlayer, MoveTop) | (MoveTop, MoveMiddle));
        if s == Unknown
            || !swap && t - self.since < (if king { 0.035 } else { 0.25 })
            || t - self.sent < 0.18
        {
            return wait;
        }
        if s == self.last {
            if recap || s <= Earnings || t - self.sent < 4. || king && t - self.since < 1. {
                return wait;
            }
            if self.retries >= 2 {
                if s == Matchup {
                    return Err("The matchup stayed open after Start. Check the game screen.");
                }
                return wait;
            }
            self.retries += 1;
        } else {
            if !follows(self.last, s) {
                return wait;
            }
            if self.last == Unknown {
                self.started = t;
                self.recap = Some(if king {
                    "kingOfCourtLoss"
                } else {
                    "openRunRecap"
                });
            }
            self.retries = 0;
        }
        self.last = s;
        self.sent = t;
        let (button, reason) = match s {
            Loss | Experience | Earnings | First | Second => (A, "Continuing the recap."),
            Board | OpenBoard => (A, "Opening the court menu."),
            Grid => (1, "Moving to the champion row."),
            Champion => (4, "Moving to King of Court."),
            King => (A, "Selecting King of Court."),
            TopPlayer => (A, "Rearranging the matchup."),
            MoveTop => (2, "Moving your player to the middle."),
            MoveMiddle => (A, "Confirming your matchup."),
            MiddlePlayer => (1, "Moving to the first slot."),
            EmptyTop | EmptyBottom => (A, "Opening teammate selection."),
            FirstPicker => (8, "Moving to Buckets."),
            Buckets => (A, "Selecting Buckets."),
            TopFilled | MiddleFilled => (2, "Moving to the last slot."),
            SecondPicker | SecondPlayer => (8, "Moving to Walls."),
            Walls => (A, "Selecting Walls."),
            Start => (16, "Starting King of Court."),
            Matchup => (16, "Starting the next Open Run."),
            Unknown => return wait,
        };
        Ok(Some(Choice::new(Kind::Menu, reason).press(button, 90)))
    }
}
#[derive(Default)]
pub struct Skill {
    first: Option<f64>,
    seen: f64,
    pressed: Option<f64>,
    presses: u32,
}
impl Skill {
    pub fn press(&mut self, t: f64, img: Image<'_>, free: bool) -> bool {
        const WHITE: &[usize] = [
            1621, 91, 1624, 91, 1627, 91, 1621, 94, 1624, 94, 1627, 94, 1618, 95, 1630, 95, 1621,
            97, 1624, 97, 1627, 97, 1621, 110, 1627, 110,
        ]
        .as_slice();
        const BLACK: &[usize] = [
            1618, 100, 1630, 100, 1616, 104, 1631, 104, 1624, 107, 1615, 108, 1631, 108, 1617, 112,
            1624, 112, 1631, 112, 1624, 116,
        ]
        .as_slice();
        if t < self.seen || t - self.seen > 2. {
            *self = Self::default();
        }
        let misses = |points: &[usize], white: bool| {
            points
                .chunks_exact(2)
                .filter(|p| {
                    let [r, g, b] =
                        img.rgb((2 * p[0] + 1) * img.w / 5120, (2 * p[1] + 1) * img.h / 2880);
                    if white {
                        r.min(g).min(b) <= 115
                    } else {
                        r.max(g).max(b) >= 85
                    }
                })
                .count()
        };
        if misses(WHITE, true) > 1 || misses(BLACK, false) > 1 {
            if self.presses == 0 {
                self.first = None;
            }
            return false;
        }
        self.seen = t;
        let first = *self.first.get_or_insert(t);
        if !free || t - first < 0.4 || self.presses >= 3 || self.pressed.is_some_and(|v| t - v < 3.)
        {
            return false;
        }
        self.presses += 1;
        self.pressed = Some(t);
        true
    }
}
