use super::{
    lines::{Lines, Zone},
    tracker::Make,
};
use accessrelay_engine_policy::{
    goals::{Goal, Goals},
    prelude::*,
};
use nba2k27_policy::{court::Feet, defense::Settings};
#[derive(Clone, Copy)]
pub struct Options {
    pub create: bool,
    pub screens: bool,
    pub dribbles: bool,
    pub counters: bool,
    pub stepbacks: bool,
    pub hesitations: bool,
    pub quick: bool,
    pub shoot: bool,
    pub avoid: bool,
    pub vary: bool,
    pub min: f64,
    pub max: f64,
    pub mid: f64,
    pub three: f64,
    pub corner: i32,
    pub gap: f64,
    pub moves: u32,
    pub horizon: f64,
    pub urgent: i32,
    pub aggression: f64,
    pub rematch: bool,
    pub king: bool,
    pub run: bool,
    pub dont_pass: bool,
    pub interval: f64,
    pub defense: Settings,
    pub guides: [bool; 3],
}
fn flag(s: &Value, k: &str, d: bool) -> Result<bool, i32> {
    s.get(k).map_or(Ok(d), |v| v.as_bool().ok_or(INVALID))
}
fn num(s: &Value, k: &str, d: f64, lo: f64, hi: f64) -> Result<f64, i32> {
    let v = s.get(k).map_or(Ok(d), |v| v.as_f64().ok_or(INVALID))?;
    (lo..=hi).contains(&v).then_some(v).ok_or(INVALID)
}
fn int(s: &Value, k: &str, d: u32, lo: u32, hi: u32) -> Result<u32, i32> {
    let v = s.get(k).map_or(Ok(d), |v| {
        v.as_u64()
            .and_then(|n| u32::try_from(n).ok())
            .ok_or(INVALID)
    })?;
    (lo..=hi).contains(&v).then_some(v).ok_or(INVALID)
}
impl Options {
    pub fn read(s: &Value) -> Result<Self, i32> {
        let c = &s["creation"];
        let m = &s["movementSettings"];
        if !c.is_object()
            || !m.is_object()
            || !matches!(
                s["gameMode"].as_str(),
                Some("street-kings" | "open-court-athletics")
            )
        {
            return Err(INVALID);
        }
        let mut defense = Settings::read(m)?;
        defense.on_ball = m["defenseMode"].as_str() == Some("ballHandler");
        let min = num(c, "minDistanceFt", 12., 1., 23.75)?;
        Ok(Self {
            create: flag(c, "createSpace", true)?,
            screens: flag(c, "useScreens", true)?,
            dribbles: flag(c, "useDribbleMoves", true)?,
            counters: flag(c, "allowCounters", true)?,
            stepbacks: flag(c, "allowStepbacks", true)?,
            hesitations: flag(c, "allowHesitations", true)?,
            quick: flag(c, "quickStop", true)?,
            shoot: flag(c, "shootWhenOpen", true)?,
            avoid: flag(c, "avoidContestedShots", true)?,
            vary: flag(c, "varyShotLocations", true)?,
            min,
            max: num(c, "maxDistanceFt", 21., min, 23.75)?,
            mid: num(c, "maxMidRangeShotFt", 23.75, 10., 23.75)?,
            three: num(c, "maxThreePointShotFt", 27.5, 23., 41.75)?,
            corner: int(c, "cornerThreePreference", 25, 0, 100)? as i32,
            gap: num(c, "separationFt", 4.5, 1., 12.)?,
            moves: int(c, "maxMoves", 3, 1, 6)?,
            horizon: int(c, "predictionMs", 250, 0, 1000)? as f64 / 1000.,
            urgent: int(c, "urgencySeconds", 5, 1, 23)? as i32,
            aggression: int(c, "aggressiveness", 70, 0, 100)? as f64 / 100.,
            rematch: flag(s, "autoRematch", true)?,
            king: flag(s, "autoStartKingOfCourt", false)?,
            run: flag(s, "autoStartOpenRun", false)?,
            dont_pass: flag(s, "dontPass", true)?,
            interval: num(s, "callForPassIntervalSeconds", 2., 0.5, 10.)?,
            defense,
            guides: [
                flag(s, "showPaint", false)?,
                flag(s, "showThreePoint", false)?,
                flag(s, "showMidRange", false)?,
            ],
        })
    }
    pub fn limit(&self, g: Zone) -> f64 {
        if g == Zone::Three {
            self.three
        } else {
            self.mid
        }
    }
    pub fn within(&self, g: Zone, p: Feet) -> Feet {
        if p.len() <= self.limit(g) {
            p
        } else {
            p.unit() * (self.limit(g) - 0.1)
        }
    }
    pub fn preference(&self, g: Zone, p: Feet) -> f64 {
        let (lo, hi) = if g == Zone::Mid {
            (self.min, self.max)
        } else {
            (23., self.three)
        };
        (lo - p.len()).max(p.len() - hi).max(0.)
    }
}
pub struct Progress {
    pub target: [u32; 2],
    selection: Option<Zone>,
    goals: Goals<2>,
}
impl Progress {
    pub fn read(s: &Value) -> Result<Self, i32> {
        let target = [
            int(s, "midRangeTarget", 600, 1, 10000)?,
            int(s, "threePointTarget", 600, 1, 10000)?,
        ];
        let selection = match s["shotSelection"].as_str() {
            Some("midRangeOnly") => Some(Zone::Mid),
            Some("threePointOnly") => Some(Zone::Three),
            Some("sequential") => None,
            _ => return Err(INVALID),
        };
        let mut goals = Goals::new(
            (0..2)
                .map(|kind| Goal {
                    kind,
                    amount: Some(target[kind]),
                    across_games: true,
                })
                .collect(),
        )
        .ok_or(INVALID)?;
        goals.count(0, int(s, "midRangeDone", 0, 0, 100000)?);
        goals.count(1, int(s, "threePointDone", 0, 0, 100000)?);
        Ok(Self {
            target,
            selection,
            goals,
        })
    }
    pub fn current(&self) -> Zone {
        self.selection
            .unwrap_or(if self.goals.progress(0) < self.target[0] {
                Zone::Mid
            } else {
                Zone::Three
            })
    }
    pub fn done(&self) -> bool {
        match self.selection {
            Some(Zone::Mid) => self.goals.progress(0) >= self.target[0],
            Some(Zone::Three) => self.goals.progress(1) >= self.target[1],
            _ => self.goals.finished(),
        }
    }
    pub fn snapshot(&self) -> [u32; 4] {
        [
            self.goals.progress(0),
            self.goals.progress(1),
            self.target[0],
            self.target[1],
        ]
    }
    pub fn valid(&self, p: Feet, l: Lines, d: f64, post: bool) -> bool {
        !post
            && l.zone(p) == self.current()
            && Lines::default().zone(p.unit() * d) == self.current()
    }
    pub fn record(&mut self, m: &Make, at: Option<Feet>, l: Lines) {
        if self.done() || m.post {
            return;
        }
        let standard = Lines::default();
        let goal = match m.points {
            2 if m.feet.is_some_and(|d| {
                d > 0.
                    && d <= 23.75
                    && at.map_or(d * d > 64. + 13.75 * 13.75, |p| {
                        l.zone(p) == Zone::Mid && standard.zone(p.unit() * d) == Zone::Mid
                    })
            }) =>
            {
                Zone::Mid
            }
            3 if m.feet.is_none_or(|d| d > 22.)
                && at.is_none_or(|p| {
                    l.zone(p) == Zone::Three
                        && m.feet
                            .is_none_or(|d| standard.zone(p.unit() * d) == Zone::Three)
                }) =>
            {
                Zone::Three
            }
            _ => return,
        };
        if goal == self.current() || self.selection.is_none() && at.is_none() {
            self.goals.count(usize::from(goal == Zone::Three), 1);
        }
    }
}
