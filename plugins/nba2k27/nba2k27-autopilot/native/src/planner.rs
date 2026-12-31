use super::{
    choice::{A, Choice, Kind},
    coverage::{self, Momentum},
    creation::{Creation, Offense},
    defense::{Cue, Defense, Handler},
    lines::{Lines, Shoes, Zone},
    moves::Moves,
    options::Options,
    tracker::Phase,
};
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    court::{Feet, ft},
    defense::Move,
};
const NEVER: f64 = f64::NEG_INFINITY;
pub struct Scene<'a> {
    pub q: &'a Input,
    pub t: f64,
    pub phase: Phase,
    pub clock: i32,
    pub goal: Zone,
    pub at: Option<Feet>,
    pub others: &'a [Feet],
    pub mine: bool,
    pub hand: i32,
    pub error: f64,
    pub passer: Option<Feet>,
    pub height: Option<f64>,
    pub heights: &'a [(Feet, f64)],
    pub ring: Option<Feet>,
    pub block: bool,
    pub shoes: Shoes,
    pub valid: bool,
    pub lines: Lines,
    pub inbound: bool,
    pub window: bool,
    pub rematch: bool,
    pub out: bool,
    pub reset: bool,
    pub near: bool,
    pub teammate: bool,
    pub guard: Move,
    pub cue: Cue,
    pub handler: Handler,
    pub deep: bool,
    pub front: bool,
    pub protected: bool,
}
#[derive(Default)]
pub struct Planner {
    creation: Creation,
    defense: Defense,
    momentum: Momentum,
    gained: Option<f64>,
    sent: bool,
    retried: bool,
    received: bool,
    last_pass: f64,
    last_window: f64,
    opponent: f64,
    front: Option<f64>,
    recover: f64,
    defending: bool,
    attacked: bool,
    returns: f64,
    possession: f64,
    back: f64,
    previous: Option<Feet>,
    observed: f64,
    coast: Feet,
    last_call: f64,
    possible: f64,
}
impl Planner {
    pub fn new() -> Self {
        let mut p = Self {
            last_pass: NEVER,
            last_window: NEVER,
            opponent: NEVER,
            possession: NEVER,
            last_call: NEVER,
            possible: NEVER,
            ..Default::default()
        };
        p.defense.reset();
        p
    }
    pub fn decide(&mut self, s: &Scene<'_>, o: Options, m: &mut Moves) -> Choice {
        let t = s.t;
        let clock = s.clock;
        let attacking = s.phase == Phase::Attack;
        let live = (1..24).contains(&clock);
        if !attacking
            || !live
            || s.inbound
            || s.at.is_none_or(|p| p.y > 30.)
            || t <= self.observed
            || self
                .previous
                .zip(s.at)
                .is_some_and(|(a, b)| (a - b).len() > 10.)
        {
            self.creation.reset(m);
            self.momentum.reset();
        }
        let carom = s.phase == Phase::Defend
            && clock == 24
            && s.cue == Cue::Carom
            && !s.reset
            && !s.inbound
            && !s.window;
        if s.phase != Phase::Defend || !carom && !live || s.inbound {
            self.defense.reset();
        }
        if !attacking || !live {
            self.possession = NEVER;
        } else if s.mine || s.hand != 0 {
            self.possession = t;
        }
        let has = s.mine || s.hand != 0 || (0.0..=0.45).contains(&(t - self.possession));
        let defense = !s.out && (s.reset || carom || s.phase == Phase::Defend && live);
        if defense && !self.defending {
            self.recover = if s.reset || self.attacked || self.sent {
                t + 1.5
            } else {
                0.
            };
        }
        if defense || s.out {
            self.attacked = false;
        } else if attacking {
            self.attacked = true;
        }
        self.defending = defense;
        if defense {
            self.received = false;
            self.last_call = NEVER;
            self.possible = NEVER;
        }
        if attacking && clock > 0 {
            if s.mine || s.hand != 0 {
                self.received = true;
            }
            if s.near {
                self.possible = t + 0.25;
            }
        }
        self.coast = Feet::default();
        let mut d = self.plan(s, o, m, has);
        if let Some(at) = s.at.filter(|_| {
            attacking && !s.out && matches!(d.kind, Kind::Run | Kind::Move | Kind::Open)
        }) {
            bounds(&mut d, s.goal, at, at + self.coast);
        }
        self.momentum.sent(
            t,
            if matches!(d.kind, Kind::Wait | Kind::Shoot) {
                Feet::default()
            } else {
                d.stick
            },
            d.sprint,
        );
        if d.kind == Kind::Inbound {
            self.received = false;
            self.possible = NEVER;
            self.possession = NEVER;
            self.last_call = t + 0.09;
            if !(o.dont_pass && s.protected) {
                d.repeat = true;
                d = d.press(A, 70);
            }
            return d;
        }
        if has
            || o.dont_pass && (self.received || s.protected)
            || matches!(d.kind, Kind::Menu | Kind::Shoot)
            || d.action.sequence != 0
            || t < self.possible
        {
            return d;
        }
        if d.kind == Kind::Run && (0.0..=0.21).contains(&(t - self.last_pass)) {
            d.repeat = true;
            return d;
        }
        if !attacking || !live || s.out || !s.teammate || t - self.last_call + 1e-6 < o.interval {
            return d;
        }
        if !o.dont_pass
            && (!matches!(d.kind, Kind::Run | Kind::Open)
                || s.passer
                    .is_some_and(|p| s.at.is_none_or(|a| !coverage::open(p, a, s.others))))
        {
            return d;
        }
        self.last_call = t;
        d.reason = "Calling for the ball.";
        d.press(A, 70)
    }
    fn plan(&mut self, s: &Scene<'_>, o: Options, m: &mut Moves, has: bool) -> Choice {
        let t = s.t;
        let clock = s.clock;
        let phase = s.phase;
        let g = s.goal;
        if s.rematch && o.rematch && matches!(phase, Phase::Unknown | Phase::Stopped) {
            return Choice::new(Kind::Menu, "Advancing past the post-game menu.").press(A, 70);
        }
        if phase != Phase::Attack {
            self.gained = None;
        }
        let settled = phase == Phase::Attack && {
            let start = *self.gained.get_or_insert(t);
            s.at.is_some_and(|p| t - start >= if p.y > 42. { 0.15 } else { 0.4 })
        };
        let previous = self.previous;
        let dt = t - self.observed;
        self.observed = t;
        let live = phase == Phase::Attack && clock > 0;
        self.previous = s.at.filter(|_| live && clock < 24);
        if !live || clock == 24 {
            self.back = 0.;
        }
        let reset = clock == 24 && (s.inbound || s.window) && !live;
        if s.rematch || s.out || clock == 0 {
            self.opponent = NEVER;
        } else if phase == Phase::Defend && clock > 0 {
            self.opponent = t;
        }
        if s.out || self.defending || clock == 0 || t < self.last_pass || s.rematch {
            self.sent = false;
            self.returns = 0.;
            self.back = 0.;
            self.last_window = NEVER;
        } else if reset && phase != Phase::Unknown {
            self.last_window = t;
            if s.inbound
                && (!self.sent
                    || s.window && !self.retried && t - self.last_pass >= o.interval.max(2.))
            {
                self.retried = self.sent;
                self.sent = true;
                self.last_pass = t;
                self.returns = t + 3.5;
                self.front = None;
                return Choice::new(Kind::Inbound, "Inbounding and sprinting upcourt.")
                    .axes(0., 1.)
                    .run();
            }
        } else if live {
            if clock >= 22
                && ((0.0..=1.25).contains(&(t - self.opponent))
                    || (0.0..=2.).contains(&(t - self.last_window)))
                && (self.sent || s.at.is_none_or(|p| p.y > 30.))
            {
                self.returns = self.returns.max(t + 3.25);
                self.front = None;
            }
            self.opponent = NEVER;
            self.last_window = NEVER;
            self.sent = false;
        }
        if live && clock < 24 && s.at.map_or(s.front, |p| p.y < 20.) {
            self.returns = 0.;
            self.back = 0.;
        }
        if t < self.returns
            && live
            && clock < 24
            && s.at.is_some_and(|p| (0.0..=30.).contains(&p.y))
        {
            let since = *self.front.get_or_insert(t);
            if g == Zone::Three || t - since >= 0.12 {
                self.returns = 0.;
                self.back = 0.;
            }
        } else {
            self.front = None;
        }
        let hidden = self.returns > 0.
            && t < self.returns + 1.25
            && dt > 0.
            && dt <= 0.35
            && live
            && (19..24).contains(&clock)
            && s.at.is_none();
        if t < self.returns || hidden {
            if live && s.at.is_some_and(|p| p.y > 42.) {
                self.back = t + 0.65;
            }
            let mut x = 0.;
            if let Some(p) = s.at.filter(|p| p.y > 30.) {
                if live {
                    x = (-p.x / 30.).clamp(-0.55, 0.55);
                }
                if let Some(a) = s.passer.filter(|_| !has) {
                    x = coverage::run(p, a, s.others);
                }
            }
            return Choice::new(Kind::Run, "Sprinting after the inbound.")
                .axes(x, 1.)
                .run();
        }
        if s.out || matches!(phase, Phase::Unknown | Phase::Stopped) {
            return Choice::wait("Ball is not in play.");
        }
        if self.defending {
            if let Some(p) = s.at {
                if p.y <= 30. {
                    self.recover = 0.;
                } else {
                    self.recover = self.recover.max(t + 0.4);
                    let x = if s.guard.tracked && s.guard.target.is_some() {
                        s.guard.stick.x
                    } else {
                        -p.x / 27.
                    };
                    return Choice::new(Kind::Defend, "Recovering toward the assigned lane.")
                        .axes(x.clamp(-0.65, 0.65), 1.)
                        .run();
                }
            } else if t < self.recover {
                return Choice::new(Kind::Defend, "Sprinting back through the camera turn.")
                    .axes(0., 1.)
                    .run();
            }
            return self.defense.decide(
                t,
                s.guard,
                if s.reset { Cue::None } else { s.cue },
                s.handler,
                o.defense,
            );
        }
        if let Some(p) = s.at.filter(|p| clock == 24 && p.y > 42.) {
            if phase == Phase::Defend && s.guard.tracked && s.guard.stick.y < -0.5 {
                return Choice::new(Kind::Defend, "Recovering on defense.")
                    .steer(s.guard.stick)
                    .run();
            }
            if settled {
                return Choice::new(Kind::Run, "Running upcourt.")
                    .axes((-p.x / 30.).clamp(-0.55, 0.55), 1.)
                    .run();
            }
        }
        if !(1..24).contains(&clock) {
            return Choice::wait("Waiting for the clock to restart.");
        }
        let Some(at) = s.at.filter(|p| p.len().is_finite()) else {
            if s.deep && live || t < self.back {
                return Choice::new(Kind::Run, "Reacquiring in the backcourt.")
                    .axes(0., 1.)
                    .run();
            }
            return Choice::wait("Your player is not visible.");
        };
        self.back = 0.;
        let l = s.lines;
        if l.paint(at) <= s.error.max(1.) {
            self.creation.reset(m);
            self.momentum.reset();
            let side = l.side(at);
            let sign = if at.x < 0. { -1. } else { 1. };
            let exit = l.spot(
                if side {
                    ft(sign * l.lane(sign), at.y.max(0.))
                } else {
                    ft(at.x, l.top())
                },
                g == Zone::Mid,
            );
            let d = Choice::new(
                if has { Kind::Move } else { Kind::Open },
                "Clearing the paint.",
            )
            .to(exit);
            return if side {
                d.axes(sign, 0.)
            } else {
                d.axes(0., -1.)
            };
        }
        if !settled {
            return Choice::wait("Waiting for the camera to settle.");
        }
        if at.y > 30. {
            let path = Lines::default().waypoint(at, ft(0., 24.)) - at;
            let mut stick = path.unit() * (path.len() / 10.).min(1.);
            if let Some(p) = s.passer.filter(|_| !has) {
                stick.x = coverage::run(at, p, s.others);
            }
            if at.y > 42. && at.x.abs() < 22. {
                self.back = t + 0.65;
            }
            return Choice::new(Kind::Run, "Running upcourt.")
                .axes(stick.x, (-stick.y).max(0.5))
                .run();
        }
        if previous.is_some_and(|p| dt > 0. && dt <= 0.35 && (p - at).len() > 28. * dt + 0.75) {
            self.creation.reset(m);
            self.momentum.reset();
            if at.y < 0. {
                return Choice::new(Kind::Move, "Recovering from the baseline.")
                    .axes(-at.x.signum() * 0.35, -0.65);
            }
            return Choice::wait("Rechecking position after a camera cut.");
        }
        let v = self.momentum.velocity(t, at);
        self.coast = self.momentum.coast(t, v);
        self.creation.decide(
            Offense {
                q: s.q,
                t,
                clock,
                goal: g,
                at,
                v,
                coast: self.coast,
                others: s.others,
                has,
                hand: s.hand,
                error: s.error,
                passer: s.passer,
                height: s.height,
                heights: s.heights,
                ring: s.ring,
                block: s.block || !s.mine,
                shoes: s.shoes,
                valid: s.valid,
                lines: l,
            },
            o,
            m,
        )
    }
}
fn bounds(d: &mut Choice, g: Zone, p: Feet, ahead: Feet) {
    let room = 25. - ahead.x.abs();
    let mut x = d.stick.x;
    let mut y = -d.stick.y;
    if room < 3. && x * ahead.x > 0. {
        let corner = g == Zone::Three && d.target.is_some_and(|v| v.y <= 10. && v.x.abs() >= 22.);
        let cap = if corner {
            ((room - 1.05) / 1.25).clamp(0., 1.)
        } else {
            ((room - 1.5) / 1.5).clamp(0., 1.)
        };
        x = if g == Zone::Three {
            x.abs().min(cap).copysign(x)
        } else {
            x * cap
        };
    }
    if room < 0.75 {
        x = -ahead.x.signum() * 0.45;
    }
    if ahead.y < 3. && y > 0. {
        y *= (ahead.y / 3.).clamp(0., 1.);
    }
    if ahead.y < -1. {
        y = y.min(-0.45);
    }
    if p.y > 86. && y < 0. {
        y = 0.;
    }
    let corner = g == Zone::Three && d.target.is_some() && p.y > 10. && room >= 4.;
    d.stick = ft(x, -y);
    d.sprint &= (p.y > 25. || corner) && room >= 1.5;
}
