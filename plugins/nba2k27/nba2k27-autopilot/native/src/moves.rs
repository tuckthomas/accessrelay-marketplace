//! Bind the installed actions once. Keep the same request until the
//! controller owner reports that exact sequence complete or cancelled.
use super::{
    choice::{Choice, Kind},
    coverage::Read,
    lines::{Lines, Zone},
    options::Options,
};
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::court::{Feet, ft};

const FILES: [&str; 9] = [
    "crossover",
    "behind-back",
    "between-legs",
    "hesitation",
    "in-and-out",
    "escape",
    "stepback",
    "size-up",
    "auto-quick-stop",
];
const STOP: usize = 8;
#[derive(Clone, Copy, Default)]
pub struct Score {
    pub samples: u32,
    pub open: u32,
    pub gain: f64,
}
#[derive(Clone, Copy)]
struct Pending {
    at: f64,
    action: Action,
    file: usize,
    hand: i32,
    goal: Zone,
    before: f64,
}
#[derive(Clone, Copy)]
pub struct ResultEvent {
    pub goal: Zone,
    pub file: &'static str,
    pub hand: i32,
    pub open: bool,
    pub gain: f64,
}
pub struct Moves {
    index: [[u32; 2]; 9],
    scores: [Score; 32],
    seq: u64,
    pending: Option<Pending>,
    completed: Option<(Pending, f64)>,
    pub count: u32,
    pub used_stop: bool,
    pub until: f64,
    pub event: Option<ResultEvent>,
}
fn slot(goal: Zone, file: usize, hand: i32) -> usize {
    usize::from(goal == Zone::Three) * 16 + file * 2 + usize::from(hand > 0)
}
impl Moves {
    pub fn new(c: &Config) -> Self {
        let mut scores = [Score::default(); 32];
        let index = std::array::from_fn(|i| {
            [-1, 1].map(|hand| {
                let key = format!("{}/{hand}", FILES[i]);
                if i != STOP {
                    for g in [Zone::Mid, Zone::Three] {
                        let k = format!("{}/{key}", g.key());
                        let v = &c.settings["movePerformance"][k.as_str()];
                        let read = |name: &str| {
                            v[name]
                                .as_u64()
                                .and_then(|x| u32::try_from(x).ok())
                                .unwrap_or(0)
                        };
                        let (samples, open) = (read("samples"), read("open"));
                        if open <= samples {
                            scores[slot(g, i, hand)] = Score {
                                samples,
                                open,
                                gain: v["totalGainFt"].as_f64().unwrap_or(0.),
                            };
                        }
                    }
                }
                c.action(&key).unwrap_or(0)
            })
        });
        Self {
            index,
            scores,
            seq: 0,
            pending: None,
            completed: None,
            count: 0,
            used_stop: false,
            until: 0.,
            event: None,
        }
    }
    pub fn reset(&mut self) {
        self.pending = None;
        self.completed = None;
        self.count = 0;
        self.used_stop = false;
        self.until = 0.;
    }
    pub fn pending(&self) -> bool {
        self.pending.is_some()
    }
    pub fn dribbles(&self) -> bool {
        self.index[..STOP].iter().flatten().all(|&i| i != 0)
    }
    pub fn quick(&self) -> bool {
        self.index[STOP].iter().all(|&i| i != 0)
    }
    fn bonus(&self, g: Zone, i: usize, hand: i32) -> f64 {
        let s = self.scores[slot(g, i, hand)];
        if s.samples < 12 {
            0.
        } else {
            ((s.open as f64 + 2.) / (s.samples as f64 + 4.) - 0.5).clamp(0., 0.4)
        }
    }
    pub fn poll(
        &mut self,
        t: f64,
        q: &Input,
        goal: Zone,
        at: Feet,
        read: &Read,
        l: Lines,
        o: Options,
        valid: bool,
        observed: bool,
    ) -> Option<Choice> {
        if !valid {
            self.completed = None;
            if self.pending.take().is_some() {
                return Some(Choice {
                    cancel: true,
                    ..Choice::wait("Rechecking possession and court tracking.")
                });
            }
            return None;
        }
        if let Some((m, done)) = self.completed {
            if t - done > 0.9 || goal != m.goal {
                self.completed = None;
            } else if t - done >= 0.18 {
                self.completed = None;
                if observed && read.guard.is_some() && m.file != STOP {
                    let gap = read.gap(at, 0.);
                    let gain = gap - m.before;
                    let open = l.eligible(goal, at, 0.6) && gap >= o.gap;
                    if gain.is_finite() {
                        let s = &mut self.scores[slot(goal, m.file, m.hand)];
                        s.samples = s.samples.saturating_add(1);
                        s.open = s.open.saturating_add(u32::from(open));
                        s.gain += gain;
                        self.event = Some(ResultEvent {
                            goal,
                            file: FILES[m.file],
                            hand: m.hand,
                            open,
                            gain,
                        });
                    }
                }
            }
        }
        let m = self.pending?;
        let a = q.owner.action;
        if (a.sequence == m.action.sequence && a.outcome != 0)
            || t - m.at > 2.
            || a.sequence > m.action.sequence
        {
            self.pending = None;
            self.count = o.moves;
            return Some(Choice {
                cancel: true,
                ..Choice::wait("Move cancelled or overdue. Rechecking the floor.")
            });
        }
        if a.sequence != m.action.sequence {
            return Some(Choice {
                action: m.action,
                ..Choice::wait("Waiting for the controller action to finish.")
            });
        }
        self.pending = None;
        self.completed = Some((m, a.at as f64 / q.frequency as f64));
        self.until = t + if m.file == STOP { 0. } else { 0.18 };
        Some(Choice::wait(
            "Move complete. Checking balance and separation.",
        ))
    }
    fn request(
        &mut self,
        t: f64,
        g: Zone,
        file: usize,
        hand: i32,
        direction: i32,
        landing: Feet,
        before: f64,
    ) -> Choice {
        self.seq += 1;
        let action = Action {
            sequence: self.seq,
            index: self.index[file][usize::from(hand > 0)],
            direction,
        };
        self.pending = Some(Pending {
            at: t,
            action,
            file,
            hand,
            goal: g,
            before,
        });
        if file == STOP {
            self.used_stop = true;
        } else {
            self.count += 1;
        }
        Choice {
            action,
            ..Choice::new(Kind::Create, "Creating space.").to(landing)
        }
    }
    pub fn quick_stop(&mut self, t: f64, g: Zone, hand: i32, landing: Feet) -> Choice {
        self.request(t, g, STOP, hand, -hand, landing, 0.)
    }
    pub fn create(
        &mut self,
        t: f64,
        g: Zone,
        at: Feet,
        v: Feet,
        hand: i32,
        margin: f64,
        read: &Read,
        l: Lines,
        o: Options,
    ) -> Option<Choice> {
        let guard = read.guard?;
        let relative = guard.at - at;
        let closing = (v - guard.v).dot(relative.unit());
        let lateral = guard.v.x;
        let before = read.gap(at, o.horizon);
        let start = at + v * 0.1;
        let mut best = f64::NEG_INFINITY;
        let mut choice = None;
        let mut consider = |file: usize, side: i32, across: f64, forward: f64, priority: f64| {
            let end = start + ft(side as f64 * across, -forward);
            if g == Zone::Three && l.in_corner(end)
                || end.len() > o.limit(g)
                || !l.eligible(g, end, margin + 0.35)
                || l.paint((at + end) * 0.5) <= margin
                || read.congestion(at, end) > 1.
            {
                return;
            }
            let gap = read.gap(end, o.horizon);
            if gap < before + if self.count > 0 { 1. } else { 0.4 } {
                return;
            }
            let score = gap + priority - o.preference(g, end) * 0.35 + self.bonus(g, file, hand);
            if score > best {
                best = score;
                choice = Some((file, side, end));
            }
        };
        if o.stepbacks && v.y < -2. && guard.v.y < -3. && relative.y <= 0. {
            consider(6, hand, 0., -4., 4.);
        }
        if lateral.abs() > 3. && lateral.signum() as i32 == hand {
            consider(0, -hand, 4., 1., 4.);
        }
        if closing > 4. && o.hesitations {
            consider(3, hand, 3., 0.5, 3.);
            consider(4, hand, 4., 1.5, 2.);
        }
        if self.count > 0 || v.dot(relative.unit()) > 3. {
            consider(1, -hand, 4., -0.5, 2.);
            consider(2, -hand, 3., 0.5, 2.);
        }
        if relative.len() < 3. || self.count > 0 {
            consider(5, -hand, 4.5, 0., 1.);
            consider(5, hand, 4.5, 0., 1.);
        }
        if lateral.abs() <= 3. && closing <= 4. {
            consider(7, hand, 2., 0., 0.);
        }
        let (file, side, end) = choice?;
        Some(self.request(t, g, file, hand, side, end, read.gap(at, 0.)))
    }
}
