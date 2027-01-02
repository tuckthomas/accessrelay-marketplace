use crate::npz;
use crate::schema::{DatasetSchema, is_safe_id, validate_relative_path};
use base64::Engine as _;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, HashMap, HashSet};
use std::fs;
use std::path::{Component, Path, PathBuf};

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Annotation {
    pub class_id: String,
    pub primitive: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub box_norm: Option<[f64; 4]>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub circle: Option<[f64; 3]>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub polygon: Option<Vec<[f64; 2]>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub text: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub attributes: Option<Map<String, Value>>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SessionInfo {
    pub session_id: String,
    pub split: String,
    pub item_count: usize,
    pub review_counts: BTreeMap<String, usize>,
    pub source_format: String,
    pub metadata: Map<String, Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct QueueEntry {
    pub session_id: String,
    pub item_id: String,
    pub split: String,
    pub review: String,
    pub frame_state: String,
    pub annotation_count: usize,
    pub source_format: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ItemDetail {
    pub session_id: String,
    pub item_id: String,
    pub split: String,
    pub review: String,
    pub frame_state: String,
    pub revision: String,
    pub annotations: Vec<Annotation>,
    pub available_offsets: Vec<i32>,
    pub source_format: String,
    pub metadata: Map<String, Value>,
}

pub fn reject_blind_path(path: &Path, schema: &DatasetSchema) -> Result<(), String> {
    for comp in path.components() {
        if let Component::Normal(part) = comp {
            let s = part.to_string_lossy();
            if schema.is_blind_split(&s) {
                return Err(format!(
                    "Access to blind split '{}' is blocked by policy.",
                    s
                ));
            }
        }
    }
    Ok(())
}

fn reject_blind_split_value(split: &str, schema: &DatasetSchema, context: &str) -> Result<(), String> {
    if schema.is_blind_split(split) {
        return Err(format!(
            "Access to blind split '{split}' in {context} is blocked by policy."
        ));
    }
    Ok(())
}

fn read_json_object(path: &Path) -> Result<Map<String, Value>, String> {
    let raw = fs::read_to_string(path)
        .map_err(|e| format!("Failed reading {}: {e}", path.display()))?;
    let val: Value = serde_json::from_str(&raw)
        .map_err(|e| format!("Invalid JSON in {}: {e}", path.display()))?;
    val.as_object()
        .cloned()
        .ok_or_else(|| format!("Expected JSON object in {}", path.display()))
}

fn write_json_atomic(path: &Path, value: &Value) -> Result<(), String> {
    let parent = path
        .parent()
        .ok_or_else(|| format!("Missing parent directory for {}", path.display()))?;
    let name = path
        .file_name()
        .and_then(|n| n.to_str())
        .ok_or_else(|| "Invalid file name".to_string())?;
    let tmp = parent.join(format!(".{name}.{}.tmp", std::process::id()));
    let bytes = serde_json::to_vec_pretty(value)
        .map_err(|e| format!("Failed serializing JSON: {e}"))?;
    fs::write(&tmp, bytes).map_err(|e| format!("Failed writing temp file: {e}"))?;
    if let Err(e) = fs::rename(&tmp, path) {
        let _ = fs::remove_file(&tmp);
        return Err(format!("Failed replacing {}: {e}", path.display()));
    }
    Ok(())
}

fn find_session_dirs(dataset_dir: &Path, schema: &DatasetSchema) -> Result<Vec<(String, PathBuf)>, String> {
    reject_blind_path(dataset_dir, schema)?;
    if !dataset_dir.is_dir() {
        return Err(format!(
            "Dataset directory does not exist: {}",
            dataset_dir.display()
        ));
    }
    let mut dirs = Vec::new();
    // Single session dir directly
    if dataset_dir.join("labels.json").is_file() {
        let id = dataset_dir
            .file_name()
            .and_then(|n| n.to_str())
            .unwrap_or("session")
            .to_string();
        dirs.push((id, dataset_dir.to_path_buf()));
        return Ok(dirs);
    }
    // Check direct child dirs and <dataset_dir>/sessions/*
    let candidate_roots = [dataset_dir.to_path_buf(), dataset_dir.join("sessions")];
    let mut seen = HashSet::new();
    for root in candidate_roots {
        if !root.is_dir() {
            continue;
        }
        let Ok(entries) = fs::read_dir(&root) else {
            continue;
        };
        for entry in entries.flatten() {
            let p = entry.path();
            if !p.is_dir() || !p.join("labels.json").is_file() {
                continue;
            }
            let name = entry.file_name().to_string_lossy().into_owned();
            if schema.is_blind_split(&name) {
                continue;
            }
            let canon = fs::canonicalize(&p).unwrap_or_else(|_| p.clone());
            if seen.insert(canon) {
                dirs.push((name, p));
            }
        }
    }
    dirs.sort_by(|a, b| a.0.cmp(&b.0));
    Ok(dirs)
}

fn resolve_session_dir(
    dataset_dir: &Path,
    session_id: &str,
    schema: &DatasetSchema,
) -> Result<PathBuf, String> {
    if !is_safe_id(session_id) {
        return Err(format!("Invalid sessionId '{session_id}'"));
    }
    reject_blind_path(dataset_dir, schema)?;
    reject_blind_split_value(session_id, schema, "sessionId")?;
    let dirs = find_session_dirs(dataset_dir, schema)?;
    dirs.into_iter()
        .find(|(id, _)| id == session_id)
        .map(|(_, p)| p)
        .ok_or_else(|| format!("Session '{session_id}' not found in dataset."))
}

fn session_source_format(dir: &Path) -> &'static str {
    if dir.join("frames.npz").is_file() {
        "npz"
    } else {
        "images"
    }
}

pub fn sha256_hex(bytes: &[u8]) -> String {
    hex::encode(Sha256::digest(bytes))
}

fn item_revision(raw_item: &Value) -> String {
    let bytes = serde_json::to_vec(raw_item).unwrap_or_default();
    sha256_hex(&bytes)
}

fn normalize_review(raw: Option<&str>) -> String {
    match raw.unwrap_or("none").trim().to_ascii_lowercase().as_str() {
        "" | "none" | "unreviewed" => "none".to_string(),
        "auto" | "assistant" | "predicted" => raw.unwrap_or("auto").trim().to_ascii_lowercase(),
        "human" | "approved" => raw.unwrap_or("human").trim().to_ascii_lowercase(),
        "person" => "human".to_string(),
        other => other.to_string(),
    }
}

/// The word to write into labels.json. ball_data.py knows only person, assistant and none.
fn stored_review(review: &str, is_ball: bool) -> Result<String, String> {
    let word = review.trim().to_ascii_lowercase();
    Ok(match word.as_str() {
        "human" | "approved" if is_ball => "person".into(),
        "auto" | "assistant" | "predicted" if is_ball => "assistant".into(),
        "human" | "approved" | "auto" | "assistant" | "predicted" => word,
        "" | "none" | "unreviewed" => "none".into(),
        _ => return Err(format!("Unknown review '{review}'. Use approved, auto or none.")),
    })
}

pub fn is_human_review(review: &str) -> bool {
    matches!(review, "human" | "approved")
}

fn is_empty_state(frame_state: &str) -> bool {
    let lower = frame_state.trim().to_ascii_lowercase();
    lower == "empty" || lower == "none"
}

fn matches_filter(review: &str, frame_state: &str, filter: &str) -> bool {
    match filter.trim().to_ascii_lowercase().as_str() {
        "" | "all" => true,
        "unreviewed" => !is_human_review(review),
        "none" => review == "none",
        "auto" | "assistant" => matches!(review, "auto" | "assistant" | "predicted"),
        "human" | "approved" => is_human_review(review),
        "empty" => is_empty_state(frame_state),
        other => review.eq_ignore_ascii_case(other) || frame_state.eq_ignore_ascii_case(other),
    }
}

fn ball_frame_id(frame: &Value) -> String {
    match frame.get("i") {
        Some(Value::Number(n)) => n.to_string(),
        Some(Value::String(s)) => s.clone(),
        _ => String::new(),
    }
}

fn generic_item_id(item: &Value) -> String {
    match item.get("id") {
        Some(Value::String(s)) => s.clone(),
        Some(Value::Number(n)) => n.to_string(),
        _ => String::new(),
    }
}

fn ball_frame_to_annotations(frame: &Value) -> Vec<Annotation> {
    let mut out = Vec::new();
    if let Some(balls) = frame.get("balls").and_then(|v| v.as_array()) {
        for b in balls {
            if let Some(arr) = b.as_array()
                && arr.len() == 4
            {
                let box_norm = [
                    arr[0].as_f64().unwrap_or(0.0),
                    arr[1].as_f64().unwrap_or(0.0),
                    arr[2].as_f64().unwrap_or(0.0),
                    arr[3].as_f64().unwrap_or(0.0),
                ];
                out.push(Annotation {
                    class_id: "ball".to_string(),
                    primitive: "box".to_string(),
                    box_norm: Some(box_norm),
                    circle: None,
                    polygon: None,
                    text: None,
                    confidence: None,
                    attributes: None,
                });
            }
        }
    }
    if let Some(rim) = frame.get("rim").and_then(|v| v.as_array())
        && rim.len() == 4
    {
        let box_norm = [
            rim[0].as_f64().unwrap_or(0.0),
            rim[1].as_f64().unwrap_or(0.0),
            rim[2].as_f64().unwrap_or(0.0),
            rim[3].as_f64().unwrap_or(0.0),
        ];
        out.push(Annotation {
            class_id: "rim".to_string(),
            primitive: "box".to_string(),
            box_norm: Some(box_norm),
            circle: None,
            polygon: None,
            text: None,
            confidence: None,
            attributes: None,
        });
    }
    out
}

fn apply_annotations_to_ball_frame(
    frame: &mut Map<String, Value>,
    annotations: &[Annotation],
    frame_state: Option<&str>,
) -> Result<(), String> {
    let mut balls = Vec::new();
    let mut rim_val: Value = Value::Null;
    for ann in annotations {
        validate_annotation_bounds(ann)?;
        match ann.class_id.as_str() {
            "ball" => {
                if let Some(b) = ann.box_norm {
                    balls.push(json!([round6(b[0]), round6(b[1]), round6(b[2]), round6(b[3])]));
                }
            }
            "rim" => {
                if let Some(b) = ann.box_norm {
                    rim_val = json!([round6(b[0]), round6(b[1]), round6(b[2]), round6(b[3])]);
                }
            }
            other => {
                return Err(format!(
                    "Unsupported class '{other}' for ball-labels-v1 storage adapter."
                ));
            }
        }
    }
    let state = frame_state
        .or_else(|| frame.get("state").and_then(|v| v.as_str()))
        .unwrap_or("")
        .to_string();
    // ball_data.py refuses the whole session when these two disagree.
    if matches!(state.as_str(), "visible" | "occluded") == balls.is_empty() {
        return Err(if balls.is_empty() {
            format!("Draw a box around the ball, or choose a state other than '{state}'.")
        } else {
            "Choose Visible or Occluded for a picture with a ball, or remove its box.".into()
        });
    }
    // The boxes in the pictures before belong to these boxes, in this order.
    if !same_boxes(frame.get("balls"), &balls) {
        frame.remove("earlierBalls");
    }
    frame.insert("balls".to_string(), Value::Array(balls));
    frame.insert("rim".to_string(), rim_val);
    frame.insert("state".to_string(), Value::String(state));
    Ok(())
}

fn same_boxes(saved: Option<&Value>, boxes: &[Value]) -> bool {
    let saved = saved.and_then(Value::as_array).map(Vec::as_slice).unwrap_or_default();
    let close = |a: &Value, b: &Value| (a.as_f64().unwrap_or(-1.0) - b.as_f64().unwrap_or(-2.0)).abs() < 2e-6;
    saved.len() == boxes.len()
        && saved.iter().zip(boxes).all(|(a, b)| match (a.as_array(), b.as_array()) {
            (Some(a), Some(b)) => a.len() == b.len() && a.iter().zip(b).all(|(a, b)| close(a, b)),
            _ => false,
        })
}

fn round6(v: f64) -> f64 {
    (v * 1_000_000.0).round() / 1_000_000.0
}

fn validate_annotation_bounds(ann: &Annotation) -> Result<(), String> {
    let valid_coord = |v: f64| v.is_finite() && (0.0..=1.0).contains(&v);
    match ann.primitive.as_str() {
        "box" | "text-region" => {
            let b = ann
                .box_norm
                .ok_or_else(|| format!("Annotation '{}' requires boxNorm [x,y,w,h]", ann.class_id))?;
            let inside = b[0] + b[2] <= 1.0 + 1e-6 && b[1] + b[3] <= 1.0 + 1e-6;
            if !b.iter().all(|&v| valid_coord(v)) || b[2] <= 0.0 || b[3] <= 0.0 || !inside {
                return Err(format!(
                    "Invalid normalized boxNorm {:?} for '{}'",
                    b, ann.class_id
                ));
            }
        }
        "circle" => {
            let c = ann
                .circle
                .ok_or_else(|| format!("Annotation '{}' requires circle [cx,cy,r]", ann.class_id))?;
            if !c.iter().all(|&v| valid_coord(v)) || c[2] <= 0.0 {
                return Err(format!(
                    "Invalid normalized circle {:?} for '{}'",
                    c, ann.class_id
                ));
            }
        }
        "polygon" => {
            let pts = ann
                .polygon
                .as_ref()
                .ok_or_else(|| format!("Annotation '{}' requires polygon points", ann.class_id))?;
            if pts.len() < 3 || !pts.iter().all(|p| valid_coord(p[0]) && valid_coord(p[1])) {
                return Err(format!("Invalid polygon for '{}'", ann.class_id));
            }
        }
        "frame-tag" => {}
        other => return Err(format!("Unsupported annotation primitive '{other}'")),
    }
    Ok(())
}

fn load_session_metadata(dir: &Path, schema: &DatasetSchema) -> Map<String, Value> {
    let session_path = dir.join("session.json");
    let Ok(obj) = read_json_object(&session_path) else {
        return Map::new();
    };
    let mut meta = Map::new();
    for field in &schema.session_fields {
        if let Some(v) = obj.get(&field.id) {
            meta.insert(field.id.clone(), v.clone());
        }
    }
    meta
}

fn resolve_item_image_path(
    session_dir: &Path,
    item_id: &str,
    explicit_image: Option<&str>,
    offset: i32,
) -> Result<Option<PathBuf>, String> {
    if !is_safe_id(item_id) {
        return Err(format!("Invalid itemId '{item_id}'"));
    }
    let canon_dir = fs::canonicalize(session_dir)
        .map_err(|e| format!("Failed resolving session directory: {e}"))?;

    let mut candidates: Vec<PathBuf> = Vec::new();
    if offset == 0
        && let Some(rel) = explicit_image
    {
        validate_relative_path(rel)?;
        candidates.push(session_dir.join(rel));
    }

    let padded = item_id
        .parse::<u64>()
        .map(|n| format!("{n:06}"))
        .unwrap_or_else(|_| item_id.to_string());
    let suffixes: Vec<String> = match offset {
        0 => vec![padded.clone(), item_id.to_string()],
        n if n < 0 => {
            let k = n.unsigned_abs();
            vec![
                format!("{padded}_prev{k}"),
                format!("{item_id}_prev{k}"),
                format!("{padded}-{k}"),
            ]
        }
        n => vec![format!("{padded}_next{n}"), format!("{item_id}_next{n}")],
    };
    let subdirs = ["", "frames", "images"];
    let exts = ["jpg", "jpeg", "png", "webp"];
    for sub in subdirs {
        let base = if sub.is_empty() {
            session_dir.to_path_buf()
        } else {
            session_dir.join(sub)
        };
        for stem in &suffixes {
            for ext in exts {
                candidates.push(base.join(format!("{stem}.{ext}")));
            }
        }
    }

    for candidate in candidates {
        if !candidate.is_file() {
            continue;
        }
        let canon = fs::canonicalize(&candidate)
            .map_err(|e| format!("Failed resolving image path: {e}"))?;
        if !canon.starts_with(&canon_dir) {
            return Err("Image path escapes session directory.".into());
        }
        return Ok(Some(canon));
    }
    Ok(None)
}

fn available_offsets_for_item(
    session_dir: &Path,
    item_id: &str,
    explicit_image: Option<&str>,
    schema: &DatasetSchema,
) -> Vec<i32> {
    let npz_path = session_dir.join("frames.npz");
    if npz_path.is_file() {
        if let Ok(found) = npz::available_npz_offsets(&npz_path, item_id) {
            return schema
                .temporal
                .neighbor_offsets
                .iter()
                .copied()
                .filter(|off| found.contains(off))
                .collect();
        }
    }
    let mut offsets = Vec::new();
    for &off in &schema.temporal.neighbor_offsets {
        if resolve_item_image_path(session_dir, item_id, explicit_image, off)
            .ok()
            .flatten()
            .is_some()
        {
            offsets.push(off);
        }
    }
    offsets
}

pub fn list_sessions(dataset_dir: &Path, schema: &DatasetSchema) -> Result<Vec<SessionInfo>, String> {
    let dirs = find_session_dirs(dataset_dir, schema)?;
    let mut sessions = Vec::new();
    for (id, dir) in dirs {
        let labels = read_json_object(&dir.join("labels.json"))?;
        let split = labels
            .get("split")
            .and_then(|v| v.as_str())
            .unwrap_or("train")
            .to_string();
        if schema.is_blind_split(&split) {
            continue;
        }
        let items_key = if schema.storage.format == "ball-labels-v1" {
            "frames"
        } else {
            "items"
        };
        let items = labels
            .get(items_key)
            .and_then(|v| v.as_array())
            .cloned()
            .unwrap_or_default();
        let mut review_counts: BTreeMap<String, usize> = BTreeMap::new();
        for item in &items {
            let rev = normalize_review(item.get("review").and_then(|v| v.as_str()));
            *review_counts.entry(rev).or_insert(0) += 1;
        }
        sessions.push(SessionInfo {
            session_id: id,
            split,
            item_count: items.len(),
            review_counts,
            source_format: session_source_format(&dir).to_string(),
            metadata: load_session_metadata(&dir, schema),
        });
    }
    Ok(sessions)
}

pub fn summary(dataset_dir: &Path, schema: &DatasetSchema) -> Result<Value, String> {
    let dirs = find_session_dirs(dataset_dir, schema)?;
    let mut by_split: BTreeMap<String, usize> = BTreeMap::new();
    let mut by_review: BTreeMap<String, usize> = BTreeMap::new();
    let mut by_state: BTreeMap<String, usize> = BTreeMap::new();
    let mut by_class: BTreeMap<String, usize> = BTreeMap::new();
    let mut session_count = 0usize;
    let mut total_items = 0usize;
    let mut empty_items = 0usize;

    for (_id, dir) in dirs {
        let labels = read_json_object(&dir.join("labels.json"))?;
        let split = labels
            .get("split")
            .and_then(|v| v.as_str())
            .unwrap_or("train")
            .to_string();
        if schema.is_blind_split(&split) {
            continue;
        }
        session_count += 1;
        let is_ball = schema.storage.format == "ball-labels-v1";
        let items = labels
            .get(if is_ball { "frames" } else { "items" })
            .and_then(|v| v.as_array())
            .cloned()
            .unwrap_or_default();
        *by_split.entry(split).or_insert(0) += items.len();
        total_items += items.len();
        for item in &items {
            let rev = normalize_review(item.get("review").and_then(|v| v.as_str()));
            *by_review.entry(rev).or_insert(0) += 1;
            let state = item
                .get("state")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .to_string();
            if !state.is_empty() {
                *by_state.entry(state.clone()).or_insert(0) += 1;
            }
            if is_empty_state(&state) {
                empty_items += 1;
            }
            let anns = if is_ball {
                ball_frame_to_annotations(item)
            } else {
                serde_json::from_value(item.get("annotations").cloned().unwrap_or(json!([])))
                    .unwrap_or_default()
            };
            for ann in anns {
                *by_class.entry(ann.class_id).or_insert(0) += 1;
            }
        }
    }

    let empty_pct = if total_items > 0 {
        ((empty_items as f64 / total_items as f64) * 1000.0).round() / 10.0
    } else {
        0.0
    };

    Ok(json!({
        "schemaId": schema.id,
        "format": schema.storage.format,
        "datasetDir": dataset_dir.to_string_lossy(),
        "sessionCount": session_count,
        "totalItems": total_items,
        "emptyItems": empty_items,
        "emptyPercent": empty_pct,
        "bySplit": by_split,
        "byReview": by_review,
        "byState": by_state,
        "byClass": by_class,
        "blindTestExcluded": true
    }))
}

pub fn get_queue(
    dataset_dir: &Path,
    schema: &DatasetSchema,
    session_id: Option<&str>,
    filter: &str,
    offset: usize,
    limit: usize,
) -> Result<Value, String> {
    let dirs = match session_id {
        Some(sid) if !sid.trim().is_empty() => {
            vec![(sid.to_string(), resolve_session_dir(dataset_dir, sid, schema)?)]
        }
        _ => find_session_dirs(dataset_dir, schema)?,
    };

    let mut matched = Vec::new();
    let is_ball = schema.storage.format == "ball-labels-v1";
    for (sid, dir) in dirs {
        let labels = read_json_object(&dir.join("labels.json"))?;
        let split = labels
            .get("split")
            .and_then(|v| v.as_str())
            .unwrap_or("train")
            .to_string();
        if schema.is_blind_split(&split) {
            continue;
        }
        let src = session_source_format(&dir).to_string();
        let items = labels
            .get(if is_ball { "frames" } else { "items" })
            .and_then(|v| v.as_array())
            .cloned()
            .unwrap_or_default();
        for item in &items {
            let item_id = if is_ball {
                ball_frame_id(item)
            } else {
                generic_item_id(item)
            };
            let review = normalize_review(item.get("review").and_then(|v| v.as_str()));
            let state = item
                .get("state")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .to_string();
            if !matches_filter(&review, &state, filter) {
                continue;
            }
            let ann_count = if is_ball {
                ball_frame_to_annotations(item).len()
            } else {
                item.get("annotations")
                    .and_then(|v| v.as_array())
                    .map(|a| a.len())
                    .unwrap_or(0)
            };
            matched.push(QueueEntry {
                session_id: sid.clone(),
                item_id,
                split: split.clone(),
                review,
                frame_state: state,
                annotation_count: ann_count,
                source_format: src.clone(),
            });
        }
    }

    let total = matched.len();
    let page: Vec<QueueEntry> = matched
        .into_iter()
        .skip(offset)
        .take(limit.clamp(1, 500))
        .collect();

    Ok(json!({
        "filter": filter,
        "total": total,
        "offset": offset,
        "limit": limit.clamp(1, 500),
        "items": page
    }))
}

pub fn get_item(
    dataset_dir: &Path,
    schema: &DatasetSchema,
    session_id: &str,
    item_id: &str,
) -> Result<ItemDetail, String> {
    let dir = resolve_session_dir(dataset_dir, session_id, schema)?;
    let labels = read_json_object(&dir.join("labels.json"))?;
    let split = labels
        .get("split")
        .and_then(|v| v.as_str())
        .unwrap_or("train")
        .to_string();
    reject_blind_split_value(&split, schema, "labels.json")?;
    let is_ball = schema.storage.format == "ball-labels-v1";
    let items = labels
        .get(if is_ball { "frames" } else { "items" })
        .and_then(|v| v.as_array())
        .ok_or_else(|| "Missing items/frames array in labels.json".to_string())?;
    let item = items
        .iter()
        .find(|it| {
            let id = if is_ball {
                ball_frame_id(it)
            } else {
                generic_item_id(it)
            };
            id == item_id
        })
        .ok_or_else(|| format!("Item '{item_id}' not found in session '{session_id}'."))?;

    let explicit_image = item.get("image").and_then(|v| v.as_str());
    let annotations = if is_ball {
        ball_frame_to_annotations(item)
    } else {
        serde_json::from_value(item.get("annotations").cloned().unwrap_or(json!([])))
            .map_err(|e| format!("Invalid annotations array: {e}"))?
    };

    Ok(ItemDetail {
        session_id: session_id.to_string(),
        item_id: item_id.to_string(),
        split,
        review: normalize_review(item.get("review").and_then(|v| v.as_str())),
        frame_state: item
            .get("state")
            .and_then(|v| v.as_str())
            .unwrap_or("")
            .to_string(),
        revision: item_revision(item),
        annotations,
        available_offsets: available_offsets_for_item(&dir, item_id, explicit_image, schema),
        source_format: session_source_format(&dir).to_string(),
        metadata: load_session_metadata(&dir, schema),
    })
}

pub fn get_image(
    dataset_dir: &Path,
    schema: &DatasetSchema,
    session_id: &str,
    item_id: &str,
    offset: i32,
) -> Result<Value, String> {
    let dir = resolve_session_dir(dataset_dir, session_id, schema)?;
    let labels = read_json_object(&dir.join("labels.json"))?;
    let split = labels
        .get("split")
        .and_then(|v| v.as_str())
        .unwrap_or("train");
    reject_blind_split_value(split, schema, "labels.json")?;
    let is_ball = schema.storage.format == "ball-labels-v1";
    let explicit_image = labels
        .get(if is_ball { "frames" } else { "items" })
        .and_then(|v| v.as_array())
        .and_then(|items| {
            items.iter().find(|it| {
                let id = if is_ball {
                    ball_frame_id(it)
                } else {
                    generic_item_id(it)
                };
                id == item_id
            })
        })
        .and_then(|it| it.get("image").and_then(|v| v.as_str()));

    let Some(img_path) = resolve_item_image_path(&dir, item_id, explicit_image, offset)? else {
        let npz_path = dir.join("frames.npz");
        if npz_path.is_file() {
            let (jpeg, width, height) = npz::extract_npz_frame_jpeg(&npz_path, item_id, offset)?;
            let encoded = base64::engine::general_purpose::STANDARD.encode(&jpeg);
            return Ok(json!({
                "available": true,
                "sourceFormat": "npz",
                "offset": offset,
                "width": width,
                "height": height,
                "mimeType": "image/jpeg",
                "bytes": jpeg.len(),
                "dataUrl": format!("data:image/jpeg;base64,{encoded}")
            }));
        }
        return Ok(json!({
            "available": false,
            "sourceFormat": session_source_format(&dir),
            "message": "No image file found for this item/offset."
        }));
    };

    let bytes = fs::read(&img_path)
        .map_err(|e| format!("Failed reading image {}: {e}", img_path.display()))?;
    if bytes.len() > 20 * 1024 * 1024 {
        return Err("Image exceeds 20 MB safety limit.".into());
    }
    let ext = img_path
        .extension()
        .and_then(|e| e.to_str())
        .unwrap_or("jpg")
        .to_ascii_lowercase();
    let mime = match ext.as_str() {
        "png" => "image/png",
        "webp" => "image/webp",
        _ => "image/jpeg",
    };
    let encoded = base64::engine::general_purpose::STANDARD.encode(&bytes);
    Ok(json!({
        "available": true,
        "sourceFormat": "images",
        "offset": offset,
        "mimeType": mime,
        "bytes": bytes.len(),
        "dataUrl": format!("data:{mime};base64,{encoded}")
    }))
}

pub fn propose_labels(
    dataset_dir: &Path,
    schema: &DatasetSchema,
    session_id: &str,
    item_id: &str,
    annotations: &[Annotation],
    frame_state: Option<&str>,
    overwrite_human: bool,
) -> Result<ItemDetail, String> {
    update_item_internal(
        dataset_dir,
        schema,
        session_id,
        item_id,
        None,
        "auto",
        frame_state,
        annotations,
        !overwrite_human,
    )
}

#[allow(clippy::too_many_arguments)]
pub fn save_review(
    dataset_dir: &Path,
    schema: &DatasetSchema,
    session_id: &str,
    item_id: &str,
    expected_revision: Option<&str>,
    review: &str,
    frame_state: Option<&str>,
    annotations: &[Annotation],
    protect_human: bool,
) -> Result<ItemDetail, String> {
    update_item_internal(
        dataset_dir,
        schema,
        session_id,
        item_id,
        expected_revision,
        review,
        frame_state,
        annotations,
        protect_human,
    )
}

#[allow(clippy::too_many_arguments)]
fn update_item_internal(
    dataset_dir: &Path,
    schema: &DatasetSchema,
    session_id: &str,
    item_id: &str,
    expected_revision: Option<&str>,
    review: &str,
    frame_state: Option<&str>,
    annotations: &[Annotation],
    protect_human: bool,
) -> Result<ItemDetail, String> {
    for ann in annotations {
        if let Some(def) = schema.class_def(&ann.class_id) {
            if def.primitive != ann.primitive {
                return Err(format!(
                    "Class '{}' expects primitive '{}', got '{}'.",
                    def.id, def.primitive, ann.primitive
                ));
            }
        } else {
            return Err(format!(
                "Unknown class '{}' for schema '{}'.",
                ann.class_id, schema.id
            ));
        }
        validate_annotation_bounds(ann)?;
    }
    for class in &schema.classes {
        let count = annotations.iter().filter(|a| a.class_id == class.id).count();
        if let Some(max) = class.max_per_item
            && count > max
        {
            return Err(format!("At most {max} '{}' per item, got {count}.", class.label));
        }
    }
    if let Some(state) = frame_state
        && !schema.frame_states.is_empty()
        && !schema.frame_states.iter().any(|s| s.id == state)
    {
        return Err(format!("Unknown frame state '{state}' for schema '{}'.", schema.id));
    }
    let is_ball = schema.storage.format == "ball-labels-v1";
    let review = stored_review(review, is_ball)?;

    let dir = resolve_session_dir(dataset_dir, session_id, schema)?;
    let labels_path = dir.join("labels.json");
    let mut labels = read_json_object(&labels_path)?;
    let split = labels
        .get("split")
        .and_then(|v| v.as_str())
        .unwrap_or("train")
        .to_string();
    reject_blind_split_value(&split, schema, "labels.json")?;

    let key = if is_ball { "frames" } else { "items" };
    let items = labels
        .get_mut(key)
        .and_then(|v| v.as_array_mut())
        .ok_or_else(|| format!("Missing '{key}' array in labels.json"))?;

    let target = items
        .iter_mut()
        .find(|it| {
            let id = if is_ball {
                ball_frame_id(it)
            } else {
                generic_item_id(it)
            };
            id == item_id
        })
        .ok_or_else(|| format!("Item '{item_id}' not found in session '{session_id}'."))?;

    let cur_rev = item_revision(target);
    if let Some(exp) = expected_revision
        && !exp.is_empty()
        && !exp.eq_ignore_ascii_case(&cur_rev)
    {
        return Err(format!(
            "Revision conflict for '{session_id}/{item_id}': expected {exp}, current {cur_rev}."
        ));
    }

    let cur_review = normalize_review(target.get("review").and_then(|v| v.as_str()));
    if protect_human && is_human_review(&cur_review) {
        return Err(format!(
            "Refusing to overwrite human-reviewed item '{session_id}/{item_id}' (review='{cur_review}')."
        ));
    }

    let obj = target
        .as_object_mut()
        .ok_or_else(|| "Item entry must be a JSON object.".to_string())?;
    if is_ball {
        apply_annotations_to_ball_frame(obj, annotations, frame_state)?;
        // A person who approves the picture has also looked for the rim. Label-Ball.py does the same.
        if review == "person" {
            obj.insert("rimChecked".to_string(), Value::Bool(true));
        }
    } else {
        obj.insert(
            "annotations".to_string(),
            serde_json::to_value(annotations).map_err(|e| format!("Failed serializing annotations: {e}"))?,
        );
        if let Some(state) = frame_state {
            obj.insert("state".to_string(), Value::String(state.to_string()));
        }
    }
    obj.insert("review".to_string(), Value::String(review));

    write_json_atomic(&labels_path, &Value::Object(labels))?;
    get_item(dataset_dir, schema, session_id, item_id)
}

pub fn update_session_meta(
    dataset_dir: &Path,
    schema: &DatasetSchema,
    session_id: &str,
    fields: &Map<String, Value>,
) -> Result<Value, String> {
    let dir = resolve_session_dir(dataset_dir, session_id, schema)?;
    let session_path = dir.join("session.json");
    let mut session = if session_path.is_file() {
        read_json_object(&session_path)?
    } else {
        json!({ "schemaVersion": 1, "sessionId": session_id })
            .as_object()
            .cloned()
            .unwrap()
    };

    for (k, v) in fields {
        let def = schema
            .session_fields
            .iter()
            .find(|f| f.id == *k)
            .ok_or_else(|| format!("Unknown session field '{k}' for schema '{}'.", schema.id))?;
        match def.kind.as_str() {
            "enum" => {
                let s = v
                    .as_str()
                    .ok_or_else(|| format!("Field '{k}' must be a string."))?;
                if !s.is_empty() && !def.options.iter().any(|o| o == s) {
                    return Err(format!(
                        "Value '{s}' is not valid for enum field '{k}'."
                    ));
                }
            }
            "text" => {
                if !v.is_string() {
                    return Err(format!("Field '{k}' must be a string."));
                }
            }
            "boolean" => {
                if !v.is_boolean() {
                    return Err(format!("Field '{k}' must be a boolean."));
                }
            }
            _ => {}
        }
        session.insert(k.clone(), v.clone());
    }

    write_json_atomic(&session_path, &Value::Object(session))?;
    Ok(json!({
        "sessionId": session_id,
        "metadata": load_session_metadata(&dir, schema)
    }))
}

pub fn audit(dataset_dir: &Path, schema: &DatasetSchema) -> Result<Value, String> {
    let dirs = find_session_dirs(dataset_dir, schema)?;
    let held_out_hashes = load_held_out_hashes(dataset_dir);
    let mut hash_to_splits: HashMap<String, HashSet<String>> = HashMap::new();
    let mut issues: Vec<String> = Vec::new();
    let mut warnings: Vec<String> = Vec::new();
    let mut total_items = 0usize;
    let mut unreviewed_items = 0usize;
    let mut missing_images = 0usize;
    let mut bad_coords = 0usize;
    let mut held_out_overlaps = 0usize;
    let mut split_counts: BTreeMap<String, usize> = BTreeMap::new();

    let is_ball = schema.storage.format == "ball-labels-v1";
    for (sid, dir) in dirs {
        let labels = read_json_object(&dir.join("labels.json"))?;
        let split = labels
            .get("split")
            .and_then(|v| v.as_str())
            .unwrap_or("train")
            .to_string();
        if schema.is_blind_split(&split) {
            continue;
        }
        let session_obj = read_json_object(&dir.join("session.json")).ok();
        if let Some(so) = &session_obj
            && let Some(hashes) = so.get("imageSha256").and_then(|v| v.as_object())
        {
            for (_k, hv) in hashes {
                if let Some(h) = hv.as_str() {
                    let h = h.to_ascii_lowercase();
                    if held_out_hashes.contains(&h) {
                        held_out_overlaps += 1;
                        issues.push(format!("Held-out hash overlap in session '{sid}' ({h})"));
                    }
                    hash_to_splits.entry(h).or_default().insert(split.clone());
                }
            }
        }
        let has_npz = dir.join("frames.npz").is_file();
        let items = labels
            .get(if is_ball { "frames" } else { "items" })
            .and_then(|v| v.as_array())
            .cloned()
            .unwrap_or_default();
        *split_counts.entry(split.clone()).or_insert(0) += items.len();
        total_items += items.len();

        for item in &items {
            let item_id = if is_ball {
                ball_frame_id(item)
            } else {
                generic_item_id(item)
            };
            let review = normalize_review(item.get("review").and_then(|v| v.as_str()));
            if !is_human_review(&review) {
                unreviewed_items += 1;
            }
            let explicit_image = item.get("image").and_then(|v| v.as_str());
            if !has_npz {
                match resolve_item_image_path(&dir, &item_id, explicit_image, 0) {
                    Ok(Some(img_path)) => {
                        if let Ok(bytes) = fs::read(&img_path) {
                            let h = sha256_hex(&bytes);
                            if held_out_hashes.contains(&h) {
                                held_out_overlaps += 1;
                                issues.push(format!(
                                    "Held-out image hash overlap in '{sid}/{item_id}'"
                                ));
                            }
                            hash_to_splits.entry(h).or_default().insert(split.clone());
                        }
                    }
                    Ok(None) => {
                        missing_images += 1;
                        warnings.push(format!("Missing image file for '{sid}/{item_id}'"));
                    }
                    Err(e) => {
                        missing_images += 1;
                        issues.push(format!("Invalid image path for '{sid}/{item_id}': {e}"));
                    }
                }
            }
            let anns: Vec<Annotation> = if is_ball {
                ball_frame_to_annotations(item)
            } else {
                serde_json::from_value(item.get("annotations").cloned().unwrap_or(json!([])))
                    .unwrap_or_default()
            };
            for ann in &anns {
                if let Err(e) = validate_annotation_bounds(ann) {
                    bad_coords += 1;
                    issues.push(format!("{sid}/{item_id}: {e}"));
                }
            }
        }
    }

    let mut cross_split_duplicates = 0usize;
    for (h, splits) in hash_to_splits {
        if splits.len() > 1 {
            cross_split_duplicates += 1;
            issues.push(format!(
                "Duplicate image hash across splits {:?}: {}",
                splits,
                &h[..h.len().min(12)]
            ));
        }
    }

    let passed = issues.is_empty();
    Ok(json!({
        "passed": passed,
        "schemaId": schema.id,
        "datasetDir": dataset_dir.to_string_lossy(),
        "totalItems": total_items,
        "splitCounts": split_counts,
        "unreviewedItems": unreviewed_items,
        "missingImages": missing_images,
        "badCoordinates": bad_coords,
        "crossSplitDuplicates": cross_split_duplicates,
        "heldOutOverlaps": held_out_overlaps,
        "issues": issues,
        "warnings": warnings
    }))
}

fn load_held_out_hashes(dataset_dir: &Path) -> HashSet<String> {
    let mut hashes = HashSet::new();
    for path in [
        dataset_dir.join("held-out.json"),
        dataset_dir.join("sessions").join("held-out.json"),
    ] {
        if !path.is_file() {
            continue;
        }
        let Ok(obj) = read_json_object(&path) else {
            continue;
        };
        if let Some(arr) = obj.get("imageSha256").and_then(|v| v.as_array()) {
            for v in arr {
                if let Some(s) = v.as_str() {
                    hashes.insert(s.to_ascii_lowercase());
                }
            }
        }
        if let Some(arr) = obj.get("hashes").and_then(|v| v.as_array()) {
            for v in arr {
                if let Some(s) = v.as_str() {
                    hashes.insert(s.to_ascii_lowercase());
                }
            }
        }
    }
    hashes
}
