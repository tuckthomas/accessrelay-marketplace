//! Interpret only new OCR snapshots. Bounds are relative to each requested crop.
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{middle, point};
const fn area(left: f64, top: f64, width: f64, height: f64) -> Region {
    Region {
        left,
        top,
        width,
        height,
    }
}
pub const CROPS: [Region; 5] = [
    area(0.8, 0., 0.2, 0.3),
    area(0.32, 0.6, 0.38, 0.4),
    area(0.22, 0., 0.56, 0.38),
    area(0., 0.2, 1., 0.8),
    area(0.2, 0.65, 0.6, 0.35),
];
#[derive(Default)]
pub struct Hud {
    pub playing: bool,
    pub out: bool,
    pub clock: Option<(bool, i32)>,
    pub points: Option<String>,
    pub touches: bool,
    pub banner: Option<String>,
    pub feet: Option<f64>,
    pub post: bool,
    pub own: bool,
    pub other: Option<(Point, String)>,
    pub rematch: bool,
    pub online: bool,
    pub turnover: bool,
    pub earned: Option<u32>,
}
struct Label {
    b: Region,
    s: String,
    score: f64,
}
fn labels(region: Region, lines: &[Line]) -> Vec<Label> {
    lines
        .iter()
        .filter(|l| l.confidence >= 0.8)
        .map(|l| {
            let c = l.bounds;
            Label {
                b: area(
                    region.left + c.left * region.width,
                    region.top + c.top * region.height,
                    c.width * region.width,
                    c.height * region.height,
                ),
                s: l.text
                    .read()
                    .unwrap_or_default()
                    .trim()
                    .to_ascii_uppercase(),
                score: l.confidence,
            }
        })
        .collect()
}
fn digits(s: &str, n: usize) -> bool {
    !s.is_empty() && s.len() <= n && s.bytes().all(|x| x.is_ascii_digit())
}
fn letters(s: &str) -> String {
    s.bytes()
        .map(|x| if matches!(x, b'L' | b'1') { b'I' } else { x })
        .filter(u8::is_ascii_alphabetic)
        .map(char::from)
        .collect()
}
fn joined(v: &[Label]) -> String {
    v.iter().map(|l| l.s.as_str()).collect::<Vec<_>>().join(" ")
}
fn earned(s: &str) -> Option<u32> {
    for key in ["VC EARNED", "EARNED VC"] {
        let Some((_, rest)) = s.split_once(key) else {
            continue;
        };
        let n = rest
            .trim_start()
            .trim_start_matches([':', '+'])
            .trim_start();
        let num = n.split(|c: char| !c.is_ascii_digit()).next()?;
        if digits(num, 5) && !num.starts_with('0') && !n[num.len()..].starts_with([',', '.']) {
            return num.parse().ok();
        }
    }
    None
}
fn distance(s: &str) -> Option<f64> {
    for (i, c) in s.char_indices() {
        let tail = &s[i..];
        if c != '\'' && c != '′' && !tail.starts_with("FT") {
            continue;
        }
        let n = s[..i]
            .trim_end()
            .rsplit(|c: char| !c.is_ascii_digit())
            .next()
            .unwrap_or_default();
        if !digits(n, 2) {
            continue;
        }
        let inches = if c == 'F' {
            0.
        } else {
            let rest = tail[c.len_utf8()..]
                .trim_start()
                .split(|c: char| !c.is_ascii_digit())
                .next()
                .unwrap_or_default();
            if digits(rest, 2) {
                rest.parse::<f64>().unwrap_or(0.)
            } else {
                0.
            }
        };
        return Some(n.parse::<f64>().ok()? + inches / 12.);
    }
    None
}
pub fn parse(q: &Input, v: &View<'_>) -> Hud {
    let [stats, clocks, mut banners, floor, menus] = std::array::from_fn(|i| {
        let first = if i == 0 {
            0
        } else {
            q.line_ends[i - 1] as usize
        };
        labels(CROPS[i], &v.lines[first..q.line_ends[i] as usize])
    });
    let mut r = Hud::default();
    for group in [&stats, &clocks, &banners, &floor, &menus] {
        let s = joined(group);
        if [
            "THE REC",
            "PRO-AM",
            "THEATER",
            "STARTING 5",
            "ANTE-UP",
            "PROVING GROUNDS",
            "CITY SLAM",
        ]
        .iter()
        .any(|x| s.contains(*x))
        {
            r.online = true;
            return r;
        }
    }
    let Some(heading) = stats.iter().find(|l| l.s.starts_with("PTS")) else {
        let s = joined(&menus);
        r.rematch = ["PLAY AGAIN", "REMATCH", "CONTINUE", "NEXT"]
            .iter()
            .any(|k| s.contains(*k));
        r.earned = earned(&format!("{s} {}", joined(&banners)));
        return r;
    };
    r.playing = true;
    if let Some(l) = stats
        .iter()
        .filter(|l| {
            digits(&l.s, 4) && l.b.top < heading.b.top && (l.b.left - heading.b.left).abs() < 0.012
        })
        .max_by(|a, b| a.score.total_cmp(&b.score))
    {
        r.points = Some(l.s.clone());
        r.touches = stats
            .iter()
            .find(|a| a.s == "REB")
            .is_some_and(|a| l.b.left + l.b.width > a.b.left);
    }
    for l in &clocks {
        let p = middle(l.b);
        r.out |= letters(&l.s).contains("BOUNDS");
        if r.clock.is_none()
            && digits(&l.s, 2)
            && p.y > 0.9
            && p.y < 0.96
            && ((p.x > 0.33 && p.x < 0.38) || (p.x > 0.62 && p.x < 0.67))
        {
            r.clock =
                l.s.parse::<i32>()
                    .ok()
                    .filter(|&n| n <= 24)
                    .map(|n| (p.x < 0.5, n));
        }
    }
    let own = floor
        .iter()
        .filter(|l| l.b.top > 0.9 && middle(l.b).x < 0.35)
        .max_by(|a, b| a.b.width.total_cmp(&b.b.width))
        .map_or_else(String::new, |l| letters(&l.s));
    let mut ambiguous = false;
    if own.len() >= 4 {
        for l in floor.iter().chain(&clocks) {
            if l.b.top <= 0.22 || l.b.top >= 0.89 {
                continue;
            }
            let name = letters(&l.s);
            if name.len() < 4 {
                continue;
            }
            if name
                .as_bytes()
                .windows(4)
                .any(|part| own.as_bytes().windows(4).any(|x| x == part))
            {
                r.own = true;
            } else if name != "EMOTE" && name != "OUTOFBOUNDS" {
                let p = point(middle(l.b).x, l.b.top - 0.045);
                if r.other
                    .as_ref()
                    .is_some_and(|(a, _)| (a.x - p.x).abs() > 0.05 || (a.y - p.y).abs() > 0.06)
                {
                    ambiguous = true;
                } else if r.other.as_ref().is_none_or(|(_, s)| s.len() < name.len()) {
                    r.other = Some((p, name));
                }
            }
        }
    }
    r.own &= r.other.is_none();
    if ambiguous {
        r.other = None;
    }
    banners.sort_by(|a, b| {
        a.b.top
            .total_cmp(&b.b.top)
            .then(a.b.left.total_cmp(&b.b.left))
    });
    r.turnover = banners.iter().any(|l| l.s == "TURNOVER");
    let s = joined(&banners);
    let summary = format!("{s} {}", joined(&stats)).replace(' ', "");
    r.post = ["POSTFADE", "POSTSHOT", "POSTHOOK"]
        .iter()
        .any(|k| summary.contains(*k));
    if s.split(|c: char| !c.is_ascii_alphanumeric())
        .any(|word| matches!(word, "RHYTHM" | "TIMING"))
    {
        r.feet = distance(&s);
        r.banner = Some(s);
    }
    r
}
