use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::court::{Court, Feet, ft};
#[derive(Clone, Copy, Default, PartialEq, Eq)]
pub enum Kind {
    #[default]
    Wait,
    Inbound,
    Run,
    Open,
    Move,
    Create,
    Shoot,
    Defend,
    Rebound,
    Steal,
    Menu,
}
impl Kind {
    pub fn name(self) -> &'static str {
        match self {
            Self::Wait => "Wait",
            Self::Inbound => "Inbound",
            Self::Run => "BringUp",
            Self::Open => "GetOpen",
            Self::Move => "MoveToSpot",
            Self::Create => "CreateSpace",
            Self::Shoot => "SettleAndShoot",
            Self::Defend => "Defend",
            Self::Rebound => "Rebound",
            Self::Steal => "Steal",
            Self::Menu => "AdvanceMenu",
        }
    }
}
pub const A: u32 = 0x1000;
pub const X: u32 = 0x4000;
pub const Y: u32 = 0x8000;
pub const LB: u32 = 0x100;
#[derive(Default, Clone, Copy)]
pub struct Choice {
    pub kind: Kind,
    pub reason: &'static str,
    pub stick: Feet,
    pub target: Option<Feet>,
    pub sprint: bool,
    pub button: u32,
    pub tap: u32,
    pub repeat: bool,
    pub clamp: bool,
    pub hands: bool,
    pub shade: i16,
    pub cancel: bool,
    pub action: Action,
}
impl Choice {
    pub fn new(kind: Kind, reason: &'static str) -> Self {
        Self {
            kind,
            reason,
            ..Default::default()
        }
    }
    pub fn wait(why: &'static str) -> Self {
        Self::new(Kind::Wait, why)
    }
    pub fn to(mut self, target: Feet) -> Self {
        self.target = Some(target);
        self
    }
    pub fn press(mut self, button: u32, ms: u32) -> Self {
        self.button = button;
        self.tap = ms;
        self
    }
    pub fn steer(mut self, v: Feet) -> Self {
        self.stick = v;
        self
    }
    pub fn axes(self, x: f64, y: f64) -> Self {
        self.steer(ft(x, -y))
    }
    pub fn run(mut self) -> Self {
        self.sprint = true;
        self
    }
    pub fn apply(self, d: &mut Decision, court: Option<Court>) {
        if self.kind != Kind::Wait {
            d.flags |= ACTIVE;
        }
        if self.kind == Kind::Shoot {
            d.flags |= TRIGGER;
        }
        if self.sprint {
            d.flags |= SPRINT;
        }
        if self.repeat {
            d.flags |= REPEAT;
        }
        if self.cancel {
            d.flags |= CANCEL_ACTION;
        }
        if let (Some(p), Some(c)) = (self.target, court) {
            let a = c.screen(p);
            if a.valid() {
                d.target = a;
                d.flags |= HAS_TARGET;
            }
        }
        d.action = self.action;
        d.button = self.button;
        d.tap_ms = self.tap;
        d.x = self.stick.x;
        d.y = -self.stick.y;
        d.left_trigger = if self.clamp { 255 } else { 0 };
        d.right_y = if self.hands { i16::MAX } else { 0 };
        d.right_x = self.shade * 12000;
    }
}
