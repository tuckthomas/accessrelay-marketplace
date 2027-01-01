use super::{
    arrows::Arrows,
    basket::Basket,
    court::*,
    drive::{History, Stance},
    identity::Player,
    sense::Sense,
    *,
};
#[derive(Clone, Copy)]
pub struct Settings {
    pub distance: f64,
    pub aggression: f64,
    pub lead: f64,
    pub smoothing: f64,
    pub smart: bool,
    pub hands: bool,
    pub rebound: bool,
    pub steal: bool,
    pub on_ball: bool,
    pub paint: bool,
}
impl Settings {
    pub fn read(s: &Value) -> Result<Self, i32> {
        let number = |name: &str, d: f64, lo: f64, hi: f64| -> Result<f64, i32> {
            let v = match s.get(name) {
                None => d,
                Some(n) => n.as_f64().ok_or(INVALID)?,
            };
            (lo..=hi).contains(&v).then_some(v).ok_or(INVALID)
        };
        let flag = |name: &str, d: bool| match s.get(name) {
            None => Ok(d),
            Some(v) => v.as_bool().ok_or(INVALID),
        };
        let strategy = |name: &str| match s.get(name) {
            None => Ok(None),
            Some(v) => match v.as_str() {
                Some("sagZone") => Ok(Some(false)),
                Some("ballHandler") => Ok(Some(true)),
                _ => Err(INVALID),
            },
        };
        Ok(Self {
            distance: number("distance", 5., 2., 10.)?,
            aggression: number("aggression", 85., 10., 100.)? / 100.,
            lead: number("prediction", 200., 0., 350.)? / 1000.,
            smoothing: number("smoothing", 30., 0., 85.)? / 100.,
            smart: flag("smartLt", true)?,
            hands: flag("handsUp", true)?,
            rebound: flag("rebound", true)?,
            steal: flag("attemptSteals", false)?,
            on_ball: strategy("strategy")?
                .or(strategy("defenseMode")?)
                .unwrap_or(false),
            paint: flag("sitPaint", false)?,
        })
    }
}
#[derive(Default)]
pub struct Tracking {
    pub basket: Basket,
    pub marker: marker::Marker,
    rim: Option<(Rim, f64)>,
    bar: Option<(Point, f64)>,
}
impl Tracking {
    pub fn observe(
        &mut self,
        t: f64,
        img: Image<'_>,
    ) -> (Option<Rim>, Option<Point>, Option<Point>) {
        self.bar = self.bar.filter(|&(_, at)| t - at <= 0.3);
        self.rim = self.rim.filter(|&(_, at)| t - at <= 0.25);
        let marker = self.marker.observe(img, self.bar.map(|x| x.0));
        if marker.is_some() && self.bar.is_none() {
            self.rim = None;
        }
        if let Some(mut rim) = self.basket.find(t, img, self.rim.map(|x| x.0)) {
            let expected = rim.y * 0.155 / img.aspect();
            rim.width = rim.width.clamp(expected * 0.85, expected * 1.1);
            if let Some((old, _)) = self.rim
                && (old.x - rim.x).abs() < 0.04
                && (old.y - rim.y).abs() < 0.04
            {
                rim.width = 0.6 * old.width + 0.4 * rim.width;
            }
            self.rim = Some((rim, t));
        }
        if let Some(m) = marker {
            self.bar = self.rim.map(|_| (m, t));
        }
        (self.rim.map(|r| r.0), marker, self.bar.map(|r| r.0))
    }
}
pub fn lane(r: Rim, img: Image<'_>) -> Option<Court> {
    if !(0.18..=0.32).contains(&r.y) || !img.full() {
        return None;
    }
    let step = (img.h / 180).max(2);
    let mut previous = 0;
    let mut best = 0;
    let mut result = None;
    let low = |x, y| {
        let [r, g, b] = img.rgb(x, y);
        r.min(g).min(b)
    };
    for n in 0..=img.h / 5 {
        let width = r.y * (0.13 + n as f64 * 0.3 / img.h as f64) / img.aspect();
        let Some(court) = Court::project(Rim { width, ..r }, img.aspect(), 1.) else {
            continue;
        };
        let left = court.screen(ft(-8., 13.75));
        let right = court.screen(ft(8., 13.75));
        let y = (left.y * img.h as f64).round_ties_even() as usize;
        if y == previous
            || y < step
            || y as f64 >= 0.85 * img.h as f64
            || left.x < 0.01
            || right.x > 0.99
        {
            continue;
        }
        previous = y;
        let mut sides = [0; 2];
        for k in 0..48 {
            let x =
                ((left.x + (right.x - left.x) * (k as f64 + 0.5) / 48.) * img.w as f64) as usize;
            let v = low(x, y);
            if v >= 143 && v - low(x, y - step) >= 18 && v - low(x, y + step) >= 18 {
                sides[k / 24] += 1;
            }
        }
        let n = sides[0] + sides[1];
        if sides[0] >= 5 && sides[1] >= 5 && n >= 20 && n > best {
            best = n;
            result = Some(court);
        }
    }
    result
}
#[derive(Default, Clone, Copy)]
pub struct Move {
    pub at: Option<Feet>,
    pub target: Option<Feet>,
    pub stick: Feet,
    pub sprint: bool,
    pub tracked: bool,
    pub status: &'static str,
    /// How the detector's ball handler compares with the one used here.
    pub comparison: u32,
}
impl Move {
    pub fn wait(status: &'static str) -> Self {
        Self {
            status,
            ..Default::default()
        }
    }
    fn active(
        at: Feet,
        target: Option<Feet>,
        stick: Feet,
        sprint: bool,
        status: &'static str,
    ) -> Self {
        Self {
            at: Some(at),
            target,
            stick,
            sprint,
            tracked: true,
            status,
            comparison: 0,
        }
    }
    pub fn apply(&self, d: &mut Decision, court: Option<Court>, sprint: bool) -> Result<(), i32> {
        d.message.put(self.status)?;
        if self.tracked {
            d.flags |= ACTIVE;
            d.x = self.stick.x;
            d.y = -self.stick.y;
        }
        if self.sprint && sprint {
            d.flags |= SPRINT;
        }
        if let (Some(at), Some(c)) = (self.target, court)
            && let p = c.screen(at)
            && p.valid()
        {
            d.flags |= HAS_TARGET;
            d.target = p;
        }
        Ok(())
    }
}
pub fn guard_point(player: Feet, opponent: Feet, cushion: f64) -> Feet {
    let lane = opponent.unit();
    let n = opponent.len();
    let gap = (n - player.dot(lane)).clamp((n * 0.25).min(1.2), cushion.min(n * 0.5));
    lane * (n - gap).min(23.)
}
pub fn in_lane(p: Feet) -> bool {
    p.x.abs() <= 9. && (-3.0..=14.).contains(&p.y) && p.len() <= 14.
}
pub fn paint_target(drive: Option<Feet>) -> Feet {
    let Some(drive) = drive.filter(|&p| in_lane(p)) else {
        return ft(0., 3.);
    };
    let p = drive.unit() * (drive.len() - 2.).clamp(0., 4.5);
    ft(p.x.clamp(-3.5, 3.5), p.y.max(0.))
}
#[derive(Default)]
pub struct Guard {
    last: Option<(Feet, f64)>,
    assignment: Option<(Feet, f64)>,
    tracking: bool,
    correction: Feet,
    own: History,
    opponent: History,
    velocity: Feet,
    pub predicted: Option<Feet>,
}
impl Guard {
    pub fn decide(
        &mut self,
        t: f64,
        o: Settings,
        at: Option<Feet>,
        handler: Option<Feet>,
        assignment: Option<Feet>,
        coast: bool,
    ) -> Move {
        self.predicted = None;
        if let Some(p) = assignment
            && !coast
        {
            self.assignment = Some((p, t));
        }
        let retained = self
            .assignment
            .filter(|&(_, s)| assignment.is_none() && (0.0..=1.25).contains(&(t - s)));
        let matchup = assignment.or_else(|| handler.filter(|_| o.on_ball && retained.is_none()));
        if self.tracking != assignment.is_some() || matchup.is_none() {
            self.opponent.clear();
            self.correction = Feet::default();
        }
        self.tracking = assignment.is_some();
        if let Some(p) = at {
            self.velocity = self.own.observe(t, p).velocity;
            self.last = Some((p, t));
        }
        if o.paint {
            let Some(player) = at else {
                return Move::wait("Waiting for the player in the paint.");
            };
            let drive = handler
                .filter(|&p| in_lane(p))
                .or_else(|| assignment.filter(|&p| !coast && in_lane(p)));
            let offset = paint_target(drive) - player;
            let speed = self.velocity.dot(offset.unit()).max(0.);
            let remaining = offset.len() - speed * o.lead - speed * speed / 70.;
            let power = ((remaining - 0.95) / 5.).clamp(0., 1.);
            let mut stick =
                offset.unit() * (power * if remaining > 9. { 1. } else { o.aggression });
            if stick.len() > 0.1
                && stick.dot(self.correction) > 0.
                && stick.len() > self.correction.len()
                && remaining <= 9.
            {
                stick = stick + (self.correction - stick) * o.smoothing;
            }
            self.correction = stick;
            return Move::active(
                player,
                drive,
                stick,
                remaining > 9.,
                if remaining > 9. {
                    "Returning to the paint."
                } else if drive.is_some() {
                    "Contesting a drive at the rim."
                } else {
                    "Holding the paint."
                },
            );
        }
        let mut drive = 0.;
        if let Some(p) = matchup {
            let body = if coast {
                drive::Body {
                    at: p,
                    ..Default::default()
                }
            } else {
                self.opponent.observe(t, p)
            };
            drive = (-body.velocity.dot(p.unit()) * body.certainty).clamp(0., 18.);
            let next = p + body.velocity * (o.lead * body.certainty);
            self.predicted = Some(ft(next.x.clamp(-25., 25.), next.y.clamp(-5.25, 89.)));
        }
        let Some((player, _)) = self.last.filter(|&(_, s)| (0.0..=0.4).contains(&(t - s))) else {
            return Move::wait("Player temporarily hidden.");
        };
        if let Some(expected) = self.predicted {
            let mut target = guard_point(player, expected, o.distance);
            if drive > 3. && o.lead > 0. {
                let room = ((expected - player).len() - 3.).max(0.);
                let intercept = room.min(drive * (o.lead * 2.).min(room / 22.));
                target =
                    target.unit() * (target.len() - (target.len() * 0.65).min(intercept)).max(0.);
            }
            target.y = target.y.max(-1.5);
            let mut error = target - player;
            let axis = error.unit();
            let along = self.velocity.dot(axis);
            let slide = self.velocity - axis * along;
            if at.is_some() && error.len() > 0.45 && slide.len() > 2. {
                error = error - slide * (o.lead + slide.len() / 80.).min(0.32);
            }
            let closing = along.max(0.);
            let remaining = error.len() - closing * o.lead - closing * closing / 64.;
            let strength = ((remaining - 0.45) / 5.5).clamp(
                0.,
                if at.is_none() {
                    0.4
                } else if coast {
                    0.55
                } else {
                    1.
                },
            );
            let mut correction =
                error.unit() * (strength * if remaining > 9. { 1. } else { o.aggression });
            if remaining < 9.
                && self.correction.dot(correction) > 0.
                && correction.len() >= self.correction.len()
            {
                correction = correction + (self.correction - correction) * o.smoothing;
            }
            self.correction = correction;
            let beaten = player.len() > expected.len() && correction.dot(player.unit()) < -0.35;
            return Move::active(
                player,
                assignment,
                correction,
                !coast && at.is_some() && remaining > 9. && (correction.y < -0.25 || beaten),
                if assignment.is_some() {
                    "Guarding the arrow assignment between the opponent and the hoop."
                } else {
                    "Guarding the ball handler."
                },
            );
        }
        self.correction = Feet::default();
        if let Some((old, s)) = retained
            && player.y <= 30.
        {
            if player.len() < 7. || at.is_none() {
                return Move::active(
                    player,
                    None,
                    Feet::default(),
                    false,
                    "Holding coverage at the rim.",
                );
            }
            let mut lane = guard_point(player, old, o.distance);
            if lane.len() > 14. && lane.x.abs() > 13. {
                lane = lane - lane.unit() * ((t - s) * 7.).min(5.);
            }
            let delta = lane - player;
            let stick = delta.unit() * ((delta.len() - 1.5) / 9.).clamp(0., 0.38);
            return Move::active(
                player,
                None,
                stick,
                false,
                "Holding the assigned lane while the arrows are hidden.",
            );
        }
        let path = ft(0., player.y.clamp(0., 6.)) - player;
        Move::active(
            player,
            None,
            path.unit() * (path.len() / 6.).min(1.),
            false,
            "Assignment unavailable. Protecting the paint.",
        )
    }
}

#[derive(Default)]
pub struct Coordinated {
    player: Player,
    arrows: Arrows,
    guard: Guard,
    baseline: Option<(f64, f64)>,
    starting: bool,
    return_until: f64,
    sense: Sense,
    ball: ball::Search,
    tracking: Tracking,
    pub people: Vec<Person>,
    pub me: Option<usize>,
    pub court: Option<Court>,
    pub marker: Option<Point>,
    pub assignment: Option<Feet>,
    pub stance: Stance,
}
impl Coordinated {
    pub fn reset(&mut self) {
        self.starting = true;
        self.return_until = 0.;
        self.player.reset_motion();
        self.arrows.reset();
        self.guard = Guard::default();
        self.tracking = Tracking::default();
        self.sense = Sense::default();
        self.court = None;
        self.marker = None;
        self.assignment = None;
        self.me = None;
        self.stance = Stance::default();
    }
    pub fn subject(
        &mut self,
        t: f64,
        img: Image<'_>,
        people: &[Person],
        marker: Option<Point>,
        paused: bool,
    ) -> Option<usize> {
        let i = self.player.identify(t, img, people, marker, None);
        if !paused {
            self.baseline = None;
        } else if let Some(f) = marker.or_else(|| i.map(|i| foot(&people[i]))) {
            self.baseline = (f.y > 0.79 && f.x > 0.26 && f.x < 0.74).then_some((f.x, t));
        }
        i
    }
    pub fn observe(&mut self, q: &Input, v: &View<'_>, o: Settings, scale: f64) -> Move {
        let img = Image::new(v);
        if !img.full() {
            self.reset();
            return Move::wait("Waiting for a full court view.");
        }
        let t = q.frame.capture as f64 / q.frequency as f64;
        let (rim, marker, recent) = self.tracking.observe(t, img);
        let floor =
            rim.and_then(|r| lane(r, img).or_else(|| Court::project(r, img.aspect(), scale)));
        let boundary = floor.map(|c| c.boundary(img));
        self.court = floor;
        self.people.clear();
        self.people.extend(
            v.people
                .iter()
                .filter(|p| boundary.is_some_and(|b| b.contains(p)) || Boundary::subject(p, marker))
                .copied(),
        );
        if self.starting {
            self.starting = false;
            if self
                .baseline
                .is_some_and(|(_, s)| (0.0..=2.5).contains(&(t - s)))
            {
                self.return_until = t + 0.85;
            }
        }
        let own = self.player.identify(
            t,
            img,
            &self.people,
            marker,
            self.baseline.map(|b| b.0).filter(|_| t < self.return_until),
        );
        self.me = own;
        let (mut me, mut handler, mut comparison) = (None, None, 0);
        self.assignment = None;
        if let Some(court) = floor {
            let mut pos = marker
                .map(|m| point(m.x, m.y - 0.025))
                .or_else(|| own.map(|i| foot(&self.people[i])));
            if pos.is_none()
                && let Some(m) = recent
            {
                let mut close = self.people.iter().enumerate().filter(|(_, p)| {
                    p.confidence >= 0.35
                        && (foot(p).x - m.x).abs() + (foot(p).y - m.y + 0.025).abs() < 0.065
                });
                if let Some((i, p)) = close.next()
                    && close.next().is_none()
                {
                    self.me = Some(i);
                    pos = Some(foot(p));
                }
            }
            me = pos.map(|p| court.floor(p));
            if let (Some(current), Some((old, s))) = (me, self.guard.last)
                && (current - old).len() > 8. + 22. * (t - s).max(0.)
            {
                self.arrows.reset();
                self.guard = Guard::default();
            }
            self.assignment = self
                .arrows
                .observe(t, img, court, &self.people, pos, self.me);
            let detection = self.sense.observe(q, v);
            if o.paint
                || (o.on_ball
                    && self.assignment.is_none()
                    && self.guard.assignment.is_none_or(|(_, s)| t - s > 1.25))
            {
                let detected = |p: &Person| {
                    detection
                        .handler
                        .is_some_and(|id| v.people[id].bounds == p.bounds)
                };
                let mut seen = 0;
                for (n, p) in self.people.iter().enumerate() {
                    if p.confidence < 0.35 || self.me == Some(n) {
                        continue;
                    }
                    let at = court.floor(foot(p));
                    if o.paint && !in_lane(at) {
                        continue;
                    }
                    let held = if drives(q) {
                        detected(p)
                    } else {
                        self.ball.orange(img, p) != 0 || ball::street(img, p) != 0
                    };
                    if held {
                        handler = Some(at);
                        seen = n as i32 + 1;
                        break;
                    }
                }
                if compares(q) {
                    let found = self.people.iter().enumerate().position(|(n, p)| {
                        self.me != Some(n)
                            && detected(p)
                            && (!o.paint || in_lane(court.floor(foot(p))))
                    });
                    comparison = compare(seen, found.map_or(0, |n| n as i32 + 1));
                }
            }
        }
        if marker.is_some() && rim.is_none()
            || me.is_some_and(|at| at.x.abs() > 30. || !(-11.0..=94.).contains(&at.y))
        {
            self.reset();
            self.marker = marker;
            return Move {
                comparison,
                ..Move::wait("Waiting for a clear view of the basket.")
            };
        }
        self.marker = marker;
        if me.is_some() || !rim.is_some_and(|r| r.y < 0.19 && r.x > 0.4 && r.x < 0.6) {
            self.return_until = 0.;
        }
        if t < self.return_until {
            return Move {
                tracked: true,
                sprint: true,
                stick: ft(0., -1.),
                status: "Returning from the baseline.",
                comparison,
                ..Default::default()
            };
        }
        let mut result = self
            .guard
            .decide(t, o, me, handler, self.assignment, self.arrows.coast);
        result.sprint |= me.is_some_and(|p| p.y > 42.) && result.stick.y < -0.5;
        result.at = me;
        result.comparison = comparison;
        result
    }
}
#[cfg(test)]
mod cases {
    use super::*;
    #[test]
    fn protect_paint_without_an_assignment() {
        let opts = Settings::read(&Value::Null).unwrap();
        let mut g = Guard::default();
        let movement = g.decide(1., opts, Some(ft(12., 27.)), None, None, false);
        assert!(movement.tracked && movement.stick.y < 0.);
        assert!(!g.decide(1.5, opts, None, None, None, false).tracked);
        assert_eq!(paint_target(Some(ft(20., 3.))), ft(0., 3.));
    }
}
