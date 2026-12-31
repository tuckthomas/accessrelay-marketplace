use super::anchor::Anchor;
use super::*;
use crate::live_v3 as v3;
use crate::signal::{person, person_json, region};
use capture::*;

fn legacy_lines(p: &Value) -> Res<Option<Vec<v3::Line>>> {
    let Some(rows) = p.as_array() else {
        return Ok(None);
    };
    if rows.len() > v3::MAX_LINES {
        return Err("Too many OCR regions.".into());
    }
    let mut lines = Vec::with_capacity(rows.len());
    for v in rows {
        let mut line = v3::Line {
            confidence: f(&v["confidence"]),
            bounds: region(&v["bounds"]),
            ..Default::default()
        };
        line.text
            .put(s(&v["text"]))
            .map_err(|_| "OCR line exceeds capacity.")?;
        lines.push(line);
    }
    Ok(Some(lines))
}
fn raw_lines(lines: &[v3::Line]) -> Value {
    Value::Array(lines.iter().map(|v|json!({"text":v.text.read().unwrap_or_default(),"bounds":Rect::from(v.bounds).data(),"confidence":v.confidence})).collect())
}
#[derive(Default)]
struct Identity {
    confidence: f64,
    verified: i64,
    line: v3::Text<512>,
}
fn save_polygon(points: &[Point], out: &mut v3::Reply, to: &mut [v3::Point]) -> Result<(), i32> {
    if points.len() > to.len() {
        return Err(v3::CAPACITY);
    }
    for ((x, y), p) in points.iter().zip(to) {
        *p = v3::Point { x: *x, y: *y };
    }
    out.vertices = points.len() as u32;
    Ok(())
}

pub struct Tracker {
    init: Value,
    evidence: crate::Evidence,
    names: crate::feedback::Tracker,
    enabled: bool,
    anchor: Option<Anchor>,
    label: Value,
    configuration: Value,
    generation: i64,
    sequence: i64,
    dims: (usize, usize),
    hz: f64,
    verified: i64,
    confirmations: u32,
    identity: Option<Identity>,
    last: Option<Rect>,
    feedback: Option<Rect>,
    relative: Option<Rect>,
    last_ocr: i64,
    diagnostic: bool,
    text: Vec<v3::Line>,
}
fn rect(v: &Value) -> Option<Rect> {
    v.is_object().then(|| Rect::read(v))
}
fn distance(a: Rect, b: Rect) -> f64 {
    ((a.cx() - b.cx()) / b.w.max(0.01)).hypot((a.cy() - b.cy()) / b.h.max(0.01))
}
fn matches_tag(raw: &str, label: &Value) -> bool {
    let expected = s(&label["text"]);
    if expected.is_empty() {
        return false;
    }
    if b(&label["isLastName"]) {
        let chars = raw.nfc().collect::<Vec<_>>();
        let fold = |c: char| match c.to_uppercase().next().unwrap_or(c) {
            'L' | '1' | '|' => 'I',
            u => u,
        };
        let target = expected
            .nfc()
            .filter(|x| !x.is_whitespace())
            .map(fold)
            .collect::<Vec<_>>();
        let seen = chars
            .iter()
            .enumerate()
            .filter(|(_, x)| !x.is_whitespace())
            .map(|(j, x)| (j, fold(*x)))
            .collect::<Vec<_>>();
        return !target.is_empty()
            && seen.windows(target.len()).any(|w| {
                let start = w[0].0;
                let end = w.last().unwrap().0 + 1;
                (start == 0 || !chars[start - 1].is_alphanumeric())
                    && (end == chars.len() || !chars[end].is_alphanumeric())
                    && w.iter().map(|x| x.1).eq(target.iter().copied())
            });
    }
    raw.match_indices(expected).any(|(start, _)| {
        !raw[..start]
            .chars()
            .next_back()
            .is_some_and(char::is_alphanumeric)
            && !raw[start + expected.len()..]
                .chars()
                .next()
                .is_some_and(char::is_alphanumeric)
    })
}
fn association(person: &v3::Person, tag: Rect) -> f64 {
    let body = Rect::from(person.bounds);
    let p = &person.keypoints;
    if p[15].confidence < 0.25 || p[16].confidence < 0.25 {
        return f64::INFINITY;
    }
    let (a, b) = ((p[15].x, p[15].y), (p[16].x, p[16].y));
    let dx = ((a.0 + b.0) * 0.5 - tag.cx()).abs() / body.w;
    let dy = (tag.y - a.1.max(b.1)) / body.h;
    if dx > 1. || !(-0.2..=1.).contains(&dy) {
        f64::INFINITY
    } else {
        dx + (dy - 0.12).abs() * 0.7
    }
}
fn clip(x: f64, y: f64, right: f64, bottom: f64) -> Rect {
    Rect::new(x, y, right - x, bottom - y).clip(FULL)
}
fn feedback(lines: &[v3::Line]) -> Option<Rect> {
    let words = [
        "TIMING", "TEMPO", "COVERAGE", "CONTEST", "RELEASE", "RHYTHM", "DISTANCE",
    ];
    let list = lines
        .iter()
        .filter_map(|v| {
            let t = v.text.read().ok()?.to_uppercase();
            let r = Rect::from(v.bounds);
            ((r.y < 0.3 || r.y > 0.65) && words.iter().any(|w| t.contains(w))).then_some((t, r))
        })
        .collect::<Vec<_>>();
    for (_, r) in &list {
        let block = list
            .iter()
            .filter(|(_, q)| (q.y - r.y).abs() < 0.16 && (q.x - r.x).abs() < 0.35)
            .collect::<Vec<_>>();
        if words
            .iter()
            .filter(|w| block.iter().any(|(t, _)| t.contains(**w)))
            .count()
            < 2
        {
            continue;
        }
        let (mut x, mut y, mut right, mut bottom) = (1f64, 1f64, 0f64, 0f64);
        for (_, q) in block {
            x = x.min(q.x);
            y = y.min(q.y);
            right = right.max(q.right());
            bottom = bottom.max(q.bottom())
        }
        return Some(clip(x - 0.025, y - 0.025, right + 0.04, bottom + 0.07));
    }
    None
}
fn intersects(a: Rect, b: Rect) -> bool {
    a.x < b.right() && b.x < a.right() && a.y < b.bottom() && b.y < a.bottom()
}
fn trim(crop: Rect, required: Rect, hud: Rect, w: usize, h: usize) -> Rect {
    if !intersects(crop, hud) || intersects(required, hud) {
        return crop;
    }
    let dx = 2. / w as f64;
    let dy = 2. / h as f64;
    [
        clip(crop.x, crop.y, hud.x - dx, crop.bottom()),
        clip(hud.right() + dx, crop.y, crop.right(), crop.bottom()),
        clip(crop.x, crop.y, crop.right(), hud.y - dy),
        clip(crop.x, hud.bottom() + dy, crop.right(), crop.bottom()),
    ]
    .into_iter()
    .filter(|r| r.contains(required))
    .max_by(|a, b| (a.w * a.h).total_cmp(&(b.w * b.h)))
    .unwrap_or(crop)
}

impl Tracker {
    pub fn with_evidence(init: &Value, evidence: crate::Evidence) -> Res<Self> {
        let t = &init["settings"]["trainingCapture"];
        let c = &t["pluginConfiguration"];
        let kind = i(&t["evidenceMode"]);
        let anchor = if kind == 2 && b(&t["configured"]) {
            capture::anchor(&init["profile"], c, true)?;
            Some(Anchor::new(c)?)
        } else {
            None
        };
        if kind == 3 {
            capture::auto(&init["profile"], c, b(&t["configured"]))?;
        }
        Ok(Self {
            init: init.clone(),
            evidence,
            names: Default::default(),
            enabled: kind == 3 || anchor.is_some(),
            anchor,
            label: init["label"].clone(),
            configuration: c.clone(),
            generation: -1,
            sequence: -1,
            dims: (0, 0),
            hz: init["ticksPerSecond"]
                .as_f64()
                .unwrap_or(10_000_000.)
                .max(1.),
            verified: 0,
            confirmations: 0,
            identity: None,
            last: None,
            feedback: rect(&c["feedback"]),
            relative: rect(&c["relativeMeter"]),
            last_ocr: 0,
            diagnostic: c["feedback"].is_null(),
            text: Vec::with_capacity(32),
        })
    }
    fn reset(&mut self) {
        self.last = None;
        self.identity = None;
        self.confirmations = 0;
        self.last_ocr = 0;
    }
    fn publish(&self, out: &mut v3::Reply) -> Result<(), i32> {
        if let Some(id) = &self.identity {
            out.flags |= v3::HAS_IDENTITY;
            let t = &mut out.tracking;
            t.expected.put(s(&self.label["text"]))?;
            t.observed = t.expected;
            t.recognized = id.line;
            t.identity_confidence = id.confidence;
            t.verified = id.verified;
            t.case_sensitive = 1;
        }
        if let Some(b) = self.feedback {
            out.flags |= v3::HAS_FEEDBACK;
            out.tracking.feedback = b.into();
        }
        Ok(())
    }
    fn missing(&mut self, out: &mut v3::Reply, msg: &str, reset: bool) -> Result<(), i32> {
        if reset {
            self.reset();
        }
        out.message.put(msg)?;
        out.region = self.last.unwrap_or(FULL).into();
        self.publish(out)
    }
    fn changed(&self, generation: i64, sequence: i64, dims: (usize, usize)) -> bool {
        (self.generation >= 0 && (generation != self.generation || dims != self.dims))
            || sequence <= self.sequence
    }

    fn fresh_text(&self, now: i64) -> bool {
        now <= 0
            || self.last_ocr <= 0
            || now < self.last_ocr
            || now.saturating_sub(self.last_ocr) as f64 >= self.hz * 0.35
    }

    fn search_region(
        &self,
        lines: Option<&[v3::Line]>,
        changed: bool,
        aspect: f64,
    ) -> Option<Rect> {
        if let Some(body) = self.last.filter(|_| !changed) {
            return Some(clip(
                body.x - body.w,
                body.y - body.h * 0.5,
                body.x + body.w * 2.,
                body.y + body.h * 1.5,
            ));
        }
        let text = lines.or_else(|| (!changed).then_some(self.text.as_slice()))?;
        let mut tags = text.iter().filter(|l| {
            l.confidence >= 0.8
                && l.bounds.valid()
                && matches_tag(l.text.read().unwrap_or_default(), &self.label)
        });
        let tag = Rect::from(tags.next()?.bounds);
        if tags.next().is_some() {
            return None;
        }
        if !aspect.is_finite() || aspect <= 0. {
            return None;
        }
        let h = (tag.h * 12.).max(tag.w * aspect * 1.6);
        let w = (tag.w * 2.2).max(h / aspect * 1.25);
        Some(clip(
            tag.cx() - w * 0.5,
            tag.y - h * 1.15,
            tag.cx() + w * 0.5,
            tag.y + h * 0.15,
        ))
    }

    pub fn call(&mut self, op: &str, p: &Value, frame: Option<&Frame<'_>>) -> Res<Value> {
        match op {
            "prepareTrack" | "searchRegion" => {
                let model = self.enabled && self.anchor.is_none();
                let dims = (i(&p["width"]) as usize, i(&p["height"]) as usize);
                let changed = self.changed(i(&p["generation"]), i(&p["sequence"]), dims);
                if op == "prepareTrack" {
                    return Ok(
                        json!({"readText":model&&(changed||self.fresh_text(i(&p["captureTicks"])))}),
                    );
                }
                return Ok(if model {
                    self.search_region(
                        legacy_lines(&p["text"])?.as_deref(),
                        changed,
                        f(&p["width"]) / f(&p["height"]),
                    )
                    .map_or(Value::Null, Rect::data)
                } else {
                    Value::Null
                });
            }
            "info" => {
                return Ok(
                    json!({"enabled":self.enabled,"models":if self.enabled&&self.anchor.is_none(){models()}else{Value::Null}}),
                );
            }
            "reset" => {
                self.reset();
                return Ok(Value::Null);
            }
            "track" if self.enabled => {}
            _ => return Err("Region tracking is not configured.".into()),
        }
        let image = frame.ok_or("A complete picture is required.")?;
        if image.width == 0
            || image.height == 0
            || image.stride < image.width * 4
            || image.pixels.len() < image.height * image.stride
        {
            return Err("The capture surface is incomplete.".into());
        }
        let capture = i(&p["captureTicks"]);
        let seq = i(&p["sequence"]);
        let lines = legacy_lines(&p["text"])?;
        let people: Vec<_> = p["people"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(person)
            .collect();
        let mut out = v3::Reply::default();
        let mut vertices = [v3::Point::default(); v3::MAX_POLYGON];
        self.step(
            image,
            i(&p["generation"]),
            seq,
            capture,
            &people,
            lines.as_deref(),
            &mut out,
            &mut vertices,
        )
        .map_err(|_| "Tracker result exceeds the native contract.")?;
        let t = &out.tracking;
        let has = |f| out.flags & f != 0;
        let id=has(v3::HAS_IDENTITY).then(||json!({"expectedTag":t.expected.read().unwrap_or_default(),
            "observedTag":t.observed.read().unwrap_or_default(),"caseSensitive":t.case_sensitive!=0,
            "confidence":t.identity_confidence,"verifiedSequence":t.verified,"recognizedLine":t.recognized.read().unwrap_or_default()}));
        let pts = (t.joint_count == 17).then(|| {
            person_json(&v3::Person {
                keypoints: t.joints,
                ..Default::default()
            })["keypoints"]
                .take()
        });
        let court: Vec<_> = vertices[..out.vertices as usize]
            .iter()
            .map(|p| (p.x, p.y))
            .collect();
        let mut result = json!({"sequence":seq,"valid":has(v3::ACQUIRED),"player":Rect::from(out.region).data(),
            "meter":has(v3::HAS_METER).then(||Rect::from(t.meter).data()),"court":polygon(&court),
            "confidence":t.confidence,"message":out.message.read().unwrap_or_default(),"identity":id,"keypoints":pts,
            "feedback":has(v3::HAS_FEEDBACK).then(||Rect::from(t.feedback).data()),"meterDetected":has(v3::METER_FOUND),
            "courtConfidence":t.court_confidence,"acquisitionComplete":has(v3::COMPLETE),
            "bodyBounds":has(v3::HAS_BODY).then(||Rect::from(t.body).data()),"captureBackend":s(&p["executionProvider"])});
        if self.diagnostic {
            result["textRegions"] = raw_lines(&self.text);
            if has(v3::ACQUIRED) {
                result["detectedPeople"] = p["people"].clone();
            }
        }
        Ok(result)
    }

    pub(crate) fn is_enabled(&self) -> bool {
        self.enabled
    }
    pub(crate) fn live(
        &mut self,
        v: &v3::View<'_>,
        image: &Frame<'_>,
        out: &mut v3::Reply,
        polygon: &mut [v3::Point],
    ) -> Result<(), i32> {
        let r = v.request;
        let changed = self.changed(
            r.generation,
            r.sequence,
            (r.width as usize, r.height as usize),
        );
        let text = (r.context.flags & v3::HAS_TEXT != 0).then_some(v.lines);
        match r.op {
            v3::PLAN => {
                if self.anchor.is_none() && (changed || self.fresh_text(r.capture)) {
                    out.flags = v3::READ_TEXT;
                }
            }
            v3::SEARCH => {
                if self.anchor.is_none()
                    && let Some(bounds) =
                        self.search_region(text, changed, r.width as f64 / r.height as f64)
                {
                    out.flags = v3::HAS_SEARCH;
                    out.region = bounds.into();
                }
            }
            v3::TRACK => {
                return self.step(
                    image,
                    r.generation,
                    r.sequence,
                    r.capture,
                    v.people,
                    text,
                    out,
                    polygon,
                );
            }
            v3::RESET => {
                self.reset();
                self.names.forget_position();
                self.text.clear();
                self.sequence = -1;
            }
            _ => return Err(v3::INVALID),
        }
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn step(
        &mut self,
        image: &Frame<'_>,
        gen_id: i64,
        seq: i64,
        now: i64,
        people: &[v3::Person],
        lines: Option<&[v3::Line]>,
        out: &mut v3::Reply,
        polygon: &mut [v3::Point],
    ) -> Result<(), i32> {
        let dims = (image.width, image.height);
        let changed = self.changed(gen_id, seq, dims);
        self.generation = gen_id;
        self.sequence = seq;
        self.dims = dims;
        if let Some(anchor) = &mut self.anchor {
            let a = anchor.track(image, changed);
            if a.valid {
                out.flags = v3::ACQUIRED;
            }
            if let Some(m) = a.meter {
                out.flags |= v3::HAS_METER;
                out.tracking.meter = m.into();
            }
            out.message.put(a.message)?;
            out.region = a.body.into();
            out.tracking.confidence = a.confidence;
            return save_polygon(a.court, out, polygon);
        }
        if changed {
            self.reset();
            self.feedback = None;
            self.relative = None;
            self.names.forget_position();
            self.text.clear();
        }
        let fresh = self.fresh_text(now) && lines.is_some();
        if let Some(lines) = lines.filter(|_| fresh) {
            self.last_ocr = now;
            self.text.clear();
            self.text.extend_from_slice(lines);
            self.names
                .observe_text(&self.init, &self.evidence, image, &self.text);
            self.names.find_anywhere(&self.evidence, image);
            if self.feedback.is_none() {
                self.feedback = feedback(&self.text);
            }
        }
        let mut tag = None;
        if let Some((x, y, w, h, confidence)) = self.names.matched() {
            let mut found = v3::Line {
                confidence: confidence.clamp(0., 1.),
                bounds: Rect::new(x, y, w, h).clip(FULL).into(),
                ..Default::default()
            };
            found.text.put(s(&self.label["text"]))?;
            tag = Some(found);
        } else {
            for line in &self.text {
                if line.confidence >= 0.8 && matches_tag(line.text.read()?, &self.label) {
                    if tag.is_some() {
                        return self.missing(out, "The displayed name is ambiguous.", true);
                    }
                    tag = Some(*line);
                }
            }
        }
        let tag = tag.filter(|_| fresh || self.identity.is_none());
        if tag.is_none()
            && (self.identity.is_none()
                || self.last.is_none()
                || now < self.verified
                || (now - self.verified) as f64 > self.hz * 0.7)
        {
            return self.missing(
                out,
                "Player identity needs a fresh name confirmation.",
                true,
            );
        }
        let (mut best, mut first, mut second) = (None, f64::INFINITY, f64::INFINITY);
        for p in people.iter().filter(|p| p.bounds.valid()) {
            let d = if let Some(tag) = tag {
                association(p, tag.bounds.into())
            } else if let Some(last) = self.last {
                distance(p.bounds.into(), last)
            } else {
                continue;
            };
            if d < first {
                second = first;
                first = d;
                best = Some(p);
            } else {
                second = second.min(d);
            }
        }
        let Some(person) = best
            .filter(|_| first <= if tag.is_some() { 1.25 } else { 0.5 } && second - first >= 0.3)
        else {
            return self.missing(
                out,
                "The name cannot be assigned uniquely to a detected player.",
                true,
            );
        };
        let body = Rect::from(person.bounds);
        if let Some(line) = tag {
            if self.last.is_some_and(|r| distance(body, r) > 0.8) {
                self.confirmations = 0;
            }
            self.confirmations = self.confirmations.saturating_add(1);
            self.verified = now;
            self.identity = Some(Identity {
                confidence: line.confidence,
                verified: seq,
                line: line.text,
            });
        }
        self.last = Some(body);
        if self.confirmations < 2 {
            return self.missing(out, "Confirming the player on a second observation.", false);
        }
        let pts = &person.keypoints;
        let visible = pts
            .iter()
            .filter(|j| j.confidence >= 0.35)
            .map(|j| (j.x, j.y));
        if visible.clone().count() < 8 || pts[5].confidence < 0.25 || pts[6].confidence < 0.25 {
            return self.missing(out, "The player's body joints are obscured.", true);
        }
        let (mut x, mut y, mut r, mut bot) = (1f64, 1f64, 0f64, 0f64);
        for (u, v) in visible {
            if !(0.0..=1.).contains(&u) || !(0.0..=1.).contains(&v) {
                return self.missing(out, "The player extends beyond the captured image.", true);
            }
            x = x.min(u);
            y = y.min(v);
            r = r.max(u);
            bot = bot.max(v);
        }
        let mut crop = clip(
            x.min(body.x) - body.w * 0.12,
            y.min(body.y) - body.h * 0.15,
            r.max(body.right()) + body.w * 0.12,
            bot.max(body.bottom()) + body.h * 0.08,
        );
        let found = if b(&self.configuration["meterOn"]) {
            find_meter(image, body)
        } else {
            None
        };
        if let Some(current) = found {
            self.relative = Some(current.relative(body))
        }
        let area = self.relative.map(|r| r.absolute(body).clip(FULL));
        let mx = body.h * image.height as f64 / image.width as f64 * 0.035;
        let my = body.h * 0.07;
        let required = clip(x - mx, y - my, r + mx, bot + my);
        for hud in [area, self.feedback].into_iter().flatten() {
            crop = trim(crop, required, hud, image.width, image.height)
        }
        let (court, score) = court(image, body);
        let mut missing = vec![];
        if self.feedback.is_none() {
            missing.push("shot feedback")
        }
        if b(&self.configuration["meterOn"]) && area.is_none() {
            missing.push("visible shot meter")
        }
        if court.len() < 3 {
            missing.push("court floor")
        }
        let message = if missing.is_empty() {
            "Player identity and pose acquired. Detected capture areas are ready for review.".into()
        } else {
            format!(
                "Player identity and pose acquired. Waiting for {}.",
                missing.join(", ")
            )
        };
        self.publish(out)?;
        out.flags |= v3::ACQUIRED | v3::HAS_BODY;
        out.region = crop.into();
        if let Some(m) = area {
            out.flags |= v3::HAS_METER;
            out.tracking.meter = m.into();
        }
        if found.is_some() {
            out.flags |= v3::METER_FOUND;
        }
        if missing.is_empty() {
            out.flags |= v3::COMPLETE;
        }
        out.message.put(&message)?;
        out.tracking.body = body.into();
        out.tracking.confidence = person.confidence.min(out.tracking.identity_confidence);
        out.tracking.joints = *pts;
        out.tracking.joint_count = 17;
        out.tracking.court_confidence = score;
        save_polygon(&court, out, polygon)
    }
}
pub(super) fn sample(image: &Frame<'_>, x: f64, y: f64) -> [i32; 3] {
    let x = ((x * image.width as f64) as usize).min(image.width - 1);
    let y = ((y * image.height as f64) as usize).min(image.height - 1);
    let a = y * image.stride + x * 4;
    [
        image.pixels[a + 2] as i32,
        image.pixels[a + 1] as i32,
        image.pixels[a] as i32,
    ]
}
fn grow(seed: usize, mask: &mut [bool], width: usize, queue: &mut Vec<usize>) {
    queue.clear();
    queue.push(seed);
    mask[seed] = false;
    let mut k = 0;
    while k < queue.len() {
        let pos = queue[k];
        k += 1;
        for step in 1..=2 {
            for n in [
                pos.wrapping_sub(step),
                pos + step,
                pos.wrapping_sub(width * step),
                pos + width * step,
            ] {
                if n < mask.len() && (n.abs_diff(pos) > 2 || n / width == pos / width) && mask[n] {
                    mask[n] = false;
                    queue.push(n)
                }
            }
        }
    }
}
fn find_meter(frame: &Frame<'_>, body: Rect) -> Option<Rect> {
    const W: usize = 160;
    const H: usize = 200;
    let view = clip(
        body.x - body.w * 0.8,
        body.y - body.h * 0.55,
        body.x + body.w * 1.8,
        body.y + body.h * 1.1,
    );
    let mut mask = vec![false; W * H];
    let mut green = vec![false; W * H];
    for y in 0..H {
        for x in 0..W {
            let u = view.x + (x as f64 + 0.5) / W as f64 * view.w;
            if u > body.x + body.w * 0.2 && u < body.x + body.w * 0.8 {
                continue;
            }
            let [r, g, b] = sample(frame, u, view.y + (y as f64 + 0.5) / H as f64 * view.h);
            let lo = r.min(g).min(b);
            let hi = r.max(g).max(b);
            let j = y * W + x;
            green[j] = g >= 115 && g - r >= 30 && g - b >= 25;
            mask[j] = green[j] || lo > 195 || hi - lo <= 4 && lo >= 80 && hi <= 225;
        }
    }
    let mut queue = Vec::new();
    let mut result = None;
    for index in 0..mask.len() {
        if !mask[index] {
            continue;
        }
        grow(index, &mut mask, W, &mut queue);
        if queue.iter().filter(|&&k| green[k]).take(4).count() < 4 {
            continue;
        }
        let (mut l, mut r) = (W, 0);
        let (mut t, mut bot) = (H, 0);
        for &k in &queue {
            l = l.min(k % W);
            r = r.max(k % W);
            t = t.min(k / W);
            bot = bot.max(k / W)
        }
        let h = (bot - t + 1) as f64 / H as f64 * view.h;
        let w = (r - l + 1) as f64 / W as f64 * view.w;
        if h < body.h * 0.18
            || h > body.h * 1.1
            || w > body.w * 0.55
            || h * frame.height as f64 / (w * frame.width as f64) < 1.6
        {
            continue;
        }
        if result.is_some() {
            return None;
        }
        let x = view.x + l as f64 / W as f64 * view.w;
        let y = view.y + t as f64 / H as f64 * view.h;
        result = Some(clip(x - 0.003, y - 0.008, x + w + 0.003, y + h + 0.008));
    }
    result
}
pub(super) fn court(frame: &Frame<'_>, body: Rect) -> (Vec<Point>, f64) {
    const W: usize = 160;
    const H: usize = 90;
    let sx = (((body.x + body.w * 1.1) * W as f64) as usize).min(W - 1);
    let sy = (((body.y + body.h * 0.98) * H as f64) as usize).min(H - 1);
    let mut pixels = vec![[0; 3]; W * H];
    for (k, x) in pixels.iter_mut().enumerate() {
        let [r, g, b] = sample(
            frame,
            ((k % W) as f64 + 0.5) / W as f64,
            ((k / W) as f64 + 0.5) / H as f64,
        );
        *x = [r - g, b - g, (77 * r + 150 * g + 29 * b) >> 8];
    }
    let first = (((body.y - 0.15f64.max(body.h * 1.5)) * H as f64) as usize).max(2);
    let last = (((body.y + body.h * 0.8) * H as f64) as usize).min(H - 2);
    let mut best = 0;
    let mut floor = 0;
    for y in first..=last {
        let mut score = 0;
        let mut votes = 0;
        for x in 8..W - 8 {
            let step = pixels[(y + 1) * W + x][2] - pixels[(y - 1) * W + x][2];
            if step >= 16 {
                votes += 1;
                score += step.min(70)
            }
        }
        if votes >= 48 && score > best {
            best = score;
            floor = y
        }
    }
    if floor == 0 || sy <= floor {
        return (vec![], 0.);
    }
    let mut palette: Vec<([i32; 3], i32, u32, u32)> = vec![];
    let close = |a: [i32; 3], b: [i32; 3], c: i32, l: i32| {
        (a[0] - b[0]).abs() < c && (a[1] - b[1]).abs() < c && (a[2] - b[2]).abs() < l
    };
    for row in 0..6 {
        for col in 0..9 {
            let x = 12 + col * (W - 25) / 8;
            let y = (floor + 3 + row * H.saturating_sub(floor + 7) / 5).clamp(1, H - 2);
            let u = (x as f64 + 0.5) / W as f64;
            let v = (y as f64 + 0.5) / H as f64;
            if u > body.x - 0.025
                && u < body.right() + 0.025
                && v > body.y - 0.025
                && v < body.bottom() + 0.025
            {
                continue;
            }
            let mut color = [0; 3];
            for ch in 0..3 {
                let mut q = [0; 9];
                for j in 0..9 {
                    q[j] = pixels[(y - 1 + j / 3) * W + x - 1 + j % 3][ch]
                }
                q.sort_unstable();
                color[ch] = q[4];
            }
            if color[2] <= 35 {
                continue;
            }
            if let Some(prev) = palette.iter_mut().find(|c| close(c.0, color, 16, 24)) {
                for ch in 0..3 {
                    prev.0[ch] = (prev.0[ch] * prev.1 + color[ch]) / (prev.1 + 1)
                }
                prev.1 += 1;
                prev.2 |= 1 << row;
                prev.3 |= 1 << col;
            } else {
                palette.push((color, 1, 1 << row, 1 << col))
            }
        }
    }
    palette.retain(|c| c.1 >= 4 && c.2.count_ones() >= 2 && c.3.count_ones() >= 2);
    let mut mask = pixels
        .iter()
        .enumerate()
        .map(|(k, &v)| k >= floor * W && v[2] > 35 && palette.iter().any(|p| close(v, p.0, 28, 65)))
        .collect::<Vec<_>>();
    let Some(seed) = (sy.saturating_sub(3)..=(sy + 3).min(H - 1))
        .flat_map(|y| (sx.saturating_sub(3)..=(sx + 3).min(W - 1)).map(move |x| y * W + x))
        .filter(|&k| mask[k])
        .min_by_key(|&k| (k % W).abs_diff(sx).max((k / W).abs_diff(sy)))
    else {
        return (vec![], 0.);
    };
    let mut queue = vec![];
    grow(seed, &mut mask, W, &mut queue);
    if queue.len() < W * H * 6 / 100 || queue.len() > W * H * 85 / 100 {
        return (vec![], 0.);
    }
    let mut rows = [(W, 0); H];
    for &k in &queue {
        let e = &mut rows[k / W];
        e.0 = e.0.min(k % W);
        e.1 = e.1.max(k % W)
    }
    let mut points = vec![];
    for (y, &(a, b)) in rows.iter().enumerate().filter(|(_, r)| r.0 < r.1) {
        points.push(((a as f64 + 0.5) / W as f64, (y as f64 + 0.5) / H as f64));
        points.push(((b as f64 + 0.5) / W as f64, (y as f64 + 0.5) / H as f64));
    }
    points.sort_by(|a, b| a.partial_cmp(b).unwrap());
    let mut hull: Vec<Point> = vec![];
    for rev in [false, true] {
        let floor = hull.len() + if rev { 0 } else { 1 };
        for &p in &points {
            while hull.len() > floor {
                let a = hull[hull.len() - 2];
                let b = hull[hull.len() - 1];
                if (b.0 - a.0) * (p.1 - a.1) > (b.1 - a.1) * (p.0 - a.0) {
                    break;
                }
                hull.pop();
            }
            hull.push(p);
        }
        points.reverse();
    }
    hull.pop();
    hull.truncate(64);
    (hull, (queue.len() as f64 / (W * H) as f64 * 2.).min(0.95))
}
