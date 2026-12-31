use super::*;
use base64::engine::general_purpose::STANDARD;
pub type Point = (f64, f64);
pub fn point(v: &Value) -> Point {
    (f(&v["x"]), f(&v["y"]))
}
pub fn points(v: &Value) -> Vec<Point> {
    v.as_array().into_iter().flatten().map(point).collect()
}
pub fn polygon(points: &[Point]) -> Value {
    Value::Array(points.iter().map(|&(x, y)| json!({"x":x,"y":y})).collect())
}
pub fn inside(points: &[Point], (x, y): Point) -> bool {
    let mut sign: f64 = 0.;
    for (index, &(ax, ay)) in points.iter().enumerate() {
        let (bx, by) = points[(index + 1) % points.len()];
        let d = (bx - ax) * (y - ay) - (by - ay) * (x - ax);
        if d.abs() < 1e-8 {
            continue;
        }
        if sign != 0. && d.signum() != sign.signum() {
            return false;
        }
        sign = d;
    }
    points.len() >= 3
}
#[derive(Clone, Copy, Default, Debug)]
pub struct Rect {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}
pub const FULL: Rect = Rect {
    x: 0.,
    y: 0.,
    w: 1.,
    h: 1.,
};
impl From<crate::live_v3::Region> for Rect {
    fn from(r: crate::live_v3::Region) -> Self {
        Self::new(r.left, r.top, r.width, r.height)
    }
}
impl From<Rect> for crate::live_v3::Region {
    fn from(r: Rect) -> Self {
        Self {
            left: r.x,
            top: r.y,
            width: r.w,
            height: r.h,
        }
    }
}
impl Rect {
    pub fn new(x: f64, y: f64, w: f64, h: f64) -> Self {
        Self { x, y, w, h }
    }
    pub fn read(v: &Value) -> Self {
        Self::new(f(&v["left"]), f(&v["top"]), f(&v["width"]), f(&v["height"]))
    }
    pub fn data(self) -> Value {
        json!({"left":self.x,"top":self.y,"width":self.w,"height":self.h})
    }
    pub fn right(self) -> f64 {
        self.x + self.w
    }
    pub fn bottom(self) -> f64 {
        self.y + self.h
    }
    pub fn cx(self) -> f64 {
        self.x + self.w * 0.5
    }
    pub fn cy(self) -> f64 {
        self.y + self.h * 0.5
    }
    pub fn contains(self, r: Self) -> bool {
        self.x <= r.x
            && self.y <= r.y
            && r.right() <= self.right() + 1e-9
            && r.bottom() <= self.bottom() + 1e-9
    }
    pub fn clip(self, view: Self) -> Self {
        let x = self.x.clamp(view.x, (view.right() - 0.00001).max(view.x));
        let y = self.y.clamp(view.y, (view.bottom() - 0.00001).max(view.y));
        Self::new(
            x,
            y,
            (self.right().min(view.right()) - x).max(0.00001),
            (self.bottom().min(view.bottom()) - y).max(0.00001),
        )
    }
    pub fn relative(self, body: Self) -> Self {
        Self::new(
            (self.x - body.x) / body.w,
            (self.y - body.y) / body.h,
            self.w / body.w,
            self.h / body.h,
        )
    }
    pub fn absolute(self, body: Self) -> Self {
        Self::new(
            body.x + self.x * body.w,
            body.y + self.y * body.h,
            self.w * body.w,
            self.h * body.h,
        )
    }
}
pub fn valid_rect(v: &Value) -> bool {
    let r = Rect::read(v);
    ["left", "top", "width", "height"]
        .iter()
        .all(|k| v[*k].is_number())
        && r.w > 0.
        && r.h > 0.
        && FULL.contains(r)
}
pub fn auto(profile: &Value, c: &Value, complete: bool) -> Res<()> {
    if c["version"] != 1
        || c["policy"] != "gamertag-pose-v1"
        || c["modelSet"] != models()
        || c["gamertag"] != profile["gamertag"]
        || c["camera"] != profile["cameraView"]
        || c["meterOn"] != profile["usesShotMeter"]
        || s(&c["gamertag"]).trim().is_empty()
    {
        return Err(
            "Set the exact displayed gamertag in Game settings, then detect capture areas again."
                .into(),
        );
    }
    if !c["feedback"].is_null() && !valid_rect(&c["feedback"]) {
        return Err("Invalid feedback area.".into());
    }
    if !c["relativeMeter"].is_null() {
        let r = Rect::read(&c["relativeMeter"]);
        if r.x.abs() > 4. || r.y.abs() > 4. || r.w <= 0. || r.h <= 0. || r.w > 4. || r.h > 4. {
            return Err("The player-relative meter region is invalid.".into());
        }
    }
    if complete && (c["feedback"].is_null() || b(&c["meterOn"]) && c["relativeMeter"].is_null()) {
        return Err(
            "Automatic capture setup has not detected the required HUD regions yet.".into(),
        );
    }
    Ok(())
}
pub fn anchor(profile: &Value, c: &Value, reference: bool) -> Res<()> {
    if c["version"] != 1
        || c["camera"] != profile["cameraView"]
        || c["playerAnchor"] != "torso-appearance-v1"
        || c["meterAnchor"] != "player-relative-region-v1"
        || c["courtAnchor"] != "floor-homography-v1"
        || !valid_rect(&c["player"])
        || !valid_rect(&c["viewport"])
    {
        return Err("Reconfigure the NBA capture anchors for this camera.".into());
    }
    if (b(&profile["usesShotMeter"]) || !c["meter"].is_null()) && !valid_rect(&c["meter"]) {
        return Err("Mark the meter's full outline while it is visible.".into());
    }
    let court = points(&c["court"]);
    if court.len() != 4
        || court
            .iter()
            .any(|p| !(0.0..=1.).contains(&p.0) || !(0.0..=1.).contains(&p.1))
    {
        return Err("Mark four court corners in order.".into());
    }
    let mut sign: f64 = 0.;
    for j in 0..4 {
        let (a, b, c) = (court[j], court[(j + 1) % 4], court[(j + 2) % 4]);
        let cross = (b.0 - a.0) * (c.1 - b.1) - (b.1 - a.1) * (c.0 - b.0);
        if cross.abs() < 0.0001 || sign != 0. && sign.signum() != cross.signum() {
            return Err("Court corners must form a non-crossing floor outline.".into());
        }
        sign = cross;
    }
    let body = Rect::read(&c["player"]);
    if !inside(&court, (body.cx(), body.bottom())) {
        return Err("The player's initial ground position must be on the marked floor.".into());
    }
    let (w, h) = (i(&c["referenceWidth"]), i(&c["referenceHeight"]));
    if reference
        && (!(32..=640).contains(&w)
            || !(32..=640).contains(&h)
            || STANDARD
                .decode(s(&c["referenceGray"]))
                .map_or(true, |v| v.len() != (w * h) as usize))
    {
        return Err("The visual anchor reference is missing. Open capture setup again.".into());
    }
    Ok(())
}
pub fn gray(
    data: &[u8],
    w: usize,
    h: usize,
    stride: usize,
    flip: bool,
    rw: usize,
    rh: usize,
    out: &mut [u8],
) {
    for y in 0..rh {
        let mut sy = (2 * y + 1) * h / (2 * rh);
        if flip {
            sy = h - 1 - sy
        }
        for x in 0..rw {
            let k = sy * stride + ((2 * x + 1) * w / (2 * rw)) * 4;
            out[y * rw + x] =
                ((data[k] as u32 * 29 + data[k + 1] as u32 * 150 + data[k + 2] as u32 * 77) >> 8)
                    as u8;
        }
    }
}
fn attach(c: &mut Value, bmp: &[u8]) -> Res<()> {
    if bmp.len() < 54 || &bmp[..2] != b"BM" || bmp[28..34] != [32, 0, 0, 0, 0, 0] {
        return Err("The capture reference must be a BGRA bitmap.".into());
    }
    let num = |at: usize| i32::from_le_bytes(bmp[at..at + 4].try_into().unwrap());
    let offset = num(10) as usize;
    let w = num(18) as usize;
    let h = num(22).unsigned_abs() as usize;
    if !(32..=16384).contains(&w)
        || !(32..=16384).contains(&h)
        || offset < 54
        || offset > bmp.len()
        || bmp.len() - offset < w * h * 4
    {
        return Err("The capture reference dimensions are invalid.".into());
    }
    let scale = 1f64
        .min(640. / w.max(h) as f64)
        .min((360000. / (w * h) as f64).sqrt());
    let rw = (w as f64 * scale).round_ties_even().max(32.) as usize;
    let rh = (h as f64 * scale).round_ties_even().max(32.) as usize;
    let mut out = vec![0; rw * rh];
    gray(&bmp[offset..], w, h, w * 4, num(22) > 0, rw, rh, &mut out);
    c["referenceWidth"] = json!(rw);
    c["referenceHeight"] = json!(rh);
    c["referenceGray"] = json!(STANDARD.encode(out));
    Ok(())
}
fn triggered(input: &Value, observation: &Value) -> bool {
    if i(&input["rightY"]).unsigned_abs() > 16000 || i(&input["buttons"]) & 16384 != 0 {
        return true;
    }
    let Some(pts) = observation["keypoints"]
        .as_array()
        .filter(|v| v.len() == 17)
    else {
        return false;
    };
    let h = f(&observation["bodyBounds"]["height"]);
    b(&observation["valid"])
        && h > 0.
        && [5, 6, 9, 10]
            .iter()
            .all(|&j| f(&pts[j]["confidence"]) >= 0.5)
        && (5..=6).all(|j| f(&pts[j + 4]["y"]) < f(&pts[j]["y"]) + h * 0.12)
}
fn evidence(cfg: &Value) -> Value {
    let t = &cfg["trainingCapture"];
    let ev = i(&t["evidenceMode"]);
    let region = |name: &str, width: i64, height: i64, crop: &Value| json!({"name":name,"file":if name=="player"{"frames.bgra".to_string()}else{format!("{name}.bgra")},"width":width,"height":height,"crop":crop});
    let mut entries = vec![region(
        "player",
        256,
        256,
        if ev == 1 {
            &t["gameplayRegion"]
        } else {
            &cfg["crop"]
        },
    )];
    if b(&t["configured"]) {
        let r = Rect::read(&t["gameplayRegion"]);
        let (w, h) = (f(&t["sourceWidth"]) * r.w, f(&t["sourceHeight"]) * r.h);
        let scale = 1f64.min(1280. / w.max(h));
        let size = |v: f64| (v * scale).round_ties_even().max(1.) as i64;
        entries.push(region(
            "scene",
            if ev == 0 { 640 } else { size(w) },
            if ev == 0 { 360 } else { size(h) },
            &t["gameplayRegion"],
        ));
        if ev != 1 && i(&t["purpose"]) == 0 && t["meterRegion"].is_object() {
            entries.push(region("meter", 256, 256, &t["meterRegion"]))
        }
        if t["feedbackRegion"].is_object() {
            entries.push(region("feedback", 640, 192, &t["feedbackRegion"]))
        }
    }
    Value::Array(entries)
}
pub fn call(profile: &Value, game: &Value, op: &str, p: &Value) -> Res<Value> {
    let mut cfg = p["settings"].clone();
    let meter = b(&profile["usesShotMeter"]);
    match op {
        "referenceTriggered" => Ok(json!(triggered(&p["input"], &Value::Null))),
        "calibrationTriggered" => Ok(json!(triggered(&p["input"], &p["observation"]))),
        "evidenceRegions" => Ok(evidence(&cfg)),
        "prepareAutomaticCapture" | "prepareCalibrationCapture" | "completeAutomaticCapture" => {
            let automatic = op == "prepareAutomaticCapture";
            let complete = op == "completeAutomaticCapture";
            let tag = label(profile, &meter::resolve(profile, &cfg, game)?);
            let obs = &p["observation"];
            let t = &mut cfg["trainingCapture"];
            t["configured"] = json!(!automatic);
            if !automatic {
                for (dst, key) in [("sourceWidth", "width"), ("sourceHeight", "height")] {
                    if !(1..=16384).contains(&i(&p[key])) {
                        return Err("Invalid capture dimensions.".into());
                    }
                    t[dst] = p[key].clone()
                }
            }
            if complete {
                let body = Rect::read(&obs["bodyBounds"]);
                if !b(&obs["valid"])
                    || !b(&obs["acquisitionComplete"])
                    || obs["identity"]["expectedTag"] != tag["text"]
                    || body.w <= 0.
                    || body.h <= 0.
                {
                    return Err("Automatic capture acquisition has not confirmed this player and the required regions.".into());
                }
                t["meterRegion"] = obs["meter"].clone();
                t["feedbackRegion"] = obs["feedback"].clone();
                t["pluginConfiguration"]["feedback"] = obs["feedback"].clone();
                t["pluginConfiguration"]["relativeMeter"] = if obs["meter"].is_null() {
                    Value::Null
                } else {
                    Rect::read(&obs["meter"]).relative(body).data()
                };
                auto(profile, &t["pluginConfiguration"], true)?;
                cfg["crop"] = obs["player"].clone();
            } else {
                t["gameplayRegion"] = FULL.data();
                t["meterRegion"] = Value::Null;
                t["feedbackRegion"] = Value::Null;
                if automatic {
                    let c = json!({"version":1,"policy":"gamertag-pose-v1","gamertag":profile["gamertag"],"camera":profile["cameraView"],"meterOn":meter,"feedback":null,"relativeMeter":null,"modelSet":models()});
                    auto(profile, &c, false)?;
                    if b(&tag["isLastName"]) && s(&tag["text"]).is_empty() {
                        return Err("This game mode shows your build's Last Name. Add the Last Name in Edit profile and detect capture areas again.".into());
                    }
                    t["evidenceMode"] = json!(3);
                    t["purpose"] = json!((!meter) as u8);
                    t["pluginConfiguration"] = c;
                } else {
                    t["evidenceMode"] = json!(1);
                    t["hudName"] = json!("Full gameplay calibration")
                }
                cfg["crop"] = FULL.data()
            }
            Ok(cfg)
        }
        "configureCapture" | "validateCapture" => {
            let edit = op == "configureCapture";
            let ev = i(&cfg["evidenceMode"]);
            let purpose = i(&cfg["purpose"]);
            if !edit {
                if !b(&cfg["configured"]) || cfg["feedbackRegion"].is_null() && ev != 1 {
                    return Err(
                        "Mark the gameplay scene and fixed shot feedback panel first.".into(),
                    );
                }
                if purpose == 0 && (!meter || ev == 0 && cfg["meterRegion"].is_null())
                    || purpose == 1 && meter
                {
                    return Err("Choose a profile matching the shot meter capture mode.".into());
                }
                if ev >= 2 && s(&cfg["gameBuild"]).trim().is_empty() {
                    return Err(
                        "Enter the game build or patch before saving detected capture areas."
                            .into(),
                    );
                }
            }
            match ev {
                3 => auto(profile, &cfg["pluginConfiguration"], true)?,
                2 => {
                    let view = Rect::read(&cfg["gameplayRegion"]);
                    let c = &mut cfg["pluginConfiguration"];
                    if edit {
                        let defaults = json!({"version":1,"camera":"2K","playerAnchor":"torso-appearance-v1","meterAnchor":"player-relative-region-v1","courtAnchor":"floor-homography-v1","viewport":view.data()});
                        if !c.is_object() {
                            return Err("Configure the capture anchors.".into());
                        }
                        for (k, v) in defaults.as_object().unwrap() {
                            if c[k].is_null() {
                                c[k] = v.clone()
                            }
                        }
                        c["viewport"] = view.data();
                    }
                    anchor(profile, c, !edit)?;
                    if edit {
                        if !view.contains(Rect::read(&c["player"]))
                            || c["meter"].is_object() && !view.contains(Rect::read(&c["meter"]))
                            || points(&c["court"]).iter().any(|&(x, y)| {
                                x < view.x || x > view.right() || y < view.y || y > view.bottom()
                            })
                        {
                            return Err("Keep the initial player, meter and floor anchors inside the gameplay image.".into());
                        }
                        attach(
                            c,
                            &STANDARD
                                .decode(s(&p["referenceBitmap"]))
                                .map_err(|e| e.to_string())?,
                        )?;
                    }
                }
                _ => {}
            }
            Ok(if edit { cfg } else { Value::Null })
        }
        _ => Err(format!("Unsupported shot profile operation {op}.")),
    }
}
