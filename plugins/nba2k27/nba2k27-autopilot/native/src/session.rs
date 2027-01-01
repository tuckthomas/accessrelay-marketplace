//! Session-local history. No model pointer, borrowed picture or input handle
//! survives a call to the policy.
use super::{
    choice::{Choice, Kind},
    clock::{self, OpenClock},
    contact, coverage,
    defense::Watch,
    events::{Board, Events, Sample},
    fit::Fit,
    hud,
    lines::{Lines, Release, Shoes},
    menu::{Restarts, Skill},
    moves::Moves,
    options::{Options, Progress},
    planner::{Planner, Scene},
    player::Player,
    tracker::{Phase, Tracker},
};
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    Image, ball,
    basket::Basket,
    compare, compares,
    court::{Boundary, Court, Feet, Rim, ft},
    defense::{Coordinated, Move},
    drives, foot,
    marker::Marker,
    point,
};
use std::collections::VecDeque;
const NEVER: f64 = f64::NEG_INFINITY;
#[derive(Default)]
pub struct Session {
    tracker: Tracker,
    planner: Planner,
    defense: Coordinated,
    defending: bool,
    watch: Watch,
    marker: Marker,
    basket: Basket,
    bar: Option<Point>,
    bar_seen: f64,
    rim: Option<Rim>,
    rim_seen: f64,
    hold: Option<(f64, Rim)>,
    people: Vec<Person>,
    others: Vec<Feet>,
    heights: Vec<(Feet, f64)>,
    ball: ball::Search,
    track: contact::Track,
    last_ball: Option<Point>,
    player: Player,
    lines: Fit,
    defensive_lines: Fit,
    open: OpenClock,
    menu: Restarts,
    skill: Skill,
    board: Board,
    shot: f64,
    release: Option<Feet>,
    release_lines: Lines,
    invalid: bool,
    check: Release,
    last_position: Option<Feet>,
    last_pose: f64,
    used: f64,
    scale: f64,
    calibration: f64,
    raw: VecDeque<(f64, f64)>,
    hud_seen: i64,
    hud: i64,
    rematch: bool,
    pub online: bool,
}
impl Session {
    pub fn new() -> Self {
        Self {
            tracker: Tracker::new(),
            planner: Planner::new(),
            bar_seen: NEVER,
            rim_seen: NEVER,
            shot: NEVER,
            last_pose: NEVER,
            used: NEVER,
            scale: 1.,
            calibration: NEVER,
            ..Default::default()
        }
    }
    pub fn observe_hud(
        &mut self,
        q: &Input,
        v: &View<'_>,
        progress: &mut Progress,
        events: &mut Events,
    ) {
        if q.hud_capture <= self.hud_seen || q.hud_capture > q.frame.capture {
            return;
        }
        self.hud_seen = q.hud_capture;
        self.rematch = false;
        // A completed scan with no readable text cannot renew the safety
        // window, authorize another rematch or confirm an end-of-game score.
        if !v.lines.iter().any(|line| {
            line.confidence >= 0.8 && line.text.read().is_ok_and(|s| !s.trim().is_empty())
        }) {
            return;
        }
        let h = hud::parse(q, v);
        self.online |= h.online;
        // Expired input can still disqualify a run. Never use it for play.
        if self.online || q.frame.capture - q.hud_capture > 2 * q.frequency {
            return;
        }
        let t = q.hud_capture as f64 / q.frequency as f64;
        self.hud = q.hud_capture;
        self.rematch = h.rematch;
        if h.banner.is_some()
            && (0.4..=4.).contains(&(t - self.shot))
            && let Some(d) = h.feet.filter(|&d| d > 0.)
        {
            if let Some(p) = self.release {
                self.invalid |= !progress.valid(p, self.release_lines, d, h.post);
            }
            if !h.post
                && t - self.calibration >= 4.
                && self.tracker.phase(t) == Phase::Attack
                && (8.0..=35.).contains(&d)
            {
                let mut raw: Vec<_> = self
                    .raw
                    .iter()
                    .filter(|a| (-0.35..=0.10).contains(&(a.0 - self.shot)))
                    .map(|a| a.1)
                    .collect();
                raw.sort_by(f64::total_cmp);
                if let Some(&sample) = raw.get(raw.len() / 2).filter(|&&n| n >= 6.) {
                    let ratio = d / sample;
                    if (0.70..=1.45).contains(&ratio) {
                        let weight = if self.calibration.is_finite() {
                            0.3
                        } else {
                            0.65
                        };
                        self.scale = (self.scale + (ratio - self.scale) * weight).clamp(0.75, 1.35);
                        self.calibration = t;
                    }
                }
            }
        }
        let location = self.release.filter(|_| !self.invalid);
        let mut makes = Vec::new();
        for m in self.tracker.update(t, &h) {
            let release = self
                .release
                .take()
                .filter(|_| (0.0..=4.).contains(&(m.time - self.shot)));
            let valid = release.is_none() || !self.invalid;
            if valid {
                progress.record(&m, release, self.release_lines);
            }
            makes.push((m, release.filter(|_| valid)));
        }
        events.hud = Some(Sample {
            at: q.hud_capture,
            read: h,
            makes,
            release: location,
            requested: self.shot,
            lines: self.release_lines,
            points: self.tracker.points,
        });
    }
    pub fn fresh(&self, q: &Input) -> bool {
        self.hud > 0 && (0..=q.frequency * 2).contains(&(q.frame.capture - self.hud))
    }
    pub fn display(&self, q: &Input, action: Kind, notices: u8, out: &mut DisplayRecord) {
        let t = q.frame.capture as f64 / q.frequency as f64;
        let phase = if self.tracker.defensive_reset(t) {
            Phase::Defend
        } else {
            self.tracker.phase(t)
        };
        super::status::Status {
            phase,
            action,
            clock: (phase != Phase::Unknown).then_some(self.tracker.clock),
            points: self.tracker.points,
            at: self.last_position.filter(|_| self.last_pose == t),
            lines: self.lines.known(),
            notices,
        }
        .write(out);
    }
    fn offense(&mut self, t: f64, img: Image<'_>, attack: bool) -> Option<Point> {
        if t - self.bar_seen > 0.3 {
            self.bar = None;
        }
        if t - self.rim_seen > 0.25 {
            self.rim = None;
        }
        let marker = if attack { self.marker.gauge(img) } else { None }
            .or_else(|| self.marker.find(img, self.bar, false))
            .or_else(|| self.marker.find(img, self.bar, true));
        if let Some(mut rim) = self.basket.find(t, img, self.rim)
            && self.hold.is_none_or(|(since, r)| {
                t - since > 0.6 || (rim.x - r.x).abs() < 0.05 && (rim.y - r.y).abs() < 0.05
            })
        {
            self.hold = Some((t, rim));
            let expected = rim.y * 0.155 / img.aspect();
            rim.width = rim.width.clamp(expected * 0.85, expected * 1.1);
            if let Some(a) = self
                .rim
                .filter(|a| (a.x - rim.x).abs() < 0.04 && (a.y - rim.y).abs() < 0.04)
            {
                rim.width = a.width * 0.6 + rim.width * 0.4;
            }
            self.rim = Some(rim);
            self.rim_seen = t;
        }
        if marker.is_some() {
            self.bar = marker.filter(|_| self.rim.is_some());
            self.bar_seen = t;
        }
        marker
    }
    fn shot(
        &mut self,
        t: f64,
        mut choice: Choice,
        valid: bool,
        at: Option<Feet>,
        l: Lines,
        goal: super::lines::Zone,
        error: f64,
        o: Options,
    ) -> Choice {
        if choice.kind != Kind::Shoot {
            self.check.reset();
            return choice;
        }
        let Some(p) = at.filter(|p| {
            valid
                && choice.action.sequence == 0
                && p.len() <= o.limit(goal)
                && l.eligible(goal, *p, error)
        }) else {
            self.check.reset();
            return Choice::wait("Settling at the shot location.");
        };
        if !self.check.confirm(t, goal, p, l, error, o.limit(goal)) {
            choice = Choice::wait("Settling at the shot location.");
        } else if t - self.shot <= 3. {
            choice = Choice::wait("Waiting for the previous shot.");
        } else {
            self.invalid = false;
            self.release = Some(p);
            self.release_lines = l;
            self.shot = t;
        }
        choice
    }
    pub fn play(
        &mut self,
        q: &Input,
        v: &View<'_>,
        o: Options,
        g: &Progress,
        m: &mut Moves,
        d: &mut Decision,
        events: &mut Events,
    ) -> Result<Choice, &'static str> {
        let img = Image::new(v);
        let t = q.frame.capture as f64 / q.frequency as f64;
        let clock = clock::street(img).or_else(|| self.open.observe(t, img));
        if let Some(c) = clock {
            self.tracker.observe(t, c, contact::rebounds(img));
            self.board.observe(q, c, img, events);
        }
        if let Some((choice, recap)) = self.menu.observe(t, img, o, clock, d)? {
            if let Some(street) = recap {
                self.board.recap(street);
                events.recap = Some(street);
            }
            self.lines.reset();
            self.check.reset();
            m.reset();
            return Ok(choice);
        }
        let reset = self.tracker.defensive_reset(t);
        let phase = if reset {
            Phase::Defend
        } else {
            self.tracker.phase(t)
        };
        let n = self.tracker.clock;
        let window = self.tracker.inbound(t);
        let attack = phase == Phase::Attack && (1..24).contains(&n);
        let defend = phase == Phase::Defend && !window;
        if defend != self.defending {
            self.lines.reset();
            self.defensive_lines.reset();
            self.defending = defend;
            self.defense.reset();
            self.bar = None;
            self.rim = None;
            self.hold = None;
            self.watch.reset();
        }
        let mut guard = Move::wait("Waiting for Lockdown Defender.");
        let mut cue = Default::default();
        let mut handler = Default::default();
        let marker = if defend {
            guard = self.defense.observe(q, v, o.defense, self.scale);
            let marker = self.defense.marker;
            if marker.is_some() {
                self.bar_seen = t;
            }
            (cue, handler) = self.watch.observe(
                q,
                v,
                &self.defense.people,
                marker.filter(|_| guard.at.is_some()),
                n,
                o.defense.rebound,
            );
            marker
        } else {
            self.offense(t, img, attack)
        };
        let fresh = self.rim_seen == t;
        let current = self.rim.filter(|r| fresh && (0.17..=0.33).contains(&r.y));
        let (fit, lane) = current.map_or((None, false), |r| self.lines.locate(t, r, img));
        let mut court = fit.or_else(|| {
            self.rim
                .and_then(|r| Court::project(r, img.aspect(), self.scale))
        });
        let boundary = court.map(|c| c.boundary(img));
        self.people.clear();
        self.people.extend(
            v.people
                .iter()
                .filter(|p| boundary.is_some_and(|b| b.contains(p)) || Boundary::subject(p, marker))
                .copied(),
        );
        let index = if defend {
            None
        } else {
            self.defense.subject(t, img, &self.people, marker, n == 24)
        };
        let pose = index.and_then(|i| self.people.get(i));
        let subject = if defend {
            None
        } else {
            self.player
                .observe(t, img, marker, pose, &self.people, boundary)
        };
        let mut hand = 0;
        if let Some(p) = pose.filter(|_| attack) {
            if drives(q) {
                hand = ball::hand(
                    ball::center(v.objects, self.last_ball, img.aspect()),
                    p,
                    img.aspect(),
                    true,
                );
            } else {
                hand = self.ball.orange(img, p);
                if hand == 0 {
                    hand = ball::street(img, p);
                }
                if compares(q) {
                    let ball = ball::center(v.objects, None, img.aspect());
                    d.comparison = compare(hand, ball::hand(ball, p, img.aspect(), true));
                }
            }
        }
        let names = if attack {
            contact::badges(self.marker.stars(img, 0.89), img, marker)
        } else {
            contact::Names::default()
        };
        let live = clock.is_some_and(|c| c.ours && (1..24).contains(&c.seconds));
        let notice = names.own && !names.other && live && contact::hold(img);
        let b = if attack {
            let visible = View {
                request: v.request,
                pixels: v.pixels,
                mask: v.mask,
                history: v.history,
                people: &self.people,
                objects: v.objects,
                lines: v.lines,
            };
            self.track.observe(q, &visible, subject, names, hand != 0)
        } else {
            self.track = contact::Track::default();
            contact::Read::default()
        };
        self.last_ball = b.center;
        let baseline = t - self.bar_seen > 0.55
            && v.people.iter().any(|p| {
                p.confidence >= 0.35
                    && p.bounds.top > 0.58
                    && foot(p).x > 0.26
                    && foot(p).x < 0.74
                    && foot(p).y > 0.84
                    && p.bounds.height >= 0.13
            });
        let inbound = window && baseline;
        let feet = marker
            .map(|a| point(a.x, a.y - 0.025))
            .or_else(|| subject.filter(|_| fresh).map(|s| s.0));
        if attack
            && fit.is_none()
            && let (Some(r), Some(f)) = (self.rim, feet)
            && (0.18..=0.32).contains(&r.y)
            && let Some(near) = Court::project(
                Rim {
                    width: 0.19 * r.y / img.aspect(),
                    ..r
                },
                img.aspect(),
                1.,
            )
            && Lines::default().paint(near.floor(f)) <= 1.
        {
            court = Some(near);
        }
        let mut lines = self.lines.known();
        if let (Some(c), Some(_)) = (court, current) {
            lines = self.lines.observe(t, c, img, lane);
            if fit.is_some() && (attack || lane || lines.visible != 0) {
                lines.guides(c, &mut d.guides, q.guide_mask);
            }
        } else if defend {
            if let Some(c) = self.defense.court.filter(|_| q.guide_mask != 0) {
                let marks = self.defensive_lines.observe(t, c, img, false);
                if marks.visible.count_ones() >= 4 {
                    marks.guides(c, &mut d.guides, q.guide_mask);
                }
            }
        } else if t - self.rim_seen > 0.25 {
            self.lines.reset();
        }
        let mut at = guard.at;
        let mut height = None;
        self.others.clear();
        self.heights.clear();
        if let Some(c) = court {
            at = marker
                .map(|a| c.floor(a) - ft(0., 2.7))
                .or_else(|| feet.map(|f| c.floor(f)))
                .filter(|p| p.x.abs() <= 30. && (-11.0..=94.).contains(&p.y));
            if let Some(p) = at {
                let raw = p.len() / c.scale;
                if !lane
                    && Lines::default().paint(p) > 1.
                    && marker.is_some()
                    && phase == Phase::Attack
                    && (4.0..=45.).contains(&raw)
                {
                    while self.raw.len() >= 80 || self.raw.front().is_some_and(|a| t - a.0 > 5.) {
                        self.raw.pop_front();
                    }
                    self.raw.push_back((t, raw));
                }
            }
            if attack {
                height = pose.and_then(|p| coverage::height(c, p, img.aspect()));
            }
            for (i, p) in self.people.iter().enumerate() {
                if p.confidence < 0.35 || index == Some(i) {
                    continue;
                }
                let f = c.floor(foot(p));
                if at.is_some_and(|a| (f - a).len() <= 1.5) {
                    continue;
                }
                self.others.push(f);
                if attack && let Some(h) = coverage::height(c, p, img.aspect()) {
                    self.heights.push((f, h));
                }
            }
        }
        let dt = t - self.last_pose;
        let cut = dt <= 0.
            || dt > 0.3
            || at
                .zip(self.last_position)
                .is_some_and(|(p, a)| (p - a).len() > 28. * dt + 0.35);
        self.last_pose = t;
        self.last_position = at;
        let error = if marker.is_none() {
            1.6
        } else if fresh && lane {
            0.6
        } else {
            1.2
        };
        let passer = if let (Some(a), Some(p), Some(c)) =
            (self.tracker.handler(t), at, court.filter(|_| fresh))
        {
            coverage::passer(c, a, p, &self.others)
        } else {
            None
        };
        let mine = self.tracker.control(t, names, b, notice);
        let rebounding = self.tracker.rebounding(t);
        let safe = subject.is_some() && self.tracker.other_now(t) && !rebounding && !mine && live;
        let near = b.near || b.incoming || b.contested || !mine && self.tracker.pending(t);
        if !mine {
            hand = 0;
        }
        let ring = if let (Some(c), Some(p)) = (
            court.filter(|_| mine && attack && fresh && o.avoid),
            at.filter(|a| (-5.0..=30.).contains(&a.y)),
        ) {
            coverage::pressure(c, p, img)
                .filter(|&a| !self.others.iter().any(|&b| (a - b).len() < 1.5))
        } else {
            None
        };
        if let Some(a) = ring {
            self.others.push(a);
        }
        let valid = !cut
            && !inbound
            && attack
            && mine
            && at.is_some()
            && (marker.is_some() || subject.is_some())
            && fresh;
        let shoes = if let (Some(c), Some(p)) = (
            court.filter(|_| attack && lane),
            at.filter(|&a| lines.in_corner(a)),
        ) {
            Shoes::read(c, lines, p, marker, pose)
        } else {
            Shoes::default()
        };
        let scene = Scene {
            q,
            t,
            phase,
            clock: n,
            goal: g.current(),
            at,
            others: &self.others,
            mine,
            hand,
            error,
            passer,
            height,
            heights: &self.heights,
            ring,
            block: !valid || rebounding || t - self.shot <= 3.,
            shoes,
            valid,
            lines,
            inbound: inbound && !rebounding,
            window,
            rematch: self.rematch,
            out: self.tracker.out,
            reset,
            near: near || self.tracker.possible(t),
            teammate: safe && (o.dont_pass || passer.is_some()),
            guard,
            cue,
            handler,
            deep: fresh
                && live
                && self
                    .rim
                    .is_some_and(|r| r.y < 0.17 && r.x > 0.4 && r.x < 0.6),
            front: fresh && self.rim.is_some_and(|r| r.y >= 0.23),
            protected: rebounding || mine || near,
        };
        let pending = m.pending();
        let mut choice = self.planner.decide(&scene, o, m);
        if pending && (!valid || m.pending() && choice.action.sequence == 0) {
            m.reset();
            choice = Choice {
                cancel: true,
                ..Choice::wait("Rechecking possession and court tracking.")
            };
        }
        events.landing = m.event.take();
        choice = self.shot(t, choice, valid, at, lines, g.current(), error, o);
        if choice.action.sequence != 0
            || choice.kind == Kind::Shoot
            || choice.repeat
            || choice.button != 0
            || choice.shade != 0
            || choice.hands
            || choice.cancel
        {
            self.used = t;
        }
        if self.skill.press(
            t,
            img,
            clock.is_some_and(|c| (1..24).contains(&c.seconds))
                && t - self.used > 0.3
                && t - self.shot > 3.,
        ) {
            choice = choice.press(0x80, 110);
            choice.reason = "Activating the GOAT Skill.";
        }
        choice.apply(d, court.or(self.defense.court));
        Ok(choice)
    }
}

#[cfg(test)]
mod hud_cases {
    use super::*;
    use accessrelay_engine_policy::serde_json::json;

    fn scan(session: &mut Session, capture: i64, at: i64, text: &str, confidence: f64) -> bool {
        let mut q = Input {
            frequency: 1000,
            hud_capture: at,
            ..Default::default()
        };
        q.frame.capture = capture;
        let mut lines = Vec::new();
        if !text.is_empty() {
            let mut line = Line {
                confidence,
                ..Default::default()
            };
            line.text.put(text).unwrap();
            lines.push(line);
            q.line_ends[..5].fill(1);
        }
        let view = View {
            request: &q.frame,
            pixels: &[],
            mask: &[],
            history: &[],
            people: &[],
            objects: &[],
            lines: &lines,
        };
        let mut events = Events::default();
        let mut progress = Progress::read(&json!({"shotSelection":"sequential"})).unwrap();
        session.observe_hud(&q, &view, &mut progress, &mut events);
        session.fresh(&q)
    }

    #[test]
    fn blank_or_unreadable_scans_cannot_extend_the_last_valid_reading() {
        let mut s = Session::new();
        assert!(!scan(&mut s, 100, 100, "", 1.));
        assert!(scan(&mut s, 200, 200, "PTS", 0.8));
        assert!(scan(&mut s, 2200, 2100, "  ", 1.));
        assert!(!scan(&mut s, 2201, 2201, "PTS", 0.79));
        assert!(!scan(&mut s, 2202, 2202, "", 1.));
        assert!(!scan(&mut s, 2300, 2199, "PTS", 1.));
    }

    #[test]
    fn a_delayed_online_marker_is_still_a_veto() {
        let mut s = Session::new();
        assert!(!scan(&mut s, 3001, 1000, "THE REC", 0.9));
        assert!(s.online);
        assert!(!scan(&mut s, 3100, 3100, "PTS", 1.));
        assert!(s.online);
    }
}
