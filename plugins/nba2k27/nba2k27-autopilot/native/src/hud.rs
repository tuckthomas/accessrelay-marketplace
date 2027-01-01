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
fn word(c: char) -> bool {
    c.is_alphanumeric() || c == '_'
}
/// A reward is saved to history, so its words and number must both be whole.
fn earned(s: &str) -> Option<u32> {
    let s = s.split_whitespace().collect::<Vec<_>>().join(" ");
    ["VC EARNED", "EARNED VC"]
        .iter()
        .flat_map(|key| s.match_indices(key))
        .filter_map(|(i, key)| {
            let n = s[i + key.len()..]
                .trim_start()
                .trim_start_matches([':', '+'])
                .trim_start();
            let num = n.split(|c: char| !c.is_ascii_digit()).next()?;
            let after = n[num.len()..].chars().next();
            (!s[..i].ends_with(word)
                && digits(num, 5)
                && !num.starts_with('0')
                && !after.is_some_and(|c| word(c) || matches!(c, ',' | '.')))
            .then(|| Some((i, num.parse().ok()?)))?
        })
        .min()
        .map(|(_, amount)| amount)
}
fn distance(s: &str) -> Option<f64> {
    for (i, c) in s.char_indices() {
        let tail = &s[i..];
        let unit = tail
            .strip_prefix("FT")
            .is_some_and(|after| !after.starts_with(word));
        if c != '\'' && c != '′' && !unit {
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
    let mut first = None;
    for l in &clocks {
        let p = middle(l.b);
        r.out |= letters(&l.s).contains("BOUNDS");
        if digits(&l.s, 2)
            && p.y > 0.9
            && p.y < 0.96
            && ((p.x > 0.33 && p.x < 0.38) || (p.x > 0.62 && p.x < 0.67))
        {
            // Only the first number counts. An impossible one means that no
            // clock was read, not that the other side has the ball.
            first.get_or_insert_with(|| {
                let n = l.s.parse().ok().filter(|&n| n <= 24)?;
                Some((p.x < 0.5, n))
            });
        }
    }
    r.clock = first.flatten();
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
    let mut s = joined(&banners);
    let summary = format!("{s} {}", joined(&stats)).replace(' ', "");
    r.post = ["POSTFADE", "POSTSHOT", "POSTHOOK"]
        .iter()
        .any(|k| summary.contains(*k));
    if s.split(|c: char| !c.is_ascii_alphanumeric())
        .any(|word| matches!(word, "RHYTHM" | "TIMING"))
    {
        // A number on the next line is not part of this distance.
        s = banners
            .iter()
            .map(|l| l.s.as_str())
            .collect::<Vec<_>>()
            .join(" | ");
        r.feet = distance(&s);
        r.banner = Some(s);
    }
    r
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Reads one screen from text placed by crop, as the live scan delivers it.
    fn read(groups: [&[(&str, f64, f64)]; 5]) -> Hud {
        let mut q = Input::default();
        let mut lines = Vec::new();
        for (i, group) in groups.iter().enumerate() {
            for &(text, x, y) in *group {
                let c = CROPS[i];
                let mut line = Line {
                    confidence: 1.,
                    bounds: area((x - c.left) / c.width, (y - c.top) / c.height, 0.01, 0.01),
                    ..Default::default()
                };
                line.text.put(text).unwrap();
                lines.push(line);
            }
            q.line_ends[i] = lines.len() as u32;
        }
        parse(
            &q,
            &View {
                request: &q.frame,
                pixels: &[],
                mask: &[],
                history: &[],
                people: &[],
                objects: &[],
                lines: &lines,
            },
        )
    }

    #[test]
    fn a_reward_needs_its_own_words_and_a_whole_number() {
        let vc = |menu: &str| read([&[], &[], &[], &[], &[(menu, 0.4, 0.8)]]).earned;
        for (text, amount) in [
            ("VC EARNED 345", 345),
            ("Earned  VC +345", 345),
            ("VC  Earned: 99999 NEXT", 99999),
            ("PRIVC EARNED 12 VC EARNED 345", 345),
        ] {
            assert_eq!(vc(text), Some(amount), "{text}");
        }
        for text in [
            "VC EARNED 345XP",
            "UNRELATEDVC EARNED 345",
            "VC EARNED 1,234",
            "VC EARNED 123456",
            "VC EARNED 045",
            "VC EARNEDLY 345",
        ] {
            assert_eq!(vc(text), None, "{text}");
        }
    }

    #[test]
    fn a_distance_stays_on_its_own_line_and_keeps_its_unit() {
        let feet = |lines: &[(&str, f64, f64)]| {
            read([&[("PTS", 0.9, 0.2)], &[], lines, &[], &[]]).feet
        };
        assert_eq!(feet(&[("TIMING 18' 6", 0.4, 0.1)]), Some(18.5));
        assert_eq!(feet(&[("TIMING 18 FT", 0.4, 0.1)]), Some(18.));
        assert_eq!(feet(&[("TIMING 18'", 0.4, 0.1), ("6", 0.4, 0.2)]), Some(18.));
        assert_eq!(feet(&[("TIMING 18 FTX", 0.4, 0.1)]), None);
    }

    #[test]
    fn an_impossible_first_clock_does_not_hand_the_ball_to_the_other_side() {
        let clock = |lines: &[(&str, f64, f64)]| {
            read([&[("PTS", 0.9, 0.2)], lines, &[], &[], &[]]).clock
        };
        assert_eq!(clock(&[("14", 0.35, 0.925)]), Some((true, 14)));
        assert_eq!(clock(&[("14", 0.64, 0.925)]), Some((false, 14)));
        assert_eq!(clock(&[("99", 0.35, 0.925), ("14", 0.64, 0.925)]), None);
    }
}
