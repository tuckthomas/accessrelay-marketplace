use super::*;

pub const MODES: &[(&str, &str, &str)] = &[
    ("mycareer", "MyCAREER", "mycareer"),
    ("mycourt", "MyCOURT", "mycourt"),
    ("street-kings", "Street Kings", "street-kings"),
    ("gatorade", "Gatorade", "gatorade"),
    ("crew-hq", "CrewHQ", "crew-hq"),
    ("theater", "The Theater 1v1", "theater"),
    ("theater-2v2", "The Theater 2v2", "theater"),
    ("theater-3v3", "The Theater 3v3", "theater"),
    ("park-2v2", "The Park 2v2", "park"),
    ("park-3v3", "The Park 3v3", "park"),
    ("casual-corner", "Casual Corner", "casual-corner"),
    (
        "open-court-athletics",
        "Open Court Athletics",
        "open-court-athletics",
    ),
    ("rec", "REC", "rec"),
    ("starting-5", "Starting 5", "starting-5"),
    ("proving-grounds", "Proving Grounds 1v1", "proving-grounds"),
    (
        "proving-grounds-2v2",
        "Proving Grounds 2v2",
        "proving-grounds",
    ),
    (
        "proving-grounds-3v3",
        "Proving Grounds 3v3",
        "proving-grounds",
    ),
];

pub fn mode(input: &str) -> Option<&'static str> {
    let s = input.trim().to_lowercase();
    let key = match s.as_str() {
        "crewhq" | "crew hq" | "crew_hq" => "crew-hq",
        "streetkings" | "street_kings" => "street-kings",
        "casualcorner" | "casual_corner" => "casual-corner",
        "openrunathletics"
        | "openrun athletics"
        | "open run athletics"
        | "opencourtathletics"
        | "open_court_athletics" => "open-court-athletics",
        "provinggrounds" | "proving grounds" | "proving_grounds" | "proving-grounds-1v1" => {
            "proving-grounds"
        }
        "my career" | "my_career" => "mycareer",
        "my court" | "my_court" => "mycourt",
        "the theater" | "theater-1v1" => "theater",
        "park" | "the park" => "park-2v2",
        "the rec" => "rec",
        "starting5" | "starting_5" | "starting five" => "starting-5",
        "gatorade training center" | "gatorade training facility" => "gatorade",
        v => v,
    };
    MODES
        .iter()
        .find(|(id, label, _)| *id == key || label.eq_ignore_ascii_case(key))
        .map(|entry| entry.0)
}
pub fn is_online(mode: &str) -> bool {
    !matches!(mode, "mycareer" | "mycourt" | "street-kings")
}
pub fn mode_id(profile: &Value, meter: &Value) -> &'static str {
    mode(s(&meter["gameMode"])).unwrap_or(if b(&profile["isOnline"]) {
        "theater"
    } else {
        "mycareer"
    })
}
pub fn label(profile: &Value, meter: &Value) -> Value {
    let last = matches!(
        mode(s(&meter["gameMode"])),
        Some("mycareer" | "street-kings" | "open-court-athletics" | "starting-5")
    );
    json!({"text":norm(&profile[if last{"lastName"}else{"gamertag"}]),"isLastName":last})
}
pub fn icon(name: &str) -> String {
    macro_rules! icon_bytes{ ($($k:literal),*)=>{match name{
  $($k=>&include_bytes!(concat!("../../../icons/",$k,".png"))[..],)*
  _=>&[][..]
 }}}
    let bytes = icon_bytes!(
        "mycareer",
        "mycourt",
        "street-kings",
        "gatorade",
        "crew-hq",
        "theater",
        "park",
        "casual-corner",
        "open-court-athletics",
        "rec",
        "starting-5",
        "proving-grounds"
    );
    format!(
        "data:image/png;base64,{}",
        base64::engine::general_purpose::STANDARD.encode(bytes)
    )
}
pub fn models() -> Value {
    json!({"id":"nba2k27-automatic-v1","poseSha256":"20aad6e2e42359cac1c5b4a0b2da00e29bfe91a72a782fdcf287d273a04c1b24",
 "textDetectorSha256":"ea07c15d38ac40cd69da3c493444ec75b44ff23840553ff8ba102c1219ed39c2",
 "textRecognizerSha256":"e8770c967605983d1570cdf5352041dfb68fa0c21664f49f47b155abd3e0e318",
 "handSha256":"9fcea307b52350eec3366cd6ad4eb11f89cff58f2a482a60ec8704d0e012e63a"})
}
fn position(input: &str) -> Option<&'static str> {
    Some(match input.trim().to_uppercase().as_str() {
        "PG" | "POINT GUARD" | "POINTGUARD" => "PG",
        "SG" | "SHOOTING GUARD" | "SHOOTINGGUARD" => "SG",
        "SF" | "SMALL FORWARD" | "SMALLFORWARD" => "SF",
        "PF" | "POWER FORWARD" | "POWERFORWARD" => "PF",
        "C" | "CENTER" => "C",
        _ => return None,
    })
}
fn infer_position(h: i64, name: &str) -> &'static str {
    let text = name.to_lowercase();
    for (pos, keys) in [
        ("C", &["center", "stretch", "big"][..]),
        ("PF", &["power forward", "pf"][..]),
        ("SF", &["small forward", "sf"][..]),
        ("SG", &["shooting guard", "sg"][..]),
        ("PG", &["point guard", "pg"][..]),
    ] {
        if keys.iter().any(|x| text.contains(x)) {
            return pos;
        }
    }
    match h {
        83.. => "C",
        81.. => "PF",
        79.. => "SF",
        77.. => "SG",
        _ => "PG",
    }
}
fn compact(h: i64) -> String {
    format!("{}'{}", h / 12, h % 12)
}
pub fn inferred_name(v: &Value) -> String {
    let name = if v["buildType"] == "goat" {
        format!(
            "GOAT - {}",
            goat(s(&v["goatBuild"])).map(|x| x.1).unwrap_or("Unknown")
        )
    } else {
        let pos = match s(&v["position"]) {
            "C" => "Center",
            "SF" => "Small Forward",
            "PF" => "Power Forward",
            "SG" => "Shooting Guard",
            _ => "Point Guard",
        };
        format!(
            "Custom - {pos} - {} ({} WS)",
            compact(i(&v["heightInches"])),
            compact(i(&v["effectiveWingspanInches"]))
        )
    };
    let nick = s(&v["nickname"]).trim();
    if nick.is_empty() {
        name
    } else {
        format!("{nick} · {name}")
    }
}

pub fn checked_profile(mut v: Value, game: &Value, editor: bool) -> Res<Value> {
    if !v.is_object() {
        return Err("The shot setup is empty.".into());
    }
    let mut p = json!({"id":"","name":"","heightInches":0,"threePointRating":0,"base":"","upperRelease1":"","upperRelease2":"","usesShotMeter":false,"meterReleaseType":"","shotSpeed":4,"release1Percent":50,"cameraView":"2K","gamertag":"","isOnline":false,"wingspanInches":null,"buildType":"custom","goatBuild":"","position":"","nickname":"","lastName":"","legacySetup":null});
    for (k, val) in p.as_object_mut().unwrap() {
        if let Some((_, src)) = v
            .as_object_mut()
            .unwrap()
            .iter_mut()
            .find(|(name, _)| name.eq_ignore_ascii_case(k))
        {
            if (val.is_boolean() && !src.is_boolean())
                || (val.is_number() && src.as_i64().is_none())
                || (val.is_string() && !src.is_string() && !src.is_null())
            {
                return Err(format!("Invalid shot profile field {k}"));
            }
            if !src.is_null() || val.is_null() {
                *val = src.take()
            }
        }
    }
    let id = guid(s(&p["id"]))?;
    p["id"] = json!(id);
    let build = s(&p["buildType"]).trim().to_lowercase();
    p["buildType"] = json!(if build.is_empty() { "custom" } else { &build });
    let h = i(&p["heightInches"]);
    let w = if p["wingspanInches"].is_null() {
        h
    } else {
        p["wingspanInches"].as_i64().ok_or("Invalid wingspan.")?
    };
    let rel = i(&p["release1Percent"]);
    if !(0..=100).contains(&rel)
        || !(0..=4).contains(&i(&p["shotSpeed"]))
        || !(0..=100).contains(&i(&p["threePointRating"]))
    {
        return Err("Choose a valid shooting rating, speed and animation blend.".into());
    }
    let pos = position(s(&p["position"]));
    if pos.is_none() && !s(&p["position"]).trim().is_empty() {
        return Err("Choose a supported player position.".into());
    }
    match s(&p["buildType"]) {
        "custom" => {
            if !((69..=88).contains(&h)
                || (36..=108).contains(&h) && p["legacySetup"]["heightInches"] == h)
                || !(h..=h + 6).contains(&w)
            {
                return Err("Choose a valid player height and wingspan.".into());
            }
            p["position"] = json!(pos.unwrap_or_else(|| infer_position(h, s(&p["name"]))));
        }
        "goat" => {
            let id = norm(&p["goatBuild"]).to_lowercase();
            let preset = goat(&id).ok_or("Choose a GOAT build.")?;
            if h != preset.3
                || w != preset.4
                || norm(&p["base"]) != preset.5
                || norm(&p["upperRelease1"]) != preset.6
                || norm(&p["upperRelease2"]) != preset.7
                || rel != preset.8
            {
                return Err(format!(
                    "Height, wingspan, and shot types are fixed for the {} GOAT build.",
                    preset.1
                ));
            }
            p["goatBuild"] = json!(id);
            p["position"] = json!(preset.2);
        }
        _ => return Err("Build must be Custom or GOAT.".into()),
    }
    if !matches!(s(&p["cameraView"]), "2K" | "2K Low" | "2K Legacy") {
        return Err("Choose the camera view 2K, 2K Low, or 2K Legacy.".into());
    }
    p["gamertag"] = json!(norm(if game["gamertag"].is_string() {
        &game["gamertag"]
    } else {
        &p["gamertag"]
    }));
    p["effectiveWingspanInches"] = json!(w);
    p["release2Percent"] = json!(100 - rel);
    p["analysisPolicy"] = json!("identity-pose-multicolor-floor-v3");
    if !b(&p["usesShotMeter"]) {
        p["meterReleaseType"] = json!("")
    }
    if p["legacySetup"].is_null() {
        p.as_object_mut().unwrap().remove("legacySetup");
    }
    if editor {
        p["nickname"] = json!(norm(&p["nickname"]));
        p["lastName"] = json!(norm(&p["lastName"]));
        p["name"] = json!(inferred_name(&p));
    }
    if s(&p["name"]).trim().is_empty() {
        return Err("A shot profile needs a name.".into());
    }
    for (key, limit) in [
        ("name", 80),
        ("nickname", 32),
        ("lastName", 32),
        ("gamertag", 32),
        ("base", 120),
        ("upperRelease1", 120),
        ("upperRelease2", 120),
        ("meterReleaseType", 120),
    ] {
        check_text(&p[key], limit, key)?;
    }
    Ok(p)
}
pub fn export(p: &Value) -> Value {
    let mut out = p.clone();
    let fp = meter::fingerprint(p);
    out["configurationFingerprint"] = json!(fp);
    out["animationProfile"] = json!(format!("nba2k27:{fp}"));
    out["usesSupervisionOverlay"] = p["usesShotMeter"].clone();
    out["poseModels"] = models();
    out["referenceDelayMs"] = json!(200);
    out
}

type Preset = (
    &'static str,
    &'static str,
    &'static str,
    i64,
    i64,
    &'static str,
    &'static str,
    &'static str,
    i64,
);
fn goat(id: &str) -> Option<&'static Preset> {
    const ALL: &[Preset] = &[
        (
            "magic-johnson",
            "Magic Johnson",
            "PG",
            81,
            85,
            "Magic Johnson",
            "Magic Johnson",
            "Magic Johnson",
            50,
        ),
        (
            "penny-hardaway",
            "Penny Hardaway",
            "PG",
            79,
            83,
            "Penny Hardaway",
            "Penny Hardaway",
            "Penny Hardaway",
            50,
        ),
        (
            "gilbert-arenas",
            "Gilbert Arenas",
            "PG",
            75,
            82,
            "Ayo Dosunmu",
            "Marcus Smart",
            "Marcus Smart",
            50,
        ),
        (
            "derrick-rose",
            "Derrick Rose",
            "PG",
            75,
            80,
            "Derrick Rose",
            "Derrick Rose",
            "Derrick Rose",
            50,
        ),
        (
            "allen-iverson",
            "Allen Iverson",
            "PG",
            72,
            75,
            "Allen Iverson",
            "Allen Iverson",
            "Allen Iverson",
            50,
        ),
        (
            "luka-doncic",
            "Luka Doncic",
            "PG",
            80,
            83,
            "Luka Doncic",
            "Luka Doncic",
            "Luka Doncic",
            50,
        ),
        (
            "russell-westbrook",
            "Russell Westbrook",
            "PG",
            75,
            80,
            "Russell Westbrook",
            "Russell Westbrook",
            "Russell Westbrook",
            50,
        ),
        (
            "shai-gilgeous-alexander",
            "Shai Gilgeous-Alexander",
            "PG",
            78,
            84,
            "Shai Gilgeous-Alexander",
            "Shai Gilgeous-Alexander",
            "Shai Gilgeous-Alexander",
            50,
        ),
        (
            "klay-thompson",
            "Klay Thompson",
            "SG",
            79,
            81,
            "Klay Thompson",
            "Klay Thompson",
            "Klay Thompson",
            50,
        ),
        (
            "kobe-bryant",
            "Kobe Bryant",
            "SG",
            78,
            83,
            "Kobe Bryant",
            "Kobe Bryant",
            "Kobe Bryant",
            50,
        ),
        (
            "ray-allen",
            "Ray Allen",
            "SG",
            77,
            80,
            "Ray Allen",
            "Ray Allen",
            "Ray Allen",
            50,
        ),
        (
            "michael-jordan",
            "Michael Jordan",
            "SG",
            78,
            83,
            "Michael Jordan",
            "Michael Jordan",
            "Michael Jordan",
            50,
        ),
        (
            "anthony-edwards",
            "Anthony Edwards",
            "SG",
            76,
            81,
            "Anthony Edwards",
            "Anthony Edwards",
            "Anthony Edwards",
            50,
        ),
        (
            "james-harden",
            "James Harden",
            "SG",
            77,
            83,
            "James Harden",
            "James Harden",
            "James Harden",
            50,
        ),
        (
            "carmelo-anthony",
            "Carmelo Anthony",
            "SF",
            80,
            84,
            "Carmelo Anthony",
            "Carmelo Anthony",
            "Carmelo Anthony",
            50,
        ),
        (
            "andrei-kirilenko",
            "Andrei Kirilenko",
            "SF",
            81,
            84,
            "Haywood Highsmith",
            "Miles Bridges",
            "Miles Bridges",
            50,
        ),
        (
            "kawhi-leonard",
            "Kawhi Leonard",
            "SF",
            79,
            87,
            "Kawhi Leonard",
            "Kawhi Leonard",
            "Kawhi Leonard",
            50,
        ),
        (
            "lebron-james",
            "LeBron James",
            "SF",
            80,
            84,
            "LeBron James",
            "LeBron James",
            "LeBron James",
            50,
        ),
        (
            "elgin-baylor",
            "Elgin Baylor",
            "SF",
            77,
            80,
            "Brook Lopez",
            "Jabari Smith Jr.",
            "Jabari Smith Jr.",
            50,
        ),
        (
            "paul-george",
            "Paul George",
            "SF",
            81,
            83,
            "Paul George",
            "Paul George",
            "Paul George",
            50,
        ),
        (
            "anthony-davis",
            "Anthony Davis",
            "PF",
            82,
            86,
            "Anthony Davis",
            "Anthony Davis",
            "Anthony Davis",
            50,
        ),
        (
            "dirk-nowitzki",
            "Dirk Nowitzki",
            "PF",
            85,
            88,
            "Dirk Nowitzki",
            "Dirk Nowitzki",
            "Dirk Nowitzki",
            50,
        ),
        (
            "kevin-garnett",
            "Kevin Garnett",
            "PF",
            83,
            89,
            "Kevin Garnett",
            "Kevin Garnett",
            "Kevin Garnett",
            50,
        ),
        (
            "zion-williamson",
            "Zion Williamson",
            "PF",
            78,
            82,
            "Zion Williamson",
            "Zion Williamson",
            "Zion Williamson",
            50,
        ),
        (
            "dwight-howard",
            "Dwight Howard",
            "C",
            83,
            89,
            "Dwight Howard",
            "Dwight Howard",
            "Dwight Howard",
            50,
        ),
        (
            "hakeem-olajuwon",
            "Hakeem Olajuwon",
            "C",
            84,
            87,
            "Nikola Vucevic",
            "DeMarcus Cousins",
            "DeMarcus Cousins",
            50,
        ),
        (
            "wilt-chamberlain",
            "Wilt Chamberlain",
            "C",
            85,
            96,
            "Patrick Ewing",
            "Sam Perkins",
            "Sam Perkins",
            50,
        ),
        (
            "karl-anthony-towns",
            "Karl-Anthony Towns",
            "C",
            84,
            88,
            "Karl-Anthony Towns",
            "Karl-Anthony Towns",
            "Karl-Anthony Towns",
            50,
        ),
        (
            "shaquille-oneal",
            "Shaquille O'Neal",
            "C",
            85,
            91,
            "Shaquille O'Neal 38",
            "Shaquille O'Neal",
            "Shaquille O'Neal",
            50,
        ),
    ];
    ALL.iter().find(|r| r.0 == id)
}
