use super::names::TextLine;
use super::*;
use super::{names::Reader, ocr::Crop};

const SCORE: Crop = Crop {
    l: 0.32,
    t: 0.82,
    w: 0.66,
    h: 0.18,
};
pub(super) struct Monitor {
    detect: bool,
    active: String,
    reader: Reader,
    reads: u32,
    part: i32,
    last: i64,
    confirm: bool,
    area: Option<Crop>,
}
impl Monitor {
    pub fn new(init: &Value, store: &Evidence) -> Self {
        Self {
            detect: init["detectMode"] != false,
            active: s(init, "modeId").into(),
            reader: Reader::new(init, store),
            reads: 0,
            part: -1,
            last: 0,
            confirm: false,
            area: None,
        }
    }
    pub fn handle(
        &mut self,
        op: &str,
        p: &Value,
        frame: Option<&Frame<'_>>,
        store: &Evidence,
        hz: f64,
    ) -> Result<Value, String> {
        let now = i(p, "ticks");
        let needs = self.reader.needs(store);
        match op {
            "envInfo" => Ok(
                json!({"checkIntervalMs":if !needs{60000}else if self.reads<16{1500}else{15000},"usesTextRecognition":true}),
            ),
            "envSearch" => {
                self.area = None;
                if self.detect
                    && (self.last == 0 || self.confirm || ms(self.last, now, hz) >= 60000.0)
                    || !needs
                {
                    return Ok(SCORE.value());
                }
                let bar = store.lock().map(|v| v["bar"].clone()).unwrap_or_default();
                let c = if bar.is_object() && ms(i(&bar, "ticks"), now, hz).abs() < 500.0 {
                    Crop {
                        l: (n(&bar, "x") - 0.15).clamp(0.0, 0.7),
                        t: (n(&bar, "y") - 0.3).clamp(0.0, 0.5),
                        w: 0.3,
                        h: 0.5,
                    }
                } else {
                    if self.part < 0 || !self.reader.waiting() {
                        self.part = (self.part + 1) % 4;
                    }
                    Crop {
                        l: self.part as f64 * 0.64 / 3.0,
                        t: 0.45,
                        w: 0.36,
                        h: 0.53,
                    }
                };
                self.area = Some(c);
                Ok(c.value())
            }
            "envObserve" => Ok(self.observe(now,Crop::read(&p["crop"]),frame,store,arr(&p["text"])).map_or(Value::Null,|option|json!({"controlId":"detectedMode","optionId":option,"requiredConfirmations":2}))),
            _ => Err(format!("Invalid environment operation {op}")),
        }
    }
    pub(super) fn observe(
        &mut self,
        now: i64,
        crop: Crop,
        frame: Option<&Frame<'_>>,
        store: &Evidence,
        text: &[impl TextLine],
    ) -> Option<&'static str> {
        let needs = self.reader.needs(store);

        if needs {
            self.reads = self.reads.saturating_add(1);
        }

        if self.area == Some(crop) {
            if let Some(f) = frame {
                if self.reader.offer(f, text, crop, store) {
                    self.reads = 0;
                }
            }
            return None;
        }
        if !self.detect {
            return None;
        }
        self.last = now;
        let mode = classify(crop, text)
            .or_else(|| frame.filter(|f| street(crop, f)).map(|_| "street-kings"));
        let update = mode.filter(|m| !self.active.eq_ignore_ascii_case(m));
        self.confirm = update.is_some();
        update
    }
}
fn team(text: &str, venue: &str) -> Option<&'static str> {
    let mut size = None;
    let bytes = text.as_bytes();
    for (idx, &token) in bytes.iter().enumerate() {
        if !(b'1'..=b'5').contains(&token) || idx > 0 && bytes[idx - 1].is_ascii_alphanumeric() {
            continue;
        }
        let rest = text[idx + 1..].trim_start();
        let Some(mut suffix) = rest
            .strip_prefix("ON")
            .or_else(|| rest.strip_prefix("VS"))
            .or_else(|| rest.strip_prefix('V'))
        else {
            continue;
        };
        suffix = suffix.trim_start_matches('.').trim_start();
        if suffix.as_bytes().first() != Some(&token)
            || suffix
                .as_bytes()
                .get(1)
                .is_some_and(u8::is_ascii_alphanumeric)
        {
            continue;
        }
        if size.is_some_and(|v| v != token) {
            return None;
        }
        size = Some(token);
    }
    match (venue, size?) {
        ("theater", b'1') => Some("theater"),
        ("theater", b'2') => Some("theater-2v2"),
        ("theater", b'3') => Some("theater-3v3"),
        ("park", b'2') => Some("park-2v2"),
        ("park", b'3') => Some("park-3v3"),
        ("proving-grounds", b'1') => Some("proving-grounds"),
        ("proving-grounds", b'2') => Some("proving-grounds-2v2"),
        ("proving-grounds", b'3') => Some("proving-grounds-3v3"),
        _ => None,
    }
}
fn classify(crop: Crop, regions: &[impl TextLine]) -> Option<&'static str> {
    let text = regions
        .iter()
        .map(|r| r.line().trim().to_uppercase())
        .collect::<Vec<_>>()
        .join(" ");
    let words: Vec<_> = text
        .split(|c: char| !c.is_alphanumeric())
        .filter(|s| !s.is_empty())
        .collect();
    let joined = format!(" {} ", words.join(" "));
    let has = |w: &str| words.contains(&w);
    if joined.contains(" CASUAL CORNER ") {
        return Some("casual-corner");
    }
    if ["OPEN COURT", "OPEN RUN", "OPENCOURT", "OPENRUN"]
        .iter()
        .any(|x| joined.contains(&format!(" {x} ATHLETICS ")))
    {
        return Some("open-court-athletics");
    }
    if has("THEATER") || has("THEATRE") {
        return team(&text, "theater");
    }
    if has("STREET") && has("KINGS") {
        return Some("street-kings");
    }
    if joined.contains(" PROVING GROUND ") || joined.contains(" PROVING GROUNDS ") {
        return team(&text, "proving-grounds");
    }
    if has("GATORADE") {
        return Some("gatorade");
    }
    if joined.contains(" STARTING 5 ")
        || joined.contains(" STARTING FIVE ")
        || has("STARTING5")
        || has("STARTINGFIVE")
    {
        return Some("starting-5");
    }
    if has("REC") {
        return Some("rec");
    }
    if has("PARK")
        && regions.iter().any(|r| {
            let bounds = r.bounds();
            let x = crop.l + (bounds.l + bounds.w * 0.5) * crop.w;
            (0.35..=0.65).contains(&x)
                && r.line()
                    .split(|v: char| !v.is_alphanumeric())
                    .any(|w| (1..=3).contains(&w.len()) && w.bytes().all(|v| v.is_ascii_digit()))
        })
    {
        return team(&text, "park");
    }
    None
}
fn street(c: Crop, f: &Frame<'_>) -> bool {
    if f.width < 48 || f.height < 24 || c.w <= 0.0 || c.h <= 0.0 {
        return false;
    }
    let span = |lo: f64, hi: f64, left: f64, w: f64, size: usize| {
        let first = ((((lo - left) / w) * size as f64).floor() as usize).min(size - 1);
        let last = ((((hi - left) / w) * size as f64).ceil() as usize).clamp(first + 1, size);
        first..last
    };
    let pixel = |x, y| {
        let px = f.pixel(x, y);
        (
            (px >> 16 & 255) as i32,
            (px >> 8 & 255) as i32,
            (px & 255) as i32,
        )
    };
    let (mut count, mut dark) = (0, 0);
    for y in span(0.89, 0.98, c.t, c.h, f.height).step_by(2) {
        for x in span(0.4, 0.6, c.l, c.w, f.width).step_by(2) {
            let (r, g, b) = pixel(x, y);
            count += 1;
            let high = r.max(g).max(b);
            if high <= 68 && high - r.min(g).min(b) <= 26 {
                dark += 1;
            }
        }
    }
    if count < 40 || dark * 100 < count * 42 {
        return false;
    }
    let (mut count, mut gold, mut ball) = (0, 0, 0);
    for y in span(0.905, 0.975, c.t, c.h, f.height) {
        for x in span(0.47, 0.53, c.l, c.w, f.width) {
            let (r, g, b) = pixel(x, y);
            count += 1;
            if r >= 135 && g >= 95 && b <= g - 35 && r >= b + 65 {
                gold += 1;
            } else if r >= 120 && g >= 20 && g <= r * 65 / 100 && b <= 75 && r - g.max(b) >= 40 {
                ball += 1;
            }
        }
    }
    count >= 60 && gold * 1000 >= 15 * count && ball * 1000 >= 12 * count
}
