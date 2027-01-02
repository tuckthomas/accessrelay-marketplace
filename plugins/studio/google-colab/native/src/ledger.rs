use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;
use std::fs::{self, File, OpenOptions};
use std::path::{Path, PathBuf};

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PendingEntry {
    #[serde(rename = "Account")]
    pub account: String,
    #[serde(rename = "Id")]
    pub id: String,
    #[serde(rename = "Reserved")]
    pub reserved: f64,
    #[serde(rename = "OpeningBalance")]
    pub opening_balance: f64,
    #[serde(rename = "Endpoint")]
    pub endpoint: Option<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct LedgerState {
    #[serde(rename = "Spent", default)]
    pub spent: BTreeMap<String, f64>,
    #[serde(rename = "Pending", default)]
    pub pending: Option<PendingEntry>,
}

pub struct Ledger {
    path: PathBuf,
}

impl Ledger {
    pub fn new(data_dir: &Path) -> Self {
        Self {
            path: data_dir.join("ledger").join("colab-allowance.json"),
        }
    }

    pub fn load(&self) -> Result<LedgerState, String> {
        if !self.path.is_file() {
            return Ok(LedgerState::default());
        }
        let raw = fs::read_to_string(&self.path)
            .map_err(|e| format!("Failed reading ledger: {e}"))?;
        serde_json::from_str(&raw).map_err(|e| format!("Invalid ledger JSON: {e}"))
    }

    pub fn save(&self, state: &LedgerState) -> Result<(), String> {
        if let Some(parent) = self.path.parent() {
            fs::create_dir_all(parent).map_err(|e| format!("Failed creating ledger dir: {e}"))?;
        }
        let tmp = self.path.with_extension("json.tmp");
        let data = serde_json::to_vec(state).map_err(|e| e.to_string())?;
        fs::write(&tmp, data).map_err(|e| format!("Failed writing ledger temp: {e}"))?;
        if let Err(e) = fs::rename(&tmp, &self.path) {
            let _ = fs::remove_file(&tmp);
            return Err(format!("Failed replacing ledger: {e}"));
        }
        Ok(())
    }

    pub fn reserve(&self, entry: PendingEntry) -> Result<(), String> {
        let mut st = self.load()?;
        if st.pending.is_some() {
            return Err("Ledger already has a pending Colab session. Reconcile first.".into());
        }
        st.pending = Some(entry);
        self.save(&st)
    }

    pub fn bind_endpoint(&self, endpoint: String) -> Result<(), String> {
        let mut st = self.load()?;
        if let Some(p) = st.pending.as_mut() {
            p.endpoint = Some(endpoint);
            self.save(&st)?;
        }
        Ok(())
    }

    pub fn close(&self, account: &str, spent_units: f64) -> Result<(), String> {
        let mut st = self.load()?;
        let cur = st.spent.entry(account.to_string()).or_insert(0.0);
        *cur += spent_units.max(0.0);
        st.pending = None;
        self.save(&st)
    }
}

pub fn owner_lock_path(data_dir: &Path) -> PathBuf {
    data_dir.join("training-owner.lock")
}

pub fn is_owner_running(data_dir: &Path) -> bool {
    let path = owner_lock_path(data_dir);
    if !path.exists() {
        return false;
    }
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        // FILE_SHARE_READ | FILE_SHARE_WRITE (3): fails with sharing violation if owner holds FileShare.None
        OpenOptions::new()
            .read(true)
            .share_mode(3)
            .open(&path)
            .is_err()
    }
    #[cfg(not(windows))]
    {
        false
    }
}

pub fn acquire_owner_lock(data_dir: &Path) -> Result<File, String> {
    fs::create_dir_all(data_dir).map_err(|e| format!("Failed creating data dir: {e}"))?;
    let path = owner_lock_path(data_dir);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        OpenOptions::new()
            .read(true)
            .write(true)
            .create(true)
            .truncate(false)
            .share_mode(0)
            .open(&path)
            .map_err(|_| "Another Colab training owner currently holds training-owner.lock.".into())
    }
    #[cfg(not(windows))]
    {
        OpenOptions::new()
            .read(true)
            .write(true)
            .create(true)
            .open(&path)
            .map_err(|e| format!("Failed locking owner file: {e}"))
    }
}

pub fn read_status_snapshot(data_dir: &Path) -> Option<serde_json::Value> {
    let path = data_dir.join("training-status.json");
    let raw = fs::read_to_string(path).ok()?;
    serde_json::from_str(&raw).ok()
}

pub fn write_status_snapshot(data_dir: &Path, snapshot: &serde_json::Value) -> Result<(), String> {
    let path = data_dir.join("training-status.json");
    let tmp = data_dir.join("training-status.json.tmp");
    let data = serde_json::to_vec(snapshot).map_err(|e| e.to_string())?;
    fs::write(&tmp, data).map_err(|e| format!("Failed writing training-status.json.tmp: {e}"))?;
    if let Err(e) = fs::rename(&tmp, &path) {
        let _ = fs::remove_file(&tmp);
        return Err(format!("Failed updating training-status.json: {e}"));
    }
    Ok(())
}
