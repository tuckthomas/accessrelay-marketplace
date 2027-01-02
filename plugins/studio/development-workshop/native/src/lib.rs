//! Dataset review for Studio's Development Workshop and for agents over MCP.
//! The add-on loads this library. The ar-dataset-studio program serves agents and the command line.

mod library;
pub mod mcp;
mod npz;
mod schema;
mod store;

use mcp::{McpHandler, ResourceDef, ToolDef};
use serde_json::{Map, Value, json};
use std::env;
use std::path::{Path, PathBuf};

pub struct DatasetServer {
    pub marketplace_root: PathBuf,
    pub default_dataset: Option<PathBuf>,
}

impl DatasetServer {
    fn resolve_dataset(&self, args: &Value) -> Result<PathBuf, String> {
        if let Some(raw) = args.get("datasetDir").and_then(|v| v.as_str())
            && !raw.trim().is_empty()
        {
            return Ok(PathBuf::from(raw.trim()));
        }
        self.default_dataset
            .clone()
            .ok_or_else(|| "Provide 'datasetDir' or start server with --default-dataset.".into())
    }

    fn resolve_schema(&self, args: &Value) -> Result<schema::DatasetSchema, String> {
        let id = args
            .get("schemaId")
            .and_then(|v| v.as_str())
            .filter(|s| !s.trim().is_empty())
            .ok_or_else(|| "Missing required parameter 'schemaId'.".to_string())?;
        schema::find_schema(&self.marketplace_root, id.trim())
    }

    pub fn dispatch(&self, op: &str, args: &Value) -> Result<Value, String> {
        match op {
            "schemas" | "dataset_list_schemas" => {
                let schemas = schema::discover_schemas(&self.marketplace_root)?;
                Ok(json!({
                    "count": schemas.len(),
                    "marketplaceRoot": self.marketplace_root.to_string_lossy(),
                    "schemas": schemas
                }))
            }
            "sessions" | "dataset_list_sessions" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                let sessions = store::list_sessions(&d, &s)?;
                Ok(json!({ "count": sessions.len(), "sessions": sessions }))
            }
            "summary" | "dataset_summary" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                store::summary(&d, &s)
            }
            "queue" | "dataset_get_queue" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                let sid = args.get("sessionId").and_then(|v| v.as_str());
                let filter = args
                    .get("filter")
                    .and_then(|v| v.as_str())
                    .unwrap_or("unreviewed");
                let offset = args.get("offset").and_then(|v| v.as_u64()).unwrap_or(0) as usize;
                let limit = args.get("limit").and_then(|v| v.as_u64()).unwrap_or(50) as usize;
                store::get_queue(&d, &s, sid, filter, offset, limit)
            }
            "item" | "dataset_get_item" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                let sid = req_str(args, "sessionId")?;
                let item_id = req_str(args, "itemId")?;
                let detail = store::get_item(&d, &s, sid, item_id)?;
                serde_json::to_value(detail).map_err(|e| e.to_string())
            }
            "image" | "dataset_get_image" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                let sid = req_str(args, "sessionId")?;
                let item_id = req_str(args, "itemId")?;
                let offset = args.get("offset").and_then(|v| v.as_i64()).unwrap_or(0) as i32;
                store::get_image(&d, &s, sid, item_id, offset)
            }
            "propose" | "dataset_propose_labels" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                let sid = req_str(args, "sessionId")?;
                let item_id = req_str(args, "itemId")?;
                let anns: Vec<store::Annotation> = serde_json::from_value(
                    args.get("annotations").cloned().unwrap_or_else(|| json!([])),
                )
                .map_err(|e| format!("Invalid annotations: {e}"))?;
                let frame_state = args.get("frameState").and_then(|v| v.as_str());
                let overwrite_human = args
                    .get("overwriteHuman")
                    .and_then(|v| v.as_bool())
                    .unwrap_or(false);
                let detail =
                    store::propose_labels(&d, &s, sid, item_id, &anns, frame_state, overwrite_human)?;
                serde_json::to_value(detail).map_err(|e| e.to_string())
            }
            "save" | "dataset_save_review" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                let sid = req_str(args, "sessionId")?;
                let item_id = req_str(args, "itemId")?;
                let expected_revision = args.get("expectedRevision").and_then(|v| v.as_str());
                let review = args
                    .get("review")
                    .and_then(|v| v.as_str())
                    .unwrap_or("approved");
                let frame_state = args.get("frameState").and_then(|v| v.as_str());
                let anns: Vec<store::Annotation> = serde_json::from_value(
                    args.get("annotations").cloned().unwrap_or_else(|| json!([])),
                )
                .map_err(|e| format!("Invalid annotations: {e}"))?;
                let detail = store::save_review(
                    &d,
                    &s,
                    sid,
                    item_id,
                    expected_revision,
                    review,
                    frame_state,
                    &anns,
                    args.get("protectHuman").and_then(|v| v.as_bool()).unwrap_or(false),
                )?;
                serde_json::to_value(detail).map_err(|e| e.to_string())
            }
            "meta" | "dataset_update_session_meta" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                let sid = req_str(args, "sessionId")?;
                let fields: Map<String, Value> = args
                    .get("fields")
                    .and_then(|v| v.as_object())
                    .cloned()
                    .ok_or_else(|| "Missing required object parameter 'fields'.".to_string())?;
                store::update_session_meta(&d, &s, sid, &fields)
            }
            "audit" | "dataset_audit" => {
                let s = self.resolve_schema(args)?;
                let d = self.resolve_dataset(args)?;
                store::audit(&d, &s)
            }
            other => Err(format!("Unknown operation '{other}'.")),
        }
    }
}

fn req_str<'a>(args: &'a Value, key: &str) -> Result<&'a str, String> {
    args.get(key)
        .and_then(|v| v.as_str())
        .filter(|s| !s.trim().is_empty())
        .ok_or_else(|| format!("Missing required parameter '{key}'."))
}

impl McpHandler for DatasetServer {
    fn server_name(&self) -> &str {
        "ar-dataset-studio"
    }

    fn server_version(&self) -> &str {
        env!("CARGO_PKG_VERSION")
    }

    fn tools(&self) -> Vec<ToolDef> {
        vec![
            ToolDef {
                name: "dataset_list_schemas",
                description: "Discover and validate all declarative dataset-schema.json manifests contributed by plugins.",
                input_schema: json!({ "type": "object", "properties": {} }),
                read_only: true,
            },
            ToolDef {
                name: "dataset_list_sessions",
                description: "List non-blind dataset sessions with split, item counts, review counts, and schema metadata.",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" }
                    }
                }),
                read_only: true,
            },
            ToolDef {
                name: "dataset_summary",
                description: "Summarize dataset totals by split, review state, frame state, and class. Blind test splits are hard-blocked.",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" }
                    }
                }),
                read_only: true,
            },
            ToolDef {
                name: "dataset_get_queue",
                description: "Return filtered review queue items (unreviewed, auto, human, empty, all).",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" },
                        "sessionId": { "type": "string" },
                        "filter": { "type": "string", "default": "unreviewed" },
                        "offset": { "type": "integer", "default": 0 },
                        "limit": { "type": "integer", "default": 50 }
                    }
                }),
                read_only: true,
            },
            ToolDef {
                name: "dataset_get_item",
                description: "Read normalized annotations, review state, optimistic revision SHA-256, and available neighbor offsets.",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId", "sessionId", "itemId"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" },
                        "sessionId": { "type": "string" },
                        "itemId": { "type": "string" }
                    }
                }),
                read_only: true,
            },
            ToolDef {
                name: "dataset_get_image",
                description: "Return bounded base64 data URL for an item frame (or temporal neighbor offset).",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId", "sessionId", "itemId"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" },
                        "sessionId": { "type": "string" },
                        "itemId": { "type": "string" },
                        "offset": { "type": "integer", "default": 0 }
                    }
                }),
                read_only: true,
            },
            ToolDef {
                name: "dataset_propose_labels",
                description: "Attach AI/model pre-labels tagged review='auto'. Refuses to overwrite human-reviewed items unless overwriteHuman=true.",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId", "sessionId", "itemId", "annotations"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" },
                        "sessionId": { "type": "string" },
                        "itemId": { "type": "string" },
                        "frameState": { "type": "string" },
                        "overwriteHuman": { "type": "boolean", "default": false },
                        "annotations": { "type": "array", "items": { "type": "object" } }
                    }
                }),
                read_only: false,
            },
            ToolDef {
                name: "dataset_save_review",
                description: "Edit or mark an item empty atomically, with optional expectedRevision check. Saved as auto: only a person can approve, and a person's labels cannot be replaced.",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId", "sessionId", "itemId", "annotations"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" },
                        "sessionId": { "type": "string" },
                        "itemId": { "type": "string" },
                        "expectedRevision": { "type": "string" },
                        "review": { "type": "string", "enum": ["auto", "none"], "default": "auto" },
                        "frameState": { "type": "string" },
                        "annotations": { "type": "array", "items": { "type": "object" } }
                    }
                }),
                read_only: false,
            },
            ToolDef {
                name: "dataset_update_session_meta",
                description: "Update schema-declared session metadata fields atomically, preserving unknown keys.",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId", "sessionId", "fields"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" },
                        "sessionId": { "type": "string" },
                        "fields": { "type": "object" }
                    }
                }),
                read_only: false,
            },
            ToolDef {
                name: "dataset_audit",
                description: "Run pure-Rust integrity audit: missing images, coordinate bounds, cross-split hash duplicates, held-out.json overlap, and unreviewed counts.",
                input_schema: json!({
                    "type": "object",
                    "required": ["schemaId"],
                    "properties": {
                        "schemaId": { "type": "string" },
                        "datasetDir": { "type": "string" }
                    }
                }),
                read_only: true,
            },
        ]
    }

    fn resources(&self) -> Vec<ResourceDef> {
        vec![ResourceDef {
            uri: "dataset://schemas",
            name: "dataset_schemas",
            description: "Declarative dataset-schema.json manifests discovered across plugins.",
            mime_type: "application/json",
        }]
    }

    fn call_tool(&mut self, name: &str, mut args: Value) -> Result<Value, String> {
        if !name.starts_with("dataset_") {
            return Err(format!("Unknown tool '{name}'."));
        }
        // Training gates count reviews by a person, so an agent can only add its own.
        if name == "dataset_save_review" {
            let review = args.get("review").and_then(|v| v.as_str()).unwrap_or("auto").to_ascii_lowercase();
            if store::is_human_review(review.trim()) {
                return Err("Only a person can approve labels, on the Datasets tab in Studio. Save with review 'auto'.".into());
            }
            args["review"] = json!(review);
            args["protectHuman"] = json!(true);
        }
        self.dispatch(name, &args)
    }

    fn read_resource(&mut self, uri: &str) -> Result<Value, String> {
        match uri {
            "dataset://schemas" => self.dispatch("schemas", &json!({})),
            _ => Err(format!("Resource not found: {uri}")),
        }
    }
}

pub fn detect_marketplace_root() -> PathBuf {
    if let Ok(val) = env::var("AR_MARKETPLACE_ROOT")
        && !val.trim().is_empty()
    {
        return PathBuf::from(val.trim());
    }
    if let Ok(exe) = env::current_exe() {
        let mut cur: Option<&Path> = exe.parent();
        for _ in 0..10 {
            if let Some(d) = cur {
                if d.join("plugins").is_dir() && d.join("catalog.json").is_file() {
                    return d.to_path_buf();
                }
                cur = d.parent();
            } else {
                break;
            }
        }
    }
    PathBuf::from(".")
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn make_temp(name: &str) -> PathBuf {
        let ts = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let dir = std::env::temp_dir().join(format!("ar-ds-{name}-{ts}"));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn ball_schema() -> schema::DatasetSchema {
        let s: schema::DatasetSchema = serde_json::from_value(json!({
            "schemaVersion": 1,
            "id": "nba2k27-ball-detector",
            "pluginId": "nba2k27-dribble-moves",
            "title": "NBA 2K27 Ball & Rim",
            "storage": { "format": "ball-labels-v1", "blindSplitNames": ["test"] },
            "temporal": { "neighborOffsets": [-2, -1, 0] },
            "frameStates": [
                { "id": "visible", "label": "Visible", "shortcut": "V", "colorToken": "mint" },
                { "id": "occluded", "label": "Occluded", "shortcut": "O", "colorToken": "amber" },
                { "id": "none", "label": "Empty", "shortcut": "E", "colorToken": "neutral" }
            ],
            "classes": [
                { "id": "ball", "label": "Ball", "primitive": "box", "colorToken": "amber" },
                { "id": "rim", "label": "Rim", "primitive": "box", "colorToken": "info", "maxPerItem": 1 }
            ],
            "sessionFields": [
                { "id": "ballSkin", "label": "Ball skin", "kind": "enum", "options": ["classic-orange", "galaxy"] }
            ]
        }))
        .unwrap();
        s.validate().unwrap();
        s
    }

    fn invoice_schema() -> schema::DatasetSchema {
        let s: schema::DatasetSchema = serde_json::from_value(json!({
            "schemaVersion": 1,
            "id": "acme-invoice-ocr",
            "pluginId": "acme-invoices",
            "title": "Invoice OCR Extractor",
            "storage": { "format": "accessrelay-frames-v1", "blindSplitNames": ["test"] },
            "frameStates": [
                { "id": "labeled", "label": "Labeled", "colorToken": "mint" },
                { "id": "empty", "label": "Empty", "colorToken": "neutral" }
            ],
            "classes": [
                { "id": "total", "label": "Invoice Total", "primitive": "text-region", "colorToken": "accent" },
                { "id": "urgent", "label": "Urgent", "primitive": "frame-tag", "colorToken": "danger" }
            ],
            "sessionFields": [
                { "id": "vendor", "label": "Vendor", "kind": "text" },
                { "id": "docType", "label": "Document type", "kind": "enum", "options": ["invoice", "receipt"] }
            ]
        }))
        .unwrap();
        s.validate().unwrap();
        s
    }

    #[test]
    fn schema_discovery_and_validation() {
        let root = make_temp("discover");
        let p = root.join("plugins").join("acme").join("acme-invoices");
        fs::create_dir_all(&p).unwrap();
        fs::write(
            p.join("dataset-schema.json"),
            serde_json::to_string_pretty(&invoice_schema()).unwrap(),
        )
        .unwrap();
        let found = schema::discover_schemas(&root).unwrap();
        assert_eq!(found.len(), 1);
        assert_eq!(found[0].id, "acme-invoice-ocr");
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn ball_labels_roundtrip_preserves_unknown_fields_and_protects_human() {
        let root = make_temp("ball");
        let sdir = root.join("sessions").join("game-1");
        fs::create_dir_all(&sdir).unwrap();
        fs::write(sdir.join("000010.jpg"), b"fakejpg1").unwrap();
        fs::write(
            sdir.join("session.json"),
            serde_json::to_string(&json!({ "sessionId": "game-1", "ballSkin": "galaxy", "extraKey": 42 })).unwrap(),
        )
        .unwrap();
        fs::write(
            sdir.join("labels.json"),
            serde_json::to_string(&json!({
                "schemaVersion": 1,
                "split": "train",
                "frames": [{
                    "i": 10,
                    "state": "visible",
                    "balls": [[0.4, 0.5, 0.02, 0.03]],
                    "rim": null,
                    "rimChecked": true,
                    "hand": "left",
                    "earlierBalls": [[[0.38, 0.49, 0.02, 0.03]]],
                    "review": "person"
                }]
            }))
            .unwrap(),
        )
        .unwrap();

        let schema = ball_schema();
        // propose_labels must refuse to overwrite human review
        assert!(
            store::propose_labels(
                &root,
                &schema,
                "game-1",
                "10",
                &[store::Annotation {
                    class_id: "ball".into(),
                    primitive: "box".into(),
                    box_norm: Some([0.1, 0.1, 0.05, 0.05]),
                    circle: None,
                    polygon: None,
                    text: None,
                    confidence: Some(0.9),
                    attributes: None,
                }],
                Some("visible"),
                false
            )
            .is_err()
        );

        let item = store::get_item(&root, &schema, "game-1", "10").unwrap();
        // Stale revision must fail
        assert!(
            store::save_review(&root, &schema, "game-1", "10", Some("badrev"), "approved", Some("visible"), &item.annotations, false).is_err()
        );
        // Valid revision succeeds and preserves earlierBalls / hand / rimChecked
        let updated = store::save_review(&root, &schema, "game-1", "10", Some(&item.revision), "approved", Some("visible"), &item.annotations, false).unwrap();
        assert_eq!(updated.review, "human");
        let raw_labels: Value = serde_json::from_str(&fs::read_to_string(sdir.join("labels.json")).unwrap()).unwrap();
        assert_eq!(raw_labels["frames"][0]["hand"], "left");
        assert_eq!(raw_labels["frames"][0]["rimChecked"], true);
        assert!(raw_labels["frames"][0]["earlierBalls"].is_array());

        let meta_res = store::update_session_meta(
            &root,
            &schema,
            "game-1",
            json!({ "ballSkin": "classic-orange" }).as_object().unwrap(),
        )
        .unwrap();
        assert_eq!(meta_res["metadata"]["ballSkin"], "classic-orange");
        let raw_session: Value = serde_json::from_str(&fs::read_to_string(sdir.join("session.json")).unwrap()).unwrap();
        assert_eq!(raw_session["extraKey"], 42);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn generic_invoice_ocr_roundtrip_proves_zero_2k_coupling() {
        let root = make_temp("invoice");
        let sdir = root.join("batch-1");
        fs::create_dir_all(&sdir).unwrap();
        fs::write(sdir.join("page1.png"), b"fakepng").unwrap();
        fs::write(
            sdir.join("labels.json"),
            serde_json::to_string(&json!({
                "schemaVersion": 1,
                "split": "train",
                "items": [{
                    "id": "page1",
                    "image": "page1.png",
                    "state": "labeled",
                    "review": "none",
                    "annotations": []
                }]
            }))
            .unwrap(),
        )
        .unwrap();

        let schema = invoice_schema();
        let anns = vec![
            store::Annotation {
                class_id: "total".into(),
                primitive: "text-region".into(),
                box_norm: Some([0.7, 0.8, 0.2, 0.05]),
                circle: None,
                polygon: None,
                text: Some("$142.50".into()),
                confidence: Some(0.97),
                attributes: None,
            },
            store::Annotation {
                class_id: "urgent".into(),
                primitive: "frame-tag".into(),
                box_norm: None,
                circle: None,
                polygon: None,
                text: None,
                confidence: None,
                attributes: None,
            },
        ];
        let saved = store::propose_labels(&root, &schema, "batch-1", "page1", &anns, Some("labeled"), false).unwrap();
        assert_eq!(saved.review, "auto");
        assert_eq!(saved.annotations.len(), 2);
        assert_eq!(saved.annotations[0].text.as_deref(), Some("$142.50"));
        let img = store::get_image(&root, &schema, "batch-1", "page1", 0).unwrap();
        assert_eq!(img["available"], true);
        let audit = store::audit(&root, &schema).unwrap();
        assert_eq!(audit["passed"], true);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn blind_test_split_is_blocked_and_audit_detects_cross_split_dupes_and_held_out() {
        let root = make_temp("blind");
        let schema = ball_schema();
        let test_dir = root.join("test");
        fs::create_dir_all(&test_dir).unwrap();
        assert!(store::summary(&test_dir, &schema).is_err());

        let train_dir = root.join("sessions").join("s-train");
        let val_dir = root.join("sessions").join("s-val");
        let sneak_test = root.join("sessions").join("s-sneak");
        fs::create_dir_all(&train_dir).unwrap();
        fs::create_dir_all(&val_dir).unwrap();
        fs::create_dir_all(&sneak_test).unwrap();

        fs::write(train_dir.join("000001.jpg"), b"same-image").unwrap();
        fs::write(val_dir.join("000001.jpg"), b"same-image").unwrap();
        let dupe_hash = store::sha256_hex(b"same-image");
        fs::write(
            root.join("held-out.json"),
            serde_json::to_string(&json!({ "imageSha256": [dupe_hash] })).unwrap(),
        )
        .unwrap();
        fs::write(
            train_dir.join("labels.json"),
            serde_json::to_string(&json!({ "split": "train", "frames": [{ "i": 1, "state": "visible", "balls": [], "review": "none" }] })).unwrap(),
        )
        .unwrap();
        fs::write(
            val_dir.join("labels.json"),
            serde_json::to_string(&json!({ "split": "validation", "frames": [{ "i": 1, "state": "visible", "balls": [], "review": "none" }] })).unwrap(),
        )
        .unwrap();
        fs::write(
            sneak_test.join("labels.json"),
            serde_json::to_string(&json!({ "split": "test", "frames": [{ "i": 1, "state": "visible", "balls": [], "review": "none" }] })).unwrap(),
        )
        .unwrap();

        assert!(store::get_item(&root, &schema, "s-sneak", "1").is_err());
        let audit = store::audit(&root, &schema).unwrap();
        assert_eq!(audit["passed"], false);
        assert!(audit["crossSplitDuplicates"].as_u64().unwrap() >= 1);
        assert!(audit["heldOutOverlaps"].as_u64().unwrap() >= 1);
        let _ = fs::remove_dir_all(&root);
    }

    fn ball_session(root: &Path, frame: Value) -> PathBuf {
        let dir = root.join("sessions").join("game-1");
        fs::create_dir_all(&dir).unwrap();
        fs::write(dir.join("labels.json"), json!({ "schemaVersion": 1, "split": "train", "frames": [frame] }).to_string()).unwrap();
        dir.join("labels.json")
    }

    fn saved_frame(labels: &Path) -> Value {
        serde_json::from_str::<Value>(&fs::read_to_string(labels).unwrap()).unwrap()["frames"][0].clone()
    }

    fn ball(x: f64) -> store::Annotation {
        serde_json::from_value(json!({ "classId": "ball", "primitive": "box", "boxNorm": [x, 0.5, 0.02, 0.03] })).unwrap()
    }

    // ball_data.py refuses the whole session when it meets any other word.
    #[test]
    fn ball_labels_keep_the_trainers_review_words() {
        let root = make_temp("words");
        let schema = ball_schema();
        let labels = ball_session(&root, json!({ "i": 10, "state": "visible", "balls": [[0.4, 0.5, 0.02, 0.03]], "rim": null, "review": "person" }));
        assert_eq!(store::get_item(&root, &schema, "game-1", "10").unwrap().review, "human");
        assert!(store::propose_labels(&root, &schema, "game-1", "10", &[ball(0.1)], Some("visible"), false).is_err());
        assert_eq!(saved_frame(&labels)["balls"][0][0], 0.4);

        ball_session(&root, json!({ "i": 10, "state": "visible", "balls": [[0.4, 0.5, 0.02, 0.03]], "rim": null, "review": "none" }));
        store::propose_labels(&root, &schema, "game-1", "10", &[ball(0.1)], Some("visible"), false).unwrap();
        assert_eq!(saved_frame(&labels)["review"], "assistant");
        assert!(saved_frame(&labels)["rimChecked"].is_null());
        store::save_review(&root, &schema, "game-1", "10", None, "approved", Some("visible"), &[ball(0.1)], false).unwrap();
        assert_eq!(saved_frame(&labels)["review"], "person");
        // A person who approves the picture has also looked for the rim.
        assert_eq!(saved_frame(&labels)["rimChecked"], true);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn moved_balls_drop_the_tracks_of_the_old_boxes() {
        let root = make_temp("tracks");
        let schema = ball_schema();
        let frame = json!({ "i": 10, "state": "visible", "balls": [[0.4, 0.5, 0.02, 0.03]], "rim": null,
            "earlierBalls": [[[0.38, 0.5, 0.02, 0.03]]], "review": "assistant" });
        let labels = ball_session(&root, frame);
        store::save_review(&root, &schema, "game-1", "10", None, "approved", Some("occluded"), &[ball(0.4)], false).unwrap();
        assert!(saved_frame(&labels)["earlierBalls"].is_array());
        store::save_review(&root, &schema, "game-1", "10", None, "approved", Some("occluded"), &[ball(0.6)], false).unwrap();
        assert!(saved_frame(&labels)["earlierBalls"].is_null());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn labels_the_trainer_would_refuse_are_not_saved() {
        let root = make_temp("refused");
        let schema = ball_schema();
        let labels = ball_session(&root, json!({ "i": 10, "state": "visible", "balls": [[0.4, 0.5, 0.02, 0.03]], "rim": null, "review": "none" }));
        let before = fs::read(&labels).unwrap();
        let save = |review: &str, state: &str, balls: &[store::Annotation]| {
            store::save_review(&root, &schema, "game-1", "10", None, review, Some(state), balls, false)
        };
        let rim: store::Annotation = serde_json::from_value(json!({ "classId": "rim", "primitive": "box", "boxNorm": [0.1, 0.1, 0.1, 0.1] })).unwrap();
        for (why, result) in [
            ("a visible ball needs a box", save("approved", "visible", &[])),
            ("an empty picture has no box", save("approved", "none", &[ball(0.4)])),
            ("unknown state", save("approved", "sideways", &[ball(0.4)])),
            ("box past the edge", save("approved", "visible", &[ball(0.99)])),
            ("unknown review word", save("great", "visible", &[ball(0.4)])),
            ("two rims", save("approved", "visible", &[ball(0.4), rim.clone(), rim.clone()])),
        ] {
            assert!(result.is_err(), "{why}");
        }
        assert_eq!(fs::read(&labels).unwrap(), before);
        save("approved", "none", &[]).unwrap();
        let _ = fs::remove_dir_all(&root);
    }

    // The promotion gates count what a person reviewed. An agent's own word must not pass them.
    #[test]
    fn agents_cannot_approve_labels_or_replace_a_persons() {
        let root = make_temp("agents");
        let plugin = root.join("plugins").join("acme-invoices");
        fs::create_dir_all(&plugin).unwrap();
        fs::write(plugin.join("dataset-schema.json"), serde_json::to_string(&invoice_schema()).unwrap()).unwrap();
        let session = root.join("data").join("batch-1");
        fs::create_dir_all(&session).unwrap();
        let write = |review: &str| fs::write(session.join("labels.json"),
            json!({ "split": "train", "items": [{ "id": "page1", "state": "labeled", "review": review, "annotations": [] }] }).to_string()).unwrap();
        let mut server = DatasetServer { marketplace_root: root.clone(), default_dataset: Some(root.join("data")) };
        let mut save = |review: Option<&str>| {
            let mut args = json!({ "schemaId": "acme-invoice-ocr", "sessionId": "batch-1", "itemId": "page1", "frameState": "empty", "annotations": [] });
            if let Some(review) = review { args["review"] = json!(review); }
            server.call_tool("dataset_save_review", args)
        };
        write("none");
        for word in ["approved", "human", "Approved"] {
            assert!(save(Some(word)).is_err(), "{word}");
        }
        assert_eq!(save(None).unwrap()["review"], "auto");
        write("approved");
        assert!(save(None).is_err());
        let _ = fs::remove_dir_all(&root);
    }
}
