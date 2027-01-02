use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::env;
use std::fs;
use std::path::{Path, PathBuf};

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ColabSettings {
    #[serde(default = "default_true")]
    pub local_only: bool,
    #[serde(default)]
    pub subscriber_email_label: String,
    #[serde(default)]
    pub venv_directory: String,
    #[serde(default)]
    pub marketplace_root: String,
    #[serde(default)]
    pub python_executable: String,
    #[serde(default = "default_true")]
    pub included_allowance_confirmed: bool,
    #[serde(default)]
    pub included_units_allowance: f64,
    #[serde(default = "default_ceiling")]
    pub session_unit_ceiling: f64,
    #[serde(default = "default_reserve")]
    pub reserve_units: f64,
    #[serde(default = "default_duration")]
    pub max_duration_minutes: u32,
    #[serde(default)]
    pub reuse_idle_minutes: u32,
    #[serde(default = "default_accel")]
    pub accelerator: String,
    #[serde(default)]
    pub enabled_workloads: Vec<String>,
}

fn default_true() -> bool { true }
fn default_ceiling() -> f64 { 5.0 }
fn default_reserve() -> f64 { 10.0 }
fn default_duration() -> u32 { 30 }
fn default_accel() -> String { "T4".to_string() }

impl Default for ColabSettings {
    fn default() -> Self {
        Self {
            local_only: true,
            subscriber_email_label: String::new(),
            venv_directory: String::new(),
            marketplace_root: String::new(),
            python_executable: String::new(),
            included_allowance_confirmed: true,
            included_units_allowance: 0.0,
            session_unit_ceiling: 5.0,
            reserve_units: 10.0,
            max_duration_minutes: 30,
            reuse_idle_minutes: 0,
            accelerator: "T4".to_string(),
            enabled_workloads: Vec::new(),
        }
    }
}

#[derive(Debug, Clone)]
pub struct HostConfig {
    pub data_dir: PathBuf,
    pub marketplace_root: Option<PathBuf>,
    pub python_executable: Option<String>,
}

impl HostConfig {
    pub fn resolve(
        data_dir: Option<PathBuf>,
        marketplace_root: Option<PathBuf>,
        python_executable: Option<String>,
    ) -> Self {
        let data = data_dir
            .or_else(|| env::var_os("AR_COLAB_DATA_DIR").filter(|v| !v.is_empty()).map(PathBuf::from))
            .unwrap_or_else(default_data_dir);
        let mp = marketplace_root
            .or_else(|| env::var_os("AR_COLAB_MARKETPLACE_ROOT").filter(|v| !v.is_empty()).map(PathBuf::from))
            .or_else(detect_marketplace_root);
        let py = python_executable
            .or_else(|| env::var("AR_COLAB_PYTHON").ok().filter(|v| !v.trim().is_empty()));
        Self {
            data_dir: data,
            marketplace_root: mp,
            python_executable: py,
        }
    }

    /// Reads colab-settings.json strictly read-only. Never modifies it.
    pub fn load_settings(&self) -> Result<ColabSettings, String> {
        let path = self.data_dir.join("colab-settings.json");
        if !path.is_file() {
            return Ok(ColabSettings::default());
        }
        let raw = fs::read_to_string(&path)
            .map_err(|e| format!("Failed reading {}: {e}", path.display()))?;
        let settings: ColabSettings = serde_json::from_str(&raw)
            .map_err(|e| format!("Invalid colab-settings.json: {e}"))?;
        Ok(settings)
    }

    pub fn effective_venv(&self, settings: &ColabSettings) -> PathBuf {
        if !settings.venv_directory.trim().is_empty() {
            PathBuf::from(settings.venv_directory.trim())
        } else {
            self.data_dir.join("venv")
        }
    }

    pub fn effective_marketplace(&self, settings: &ColabSettings) -> Option<PathBuf> {
        self.marketplace_root.clone().or_else(|| {
            if !settings.marketplace_root.trim().is_empty() {
                Some(PathBuf::from(settings.marketplace_root.trim()))
            } else {
                None
            }
        })
    }

    pub fn effective_python(&self, settings: &ColabSettings) -> String {
        self.python_executable
            .clone()
            .or_else(|| {
                let s = settings.python_executable.trim();
                if s.is_empty() { None } else { Some(s.to_string()) }
            })
            .unwrap_or_else(|| "python".to_string())
    }
}

/// Computes the exact same GUID string as .NET `new Guid(SHA256("accessrelay-colab-account:" + email.toLowerInvariant())[..16])`.
pub fn account_id_for(email: &str) -> Option<String> {
    let normalized = email.trim().to_ascii_lowercase();
    if normalized.is_empty() {
        return None;
    }
    let input = format!("accessrelay-colab-account:{normalized}");
    let hash = Sha256::digest(input.as_bytes());
    let d1 = u32::from_le_bytes([hash[0], hash[1], hash[2], hash[3]]);
    let d2 = u16::from_le_bytes([hash[4], hash[5]]);
    let d3 = u16::from_le_bytes([hash[6], hash[7]]);
    Some(format!(
        "{d1:08x}-{d2:04x}-{d3:04x}-{:02x}{:02x}-{:02x}{:02x}{:02x}{:02x}{:02x}{:02x}",
        hash[8], hash[9], hash[10], hash[11], hash[12], hash[13], hash[14], hash[15]
    ))
}

fn default_data_dir() -> PathBuf {
    let base = env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("."));
    base.join("AccessRelayStudio").join("Plugins").join("google-colab")
}

fn detect_marketplace_root() -> Option<PathBuf> {
    let exe = env::current_exe().ok()?;
    let mut cur: Option<&Path> = exe.parent();
    for _ in 0..10 {
        let d = cur?;
        if d.join("plugins").is_dir() && d.join("catalog.json").is_file() {
            return Some(d.to_path_buf());
        }
        cur = d.parent();
    }
    None
}
