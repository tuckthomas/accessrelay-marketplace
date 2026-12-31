//! Versioned little-endian package-private history events. Decode only on
//! the background persistence worker. No pixels, strings or OCR lines escape.
use super::{
    clock::Clock,
    hud::Hud,
    lines::{Lines, Zone},
    moves::ResultEvent,
    screens::Screen,
    tracker::Make,
};
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{Image, court::Feet};
#[derive(Default)]
pub struct Board {
    previous: i64,
    wide: i64,
    first: i64,
    returned: i64,
    wide_votes: u32,
    single_votes: u32,
    recap: Option<bool>,
}
impl Board {
    pub fn recap(&mut self, street: bool) {
        self.wide = 0;
        self.wide_votes = 0;
        self.single_votes = 0;
        self.recap = Some(street);
    }
    pub fn observe(&mut self, q: &Input, c: Clock, img: Image<'_>, events: &mut Events) {
        if !(1..24).contains(&c.seconds) {
            return;
        }
        if self.recap == Some(c.street) {
            events.resume = Some(c.street);
            self.recap = None;
        }
        let view = Screen(img);
        if !c.street || !view.scoreboard() {
            return;
        }
        let ticks = q.frame.capture;
        let gap = ticks - self.previous;
        self.previous = ticks;
        if gap >= 2 * q.frequency {
            self.returned = ticks;
        }
        if gap > q.frequency / 2 {
            self.wide_votes = 0;
            self.single_votes = 0;
        }
        let ours = view.digits(249);
        if ours == 2 {
            self.single_votes = 0;
            self.wide_votes = self.wide_votes.saturating_add(1);
            if self.wide_votes >= 3 {
                self.wide = ticks;
            }
            return;
        }
        self.wide_votes = 0;
        if self.wide == 0 || ours != 1 || view.digits(545) != 1 {
            self.single_votes = 0;
            return;
        }
        if self.single_votes == 0 {
            if self.returned <= self.wide || ticks - self.returned > 3 * q.frequency {
                return;
            }
            self.first = ticks;
        }
        self.single_votes += 1;
        if self.single_votes >= 3 {
            events.reset = Some((self.wide, self.first));
            self.wide = 0;
            self.single_votes = 0;
        }
    }
}
pub struct Sample {
    pub at: i64,
    pub read: Hud,
    pub makes: Vec<(Make, Option<Feet>)>,
    pub release: Option<Feet>,
    pub requested: f64,
    pub lines: Lines,
    pub points: Option<i32>,
}
#[derive(Default)]
pub struct Events {
    pub hud: Option<Sample>,
    pub recap: Option<bool>,
    pub resume: Option<bool>,
    pub reset: Option<(i64, i64)>,
    pub landing: Option<ResultEvent>,
}
struct Writer<'a>(&'a mut Record);
impl Writer<'_> {
    fn put(&mut self, b: &[u8]) -> Result<(), i32> {
        let i = self.0.count as usize;
        self.0
            .bytes
            .get_mut(i..i + b.len())
            .ok_or(INVALID)?
            .copy_from_slice(b);
        self.0.count += b.len() as u32;
        Ok(())
    }
    fn i(&mut self, n: i32) -> Result<(), i32> {
        self.put(&n.to_le_bytes())
    }
    fn stamp(&mut self, t: i64) -> Result<(), i32> {
        self.put(&t.to_le_bytes())
    }
    fn number(&mut self, x: f64) -> Result<(), i32> {
        if !x.is_finite() {
            return Err(INVALID);
        }
        self.put(&x.to_le_bytes())
    }
    fn position(&mut self, p: Option<Feet>) -> Result<(), i32> {
        self.i(i32::from(p.is_some()))?;
        if let Some(p) = p {
            self.number(p.x)?;
            self.number(p.y)?;
        }
        Ok(())
    }
}
impl Events {
    pub fn write(&self, d: &mut Decision) -> Result<(), i32> {
        let mut flags = 0;
        for (i, yes) in [
            self.hud.is_some(),
            self.recap.is_some(),
            self.resume.is_some(),
            self.reset.is_some(),
            self.landing.is_some(),
        ]
        .into_iter()
        .enumerate()
        {
            if yes {
                flags |= 1 << i;
            }
        }
        if flags == 0 {
            return Ok(());
        }
        let mut w = Writer(&mut d.event);
        w.put(b"AP01")?;
        w.i(flags)?;
        for n in d.progress {
            w.i(n as i32)?;
        }
        if let Some(b) = self.recap {
            w.i(i32::from(b))?;
        }
        if let Some(b) = self.resume {
            w.i(i32::from(b))?;
        }
        if let Some((a, b)) = self.reset {
            w.stamp(a)?;
            w.stamp(b)?;
        }
        if let Some(m) = self.landing {
            w.i(i32::from(m.goal == Zone::Three))?;
            w.i(m.hand)?;
            w.i(i32::from(m.open))?;
            w.number(m.gain)?;
            w.i(m.file.len() as i32)?;
            w.put(m.file.as_bytes())?;
        }
        if let Some(h) = &self.hud {
            let r = &h.read;
            w.stamp(h.at)?;
            let mut bits = 0;
            for (i, b) in [
                r.playing,
                r.out,
                r.touches,
                r.banner.is_some(),
                r.rematch,
                r.turnover,
                r.post,
            ]
            .into_iter()
            .enumerate()
            {
                if b {
                    bits |= 1 << i;
                }
            }
            w.i(bits)?;
            w.i(r.clock.map_or(-1, |c| i32::from(c.0)))?;
            w.i(r.clock.map_or(-1, |c| c.1))?;
            w.i(r.points.as_ref().and_then(|s| s.parse().ok()).unwrap_or(-1))?;
            w.i(h.points.unwrap_or(-1))?;
            w.i(r.earned.map_or(-1, |n| n as i32))?;
            w.number(r.feet.unwrap_or(-1.))?;
            w.number(h.requested.max(-1.))?;
            w.position(h.release)?;
            for n in h.lines.offsets {
                w.number(n)?;
            }
            w.i(h.makes.len() as i32)?;
            for (m, p) in &h.makes {
                w.number(m.time)?;
                w.i(m.points)?;
                w.number(m.feet.unwrap_or(-1.))?;
                w.i(i32::from(m.post))?;
                w.position(*p)?;
            }
        }
        Ok(())
    }
}
