use super::{
    choice::{Choice, Kind, X, Y},
    flight::Flight,
};
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    Image, ball,
    court::{Feet, ft},
    defense::{Move, Settings},
    drive::Stance,
    drives, foot, point,
    sense::Sense,
};
const NEVER: f64 = f64::NEG_INFINITY;
#[derive(Clone, Copy, Default, PartialEq, Eq)]
pub enum Cue {
    #[default]
    None,
    Held,
    Close,
    Raised,
    Flight,
    Rim,
    Carom,
}
#[derive(Clone, Copy, Default)]
pub struct Handler {
    close: bool,
    side: i16,
    height: f64,
    repeated: bool,
}
fn classify(p: &Person, ball: Point, marker: Point, aspect: f64) -> (Cue, Handler) {
    let h = p.bounds.height;
    let at = foot(p);
    let height = (ball.y - p.bounds.top) / h;
    let close =
        (at.x - marker.x).abs() * aspect <= h * 0.65 && (at.y - marker.y + 0.025).abs() <= h * 0.23;
    let side = if ball.x == at.x {
        0
    } else {
        (ball.x - at.x).signum() as i16
    };
    let cue = if height <= 0.2 {
        Cue::Raised
    } else if height >= 0.42 && close {
        Cue::Close
    } else {
        Cue::Held
    };
    (
        cue,
        Handler {
            close,
            side,
            height,
            repeated: false,
        },
    )
}
#[derive(Default)]
pub struct Watch {
    flight: Flight,
    sense: Sense,
    opponents: Vec<Person>,
    ball: ball::Search,
}
impl Watch {
    pub fn reset(&mut self) {
        self.flight.reset();
        self.sense = Sense::default();
    }
    pub fn observe(
        &mut self,
        q: &Input,
        v: &View<'_>,
        people: &[Person],
        marker: Option<Point>,
        clock: i32,
        rebound: bool,
    ) -> (Cue, Handler) {
        let (mut cue, h) = if let Some(m) = marker.filter(|_| (1..24).contains(&clock)) {
            self.read(q, v, people, m)
        } else {
            (Cue::None, Handler::default())
        };
        if rebound && (1..=24).contains(&clock) {
            let f = self.flight.observe(q, v, clock == 24);
            if f != Cue::None {
                cue = f;
            }
        } else {
            self.flight.reset();
        }
        (cue, h)
    }
    fn read(&mut self, q: &Input, v: &View<'_>, people: &[Person], m: Point) -> (Cue, Handler) {
        let img = Image::new(v);
        let mut found = None;
        let opponent = |p: &&Person| {
            p.confidence >= 0.45
                && p.bounds.height >= 0.06
                && (foot(p).x - m.x).abs() + (foot(p).y - m.y + 0.025).abs() >= 0.035
        };
        if drives(q) {
            self.opponents.clear();
            self.opponents
                .extend(people.iter().filter(opponent).copied());
            let view = View {
                request: v.request,
                pixels: v.pixels,
                mask: v.mask,
                history: v.history,
                people: &self.opponents,
                objects: v.objects,
                lines: v.lines,
            };
            let b = self.sense.observe(q, &view);
            let h = Handler {
                repeated: b.repeated,
                ..Default::default()
            };
            if b.contested {
                return (Cue::Held, h);
            }
            let (Some(ball), Some(p)) = (b.observed, b.handler.and_then(|i| self.opponents.get(i)))
            else {
                return (Cue::None, h);
            };
            let (cue, mut h) = classify(p, ball, m, img.aspect());
            h.repeated = b.repeated;
            return (cue, h);
        }
        for p in people.iter().filter(opponent) {
            let mut side = self.ball.orange(img, p);
            if side == 0 {
                side = ball::street(img, p);
            }
            if side == 0 {
                continue;
            }
            if found.is_some() {
                return (Cue::Held, Handler::default());
            }
            let wrist = p.keypoints[if side < 0 { 9 } else { 10 }];
            found = Some(classify(p, point(wrist.x, wrist.y), m, img.aspect()));
        }
        found.unwrap_or_default()
    }
}
#[derive(Default)]
pub struct Defense {
    raised: f64,
    released: f64,
    reach: Option<f64>,
    dribble: f64,
    jumped: bool,
    jump: Option<f64>,
    confirmed: bool,
    flight: f64,
    close: f64,
    contest: f64,
    wrist: f64,
    stance: Stance,
}
impl Defense {
    pub fn reset(&mut self) {
        self.raised = NEVER;
        self.released = NEVER;
        self.dribble = NEVER;
        self.close = NEVER;
        self.contest = 0.;
        self.stance = Stance::default();
        self.flight = NEVER;
        self.jumped = false;
        self.confirmed = false;
    }
    pub fn decide(&mut self, t: f64, guard: Move, cue: Cue, h: Handler, o: Settings) -> Choice {
        if !guard.tracked {
            self.reset();
            return Choice::wait(guard.status);
        }
        let mut d = Choice::new(Kind::Defend, guard.status).steer(guard.stick);
        d.sprint = guard.sprint;
        d.target = guard.target;
        let Some(p) = guard.at else {
            self.reset();
            return d;
        };
        let speed = guard.stick.len();
        let mut gap = guard.target.map_or(
            if h.close && cue != Cue::None {
                0.
            } else {
                f64::INFINITY
            },
            |a| (a - p).len(),
        );
        if o.paint {
            gap = gap.min(p.len());
        }
        let set = !guard.sprint && speed < 0.8;
        let inside = p.len() <= 8. && gap <= 7.;
        let engaged = h.close && cue != Cue::None && set;
        let consecutive = engaged && t > self.close && t - self.close <= 0.22;
        let fresh = !h.repeated;
        d.clamp = o.smart && self.stance.update(t, gap, speed, guard.sprint);
        if !consecutive || h.height > 0.38 {
            self.contest = 0.;
        } else if fresh && cue == Cue::Raised && self.wrist - h.height >= 0.055 {
            self.contest = t + 0.24;
        }
        let contest = engaged && t < self.contest;
        if fresh || !engaged {
            self.close = if engaged { t } else { NEVER };
            self.wrist = h.height;
        }
        d.hands =
            o.hands && !guard.sprint && (inside || set && (d.clamp || speed <= 0.12 || contest));
        if d.clamp && engaged && !contest && cue == Cue::Close {
            d.shade = h.side;
        }
        let can_jump = p.len() <= 8. && self.jump.is_none_or(|a| t - a > 0.95);
        if o.rebound && matches!(cue, Cue::Flight | Cue::Rim | Cue::Carom) {
            if t - self.flight > 0.65 && t - self.released > 1.45 {
                self.jumped = false;
            }
            self.flight = t;
            self.raised = NEVER;
            self.confirmed = false;
            let jump = !self.jumped && cue == Cue::Rim && can_jump;
            if jump {
                self.jump = Some(t);
                self.jumped = true;
            }
            return board(p, jump, o.smart);
        }
        if cue == Cue::None && (0.0..=0.26).contains(&(t - self.flight)) {
            return board(p, false, o.smart);
        }
        if cue != Cue::None {
            self.flight = NEVER;
            self.released = NEVER;
            if fresh || cue != Cue::Raised {
                self.confirmed = cue == Cue::Raised && t > self.raised && t - self.raised <= 0.3;
                self.raised = if cue == Cue::Raised { t } else { NEVER };
            }
            self.jumped = false;
        } else if o.rebound && self.confirmed && (0.09..=0.35).contains(&(t - self.raised)) {
            self.released = self.raised;
            self.raised = NEVER;
        }
        if o.rebound && (0.0..=1.45).contains(&(t - self.released)) && !self.jumped {
            self.jumped = can_jump && t - self.released >= 0.72;
            if self.jumped {
                self.jump = Some(t);
            }
            return board(p, self.jumped, o.smart);
        }
        let low = cue == Cue::Close;
        let confirmed = low && fresh && t > self.dribble && t - self.dribble <= 0.2;
        if fresh || !low {
            self.dribble = if low { t } else { NEVER };
        }
        if o.steal && confirmed && self.reach.is_none_or(|a| t - a >= 2.5) {
            self.reach = Some(t);
            return Choice::new(Kind::Steal, "Reaching for a low dribble.")
                .steer(guard.stick)
                .press(X, 70);
        }
        d
    }
}
fn board(p: Feet, jump: bool, smart: bool) -> Choice {
    let delta = ft(0., 3.) - p;
    let boxing = !jump && delta.len() <= 4.5;
    let stick = delta.unit() * ((delta.len() - 1.) / 4.).clamp(0., if boxing { 0.4 } else { 1. });
    let mut d = Choice::new(
        Kind::Rebound,
        if jump {
            "Jumping for the rebound."
        } else if boxing {
            "Boxing out under the basket."
        } else {
            "Moving to the rim."
        },
    )
    .steer(stick);
    d.clamp = boxing && smart;
    d.sprint = delta.len() > 9.;
    if jump { d.press(Y, 70) } else { d }
}
