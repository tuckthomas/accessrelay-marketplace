use nba2k27_policy::Image;
#[derive(Clone, Copy)]
enum Ink {
    White,
    Light,
    Dark,
    Text,
    Red,
    Gold,
    Mint,
    Cyan,
    Blue,
    Empty,
}
use Ink::*;
#[derive(Clone, Copy, Default, PartialEq, PartialOrd, Eq)]
pub enum Step {
    #[default]
    Unknown,
    Loss,
    Experience,
    Earnings,
    Board,
    Grid,
    Champion,
    King,
    TopPlayer,
    MoveTop,
    MoveMiddle,
    MiddlePlayer,
    EmptyTop,
    FirstPicker,
    Buckets,
    TopFilled,
    MiddleFilled,
    EmptyBottom,
    SecondPicker,
    SecondPlayer,
    Walls,
    Start,
    First,
    Second,
    OpenBoard,
    Matchup,
}
use Step::*;
pub struct Screen<'a>(pub Image<'a>);
impl Screen<'_> {
    fn hit(&self, ink: Ink, x: usize, y: usize) -> bool {
        let [r, g, b] = self.0.rgb(x, y);
        match ink {
            White => r > 135 && g > 135 && b > 135,
            Light => r > 95 && g > 95 && b > 95,
            Dark => r < 65 && g < 65 && b < 65,
            Text => g < 100,
            Red => r > 95 && r > g + 45 && r > b + 32,
            Gold => r > 100 && r > b + 50 && g > 70,
            Mint => g >= 125 && g > b + 13 && g > r + 40,
            Cyan => g >= 105 && b > g + 8 && g > r + 42,
            Blue => b > 85 && b > g + 25 && b > r + 44,
            Empty => r < 110 && (r - b).abs() < 20 && (g - b).abs() < 20,
        }
    }
    fn percent(&self, ink: Ink, x: usize, y: usize, w: usize, h: usize) -> usize {
        let mut hits = 0;
        for j in y..y + h {
            for i in x..x + w {
                hits += usize::from(self.hit(
                    ink,
                    (2 * i + 1) * self.0.w / 1600,
                    (2 * j + 1) * self.0.h / 900,
                ));
            }
        }
        100 * hits / (w * h)
    }
    fn word(
        &self,
        ink: Ink,
        x: usize,
        y: usize,
        w: usize,
        h: usize,
        mask: u64,
        limit: u32,
    ) -> bool {
        let mut bits = 0u64;
        for row in 0..5 {
            for col in 0..12 {
                let mut n = 0;
                for j in 0..4 {
                    for i in 0..4 {
                        n += i32::from(self.hit(
                            ink,
                            (96 * x + (8 * col + 2 * i + 1) * w) * self.0.w / (96 * 800),
                            (40 * y + (8 * row + 2 * j + 1) * h) * self.0.h / (40 * 450),
                        ));
                    }
                }
                if n >= 5 {
                    bits |= 1 << (row * 12 + col);
                }
            }
        }
        (bits ^ mask).count_ones() <= limit
    }
    pub fn scoreboard(&self) -> bool {
        self.percent(Blue, 166, 406, 67, 33) >= 40 && self.percent(Red, 565, 407, 65, 32) >= 8
    }
    pub fn digits(&self, c: usize) -> u32 {
        let mut first = None;
        let mut last = 0;
        for i in c - 11..=c + 11 {
            if self.percent(White, i, 415, 1, 20) >= 20 {
                first.get_or_insert(i);
                last = i;
            }
        }
        let Some(x) = first.filter(|x| (x + last).abs_diff(2 * c) <= 3) else {
            return 0;
        };
        match last + 1 - x {
            5..=10 => 1,
            13..=20 => 2,
            _ => 0,
        }
    }
    pub fn king(&self, prev: Step) -> Step {
        let p = |a, x, y, w, h| self.percent(a, x, y, w, h);
        if p(Gold, 732, 0, 40, 18) > 20
            && p(White, 57, 9, 63, 14) > 28
            && p(Dark, 364, 160, 72, 20) > 62
            && p(White, 385, 165, 47, 10) > 8
        {
            if p(White, 52, 45, 77, 13) > 15
                && p(White, 316, 45, 77, 13) > 15
                && self.word(Red, 379, 119, 51, 23, 0x3e069b27bffad92, 10)
            {
                return Loss;
            }
            if p(Gold, 385, 91, 21, 21) > 12 && p(Gold, 682, 91, 21, 21) > 12 {
                return Earnings;
            }
            if p(White, 134, 36, 86, 12) > 8 && p(Mint, 85, 39, 35, 30) > 10 {
                return Experience;
            }
        }
        if prev == Unknown {
            return Unknown;
        }
        if p(Dark, 364, 428, 72, 14) > 38
            && p(Light, 376, 431, 59, 9) > 6
            && self.word(Light, 376, 431, 59, 9, 0xa42b42302000, 10)
        {
            return Board;
        }
        if p(White, 578, 48, 117, 15) > 11
            && p(White, 308, 11, 65, 15) > 5
            && self.word(White, 46, 13, 77, 14, 0x400ffffbf1a3000, 11)
        {
            if p(Mint, 120, 110, 166, 16) > 42 && p(White, 581, 334, 137, 12) > 15 {
                return King;
            }
            if p(Mint, 303, 128, 77, 15) > 50 {
                return Champion;
            }
            if (0..5).any(|i| p(Mint, 150 + 81 * i, 225, 77, 15) > 50) {
                return Grid;
            }
        }
        if p(White, 69, 10, 50, 14) > 51 && p(White, 535, 47, 121, 16) > 14 {
            let second = prev >= EmptyBottom;
            let selected = |x| p(Mint, x, 375, 70, 12) > 60 || p(Mint, x, 385, 70, 19) > 48;
            if selected(65) {
                return if second { SecondPicker } else { FirstPicker };
            }
            if selected(151) {
                if second {
                    return SecondPlayer;
                }
                if self.word(White, 44, 52, 63, 14, 0xdffffffffb63003, 10) {
                    return Buckets;
                }
            }
            if second && selected(238) && self.word(White, 44, 52, 46, 14, 0x7b27fe7ff1af18d, 10) {
                return Walls;
            }
        }
        for y in [97, 203, 311] {
            if p(Blue, 62, y, 70, 51) < 50 || p(Red, 394, y, 65, 50) < 36 {
                return Unknown;
            }
        }
        let [top, middle, bottom] = [165, 268, 380].map(|y| p(Cyan, 46, y, 168, 14) > 55);
        if top as u8 + middle as u8 + bottom as u8 != 1 {
            return Unknown;
        }
        let [a, b, c] = [97, 205, 307].map(|y| p(Empty, 156, y, 30, 38) > 80);
        let confirm = |y| p(Text, 76, y, 18, 10) > 12 && p(Text, 164, y, 24, 10) > 12;
        if !c {
            return if !a
                && !b
                && bottom
                && p(Mint, 255, 375, 81, 18) > 55
                && self.word(Text, 278, 380, 54, 10, 0x7cf6cf073000, 10)
            {
                Start
            } else {
                Unknown
            };
        }
        if b && top && !a {
            return if confirm(170) { MoveTop } else { TopPlayer };
        }
        if !b && a {
            if top {
                return EmptyTop;
            }
            if middle {
                return if confirm(273) {
                    MoveMiddle
                } else {
                    MiddlePlayer
                };
            }
        }
        if !a && !b {
            return if top {
                TopFilled
            } else if middle {
                MiddleFilled
            } else {
                EmptyBottom
            };
        }
        Unknown
    }
    pub fn run(&self) -> Step {
        if self.word(White, 384, 188, 48, 10, 0x206f3fffc023000, 10)
            && self.word(White, 105, 12, 53, 12, 0x2ff7ffd9fdffd6f, 10)
            && self.percent(Dark, 364, 185, 72, 17) > 60
        {
            let first = self.percent(White, 248, 31, 32, 2) > 50;
            let second = self.percent(White, 329, 31, 32, 2) > 50;
            return if first == second {
                Unknown
            } else if first {
                First
            } else {
                Second
            };
        }
        if self.word(Light, 376, 431, 59, 9, 0xa42b42302000, 10)
            && self.percent(Dark, 364, 428, 72, 14) > 38
        {
            return OpenBoard;
        }
        if self.word(Light, 128, 421, 48, 9, 0x9df98ff9f041, 10)
            && self.word(White, 62, 14, 66, 11, 0xfbbfbffbffbf000, 8)
            && self.word(White, 126, 14, 64, 11, 0xffeffafeeffe040, 8)
        {
            Matchup
        } else {
            Unknown
        }
    }
}
