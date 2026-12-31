//! Shared setup, visual cues and stick steering for the two hold trackers.
use accessrelay_engine_policy::prelude::*;
pub mod hud;
pub struct Settings {
    pub strength: f64,
    pub radius: f64,
    pub count: u32,
}
impl Settings {
    pub fn read(c: &Config, info: &mut Info, pulses: bool) -> Result<Self, i32> {
        let s = &c.settings;
        if c.role != HOLD || (pulses || s.get("control").is_some()) && s["control"] != "LeftTrigger"
        {
            return Err(INVALID);
        }
        info.roles = HOLD | RIGHT | if pulses { PULSE } else { 0 };
        info.area = Region {
            left: 0.2,
            top: 0.15,
            width: 0.6,
            height: 0.7,
        };
        let num =
            |name: &str, range: std::ops::RangeInclusive<u64>, default: u64| -> Result<u64, i32> {
                if s.get(name).is_none() && !pulses {
                    return Ok(default);
                }
                s[name]
                    .as_u64()
                    .filter(|x| range.contains(x))
                    .ok_or(INVALID)
            };
        Ok(Self {
            strength: num("strength", 10..=100, 65)? as f64 / 100.,
            radius: num("radius", 5..=25, 16)? as f64 / 100.,
            count: if pulses {
                num("shotsPerTarget", 1..=10, 2)? as u32
            } else {
                0
            },
        })
    }
}
#[derive(Clone, Copy)]
pub struct Target {
    pub x: f64,
    pub y: f64,
    pub height: f64,
    pub aim: Point,
    pub score: f64,
}
pub fn candidate(p: &Person, confidence: f64, min: f64, bottom: f64) -> bool {
    let b = p.bounds;
    p.confidence >= confidence
        && (min..=0.63).contains(&b.height)
        && (0.012..=0.28).contains(&b.width)
        && b.width <= b.height * 0.95
        && !(b.top + b.height >= bottom && b.height > 0.35 && b.left < 0.49)
}
pub fn distance(x: f64, y: f64, aspect: f64) -> f64 {
    (x * x + y * y / (aspect * aspect)).sqrt()
}
pub fn add(v: &mut Vec<Target>, t: Target, aspect: f64) {
    if let Some(old) = v
        .iter_mut()
        .find(|old| distance(old.x - t.x, old.y - t.y, aspect) < 0.012)
    {
        if t.score > old.score {
            *old = t;
        }
    } else {
        v.push(t);
    }
}
pub fn steer(
    d: &mut Decision,
    aim: Point,
    aspect: f64,
    strength: f64,
    tolerance: f64,
    minimum: f64,
    maximum: f64,
) -> bool {
    let (x, y) = (aim.x - 0.5, (0.5 - aim.y) / aspect);
    d.flags |= ACTIVE | HAS_TARGET;
    d.target = aim;
    let error = (x * x + y * y).sqrt();
    if error <= tolerance {
        return true;
    }
    let scale = (minimum + strength * (error * 6.).min(1.)).min(maximum) / error.max(0.0001);
    d.x = x * scale;
    d.y = y * scale;
    false
}
