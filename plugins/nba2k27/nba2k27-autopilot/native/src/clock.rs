//! Scoreboard clocks from both supported camera layouts. Clock evidence has
//! priority over the slower OCR reader and is never extrapolated.
use nba2k27_policy::Image;
const LEFT: [u64; 10] = [
    0x1efddf3e3c7dffbe,
    0x183060c183478f1c,
    0x7ffffce38e1dffbe,
    0x1effdf83ce9cffbe,
    0x3871fffff6cf1e38,
    0x3effdf87f7e1df3e,
    0x3efddfbff7e1ffbe,
    0x1c3870e1c70e3fff,
    0x3effdf1ffffdffbe,
    0x1e7fdfe7fe7dffbe,
];
const RIGHT: [u64; 10] = [
    0x3cfddf3e7cf9ff3e,
    0x183060c183078f1c,
    0x7ffffce38c99ff3e,
    0x3effdf87ce1cffbe,
    0x3061fffff6cf1c38,
    0x3effdf07e7c1bf7e,
    0x3cfd9f3ff7e9ff7c,
    0x1c3870e1c71c3fff,
    0x3eff9f3fefd9ff3e,
    0x3effdb67eef9ffbe,
];
const OPEN: [u64; 10] = [
    0x1efbfcf3cff79e,
    0,
    0x3ffce738cbff9e,
    0x1eff3f1ce33fde,
    0x1863ffdb79c718,
    0x1eff3c3e7befbe,
    0x1efb7dff6d7f9e,
    0xe38c31c638fff,
    0x1eff3cdedb3f9e,
    0x1e7fadbfefb7de,
];
pub fn rgb(img: Image<'_>, x: usize, y: usize) -> [i32; 3] {
    img.rgb(x * img.w / 2560, y * img.h / 1440)
}
fn closest(bits: u64, templates: &[u64], limit: u32) -> Option<i32> {
    let (mut cost, mut second, mut choice) = (64, 64, None);
    for (i, &mask) in templates.iter().enumerate() {
        if mask == 0 {
            continue;
        }
        let n = (bits ^ mask).count_ones();
        if n < cost {
            second = cost;
            cost = n;
            choice = Some(i as i32);
        } else {
            second = second.min(n);
        }
    }
    choice.filter(|_| cost <= limit && second > cost)
}
fn street_digit(img: Image<'_>, x: usize, tens: bool, ours: bool) -> Option<i32> {
    let mut bits = 0_u64;
    for j in 0..9 {
        for i in 0..7 {
            let [_, g, b] = rgb(img, x + (2 * i + 1) * 17 / 14, 1316 + (2 * j + 1) * 20 / 18);
            if g >= 129 && b >= 117 {
                bits |= 1 << (7 * j + i);
            }
        }
    }
    if ours && tens {
        return closest(
            bits,
            &[0x1e7fdf9f3e7ddfbe, 0x1c3870e1c3878f9c, 0x7ffffcf38e1dffbe],
            10,
        );
    }
    let table = if ours { LEFT } else { RIGHT };
    closest(bits, &table[..if tens { 3 } else { 10 }], 10)
}
fn slot(img: Image<'_>, ours: bool) -> Option<i32> {
    let left = if ours { 886 } else { 1631 };
    let mut panel = 0;
    for i in 0..10 {
        let [r, g, b] = rgb(img, left - 3 + i * 4, 1310);
        panel += if ours {
            r > 110 && r > g + 44 && r > b + 44
        } else {
            (54..=96).contains(&g) && (r - b).abs() < 20
        } as usize;
    }
    if panel < 7 {
        return None;
    }
    if rgb(img, left + 17, 1332)[1] > 140
        && rgb(img, left + 17, 1320)[1] < 110
        && let (Some(whole), Some(frac)) = (
            street_digit(img, left - 4, false, ours),
            street_digit(img, left + 22, false, ours),
        )
        && whole < 5
    {
        return Some(whole + i32::from(frac > 0));
    }
    let value =
        street_digit(img, left, true, ours)? * 10 + street_digit(img, left + 18, false, ours)?;
    (value <= 24).then_some(value)
}
#[derive(Default, Debug, Clone, Copy)]
pub struct Clock {
    pub ours: bool,
    pub seconds: i32,
    pub stopped: bool,
    pub out: bool,
    pub street: bool,
}
pub fn street(img: Image<'_>) -> Option<Clock> {
    if !img.full() {
        return None;
    }
    let (ours, seconds) = match (slot(img, true), slot(img, false)) {
        (Some(n), None) => (true, n),
        (None, Some(n)) => (false, n),
        _ => return None,
    };
    let stopped = ours
        && (1..24).contains(&seconds)
        && [0x16d0684360d86c98_u64, 0x18dcc84630cccc70]
            .iter()
            .enumerate()
            .all(|(row, word)| {
                let mut bits = 0_u64;
                for k in 0..64 {
                    let [r, g, b] = rgb(img, 1024 + k * 3, 1265 + row * 8);
                    let low = r.min(g).min(b);
                    if low > 153 && r.max(g).max(b) - low < 32 {
                        bits |= 1 << k;
                    }
                }
                (bits ^ word).count_ones() <= 14
            });
    Some(Clock {
        ours,
        seconds,
        stopped,
        out: false,
        street: true,
    })
}
fn white(img: Image<'_>, x: usize, y: usize) -> bool {
    img.rgb(x, y).iter().all(|v| *v > 140)
}
fn digit(img: Image<'_>, left: usize, w: usize, top: usize, h: usize, room: usize) -> Option<i32> {
    if (h as f64) < room as f64 * 0.6 || (w as f64) < h as f64 * 0.3 {
        return None;
    }
    let mut mask = 0_u64;
    for j in 0..9 {
        for i in 0..6 {
            if white(img, left + (2 * i + 1) * w / 12, top + (2 * j + 1) * h / 18) {
                mask |= 1 << (6 * j + i);
            }
        }
    }
    if (w as f64) < h as f64 * 0.66 {
        return ((mask ^ 0x38e38e38e3fffc).count_ones() <= 14).then_some(1);
    }
    closest(mask, &OPEN, 12)
}
fn number(img: Image<'_>, l: usize, r: usize, t: usize, b: usize) -> Option<i32> {
    let (l, r, t, b) = (
        l * img.w / 2560,
        r * img.w / 2560,
        t * img.h / 1440,
        b * img.h / 1440,
    );
    let (mut value, mut count, mut start, mut high, mut low) = (0, 0, None, b, 0);
    for x in l..=r {
        let mut on = false;
        if x < r {
            for y in t..b {
                if white(img, x, y) {
                    on = true;
                    high = high.min(y);
                    low = low.max(y);
                }
            }
        }
        if on {
            start.get_or_insert(x);
        } else if let Some(s) = start.take() {
            count += 1;
            if count > 2 {
                return None;
            }
            value = value * 10 + digit(img, s, x - s, high, low - high + 1, b - t)?;
            high = b;
            low = 0;
        }
    }
    (count == 2).then_some(value)
}
#[derive(Default)]
pub struct OpenClock {
    seen: Option<f64>,
    since: f64,
    score_since: f64,
    live: Option<bool>,
    candidate: Option<bool>,
    opposite: bool,
    proven: bool,
    conflicts: usize,
    score: Option<(i32, i32)>,
    pending: Option<(i32, i32)>,
}
impl OpenClock {
    pub fn observe(&mut self, t: f64, img: Image<'_>) -> Option<Clock> {
        if !img.full() {
            return None;
        }
        let (mut red, mut blue, mut dark) = (0, 0, 0);
        for i in 0..10 {
            let [r, g, b] = rgb(img, 2052 + i * 9, 1326);
            red += (r > 90 && r > g + 60 && r > b + 50) as i32;
            let [r, g, b] = rgb(img, 2294 + i * 9, 1326);
            blue += (b > 90 && b > r + 50 && b > g + 25) as i32;
            dark += rgb(img, 2176 + i * 9, 1345).iter().all(|&c| c < 80) as i32;
        }
        if red < 8 || blue < 8 || dark < 8 {
            return None;
        }
        if self.seen.is_none_or(|s| !(0.0..=20.).contains(&(t - s))) {
            *self = Self::default();
        }
        self.seen = Some(t);
        let (mut yellow, mut black) = (0, 0);
        for i in 0..40 {
            let [r, g, b] = rgb(img, 2030 + i * 9, 1230);
            yellow += (r > 130 && g > 120 && b < 100) as i32;
            black += (r.max(g).max(b) < 80) as i32;
        }
        let stopped = yellow >= 28 || black >= 32;
        let score = number(img, 2045, 2150, 1329, 1386).zip(number(img, 2285, 2385, 1329, 1386));
        if self.pending != score {
            self.pending = score;
            self.score_since = t;
        } else if let Some(now) = score
            && self.score != score
            && t - self.score_since >= 0.3
        {
            if let (Some(old), Some(live)) = (self.score, self.live) {
                let (ours, theirs) = (now.1 - old.1, now.0 - old.0);
                if matches!((ours, theirs), (1..=4, 0) | (0, 1..=4)) {
                    let opposite = live != (ours > 0);
                    self.conflicts = if self.opposite == opposite {
                        0
                    } else {
                        self.conflicts + 1
                    };
                    if self.conflicts > usize::from(self.proven) {
                        self.opposite = opposite;
                        self.conflicts = 0;
                    }
                    self.proven = true;
                }
            }
            self.score = score;
        }
        let end = Self::facing(img);
        let seconds = number(img, 2190, 2250, 1358, 1391).filter(|n| *n <= 24);
        if end != self.candidate {
            self.candidate = end;
            self.since = t;
        } else if end.is_some()
            && !stopped
            && seconds.is_some_and(|n| (1..24).contains(&n))
            && t - self.since >= 0.12
        {
            self.live = end;
        }
        Some(Clock {
            ours: self.live? != self.opposite,
            seconds: seconds?,
            stopped,
            out: black >= 32,
            street: false,
        })
    }
    fn facing(img: Image<'_>) -> Option<bool> {
        let (mut red, mut high, mut black) = (0, 0, 0);
        for j in 0..12 {
            for i in 0..64 {
                let [r, g, b] = img.rgb(
                    ((0.3 + 0.4 * (i as f64 + 0.5) / 64.) * img.w as f64) as usize,
                    (2 * j + 1) * img.h / 180,
                );
                if r > 70 && r > g + 45 && r > b + 30 {
                    red += 1;
                    high += (j < 6) as i32;
                }
                black += (j < 6 && r.max(g).max(b) < 60) as i32;
            }
        }
        if red >= 77 && black < 250 {
            Some(false)
        } else if high <= 27 && black >= 250 {
            Some(true)
        } else {
            None
        }
    }
}
