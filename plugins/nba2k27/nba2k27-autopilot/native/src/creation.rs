//! Select a safe landing before requesting a script or a timed release.
use super::{
    choice::{Choice, Kind},
    coverage::Read,
    lines::{Lines, Shoes, Zone},
    moves::Moves,
    options::Options,
    route::{Search, lateral},
    screen::Screen,
};
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::court::Feet;
pub struct Offense<'a> {
    pub q: &'a Input,
    pub t: f64,
    pub clock: i32,
    pub goal: Zone,
    pub at: Feet,
    pub v: Feet,
    pub coast: Feet,
    pub others: &'a [Feet],
    pub has: bool,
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
}
#[derive(Default)]
pub struct Creation {
    read: Read,
    screen: Screen,
    corner: Option<Feet>,
    route: Option<Feet>,
    cut: Option<(Feet, f64)>,
    had: bool,
    possessions: u64,
    goal: Zone,
    clear: f64,
    arrival: Option<f64>,
    leave: bool,
}
impl Creation {
    pub fn reset(&mut self, moves: &mut Moves) {
        self.read.reset();
        self.screen = Screen::default();
        self.corner = None;
        self.route = None;
        self.cut = None;
        self.had = false;
        self.arrival = None;
        self.leave = false;
        self.goal = Zone::Off;
        moves.reset();
    }
    pub fn decide(&mut self, input: Offense<'_>, o: Options, moves: &mut Moves) -> Choice {
        let Offense {
            q,
            t,
            clock,
            goal: g,
            at,
            v,
            coast,
            others,
            has,
            hand,
            error,
            passer,
            height,
            heights,
            ring,
            block,
            shoes,
            valid,
            lines: l,
        } = input;
        if self.goal != g || self.had != has {
            self.reset(moves);
            self.goal = g;
            self.had = has;
            if has {
                self.possessions += 1;
            }
        }
        self.read.observe(t, at, v, others, height, heights);
        let r = &self.read;
        if let Some(choice) = moves.poll(t, q, g, at, r, l, o, valid, !others.is_empty()) {
            if !moves.pending() {
                self.route = None;
            }
            return choice;
        }
        let speed = v.len();
        let stop = at + coast;
        let margin = error + (speed * 0.055).min(1.2);
        let legal = l.eligible(g, at, margin);
        let safe = stop.len() <= o.limit(g) && l.eligible(g, stop, margin);
        let three = g == Zone::Three;
        let ahead = if r.taller() {
            (o.horizon + 0.2).min(1.)
        } else {
            o.horizon
        };
        let gap = r.gap(stop, ahead);
        let mut open = gap >= o.gap;
        let urgent = clock <= o.urgent;
        let balanced = speed <= 3.;
        let in_range = at.len() <= o.limit(g);
        let at_corner = three && l.in_corner(at);
        let corner = at_corner || three && l.in_corner(stop);
        let clear = !corner || shoes.clear(l, at, coast);
        if !at_corner || !has || at.x.abs() < 21. {
            self.arrival = None;
        } else if t - *self.arrival.get_or_insert(t) >= 2.5 && !clear {
            self.leave = true;
        }
        let corners = o.corner > 0 && !self.leave;
        if !corners {
            self.corner = None;
        }
        let ready = in_range && legal && safe && balanced && (!corner || o.corner > 0 && clear);
        let running = !urgent
            && self.corner.is_some_and(|p| {
                (at - p).len() > 2.
                    && (stop - p).len() > 1.5
                    && r.gap(p, o.horizon) >= o.gap.max(6.)
            });
        if clock <= 6 || urgent || !has || block || open {
            self.screen.active = false;
        }
        let blind = has && !three && o.create && o.avoid && !urgent && r.gap(at, 0.) > 10.;
        if blind && legal && safe && balanced && self.cut.is_none() {
            self.cut = Some((at, t));
            self.route = None;
        }
        let cut = self
            .cut
            .filter(|&(p, since)| {
                blind && t - since < 1.6 && lateral(p, at) < (o.gap * 0.75).min(3.5)
            })
            .map(|a| a.0);
        if cut.is_some() {
            open = false;
        }
        let preferred = o.preference(g, at) == 0.;
        let take = clock <= o.urgent.min(2)
            || (o.shoot || preferred || urgent) && (open || !o.avoid && gap >= 1.5);
        if has && !running && ready && take && (t >= moves.until || !others.is_empty() || urgent) {
            self.corner = None;
            return Choice::new(
                Kind::Shoot,
                if urgent {
                    "Taking a legal pull-up before the buzzer."
                } else {
                    "Balanced pull-up at the current opening."
                },
            );
        }
        if t < moves.until && !urgent {
            return Choice::wait("Reading the defender after the move.");
        }
        let search = Search {
            o,
            lines: l,
            read: r,
            bodies: others,
            goal: g,
            at,
            stop,
            clock,
            has,
            passer: if has { None } else { passer },
            possession: self.possessions,
            held: self.route,
        };
        if at_corner
            && corners
            && has
            && balanced
            && (open || urgent)
            && at.x.abs() >= 21.
            && (!clear || !legal || !safe || !in_range)
        {
            let p = search.pocket(at.x.signum());
            if l.eligible(g, p, error) {
                let dx = p.x - stop.x;
                let x = if dx.abs() < 0.18 || dx * (p.x - at.x) <= 0. {
                    0.
                } else {
                    (dx.abs() / 3.5).clamp(0.26, 0.55).copysign(dx)
                };
                let y = if !in_range || stop.y < -3. {
                    ((stop.y - p.y) / 4.).clamp(-0.55, 0.55)
                } else {
                    0.
                };
                return Choice::new(Kind::Move, "Setting both feet behind the corner line.")
                    .axes(x, y)
                    .to(p);
            }
        }
        if valid
            && has
            && !running
            && !balanced
            && legal
            && !moves.used_stop
            && o.quick
            && moves.quick()
            && hand != 0
            && clock > 1
            && r.gap(at, ahead) >= o.gap
            && (!safe || !open || coast.len() > 2.)
        {
            let end = at + v * 0.065;
            if (!three || corners || !l.in_corner(end))
                && end.len() <= o.limit(g)
                && l.eligible(g, end, margin)
                && r.gap(end, ahead) >= o.gap
            {
                self.screen.active = false;
                return moves.quick_stop(t, g, hand, end);
            }
        }
        let kind = if has { Kind::Move } else { Kind::Open };
        if !balanced && l.paint(stop) <= margin + 0.75 {
            let choice = Choice::new(kind, "Braking outside the paint.");
            return if l.side(at) {
                choice.axes(at.x.signum() * 0.7, 0.)
            } else {
                choice.axes(0., -0.7)
            };
        }
        if has && !running && !balanced && safe && (open || urgent) && (!corner || corners) {
            return Choice::new(Kind::Move, "Coasting into the opening.").to(stop);
        }
        if three && has && !running && legal && open && !in_range {
            let arc = o.within(g, l.spot(at, false));
            if (corners || !l.in_corner(arc))
                && l.eligible(g, arc, error)
                && r.gap(arc, ahead) >= o.gap
            {
                let stick = (arc - at).unit()
                    * (((arc - at).len() + v.dot(at.unit()) * 0.28) / 4.)
                        .clamp(if balanced { 0.3 } else { 0. }, 1.);
                return Choice::new(Kind::Move, "Approaching the open three-point line.")
                    .steer(stick)
                    .to(arc);
            }
        }
        if three
            && has
            && !running
            && !balanced
            && !urgent
            && in_range
            && legal
            && open
            && !safe
            && v.dot(at) < 0.
        {
            return Choice::new(Kind::Move, "Braking behind the three-point line.").to(at);
        }
        let held = self
            .corner
            .filter(|&p| three && has && (p - at).len() < 12.);
        self.corner = if three && corners && (!urgent || held.is_some()) {
            search.corner(error, self.corner)
        } else {
            None
        };
        if held.is_none_or(|p| self.corner.is_some_and(|a| a.x * p.x > 0.)) {
            self.clear = t;
        } else if urgent {
            self.corner = None;
        } else if t - self.clear < 0.5 {
            self.corner = held;
        }
        let mut route = None;
        if self.corner.is_some() && o.corner < 100 && !running && held.is_none() {
            route = search.route(error, None, self.corner);
            if route != self.corner {
                self.corner = None;
            }
        }
        if has && !open && !urgent && clock > 6 && !block && o.create && o.screens && cut.is_none()
        {
            let call = moves.count == 0
                && speed <= 7.
                && l.clearance(g, at) >= -2.
                && r.guard.is_some_and(|b| {
                    (b.at + b.v * ahead - at).len() <= o.gap + 1.5
                        && (r.taller() || others.len() >= 2 || b.n >= 6)
                })
                && self
                    .corner
                    .is_none_or(|p| r.taller() || r.congestion(at, l.waypoint(at, p)) > 1.);
            if let Some(d) = self
                .screen
                .plan(t, g, at, r, l, error + 0.15, call, ring, o)
            {
                return d;
            }
        } else {
            self.screen.active = false;
        }
        if valid
            && self.corner.is_none()
            && has
            && !open
            && hand != 0
            && !urgent
            && o.create
            && o.dribbles
            && moves.dribbles()
            && moves.count < o.moves
            && (moves.count == 0 || o.counters)
        {
            if let Some(d) = moves.create(t, g, at, v, hand, margin, r, l, o) {
                return d;
            }
        }
        self.route = self
            .corner
            .or(route)
            .or_else(|| search.route(margin, cut, None));
        if self.route.is_none() && margin > error {
            self.route = search.route(error, cut, None);
        }
        let Some(target) = self.route else {
            return Choice::wait("No safe landing inside the selected zone.");
        };
        if urgent
            && has
            && ready
            && (r.gap(target, o.horizon) < gap + 1.
                || (target - at).len() / 14. + 1. >= clock as f64)
        {
            return Choice::new(Kind::Shoot, "Best remaining legal pull-up.");
        }
        let w = l.waypoint(at, target);
        let mut path = w - at;
        if w == target && (target - stop).dot(path) > 0. {
            path = target - stop;
        } else {
            path = path.unit() * (path.len() - coast.dot(path.unit()).max(0.)).max(0.);
        }
        let remaining = path.len();
        let mut stick = path.unit()
            * (remaining / if self.corner.is_some() { 3.5 } else { 6. })
                .clamp(if balanced && !in_range { 0.3 } else { 0. }, 1.);
        if !balanced && stick.dot(v) < 0. && l.eligible(g, at, 0.) {
            stick = stick - v.unit() * stick.dot(v.unit());
        }
        let why = if self.corner.is_some() {
            if (target - at).len() < 1. {
                "Spacing in the open corner."
            } else {
                "Running to the open corner."
            }
        } else if !has {
            if passer.is_some() {
                "Moving into a clear passing lane."
            } else {
                "Spacing for a pass."
            }
        } else if cut.is_some() {
            "Creating lateral space before rechecking coverage."
        } else if urgent {
            "Seeking a legal pull-up."
        } else if !open && o.dribbles && !moves.dribbles() {
            "Dribble Moves unavailable. Finding space on foot."
        } else {
            "Moving to a clear pull-up."
        };
        let d = Choice::new(kind, why).steer(stick).to(target);
        if self.corner.is_some() && remaining > 12. && stick.y < -0.25 {
            d.run()
        } else {
            d
        }
    }
}
