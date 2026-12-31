//! Monotonic scoreboard, possession and make confirmation state.
use super::{
    clock::Clock,
    contact::{Names, Read},
    hud::Hud,
};
use accessrelay_engine_policy::prelude::Point;
use std::collections::VecDeque;
const NEVER: f64 = f64::NEG_INFINITY;
#[derive(Clone, Copy, PartialEq, Eq, Default)]
pub enum Phase {
    #[default]
    Unknown,
    Stopped,
    Attack,
    Defend,
}
pub struct Make {
    pub time: f64,
    pub points: i32,
    pub feet: Option<f64>,
    pub post: bool,
}
#[derive(Default)]
pub struct Tracker {
    banners: VecDeque<(f64, String, Option<f64>)>,
    rises: VecDeque<(f64, i32)>,
    pub points: Option<i32>,
    maybe: Option<(i32, f64, i32)>,
    playing: f64,
    seen: f64,
    changed: f64,
    frame: f64,
    side: f64,
    post: f64,
    ours: Option<bool>,
    pub clock: i32,
    pub out: bool,
    scored: bool,
    violation: bool,
    reset: bool,
    own: f64,
    other: f64,
    other_confirmed: bool,
    handler: Option<(Point, String)>,
    mine: bool,
    rebound_base: Option<(u128, f64)>,
    rebound_sample: Option<(u128, f64)>,
    rebound: f64,
    contact: f64,
    pair: f64,
    last_pair: f64,
    notice: f64,
    disputed: f64,
    candidate: f64,
    confirmed: bool,
    other_ball: bool,
}
impl Tracker {
    pub fn new() -> Self {
        Self {
            clock: -1,
            playing: NEVER,
            seen: NEVER,
            frame: NEVER,
            side: NEVER,
            post: NEVER,
            own: NEVER,
            other: NEVER,
            rebound: NEVER,
            contact: NEVER,
            pair: NEVER,
            last_pair: NEVER,
            notice: NEVER,
            disputed: NEVER,
            candidate: NEVER,
            ..Default::default()
        }
    }
    pub fn phase(&self, t: f64) -> Phase {
        if t - self.playing > 1.2 || t - self.seen > 2.5 {
            Phase::Unknown
        } else if self.out || self.scored || self.violation || self.seen - self.changed >= 1.8 {
            Phase::Stopped
        } else if self.ours == Some(true) {
            Phase::Attack
        } else {
            Phase::Defend
        }
    }
    pub fn defensive_reset(&self, t: f64) -> bool {
        self.reset && !self.out && self.phase(t) != Phase::Unknown
    }
    pub fn inbound(&self, t: f64) -> bool {
        self.ours == Some(false)
            && self.clock == 24
            && !self.out
            && t - self.changed >= 0.5
            && (-0.2..=1.25).contains(&(t - self.seen))
            && t - self.playing <= 1.25
    }
    pub fn possible(&self, t: f64) -> bool {
        !self.mine && (-0.2..0.55).contains(&(t - self.own))
    }
    pub fn handler(&self, t: f64) -> Option<Point> {
        if !self.mine
            && self.other_confirmed
            && self.phase(t) == Phase::Attack
            && (-0.2..=0.55).contains(&(t - self.other))
        {
            self.handler.as_ref().map(|v| v.0)
        } else {
            None
        }
    }
    pub fn pending(&self, t: f64) -> bool {
        (0.0..0.32).contains(&(t - self.contact))
    }
    pub fn rebounding(&self, t: f64) -> bool {
        (0.0..=1.5).contains(&(t - self.rebound))
    }
    pub fn other_now(&self, t: f64) -> bool {
        self.other_ball && self.last_pair == t && t - self.pair >= 0.08
    }
    fn in_hand(&mut self, t: f64) {
        if self.phase(t) == Phase::Attack && self.clock > 0 {
            self.mine = true;
            self.other_confirmed = false;
            self.other = NEVER;
        }
    }
    fn set(&mut self, t: f64, ours: bool, n: i32) {
        let changed = self.ours != Some(ours);
        if changed {
            self.side = t;
            self.contact = NEVER;
            self.candidate = NEVER;
            self.last_pair = NEVER;
            self.notice = NEVER;
            self.disputed = NEVER;
            if !ours {
                self.rebound = NEVER;
            }
            self.confirmed = false;
            self.other = NEVER;
            self.own = NEVER;
            self.handler = None;
            self.mine = false;
            self.other_confirmed = false;
            self.out = false;
        }
        if changed || n != self.clock {
            if changed || n == 24 {
                self.violation = false;
            }
            self.reset = ours && n == 24 && !changed && (1..24).contains(&self.clock);
            if changed || n < 24 {
                self.scored = false;
            }
            if n < 24 {
                self.out = false;
            }
            self.ours = Some(ours);
            self.clock = n;
            self.changed = t;
        }
        self.seen = t;
    }
    pub fn observe(&mut self, t: f64, c: Clock, glyph: Option<u128>) {
        if t < self.seen {
            return;
        }
        self.frame = t;
        self.playing = t;
        self.set(t, c.ours, c.seconds);
        self.violation |= c.stopped && c.ours && (1..24).contains(&c.seconds);
        self.out |= c.out;
        if let Some(g) = glyph {
            if self
                .rebound_sample
                .is_some_and(|(a, when)| t > when && t - when <= 0.4 && (a ^ g).count_ones() <= 5)
            {
                if self.rebound_base.is_some_and(|(a, when)| {
                    (0.0..2.).contains(&(t - when)) && (a ^ g).count_ones() >= 12
                }) && (!c.ours || c.seconds >= 19 || c.seconds == 14)
                {
                    self.rebound = t;
                }
                self.rebound_base = Some((g, t));
            }
            self.rebound_sample = Some((g, t));
        }
        if self.rebounding(t) {
            self.in_hand(t);
        }
    }
    pub fn control(&mut self, t: f64, n: Names, b: Read, hold: bool) -> bool {
        let live = self.phase(t) == Phase::Attack && (1..24).contains(&self.clock);
        let rebound = self.rebounding(t) && self.phase(t) == Phase::Attack;
        let conflict = n.overlap || b.contested || b.incoming;
        let alone = n.own && !n.other;
        let notice = live && alone && hold && !conflict && !b.at_handler && !b.handler_contact;
        let held = notice && t > self.notice && t - self.notice <= 0.3;
        self.notice = if notice { t } else { NEVER };
        if live && n.other && b.near {
            self.disputed = t;
        }
        if live && n.own && n.other && !conflict && !b.near && !rebound && !self.pending(t) {
            if t <= self.last_pair || t - self.last_pair > 0.35 {
                self.pair = t;
            }
            self.last_pair = t;
        } else {
            self.last_pair = NEVER;
        }
        self.other_ball = b.at_handler;
        if held || rebound {
            self.candidate = t - 0.25;
            self.contact = t;
            self.in_hand(t);
            self.confirmed = true;
        } else if !live || (b.at_handler && !conflict) {
            self.contact = NEVER;
            self.candidate = NEVER;
            if b.at_handler {
                self.mine = false;
            }
            self.confirmed = false;
        } else if n.other || conflict {
            self.candidate = NEVER;
            self.confirmed = false;
        } else {
            if b.player_contact {
                if t <= self.contact || t - self.contact > 0.65 || !self.candidate.is_finite() {
                    self.candidate = t;
                }
                self.contact = t;
            }
            let age = t - self.contact;
            if (0.0..=1.).contains(&(self.candidate - self.disputed)) && t - self.candidate < 0.2 {
                self.confirmed = false;
            } else if self.candidate.is_finite()
                && (0.0..=0.5).contains(&age)
                && (self.contact - self.candidate >= 0.08 || alone && t - self.candidate >= 0.12)
            {
                self.in_hand(t);
                self.confirmed = true;
            } else {
                self.confirmed &= age >= 0. && age <= if alone { 1.95 } else { 0.6 };
            }
        }
        self.confirmed
    }
    fn accept(&mut self, t: f64, n: i32) -> bool {
        let diff = n - self.points.unwrap_or(n);
        self.points = Some(n);
        self.maybe = None;
        if !(1..=3).contains(&diff) {
            return false;
        }
        if self.rises.len() == 16 {
            self.rises.pop_front();
        }
        self.rises.push_back((t, diff));
        true
    }
    fn score(&mut self, t: f64, h: &Hud) -> bool {
        let Some(s) = h.points.as_deref().filter(|_| h.playing) else {
            let Some((n, when, _)) = self.maybe else {
                return false;
            };
            if !h.playing
                && t - when >= 0.9
                && self.points.is_some_and(|p| (1..=3).contains(&(n - p)))
                && self.banners.back().is_some_and(|b| when - b.0 <= 4.)
            {
                return self.accept(when, n);
            }
            return false;
        };
        let value = if h.touches && s.len() > 1 {
            (1..s.len())
                .filter_map(|i| s[..i].parse::<i32>().ok())
                .find(|n| self.points.is_some_and(|p| (0..=3).contains(&(*n - p))))
        } else {
            s.parse().ok()
        };
        let Some(n) = value.filter(|v| self.points != Some(*v)) else {
            self.maybe = None;
            return false;
        };
        let votes = self.maybe.filter(|a| a.0 == n).map_or(1, |a| a.2 + 1);
        self.maybe = Some((n, t, votes));
        let required = if self.points.is_none_or(|p| (1..=3).contains(&(n - p))) {
            2
        } else {
            5
        };
        votes >= required && self.accept(t, n)
    }
    pub fn update(&mut self, t: f64, h: &Hud) -> Vec<Make> {
        if h.playing {
            self.playing = self.playing.max(t);
        }
        if h.post {
            self.post = t;
        }
        if t > self.frame + 0.35 && t >= self.seen {
            if let Some((ours, n)) = h.clock {
                self.set(t, ours, n);
            }
        }
        let current = t >= self.side
            && t >= self.frame - 2.5
            && h.clock.is_none_or(|c| Some(c.0) == self.ours);
        if current && h.playing {
            self.out = h.out;
        }
        if let Some(s) = &h.banner {
            if self.banners.back().is_none_or(|a| a.1 != *s) {
                if self.banners.len() == 32 {
                    self.banners.pop_front();
                }
                self.banners.push_back((t, s.clone(), h.feet));
            }
        }
        self.banners.retain(|b| t - b.0 <= 6.);
        if self.score(t, h) && current {
            self.scored = true;
        }
        if self.scored && self.ours == Some(true) && self.clock == 24 {
            self.reset = true;
        }
        let attack = self.phase(t.max(self.frame)) == Phase::Attack;
        let other =
            current && attack && t - self.seen <= 1. && h.playing && h.other.is_some() && !h.own;
        self.other_confirmed = other
            && t > self.other
            && t - self.other <= 1.25
            && self
                .handler
                .as_ref()
                .zip(h.other.as_ref())
                .is_some_and(|((_, a), (_, b))| a.contains(b.as_str()) || b.contains(a.as_str()));
        self.handler = if other { h.other.clone() } else { None };
        self.other = if other { t } else { NEVER };
        if !attack || self.clock <= 0 {
            self.mine = false;
            self.own = NEVER;
        } else {
            if self.other_confirmed {
                self.mine = false;
            }
            let alone = current && h.playing && h.own && !other;
            if alone && t > self.own && t - self.own <= 1.25 {
                self.mine = true;
            }
            self.own = if alone { t } else { NEVER };
        }
        let mut makes = Vec::new();
        while let Some(&(time, points)) = self.rises.front() {
            let shot = self.banners.iter().rposition(|a| a.0 >= time - 4.);
            if shot.is_none() && t - time < 1.5 {
                break;
            }
            let feet = shot.and_then(|i| self.banners[i].2);
            makes.push(Make {
                time,
                points,
                feet,
                post: self.post >= time - 2.,
            });
            if let Some(i) = shot {
                self.banners.drain(..=i);
            }
            self.rises.pop_front();
        }
        makes
    }
}
