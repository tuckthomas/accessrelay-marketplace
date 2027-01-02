use crate::recipes::Recipe;
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::collections::BTreeSet;
use std::fs::{self, File};
use std::io::{self, Read};
use std::path::{Component, Path, PathBuf};
use std::process::Command;
use uuid::Uuid;
use zip::write::SimpleFileOptions;
use zip::ZipWriter;

const FORBIDDEN_EXTS: &[&str] = &[
    ".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".sys", ".pyd", ".so", ".dylib",
];
const SECRET_SUBSTRINGS: &[&str] = &[
    "credentials", "oauth", "token", "secret", "id_rsa", ".env", "sessions.json",
];

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct StagedPreview {
    pub recipe_id: String,
    pub workload: String,
    pub audit_passed: bool,
    pub audit_summary: String,
    pub file_count: usize,
    pub total_bytes: u64,
    pub categories: Vec<String>,
    pub manifest_sha256: String,
    pub staging_dir: PathBuf,
    pub archive_path: PathBuf,
}

pub fn run_local_audit(
    python_exe: &str,
    training_dir: &Path,
    recipe: &Recipe,
    dataset_path: &Path,
) -> Result<String, String> {
    let audit_script = training_dir.join(recipe.audit_script);
    if !audit_script.is_file() {
        return Err(format!("Missing local audit script: {}", audit_script.display()));
    }
    let tmp_dir = std::env::temp_dir().join(format!("ar-colab-audit-{}", Uuid::new_v4().simple()));
    let result = if recipe.workload.starts_with("Policy") {
        let manifest = if dataset_path.is_dir() {
            dataset_path.join("dataset-manifest.json")
        } else {
            dataset_path.to_path_buf()
        };
        if !manifest.is_file() {
            return Err("Policy ML datasets require dataset-manifest.json.".into());
        }
        let report = tmp_dir.with_extension("json");
        let output = Command::new(python_exe)
            .current_dir(training_dir)
            .arg(&audit_script)
            .arg("--dataset-manifest")
            .arg(&manifest)
            .arg("--out")
            .arg(&report)
            .output()
            .map_err(|e| format!("Failed launching Python audit: {e}"))?;
        let _ = fs::remove_file(&report);
        if !output.status.success() {
            let err = String::from_utf8_lossy(&output.stderr).trim().to_string();
            return Err(if err.is_empty() {
                "Policy dataset audit failed.".into()
            } else {
                err
            });
        }
        Ok("Policy dataset passed local split-isolation and provenance audit.".to_string())
    } else {
        let sessions = find_vision_session_dirs(dataset_path);
        if sessions.is_empty() {
            return Err("Vision datasets require train and validation session folders containing session.json and labels.json.".into());
        }
        let mut train_count = 0usize;
        let mut val_count = 0usize;
        for dir in &sessions {
            let raw = fs::read_to_string(dir.join("labels.json"))
                .map_err(|e| format!("Failed reading labels.json: {e}"))?;
            let val: serde_json::Value =
                serde_json::from_str(&raw).map_err(|e| format!("Invalid labels.json: {e}"))?;
            match val.get("split").and_then(|v| v.as_str()) {
                Some("train") => train_count += 1,
                Some("validation") => val_count += 1,
                _ => {}
            }
        }
        if train_count == 0 || val_count == 0 {
            return Err("Vision datasets require both 'train' and 'validation' session folders.".into());
        }
        let mut cmd = Command::new(python_exe);
        cmd.current_dir(training_dir)
            .arg(&audit_script)
            .arg("--sessions");
        for dir in &sessions {
            cmd.arg(dir);
        }
        cmd.arg("--out").arg(&tmp_dir);
        let output = cmd
            .output()
            .map_err(|e| format!("Failed launching Python vision audit: {e}"))?;
        let _ = fs::remove_dir_all(&tmp_dir);
        if !output.status.success() {
            let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
            let stdout = String::from_utf8_lossy(&output.stdout).trim().to_string();
            let detail = if !stderr.is_empty() { stderr } else { stdout };
            return Err(if detail.is_empty() {
                "Local vision dataset audit failed.".into()
            } else {
                detail
            });
        }
        Ok(format!(
            "Vision dataset passed local audit ({train_count} train, {val_count} validation)."
        ))
    };
    result
}

pub fn find_vision_session_dirs(dataset_path: &Path) -> Vec<PathBuf> {
    let mut dirs = Vec::new();
    if !dataset_path.is_dir() {
        return dirs;
    }
    if dataset_path.join("session.json").is_file() && dataset_path.join("labels.json").is_file() {
        dirs.push(dataset_path.to_path_buf());
        return dirs;
    }
    if let Ok(entries) = fs::read_dir(dataset_path) {
        for entry in entries.flatten() {
            let p = entry.path();
            if p.is_dir() && p.join("session.json").is_file() && p.join("labels.json").is_file() {
                dirs.push(p);
            }
        }
    }
    dirs.sort();
    dirs
}

pub fn is_safe_relative_name(rel: &str) -> bool {
    if rel.is_empty() || rel.contains('\0') || rel.contains('\\') {
        return false;
    }
    let p = Path::new(rel);
    if p.is_absolute() {
        return false;
    }
    p.components()
        .all(|c| matches!(c, Component::Normal(_)))
}

pub fn validate_stage_file(rel: &str, recipe: &Recipe) -> Result<&'static str, String> {
    if !is_safe_relative_name(rel) {
        return Err(format!("Rejected unsafe staged path '{rel}'."));
    }
    let lower = rel.to_ascii_lowercase();
    for secret in SECRET_SUBSTRINGS {
        if lower.contains(secret) {
            return Err(format!("Rejected potential secret file '{rel}'."));
        }
    }
    for ext in FORBIDDEN_EXTS {
        if lower.ends_with(ext) {
            return Err(format!("Rejected executable/binary file '{rel}'."));
        }
    }
    let allowed = recipe
        .allowed_extensions
        .iter()
        .any(|ext| lower.ends_with(ext));
    if !allowed {
        return Err(format!(
            "File '{rel}' extension is not allowed for recipe '{}'.",
            recipe.recipe_id
        ));
    }
    let category = if lower.ends_with(".py") {
        "Reviewed script"
    } else if lower.ends_with(".npz") || lower.ends_with(".npy") {
        "Numeric tensor"
    } else if lower.ends_with(".png") || lower.ends_with(".jpg") || lower.ends_with(".jpeg") {
        "Image frame"
    } else {
        "Dataset metadata/table"
    };
    Ok(category)
}

pub fn stage_bundle(
    recipe: &Recipe,
    training_dir: &Path,
    dataset_path: &Path,
    staging_root: &Path,
    account_label: &str,
    epochs: u32,
    audit_summary: String,
    cache_in_drive: bool,
) -> Result<StagedPreview, String> {
    let mut files: Vec<(String, PathBuf)> = Vec::new();
    if let Ok(entries) = fs::read_dir(training_dir) {
        for entry in entries.flatten() {
            let p = entry.path();
            if p.is_file() && p.extension().and_then(|e| e.to_str()) == Some("py") {
                let name = entry.file_name().to_string_lossy().into_owned();
                files.push((name, p));
            }
        }
    }
    if dataset_path.is_file() {
        let name = dataset_path
            .file_name()
            .and_then(|n| n.to_str())
            .ok_or_else(|| "Invalid dataset filename".to_string())?;
        files.push((format!("dataset/{name}"), dataset_path.to_path_buf()));
    } else if dataset_path.is_dir() {
        collect_dir_files(dataset_path, dataset_path, "dataset", &mut files)?;
    }
    files.sort_by(|a, b| a.0.cmp(&b.0));

    if files.len() > recipe.max_file_count {
        return Err(format!(
            "Staged file count ({}) exceeds recipe limit ({}).",
            files.len(),
            recipe.max_file_count
        ));
    }

    let mut total_bytes = 0u64;
    let mut categories = BTreeSet::new();
    let mut manifest_hasher = Sha256::new();
    for (rel, path) in &files {
        let cat = validate_stage_file(rel, recipe)?;
        categories.insert(cat.to_string());
        let meta = fs::symlink_metadata(path)
            .map_err(|e| format!("Failed stat {}: {e}", path.display()))?;
        if meta.file_type().is_symlink() {
            return Err(format!("Symlink rejected in staged bundle: {rel}"));
        }
        total_bytes += meta.len();
        if total_bytes > recipe.max_total_bytes {
            return Err(format!(
                "Staged bundle exceeds recipe byte limit ({}).",
                recipe.max_total_bytes
            ));
        }
        let file_hash = sha256_file(path)?;
        manifest_hasher.update(rel.as_bytes());
        manifest_hasher.update(b":");
        manifest_hasher.update(file_hash.as_bytes());
        manifest_hasher.update(b"\n");
    }

    let raw_manifest_sha = hex::encode(manifest_hasher.finalize());
    let approval_payload = serde_json::json!({
        "manifestSha256": raw_manifest_sha,
        "destinationAccountLabel": account_label,
        "epochs": epochs,
        "resume": serde_json::Value::Null,
        "cacheInDrive": cache_in_drive
    });
    let approval_digest = hex::encode(Sha256::digest(
        serde_json::to_vec(&approval_payload).unwrap_or_default(),
    ));

    let stage_dir = staging_root.join(format!("stage-{}", Uuid::new_v4().simple()));
    fs::create_dir_all(&stage_dir).map_err(|e| format!("Failed creating stage dir: {e}"))?;
    let archive_path = stage_dir.join("inputs.zip");
    {
        let file = File::create(&archive_path)
            .map_err(|e| format!("Failed creating inputs.zip: {e}"))?;
        let mut zip = ZipWriter::new(file);
        let opts = SimpleFileOptions::default().compression_method(zip::CompressionMethod::Deflated);
        for (rel, path) in &files {
            zip.start_file(rel, opts)
                .map_err(|e| format!("Zip start_file failed for {rel}: {e}"))?;
            let mut f = File::open(path).map_err(|e| format!("Failed opening {rel}: {e}"))?;
            io::copy(&mut f, &mut zip).map_err(|e| format!("Failed zipping {rel}: {e}"))?;
        }
        zip.finish().map_err(|e| format!("Failed finishing zip: {e}"))?;
    }

    Ok(StagedPreview {
        recipe_id: recipe.recipe_id.to_string(),
        workload: recipe.workload.to_string(),
        audit_passed: true,
        audit_summary,
        file_count: files.len(),
        total_bytes,
        categories: categories.into_iter().collect(),
        manifest_sha256: approval_digest,
        staging_dir: stage_dir,
        archive_path,
    })
}

fn collect_dir_files(
    base: &Path,
    cur: &Path,
    prefix: &str,
    out: &mut Vec<(String, PathBuf)>,
) -> Result<(), String> {
    let entries = fs::read_dir(cur).map_err(|e| format!("Failed reading {}: {e}", cur.display()))?;
    for entry in entries.flatten() {
        let p = entry.path();
        if p.is_dir() {
            collect_dir_files(base, &p, prefix, out)?;
        } else if p.is_file() {
            let rel = p
                .strip_prefix(base)
                .map_err(|_| "Relative path error".to_string())?
                .to_string_lossy()
                .replace('\\', "/");
            out.push((format!("{prefix}/{rel}"), p));
        }
    }
    Ok(())
}

pub fn sha256_file(path: &Path) -> Result<String, String> {
    let mut file = File::open(path).map_err(|e| format!("Failed opening {}: {e}", path.display()))?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = file.read(&mut buf).map_err(|e| format!("Read error: {e}"))?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    Ok(hex::encode(hasher.finalize()))
}

pub fn extract_and_verify_candidate(
    zip_path: &Path,
    quarantine_root: &Path,
    candidates_root: &Path,
    job_id: &str,
    recipe: &Recipe,
) -> Result<PathBuf, String> {
    let q_dir = quarantine_root.join(format!("q-{}", job_id.replace('-', "")));
    let _ = fs::remove_dir_all(&q_dir);
    fs::create_dir_all(&q_dir).map_err(|e| e.to_string())?;

    let file = File::open(zip_path).map_err(|e| format!("Failed opening outputs zip: {e}"))?;
    let mut archive =
        zip::ZipArchive::new(file).map_err(|e| format!("Invalid outputs zip: {e}"))?;

    let mut total_uncompressed = 0u64;
    for i in 0..archive.len() {
        let mut entry = archive.by_index(i).map_err(|e| e.to_string())?;
        if entry.is_dir() {
            continue;
        }
        let name = entry.name().replace('\\', "/");
        if !is_safe_relative_name(&name) {
            let _ = fs::remove_dir_all(&q_dir);
            return Err(format!("Output archive contained unsafe path '{name}'."));
        }
        let lower = name.to_ascii_lowercase();
        if FORBIDDEN_EXTS.iter().any(|ext| lower.ends_with(ext)) {
            let _ = fs::remove_dir_all(&q_dir);
            return Err(format!("Output archive contained forbidden file '{name}'."));
        }
        total_uncompressed += entry.size();
        if total_uncompressed > recipe.max_output_bytes {
            let _ = fs::remove_dir_all(&q_dir);
            return Err("Output archive exceeds maximum allowed bytes.".into());
        }
        let dest = q_dir.join(&name);
        if let Some(parent) = dest.parent() {
            fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
        let mut out_f = File::create(&dest).map_err(|e| e.to_string())?;
        io::copy(&mut entry, &mut out_f).map_err(|e| e.to_string())?;
    }

    for required in recipe.expected_outputs {
        if !q_dir.join(required).is_file() {
            let _ = fs::remove_dir_all(&q_dir);
            return Err(format!("Output archive missing required file '{required}'."));
        }
    }

    fs::create_dir_all(candidates_root).map_err(|e| e.to_string())?;
    let final_dir = candidates_root.join(format!("candidate-{}", job_id.replace('-', "")));
    let _ = fs::remove_dir_all(&final_dir);
    fs::rename(&q_dir, &final_dir).map_err(|e| {
        let _ = fs::remove_dir_all(&q_dir);
        format!("Failed publishing candidate directory: {e}")
    })?;
    Ok(final_dir)
}
