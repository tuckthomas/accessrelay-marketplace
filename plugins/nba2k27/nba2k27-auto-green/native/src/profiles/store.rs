use super::*;
use std::fs::{self, File};
use std::io::{Read, Write};
use std::sync::{LazyLock, Mutex};

static GATE: Mutex<()> = Mutex::new(());
const SELECTION: &str = "selected-shot-profile.txt";
const GAME: &str = "game-settings.json";
const NOTICES: &str = "shot-notices.config";
static NOTICE_DEFAULTS: LazyLock<Value> = LazyLock::new(|| {
    json!({
        "enabled": true,
        "missAdjusted": true,
        "excellentAdjusted": true,
        "missHeld": true,
        "excellentHeld": false,
        "cancelled": true,
        "ungraded": false
    })
});
pub fn guid(input: &str) -> Res<String> {
    let clean = input.replace('-', "").to_ascii_lowercase();
    if !matches!(input.len(), 32 | 36)
        || clean.len() != 32
        || !clean.bytes().all(|x| x.is_ascii_hexdigit())
        || clean.bytes().all(|x| x == b'0')
    {
        return Err("Choose an existing shot profile ID.".into());
    }
    Ok(format!(
        "{}-{}-{}-{}-{}",
        &clean[..8],
        &clean[8..12],
        &clean[12..16],
        &clean[16..20],
        &clean[20..]
    ))
}
pub fn new_id() -> Res<String> {
    let mut bytes = [0; 16];
    getrandom::fill(&mut bytes).map_err(|e| e.to_string())?;
    bytes[6] = (bytes[6] & 15) | 64;
    bytes[8] = (bytes[8] & 63) | 128;
    guid(&format!("{:032x}", u128::from_be_bytes(bytes)))
}
fn path_for(dir: &Path, id: &str) -> Res<PathBuf> {
    Ok(dir.join(format!("{}.json", guid(id)?.replace('-', ""))))
}
fn io_err(err: std::io::Error) -> String {
    err.to_string()
}
fn read_bytes(path: &Path, limit: u64) -> Res<Vec<u8>> {
    let meta = fs::symlink_metadata(path).map_err(io_err)?;
    if !meta.is_file() || meta.len() == 0 || meta.len() > limit {
        return Err("Profile data is unavailable or too large.".into());
    }
    let mut bytes = Vec::with_capacity(meta.len() as usize);
    File::open(path)
        .map_err(io_err)?
        .take(limit + 1)
        .read_to_end(&mut bytes)
        .map_err(io_err)?;
    if bytes.len() as u64 > limit {
        return Err("Profile data is too large.".into());
    }
    Ok(bytes)
}
fn read_json(path: &Path, limit: u64) -> Res<Value> {
    let bytes = read_bytes(path, limit)?;
    serde_json::from_slice(bytes.strip_prefix(&[239, 187, 191]).unwrap_or(&bytes))
        .map_err(|e| e.to_string())
}
fn atomic(path: &Path, bytes: &[u8]) -> Res<()> {
    let folder = path.parent().ok_or("Invalid profile directory.")?;
    fs::create_dir_all(folder).map_err(io_err)?;
    let tmp = folder.join(format!(".{}.tmp", new_id()?));
    let mut file = File::create_new(&tmp).map_err(io_err)?;
    let result = (|| {
        file.write_all(bytes)?;
        file.sync_all()?;
        drop(file);
        fs::rename(&tmp, path)
    })();
    if result.is_err() {
        let _ = fs::remove_file(&tmp);
    }
    result.map_err(io_err)
}
fn write(path: &Path, value: &Value, limit: usize) -> Res<()> {
    let bytes = serde_json::to_vec_pretty(value).map_err(|e| e.to_string())?;
    if bytes.len() > limit {
        return Err("Profile data is too large.".into());
    }
    atomic(path, &bytes)
}
fn remove(path: PathBuf) -> Res<()> {
    match fs::remove_file(path) {
        Err(e) if e.kind() != std::io::ErrorKind::NotFound => Err(e.to_string()),
        _ => Ok(()),
    }
}
fn game_defaults() -> Value {
    json!({"gamertag":"","shotMeterGraphic":"Curve","shotMeterSize":"Large","shotMeterPlacement":"To The Side","gameMode":"","modeTimingOffsets":null,"modeShotTimings":null})
}
fn read_game(dir: &Path) -> Res<Value> {
    let path = dir.join(GAME);
    if !path.try_exists().map_err(io_err)? {
        return Ok(Value::Null);
    }
    let mut doc = read_json(&path, 65536)?;
    if doc["version"] != 1 || !doc["settings"].is_object() {
        return Err("Invalid game settings document.".into());
    }
    let mut game = game_defaults();
    game.as_object_mut()
        .unwrap()
        .extend(doc["settings"].take().as_object().unwrap().clone());
    game["gamertag"] = json!(norm(&game["gamertag"]));
    game["gameMode"] = json!(mode(s(&game["gameMode"])).unwrap_or_default());
    validate_game(&game)?;
    Ok(game)
}
fn validate_game(game: &Value) -> Res<()> {
    check_text(&game["gamertag"], 32, "Gamertag")?;
    if !matches!(s(&game["shotMeterGraphic"]), "Curve" | "Arrow 2")
        || game["shotMeterSize"] != "Large"
        || game["shotMeterPlacement"] != "To The Side"
        || (!s(&game["gameMode"]).is_empty() && mode(s(&game["gameMode"])).is_none())
    {
        return Err("Invalid shared game settings.".into());
    }
    for name in ["modeShotTimings", "modeTimingOffsets"] {
        if game[name].is_null() {
            continue;
        }
        for (id, data) in game[name]
            .as_object()
            .ok_or("Invalid saved game mode timings.")?
        {
            let valid = |v: &Value| v.as_f64().is_some_and(|n| n.abs() <= 1000.);
            if mode(id).is_none()
                || if name == "modeShotTimings" {
                    !data
                        .as_object()
                        .is_some_and(|o| o.len() <= 64 && o.values().all(valid))
                } else {
                    !valid(data)
                }
            {
                return Err("Invalid saved game mode timings.".into());
            }
        }
    }
    Ok(())
}
pub(crate) fn notice_enabled(prefs: &Value, key: &str) -> bool {
    prefs[key]
        .as_bool()
        .unwrap_or_else(|| NOTICE_DEFAULTS[key] == true)
}

pub(crate) fn read_notices(dir: &Path) -> Option<Value> {
    let doc = read_json(&dir.join(NOTICES), 65536).ok()?;
    let saved = doc.as_object()?;
    let mut value = NOTICE_DEFAULTS.clone();
    for (key, current) in value.as_object_mut().unwrap() {
        if let Some(choice) = saved.get(key).and_then(Value::as_bool) {
            *current = Value::Bool(choice);
        }
    }
    Some(value)
}

pub fn notices(dir: &Path) -> Value {
    read_notices(dir).unwrap_or_else(|| NOTICE_DEFAULTS.clone())
}
pub fn record_mode_timing(
    directory: &str,
    mode_id: &str,
    shot_group_key: &str,
    correction: f64,
) -> Res<()> {
    let Some(mode) = mode(mode_id) else {
        return Ok(());
    };
    if !correction.is_finite() || correction.abs() > 1000. || directory.is_empty() {
        return Ok(());
    }
    let _guard = GATE.lock().unwrap_or_else(|e| e.into_inner());
    let dir = Path::new(directory);
    let mut game = read_game(dir)?;
    if game.is_null() {
        game = game_defaults()
    }
    let shots = &mut game["modeShotTimings"][mode];
    if shots.is_null() {
        *shots = json!({})
    }
    let map = shots.as_object_mut().ok_or("Invalid shot timing store.")?;
    map.insert(shot_group_key.into(), json!(correction));
    // Remember write order independently of JSON's map order for bounded per-mode replacement.
    let keys = map.keys().cloned().collect::<Vec<_>>();
    let mut order = game["modeTimingOrder"][mode]
        .as_array()
        .cloned()
        .unwrap_or_default();
    order.retain(|v| s(v) != shot_group_key && keys.iter().any(|k| k == s(v)));
    for k in keys {
        if k != shot_group_key && !order.contains(&json!(k)) {
            order.push(json!(k))
        }
    }
    order.push(json!(shot_group_key));
    while order.len() > 64 {
        let first = order.remove(0);
        game["modeShotTimings"][mode]
            .as_object_mut()
            .unwrap()
            .remove(s(&first));
    }
    game["modeTimingOrder"][mode] = Value::Array(order);
    let mid = median(
        game["modeShotTimings"][mode]
            .as_object()
            .unwrap()
            .values()
            .filter_map(Value::as_f64),
    );
    game["modeTimingOffsets"][mode] = json!(mid);
    validate_game(&game)?;
    write(
        &dir.join(GAME),
        &json!({"version":1,"settings":game}),
        65536,
    )
}
pub struct Store {
    pub dir: PathBuf,
    vision: Option<PathBuf>,
}
impl Store {
    pub fn new(init: &Value) -> Res<Self> {
        let isolated = init["profileDirectory"].as_str();
        let base = Path::new(s(&init["defaultProfileDirectory"]));
        if isolated.is_none() && base.as_os_str().is_empty() {
            return Err("A local profile location is required.".into());
        }
        let dir = isolated
            .map(PathBuf::from)
            .unwrap_or_else(|| base.join("Nba2K27/ShotProfiles"));
        if dir.as_os_str().is_empty() {
            return Err("The profile directory is empty.".into());
        }
        Ok(Self {
            dir,
            vision: isolated.is_none().then(|| base.join("Vision")),
        })
    }
    pub fn game(&self) -> Value {
        read_game(&self.dir).unwrap_or_default()
    }
    pub fn update_game(&self, fields: &Value) -> Res<()> {
        let _guard = GATE.lock().unwrap_or_else(|e| e.into_inner());
        let mut game = read_game(&self.dir)?;
        if game.is_null() {
            game = game_defaults()
        }
        for name in [
            "shotMeterSize",
            "shotMeterPlacement",
            "shotMeterGraphic",
            "gamertag",
            "gameMode",
        ] {
            if fields[name].is_string() && (name != "gameMode" || !s(&fields[name]).is_empty()) {
                game[name] = fields[name].clone()
            }
        }
        validate_game(&game)?;
        write(
            &self.dir.join(GAME),
            &json!({"version":1,"settings":game}),
            65536,
        )?;
        self.sync_tags(s(&game["gamertag"]), None);
        Ok(())
    }
    pub fn update_notices(&self, changes: &Value) -> Res<()> {
        let _guard = GATE.lock().unwrap_or_else(|e| e.into_inner());
        let mut n = notices(&self.dir);
        for (k, v) in changes
            .as_object()
            .filter(|o| !o.is_empty())
            .ok_or("Choose a shot notification to change.")?
        {
            if !n[k].is_boolean() || !v.is_boolean() {
                return Err("Invalid shot notification.".into());
            }
            n[k] = v.clone();
        }
        write(&self.dir.join(NOTICES), &n, 65536)
    }
    fn load_as(&self, id: &str, game: &Value) -> Res<Value> {
        let mut doc = read_json(&path_for(&self.dir, id)?, 65536)?;
        if doc["version"] != 1 || guid(s(&doc["profile"]["id"]))? != guid(id)? {
            return Err("The shot profile version or filename identity is invalid.".into());
        }
        checked_profile(doc["profile"].take(), game, false)
    }
    pub fn load(&self, id: &str) -> Res<Value> {
        self.load_as(id, &self.game())
    }
    pub fn all(&self) -> Res<Vec<Value>> {
        let game = self.game();
        let mut profiles = vec![];
        if self.dir.try_exists().map_err(io_err)? {
            for entry in fs::read_dir(&self.dir).map_err(io_err)?.flatten() {
                let file = entry.path();
                if file
                    .extension()
                    .is_some_and(|x| x.eq_ignore_ascii_case("json"))
                    && let Some(name) = file
                        .file_stem()
                        .and_then(|x| x.to_str())
                        .filter(|name| name.len() == 32)
                    && let Ok(profile) = self.load_as(name, &game)
                {
                    profiles.push(profile);
                    if profiles.len() >= 64 {
                        break;
                    }
                }
            }
        }
        profiles.sort_by_cached_key(|p| s(&p["name"]).to_lowercase());
        Ok(profiles)
    }
    pub fn selected(&self) -> Option<String> {
        let raw = read_bytes(&self.dir.join(SELECTION), 128).ok()?;
        guid(std::str::from_utf8(&raw).ok()?.trim()).ok()
    }
    pub fn select(&self, id: &str) -> Res<()> {
        let _guard = GATE.lock().unwrap_or_else(|e| e.into_inner());
        self.load(id)?;
        atomic(
            &self.dir.join(SELECTION),
            guid(id)?.replace('-', "").as_bytes(),
        )
    }
    pub fn save(&self, mut data: Value, expected: &str) -> Res<String> {
        let _guard = GATE.lock().unwrap_or_else(|e| e.into_inner());
        if !data.is_object() {
            return Err("The shot setup is empty.".into());
        }
        let id = match s(&data["id"]) {
            "" | "00000000-0000-0000-0000-000000000000" => new_id()?,
            v => guid(v)?,
        };
        let path = path_for(&self.dir, &id)?;
        data["id"] = json!(id);
        if path.try_exists().map_err(io_err)? {
            let old = self.load(&id)?;
            if !expected.is_empty() && meter::fingerprint(&old) != expected {
                return Err("This setup changed elsewhere. Reopen it before saving.".into());
            }
            data["legacySetup"] = old["legacySetup"].clone()
        } else {
            if !expected.is_empty() {
                return Err("The saved shot profile no longer exists.".into());
            }
            if self.all()?.len() >= 64 {
                return Err(
                    "Save up to 64 shot profiles. Delete one before creating another.".into(),
                );
            }
            data.as_object_mut().unwrap().remove("legacySetup");
        }
        let profile = checked_profile(data, &self.game(), true)?;
        write(&path, &json!({"version":1,"profile":profile}), 65536)?;
        atomic(&self.dir.join(SELECTION), id.replace('-', "").as_bytes())?;
        Ok(id)
    }
    pub fn duplicate(&self, id: &str) -> Res<String> {
        let mut orig = self.load(id)?;
        let name = norm(&orig["nickname"]);
        let profiles = self.all()?;
        for k in 1..=65 {
            let suffix = if k == 1 {
                "copy".to_owned()
            } else {
                format!("copy {k}")
            };
            let next = if name.is_empty() {
                suffix.replacen('c', "C", 1)
            } else {
                let mut n = name.clone();
                while n.encode_utf16().count() + suffix.len() + 1 > 32 {
                    n.pop();
                }
                format!("{} {suffix}", n.trim_end())
            };
            if !profiles
                .iter()
                .any(|p| s(&p["nickname"]).eq_ignore_ascii_case(&next))
            {
                orig["nickname"] = json!(next);
                break;
            }
        }
        orig["id"] = json!(new_id()?);
        self.save(orig, "")
    }
    pub fn delete(&self, id: &str) -> Res<()> {
        let _guard = GATE.lock().unwrap_or_else(|e| e.into_inner());
        let id = guid(id)?;
        self.load(&id)?;
        remove(path_for(&self.dir, &id)?)?;
        if self.selected().as_ref() == Some(&id) {
            remove(self.dir.join(SELECTION))?;
        }
        let prefix = format!("{}.", id.replace('-', ""));
        let timing = self.dir.join("MeterTiming");
        if fs::symlink_metadata(&timing).is_ok_and(|m| m.is_dir()) {
            for file in fs::read_dir(timing).map_err(io_err)?.flatten() {
                let name = file.file_name();
                let name = name.to_string_lossy();
                if name.starts_with(&prefix) && name.ends_with(".json") {
                    remove(file.path())?;
                }
            }
        }
        Ok(())
    }
    pub fn settings(&self, id: &str) -> Option<Value> {
        let mut doc = read_json(&path_for(self.vision.as_ref()?, id).ok()?, 1048576).ok()?;
        if guid(s(&doc["profileId"])).ok()? != id || !doc["settings"].is_object() {
            return None;
        }
        Some(doc["settings"].take())
    }
    pub fn sync_tags(&self, tag: &str, id: Option<&str>) {
        // Isolated stores never touch the live Vision directory or another add-on's settings.
        for (dir, vision) in [
            Some((&self.dir, false)),
            self.vision.as_ref().map(|x| (x, true)),
        ]
        .into_iter()
        .flatten()
        {
            let Ok(files) = fs::read_dir(dir) else {
                continue;
            };
            for e in files.flatten() {
                let path = e.path();
                if path.extension().is_none_or(|x| x != "json") {
                    continue;
                }
                let Ok(file_id) = guid(
                    path.file_stem()
                        .and_then(|x| x.to_str())
                        .unwrap_or_default(),
                ) else {
                    continue;
                };
                if id.is_some_and(|x| x != file_id) {
                    continue;
                }
                let limit = if vision { 1048576 } else { 65536 };
                let Ok(mut doc) = read_json(&path, limit) else {
                    continue;
                };
                if vision {
                    if guid(s(&doc["profileId"])).ok() != Some(file_id)
                        || !s(&doc["settings"]["animationProfile"]).starts_with("nba2k27:")
                    {
                        continue;
                    }
                } else if guid(s(&doc["profile"]["id"])).ok() != Some(file_id) {
                    continue;
                }
                let mut changed = false;
                let paths = if vision {
                    &[
                        "/settings/pluginAssistance/gamertag",
                        "/settings/trainingCapture/pluginConfiguration/gamertag",
                    ][..]
                } else {
                    &["/profile/gamertag"][..]
                };
                for pointer in paths {
                    if let Some(v) = doc.pointer_mut(pointer)
                        && v.is_string()
                        && v != tag
                    {
                        *v = json!(tag);
                        changed = true;
                    }
                }
                if changed {
                    let _ = write(&path, &doc, limit as usize);
                }
            }
        }
    }
}

fn median(values: impl Iterator<Item = f64>) -> Option<f64> {
    let mut v: Vec<_> = values.collect();
    if v.is_empty() {
        return None;
    }
    v.sort_by(f64::total_cmp);
    Some((v[(v.len() - 1) / 2] + v[v.len() / 2]) * 0.5)
}
pub fn starting(game: &Value, mode: &str, group: &str) -> Option<f64> {
    let ledgers = game["modeShotTimings"].as_object();
    let offsets = game["modeTimingOffsets"].as_object();
    let online = is_online(mode);
    if let Some(here) = game["modeShotTimings"][mode]
        .as_object()
        .filter(|m| !m.is_empty())
    {
        if let Some(v) = here.get(group).and_then(Value::as_f64) {
            return Some(v);
        }
        let mut estimates = vec![];
        for (id, other) in ledgers.into_iter().flatten() {
            if id == mode || !online && is_online(id) {
                continue;
            }
            if let Some(elsewhere) = other[group].as_f64() {
                for (key, known) in here {
                    if let Some(reference) = other[key].as_f64()
                        && (elsewhere - reference).abs() <= 25.
                    {
                        estimates.push(f(known) + elsewhere - reference)
                    }
                }
            }
        }
        return median(estimates.into_iter())
            .or_else(|| median(here.values().filter_map(Value::as_f64)));
    }
    if let Some(value) = game["modeTimingOffsets"][mode].as_f64() {
        return Some(value);
    }
    median(
        ledgers
            .into_iter()
            .flatten()
            .filter(|(k, _)| k.as_str() != mode && is_online(k) == online)
            .filter_map(|(_, v)| v[group].as_f64()),
    )
    .or_else(|| {
        median(
            offsets
                .into_iter()
                .flatten()
                .filter(|(k, _)| k.as_str() != mode && is_online(k) == online)
                .filter_map(|(_, v)| v.as_f64()),
        )
    })
}
