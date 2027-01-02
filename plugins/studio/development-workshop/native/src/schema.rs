use serde::{Deserialize, Serialize};
use std::fs;
use std::path::{Component, Path, PathBuf};

pub const VALID_PRIMITIVES: &[&str] = &["circle", "box", "polygon", "frame-tag", "text-region"];
pub const VALID_COLOR_TOKENS: &[&str] = &["accent", "mint", "amber", "danger", "info", "neutral"];
pub const VALID_STORAGE_FORMATS: &[&str] = &["accessrelay-frames-v1", "ball-labels-v1"];
pub const VALID_FIELD_KINDS: &[&str] = &["enum", "text", "boolean"];

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DatasetSchema {
    pub schema_version: u32,
    pub id: String,
    pub plugin_id: String,
    pub title: String,
    #[serde(default)]
    pub description: String,
    #[serde(default)]
    pub guidelines: Vec<String>,
    pub storage: StorageConfig,
    #[serde(default)]
    pub temporal: TemporalConfig,
    #[serde(default)]
    pub frame_states: Vec<FrameStateDef>,
    pub classes: Vec<ClassDef>,
    #[serde(default)]
    pub session_fields: Vec<SessionFieldDef>,
    #[serde(default)]
    pub workflows: WorkflowConfig,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub source_path: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StorageConfig {
    pub format: String,
    #[serde(default = "default_blind_splits")]
    pub blind_split_names: Vec<String>,
}

fn default_blind_splits() -> Vec<String> {
    vec!["test".to_string()]
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TemporalConfig {
    #[serde(default = "default_offsets")]
    pub neighbor_offsets: Vec<i32>,
}

impl Default for TemporalConfig {
    fn default() -> Self {
        Self {
            neighbor_offsets: default_offsets(),
        }
    }
}

fn default_offsets() -> Vec<i32> {
    vec![0]
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct FrameStateDef {
    pub id: String,
    pub label: String,
    #[serde(default)]
    pub shortcut: Option<String>,
    #[serde(default = "default_neutral_token")]
    pub color_token: String,
}

fn default_neutral_token() -> String {
    "neutral".to_string()
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ClassDef {
    pub id: String,
    pub label: String,
    pub primitive: String,
    #[serde(default = "default_accent_token")]
    pub color_token: String,
    #[serde(default)]
    pub shortcut: Option<String>,
    #[serde(default)]
    pub max_per_item: Option<usize>,
    #[serde(default)]
    pub help_text: Option<String>,
}

fn default_accent_token() -> String {
    "accent".to_string()
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SessionFieldDef {
    pub id: String,
    pub label: String,
    pub kind: String,
    #[serde(default)]
    pub options: Vec<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkflowConfig {
    #[serde(default)]
    pub audit_script: Option<String>,
    #[serde(default)]
    pub train_recipes: Vec<String>,
}

impl DatasetSchema {
    pub fn validate(&self) -> Result<(), String> {
        if self.schema_version != 1 {
            return Err(format!("Unsupported schemaVersion: {}", self.schema_version));
        }
        if !is_safe_id(&self.id) {
            return Err(format!("Invalid schema id '{}'", self.id));
        }
        if !is_safe_id(&self.plugin_id) {
            return Err(format!("Invalid pluginId '{}'", self.plugin_id));
        }
        if self.title.trim().is_empty() {
            return Err("Schema title must not be empty".into());
        }
        if !VALID_STORAGE_FORMATS.contains(&self.storage.format.as_str()) {
            return Err(format!("Unsupported storage.format '{}'", self.storage.format));
        }
        if self.classes.is_empty() {
            return Err("Schema must declare at least one class".into());
        }
        for state in &self.frame_states {
            if !is_safe_id(&state.id) {
                return Err(format!("Invalid frameState id '{}'", state.id));
            }
            if !VALID_COLOR_TOKENS.contains(&state.color_token.as_str()) {
                return Err(format!(
                    "Invalid colorToken '{}' on frameState '{}'",
                    state.color_token, state.id
                ));
            }
        }
        for class in &self.classes {
            if !is_safe_id(&class.id) {
                return Err(format!("Invalid class id '{}'", class.id));
            }
            if !VALID_PRIMITIVES.contains(&class.primitive.as_str()) {
                return Err(format!(
                    "Invalid primitive '{}' on class '{}'",
                    class.primitive, class.id
                ));
            }
            if !VALID_COLOR_TOKENS.contains(&class.color_token.as_str()) {
                return Err(format!(
                    "Invalid colorToken '{}' on class '{}'",
                    class.color_token, class.id
                ));
            }
        }
        for field in &self.session_fields {
            if !is_safe_id(&field.id) {
                return Err(format!("Invalid sessionField id '{}'", field.id));
            }
            if !VALID_FIELD_KINDS.contains(&field.kind.as_str()) {
                return Err(format!(
                    "Invalid kind '{}' on sessionField '{}'",
                    field.kind, field.id
                ));
            }
            if field.kind == "enum" && field.options.is_empty() {
                return Err(format!(
                    "Enum sessionField '{}' must declare options",
                    field.id
                ));
            }
        }
        if let Some(script) = &self.workflows.audit_script {
            validate_relative_path(script)?;
        }
        Ok(())
    }

    pub fn is_blind_split(&self, split: &str) -> bool {
        let lower = split.trim().to_ascii_lowercase();
        lower == "test"
            || self
                .storage
                .blind_split_names
                .iter()
                .any(|s| s.trim().to_ascii_lowercase() == lower)
    }

    pub fn class_def(&self, id: &str) -> Option<&ClassDef> {
        self.classes.iter().find(|c| c.id == id)
    }
}

pub fn is_safe_id(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 80
        && value
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b'.'))
        && !value.contains("..")
}

pub fn validate_relative_path(raw: &str) -> Result<(), String> {
    let p = Path::new(raw);
    if p.is_absolute() {
        return Err(format!("Path must be relative: '{raw}'"));
    }
    for comp in p.components() {
        match comp {
            Component::ParentDir | Component::RootDir | Component::Prefix(_) => {
                return Err(format!("Path traversal rejected: '{raw}'"));
            }
            _ => {}
        }
    }
    Ok(())
}

pub fn discover_schemas(marketplace_root: &Path) -> Result<Vec<DatasetSchema>, String> {
    let plugins_dir = marketplace_root.join("plugins");
    if !plugins_dir.is_dir() {
        return Ok(Vec::new());
    }
    let mut found_paths = Vec::new();
    collect_schema_files(&plugins_dir, 0, 3, &mut found_paths);
    found_paths.sort();

    let mut schemas = Vec::new();
    for path in found_paths {
        let raw = fs::read_to_string(&path)
            .map_err(|e| format!("Failed reading {}: {e}", path.display()))?;
        let mut schema: DatasetSchema = serde_json::from_str(&raw)
            .map_err(|e| format!("Invalid JSON in {}: {e}", path.display()))?;
        schema.validate().map_err(|e| format!("{}: {e}", path.display()))?;
        schema.source_path = Some(path.to_string_lossy().into_owned());
        schemas.push(schema);
    }
    Ok(schemas)
}

fn collect_schema_files(dir: &Path, depth: usize, max_depth: usize, out: &mut Vec<PathBuf>) {
    if depth > max_depth {
        return;
    }
    let Ok(entries) = fs::read_dir(dir) else {
        return;
    };
    for entry in entries.flatten() {
        let path = entry.path();
        let file_name = entry.file_name();
        let name = file_name.to_string_lossy();
        if matches!(
            name.as_ref(),
            "node_modules" | "bin" | "obj" | "target" | "dist" | ".git"
        ) {
            continue;
        }
        if path.is_file() && name == "dataset-schema.json" {
            out.push(path);
        } else if path.is_dir() && depth < max_depth {
            collect_schema_files(&path, depth + 1, max_depth, out);
        }
    }
}

pub fn find_schema(marketplace_root: &Path, schema_id: &str) -> Result<DatasetSchema, String> {
    discover_schemas(marketplace_root)?
        .into_iter()
        .find(|s| s.id == schema_id)
        .ok_or_else(|| format!("Dataset schema '{schema_id}' not found."))
}
