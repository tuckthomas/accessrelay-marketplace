use super::names::TextLine;
use super::*;
use unicode_normalization::UnicodeNormalization;
#[derive(Clone, Copy, PartialEq)]
pub(super) struct Crop {
    pub l: f64,
    pub t: f64,
    pub w: f64,
    pub h: f64,
}
impl Crop {
    pub fn read(x: &Value) -> Self {
        Self {
            l: n(x, "left"),
            t: n(x, "top"),
            w: n(x, "width"),
            h: n(x, "height"),
        }
    }
    pub fn value(self) -> Value {
        json!({"left":self.l,"top":self.t,"width":self.w,"height":self.h})
    }
    fn nearby(self, r: Self) -> bool {
        (self.t - r.t).abs() <= 0.08f64.max(self.h.max(r.h) * 6.0)
            && self.l <= r.l + r.w + 0.25
            && r.l <= self.l + self.w + 0.25
    }
    fn next(self, r: Self) -> bool {
        r.l >= self.l + self.w
            && r.l <= self.l + self.w + 0.25
            && (self.t - r.t).abs() <= self.h.max(r.h)
    }
    fn under(self, r: Self) -> bool {
        r.t > self.t
            && r.t - self.t <= 2.5 * self.h.max(r.h)
            && (r.l + r.w * 0.5 - self.l - self.w * 0.5).abs() <= self.w * 0.5
    }
    fn expanded(self) -> Self {
        let w = (self.w + 0.16).clamp(0.42, 1.0);
        let t = (self.t - 0.03).clamp(0.0, 0.62);
        Self {
            l: (self.l + (self.w - w) * 0.5).clamp(0.0, 1.0 - w),
            t,
            w,
            h: (self.h + 0.14).clamp(0.36, 1.0 - t),
        }
    }
    fn project(self, c: Self) -> Self {
        let l = self.l + c.l * self.w;
        let t = self.t + c.t * self.h;
        Self {
            l,
            t,
            w: (self.w * c.w).min(1.0 - l),
            h: (self.h * c.h).min(1.0 - t),
        }
    }
}
pub(super) struct Hud {
    primary: Crop,
    misses: usize,
    last: i64,
    start: i64,
    agreements: usize,
    empty: usize,
    baseline: bool,
    candidate: Value,
    visible: Value,
}
impl Hud {
    pub fn new(saved: &Value) -> Self {
        Self {
            primary: if saved.is_object() {
                Crop::read(saved).expanded()
            } else {
                Crop {
                    l: 0.22,
                    t: 0.0,
                    w: 0.56,
                    h: 0.38,
                }
            },
            misses: 0,
            last: 0,
            start: 0,
            agreements: 0,
            empty: 0,
            baseline: false,
            candidate: Value::Null,
            visible: Value::Null,
        }
    }
    pub fn search(&mut self, elapsed: Option<f64>) -> Value {
        self.region(elapsed).value()
    }
    pub(super) fn region(&mut self, elapsed: Option<f64>) -> Crop {
        if elapsed.unwrap_or_default() == 0.0 {
            self.misses = 0;
        }
        let mut crop = self.primary;
        if elapsed.unwrap_or_default() > 1200.0 && self.misses >= 5 && self.misses % 2 == 1 {
            crop = match (2 + self.misses / 2) % 4 {
                2 => Crop {
                    l: 0.0,
                    t: 0.0,
                    w: 1.0,
                    h: 0.42,
                },
                3 => Crop {
                    l: 0.0,
                    t: 0.24,
                    w: 1.0,
                    h: 0.48,
                },
                1 => Crop {
                    l: 0.1,
                    t: 0.54,
                    w: 0.8,
                    h: 0.46,
                },
                _ => crop,
            };
        }
        crop
    }
    pub fn observe(&mut self, p: &Value) -> Value {
        let ticks = i(p, "captureTicks");
        let cleared = i(p, "lastClearTicks");
        let crop = Crop::read(&p["crop"]);
        let regions = arr(&p["regions"]);
        let (started, result, heading) = self.read(ticks, cleared, crop, regions);
        json!({"startedAt":started,"result":result,"heading":heading})
    }
    pub(super) fn read<'a, T: TextLine>(
        &mut self,
        ticks: i64,
        cleared: i64,
        crop: Crop,
        regions: &'a [T],
    ) -> (i64, Value, Option<&'a T>) {
        let heading = regions
            .iter()
            .find(|r| r.confidence() >= 0.8 && has(&clean(r.line(), true), &HEAD));
        let banner = parse(regions);
        if cleared < ticks && cleared > self.last {
            self.last = cleared;
            self.agreements = 0;
            self.empty = 0;
            self.baseline = true;
            self.visible = Value::Null;
        }
        let mut result = Value::Null;
        if ticks > self.last {
            self.last = ticks;
            if let Some(ref read) = banner {
                self.empty = 0;
                if self.agreements == 0
                    || ["shotType", "timing", "tempo", "coverage", "distance"]
                        .iter()
                        .any(|&k| self.candidate[k] != read[k])
                {
                    self.agreements = 1;
                    self.start = ticks;
                    self.candidate = read.clone();
                } else {
                    self.agreements += 1;
                    if self.agreements == 2 {
                        let changed = self.visible.is_null()
                            || self.visible["shotType"] != read["shotType"]
                            || self.visible["timing"] != read["timing"]
                            || (!self.visible["distance"].is_null()
                                && !read["distance"].is_null()
                                && self.visible["distance"] != read["distance"]);
                        if changed && self.baseline {
                            result = read.clone();
                        }
                        if changed || self.visible["distance"].is_null() {
                            self.visible = read.clone();
                        }
                        self.baseline = true;
                    }
                }
            } else if crop == self.primary {
                self.agreements = 0;
                self.empty = if regions.iter().any(|r| has(&clean(r.line(), true), &HEAD)) {
                    0
                } else {
                    self.empty + 1
                };
                if self.empty >= 2 {
                    self.baseline = true;
                    self.visible = Value::Null;
                }
            }
        }
        if let Some(ref read) = banner {
            self.misses = 0;
            if crop != self.primary {
                self.primary = crop.project(Crop::read(&read["bannerBounds"])).expanded();
            }
        } else {
            self.misses += 1;
        }
        (
            if result.is_null() { 0 } else { self.start },
            result,
            if banner.is_some() { heading } else { None },
        )
    }
}
const HEAD: [&str; 3] = ["RHYTHM", "TIMING", "TEMPO"];
fn has(text: &str, terms: &[&str]) -> bool {
    text.split_ascii_whitespace().any(|w| terms.contains(&w))
}
fn clean(text: &str, normalized: bool) -> String {
    let simplified: String = text
        .nfkc()
        .flat_map(|x| x.to_uppercase())
        .filter_map(|c| {
            Some(match c {
                'A'..='Z' | ' ' => c,
                '-' | '_' | '/' | ':' => ' ',
                '0'..='9' | '.' | '\'' if !normalized => c,
                '’' | '‘' if !normalized => '\'',
                '0' => 'O',
                '1' | '|' => 'I',
                '3' => 'E',
                '4' => 'A',
                '5' => 'S',
                '8' => 'B',
                _ => return None,
            })
        })
        .collect();
    simplified.split_whitespace().collect::<Vec<_>>().join(" ")
}
fn coverage(text: &str) -> Option<&'static str> {
    let compact = text.replace(' ', "");
    [
        "Wide Open",
        "Semi Open",
        "Solid Contest",
        "Light Contest",
        "Heavy Contest",
        "Lightly Contested",
        "Smothered",
        "Bothered",
        "Tight",
        "Contested",
        "Open",
    ]
    .into_iter()
    .find(|grade| compact.contains(&grade.replace(' ', "").to_uppercase()))
}
fn distance(raw: &str, bare: bool) -> Option<String> {
    let words: Vec<_> = raw.split_ascii_whitespace().collect();
    for (j, w) in words.iter().enumerate() {
        let w = w.trim_end_matches('.');
        let next = words.get(j + 1).copied().unwrap_or("");
        if let Some((feet, rest)) = w.split_once('\'') {
            if let Ok(f @ 1..=94) = feet.parse::<u8>() {
                if let Ok(inch @ 0..=11) = (if rest.is_empty() { next } else { rest }).parse::<u8>()
                {
                    return Some(format!("{f}'{inch}"));
                }
                if rest.is_empty() {
                    return Some(format!("{f} ft"));
                }
            }
        } else if let Ok(f @ 1..=94) = w.trim_end_matches("FT").parse::<u8>() {
            if bare || w.ends_with("FT") || next.starts_with("FT") {
                return Some(format!("{f} ft"));
            }
        }
    }
    None
}
fn grade(tokens: &[&str]) -> Result<(Option<&'static str>, Option<&'static str>), ()> {
    let (mut timing, mut tempo) = (None, None);
    for (j, tok) in tokens.iter().copied().enumerate() {
        let slight = j > 0 && tokens[j - 1] == "SLIGHTLY";
        let (slot, grade) = match tok {
            "EXCELLENT" | "GREEN" => (&mut timing, "excellent"),
            "EARLY" => (&mut timing, if slight { "slightlyEarly" } else { "early" }),
            "LATE" => (&mut timing, if slight { "slightlyLate" } else { "late" }),
            "FAST" | "RUSHED" => (&mut tempo, if slight { "slightlyFast" } else { "fast" }),
            "SLOW" => (&mut tempo, if slight { "slightlySlow" } else { "slow" }),
            _ if tok.starts_with("SLIGHTLYEAR") => (&mut timing, "slightlyEarly"),
            _ if tok.starts_with("SLIGHTLYLAT") => (&mut timing, "slightlyLate"),
            "SLIGHTLYFAST" | "SLIGHTLYRUSHED" => (&mut tempo, "slightlyFast"),
            "SLIGHTLYSLOW" => (&mut tempo, "slightlySlow"),
            _ => continue,
        };
        if slot.is_some_and(|value| value != grade) {
            return Err(());
        }
        *slot = Some(grade);
    }
    Ok((timing, tempo))
}
struct Line {
    raw: String,
    text: String,
    c: Crop,
}
fn parse(regions: &[impl TextLine]) -> Option<Value> {
    let mut lines: Vec<_> = regions
        .iter()
        .filter(|r| r.confidence() >= 0.8 && !r.line().trim().is_empty())
        .map(|r| {
            let raw = r.line();
            Line {
                raw: clean(raw, false),
                text: clean(raw, true),
                c: r.bounds(),
            }
        })
        .collect();
    lines.sort_by(|a, b| a.c.t.total_cmp(&b.c.t).then(a.c.l.total_cmp(&b.c.l)));
    let mut roots = lines.iter().filter(|l| has(&l.text, &HEAD[..2]));
    let root = roots.next()?.c;
    if roots.any(|l| !root.nearby(l.c)) {
        return None;
    }
    let mut local: Vec<_> = lines.iter().filter(|l| root.nearby(l.c)).collect();
    let rhythm = local.iter().any(|l| has(&l.text, &["RHYTHM", "TEMPO"]));
    let (mut timing, mut tempo) = (None, None);
    for line in &local {
        let tokens: Vec<_> = line.text.split_whitespace().collect();
        let mut labels: Vec<_> = tokens
            .iter()
            .enumerate()
            .filter_map(|(j, word)| HEAD.contains(word).then_some(j))
            .collect();
        if labels.len() < 2 {
            labels = vec![0]
        } else if grade(&tokens[..labels[0]]).ok()? != (None, None) {
            return None;
        }
        labels.push(tokens.len());
        for pair in labels.windows(2) {
            let section = &tokens[pair[0]..pair[1]];
            let (time, speed) = grade(section).ok()?;
            if let Some(speed) = speed {
                if tempo.is_some_and(|g| g != speed) {
                    return None;
                }
                tempo = Some(speed);
            }
            if let Some(g) = time {
                let mut for_tempo = false;
                if !section.contains(&"TIMING") && !section.contains(&"RHYTHM") {
                    for_tempo = section.contains(&"TEMPO");
                    if !for_tempo {
                        let mut roles: Vec<_> = local
                            .iter()
                            .filter(|l| {
                                has(&l.text, &["TIMING", "TEMPO"]) && l.c.t <= line.c.t + line.c.h
                            })
                            .map(|l| {
                                (
                                    (l.c.l - line.c.l).abs() * 2.0 + (l.c.t - line.c.t).abs(),
                                    !has(&l.text, &["TIMING"]),
                                )
                            })
                            .collect();
                        roles.sort_by(|a, b| a.0.total_cmp(&b.0));
                        if roles.len() > 1
                            && roles[1].1 != roles[0].1
                            && roles[1].0 - roles[0].0 < 0.02
                        {
                            return None;
                        }
                        if let Some((_, role)) = roles.first() {
                            for_tempo = *role;
                        }
                    }
                }
                if for_tempo && g != "excellent" {
                    return None;
                }
                let target = if for_tempo { &mut tempo } else { &mut timing };
                if target.is_some_and(|v| v != g) {
                    return None;
                }
                *target = Some(g);
            }
        }
    }
    let timing = timing?;
    if !rhythm && tempo.is_some() {
        return None;
    }
    let heads: Vec<_> = local
        .iter()
        .filter(|l| has(&l.text, &["COVERAGE"]) && root.next(l.c))
        .collect();
    if let [cover] = heads.as_slice() {
        let distances: Vec<_> = lines
            .iter()
            .filter(|l| has(&l.text, &["DISTANCE"]) && cover.c.next(l.c))
            .collect();
        if let [head] = distances.as_slice() {
            local = lines
                .iter()
                .filter(|l| {
                    root.nearby(l.c)
                        || l.c == head.c
                        || head.c.under(l.c) && distance(&l.raw, true).is_some()
                })
                .collect();
        }
    }
    let (mut l, mut t, mut r, mut bottom) = (1.0_f64, 1.0_f64, 0.0_f64, 0.0_f64);
    let mut dist = None;
    let mut cover = None;
    for line in &local {
        let c = line.c;
        let d = local.iter().any(|h| {
            h.text.contains("DISTANCE")
                && (h.c.under(c)
                    || (h.c.t - c.t).abs() <= h.c.h / 2.0
                        && c.l >= h.c.l
                        && c.l <= h.c.l + h.c.w + 0.05)
        });
        dist = dist.or_else(|| distance(&line.raw, d));
        cover = cover.or_else(|| coverage(&line.text));
        if has(
            &line.text,
            &["RHYTHM", "TIMING", "TEMPO", "COVERAGE", "DISTANCE"],
        ) || coverage(&line.text).is_some()
            || distance(&line.raw, false).is_some()
            || grade(&line.text.split_whitespace().collect::<Vec<_>>()).ok() != (Some((None, None)))
        {
            l = l.min(c.l);
            t = t.min(c.t);
            r = r.max(c.l + c.w);
            bottom = bottom.max(c.t + c.h);
        }
    }
    let bounds = Crop {
        l,
        t,
        w: (r - l).max(0.01).min(1.0 - l),
        h: (bottom - t).max(0.01).min(1.0 - t),
    };
    Some(
        json!({"shotType":if rhythm{"rhythm"}else{"timing"},"timing":timing,"tempo":tempo.unwrap_or("none"),
        "rawText":local.iter().map(|line|line.raw.as_str()).collect::<Vec<_>>().join(" | "),
        "distance":dist,"coverage":cover,"bannerBounds":bounds.value()}),
    )
}
pub fn verdict(result: &Value) -> Value {
    if !result.is_object() {
        return Value::Null;
    }
    let label = if result["shotType"] == "timing" {
        "Button shot - use the right stick"
    } else {
        match s(result, "tempo") {
            "excellent" => "Excellent Tempo",
            "slightlyFast" => "Slightly Fast",
            "fast" => "Too Fast",
            "slightlySlow" => "Slightly Slow",
            "slow" => "Too Slow",
            _ => "Tempo not read",
        }
    };
    json!({"label":label,"accepted":label=="Excellent Tempo"})
}
