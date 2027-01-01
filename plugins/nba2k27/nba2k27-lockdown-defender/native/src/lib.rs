use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{
    Image,
    court::Feet,
    defense::{Coordinated, Settings},
    drive::Stance,
};
mod direct;
struct Defense {
    options: Settings,
    coordinated: Option<Coordinated>,
    direct: direct::Direct,
    stance: Stance,
    last: Option<f64>,
    guard: Option<f64>,
    stick: Feet,
}
impl Defense {
    fn lose(&self, d: &mut Decision, message: &str) -> Result<(), i32> {
        if self.guard.is_some() {
            d.flags = STOP;
            d.message.put("Lock lost. Release and hold again.")
        } else {
            d.message.put(message)
        }
    }
}
impl Policy for Defense {
    const ID: &'static str = "nba2k27-lockdown-defender";
    fn open(cfg: &Config, info: &mut Info) -> Result<Self, i32> {
        info.roles = HOLD | ALLOW_MANUAL;
        let options = Settings::read(&cfg.settings)?;
        Ok(Self {
            options,
            coordinated: (options.paint || cfg.settings.get("strategy").is_some())
                .then(Coordinated::default),
            direct: Default::default(),
            stance: Default::default(),
            last: None,
            guard: None,
            stick: Feet::default(),
        })
    }
    fn reset(&mut self) {
        self.direct = Default::default();
        self.stance = Default::default();
        self.last = None;
        if self.coordinated.is_some() {
            self.coordinated = Some(Coordinated::default());
        }
        self.guard = None;
        self.stick = Feet::default();
    }
    fn observe(&mut self, q: &Input, v: &View<'_>, d: &mut Decision) -> Result<(), i32> {
        let t = q.frame.capture as f64 / q.frequency as f64;
        if self
            .last
            .replace(t)
            .is_some_and(|last| t <= last || t - last > 0.2)
        {
            return self.lose(d, "Video interrupted.");
        }
        let img = Image::new(v);
        if !img.full() {
            return self.lose(d, "Waiting for a full court view.");
        }
        let o = self.options;
        let (distance, sprint) = if let Some(c) = &mut self.coordinated {
            let movement = c.observe(q, v, o, 1.);
            d.comparison = movement.comparison;
            if !movement.tracked || movement.at.is_none() {
                return self.lose(d, movement.status);
            }
            movement.apply(d, c.court, false)?;
            (movement.at.unwrap().len(), movement.sprint)
        } else {
            let view = self.direct.observe(t, img, v.people);
            let Some((mine, other)) = view.guard else {
                if self.guard.is_some_and(|s| t - s <= 0.4) && view.other {
                    self.stick = Feet::default();
                    return d.message.put("Reacquiring matchup.");
                }
                let message = view.message;
                return self.lose(d, message);
            };
            let (stick, _) = nba2k27_policy::drive::intercept(
                mine,
                other,
                view.others.iter().copied(),
                o.lead,
                o.distance,
            );
            let prev = if self.guard.is_some() && stick.len() > 0. {
                o.smoothing
            } else {
                0.
            };
            self.stick = self.stick * prev + stick * ((1. - prev) * o.aggression);
            d.flags = ACTIVE;
            d.x = self.stick.x;
            d.y = -self.stick.y;
            d.message
                .put("Guarding. Release to stop. Moving the stick overrides steering.")?;
            ((mine.at - other.at).len(), false)
        };
        self.guard = Some(t);
        if o.smart && self.stance.update(t, distance, d.x.hypot(d.y), sprint) {
            d.limit = 0.8;
        }
        if o.hands && (!o.paint || distance <= 8. && !sprint) {
            d.right_y = i16::MAX;
        }
        d.neutral = 0.12;
        d.flags |= FOLLOW_LT;
        Ok(())
    }
}
export_policy!(Defense);
