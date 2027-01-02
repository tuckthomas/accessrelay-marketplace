use chrono::Utc;
use serde::Serialize;
use std::path::{Path, PathBuf};
use std::process::Command;

pub const CLI_PIN: &str = "0.8.1";
const ALLOWED_COMMANDS: &[&str] = &[
    "version", "whoami", "usage", "sessions", "new", "exec", "stop", "upload", "download", "rm",
];
const ALLOWED_ACCELS: &[&str] = &["T4", "L4", "A100", "V100"];

#[derive(Debug, Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AccountUsage {
    pub balance: f64,
    pub units_per_hour: f64,
    pub active_assignments: u32,
    pub observed_at: String,
}

#[derive(Debug, Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Assignment {
    pub name: String,
    pub endpoint: String,
    pub hardware: String,
}

pub fn resolve_executable(venv_dir: &Path) -> PathBuf {
    if cfg!(windows) {
        venv_dir.join("Scripts").join("colab.exe")
    } else {
        venv_dir.join("bin").join("colab")
    }
}

pub fn session_name(session_id: &str) -> String {
    format!("ar-{}", session_id.replace('-', "").to_ascii_lowercase())
}

pub fn validate_args(args: &[String]) -> Result<(), String> {
    let Some(cmd) = args.first() else {
        return Err("Empty Colab CLI command.".into());
    };
    if !ALLOWED_COMMANDS.contains(&cmd.as_str()) {
        return Err(format!("Blocked disallowed Colab CLI command '{cmd}'."));
    }
    for a in args {
        if matches!(a.as_str(), "--all" | "drivemount" | "pay") {
            return Err(format!("Blocked forbidden Colab CLI argument '{a}'."));
        }
    }
    Ok(())
}

pub fn validate_remote_path(session_id: &str, remote: &str) -> bool {
    let prefix = format!("/content/{}", session_name(session_id));
    if remote.contains("..") || remote.contains('\0') {
        return false;
    }
    remote.starts_with(&format!("{prefix}-job-"))
        || remote.starts_with(&format!("{prefix}/"))
}

pub struct ColabCli {
    exe: PathBuf,
    config_file: PathBuf,
    work_dir: PathBuf,
}

impl ColabCli {
    pub fn new(venv_dir: &Path, data_dir: &Path) -> Self {
        Self {
            exe: resolve_executable(venv_dir),
            config_file: data_dir.join("sessions.json"),
            work_dir: data_dir.to_path_buf(),
        }
    }

    pub fn run(&self, args: &[String]) -> Result<String, String> {
        validate_args(args)?;
        if !self.exe.is_file() {
            return Err(format!(
                "Pinned Colab CLI {CLI_PIN} not found at {}",
                self.exe.display()
            ));
        }
        let mut cmd = Command::new(&self.exe);
        cmd.current_dir(&self.work_dir)
            .env("NO_COLOR", "1")
            .env("PYTHONNOUSERSITE", "1")
            .env("PYTHONUTF8", "1")
            .env("COLAB_CLI_ASSIGN_RETRIES", "0")
            .env("COLAB_CLI_REQUEST_TIMEOUT", "10")
            .arg("--config")
            .arg(&self.config_file)
            .arg("--auth")
            .arg("oauth2")
            .args(args);

        let output = cmd
            .output()
            .map_err(|e| format!("Failed launching colab CLI: {e}"))?;
        let stdout = String::from_utf8_lossy(&output.stdout).into_owned();
        let stderr = String::from_utf8_lossy(&output.stderr).into_owned();
        if !output.status.success() {
            let detail = sanitize_detail(&stderr).or_else(|| sanitize_detail(&stdout));
            return Err(detail.unwrap_or_else(|| format!("Colab CLI exited with {}", output.status)));
        }
        Ok(stdout)
    }

    pub fn verify_version(&self) -> Result<(), String> {
        let out = self.run(&["version".into()])?;
        if out.trim() != format!("Version: {CLI_PIN}") {
            return Err(format!("Expected 'Version: {CLI_PIN}', got '{}'.", out.trim()));
        }
        Ok(())
    }

    pub fn verify_identity(&self, expected_email: &str) -> Result<(), String> {
        let out = self.run(&["whoami".into()])?;
        let email = extract_identity_email(&out)
            .ok_or_else(|| "Colab sign-in did not return a verified OAuth2 account.".to_string())?;
        if !email.eq_ignore_ascii_case(expected_email.trim()) {
            return Err("Signed-in Colab account does not match colab-settings.json.".into());
        }
        Ok(())
    }

    pub fn usage(&self) -> Result<AccountUsage, String> {
        let out = self.run(&["usage".into()])?;
        parse_usage(&out)
    }

    pub fn sessions(&self) -> Result<Vec<Assignment>, String> {
        let out = self.run(&["sessions".into()])?;
        parse_sessions(&out)
    }

    pub fn allocate(&self, session_id: &str, accelerator: &str) -> Result<(), String> {
        let accel = accelerator.trim().to_ascii_uppercase();
        if !ALLOWED_ACCELS.contains(&accel.as_str()) {
            return Err(format!("Unsupported accelerator '{accelerator}'."));
        }
        let args = vec![
            "new".into(),
            "--session".into(),
            session_name(session_id),
            "--gpu".into(),
            accel,
        ];
        let out = self.run(&args)?;
        if !is_allocation_ready(&out) {
            return Err("Colab session did not report READY.".into());
        }
        Ok(())
    }

    pub fn stop(&self, session_id: &str) -> Result<(), String> {
        let args = vec!["stop".into(), "--session".into(), session_name(session_id)];
        self.run(&args).map(|_| ())
    }

    pub fn upload(&self, session_id: &str, local: &Path, remote: &str) -> Result<(), String> {
        if !validate_remote_path(session_id, remote) {
            return Err(format!("Invalid remote path '{remote}'."));
        }
        let args = vec![
            "upload".into(),
            "--session".into(),
            session_name(session_id),
            local.to_string_lossy().into_owned(),
            remote.to_string(),
        ];
        self.run(&args).map(|_| ())
    }

    pub fn download(&self, session_id: &str, remote: &str, local: &Path) -> Result<(), String> {
        if !validate_remote_path(session_id, remote) {
            return Err(format!("Invalid remote path '{remote}'."));
        }
        let args = vec![
            "download".into(),
            "--session".into(),
            session_name(session_id),
            remote.to_string(),
            local.to_string_lossy().into_owned(),
        ];
        self.run(&args).map(|_| ())
    }

    pub fn exec_file(&self, session_id: &str, script: &Path, timeout_secs: u64) -> Result<String, String> {
        let args = vec![
            "exec".into(),
            "--session".into(),
            session_name(session_id),
            "--timeout".into(),
            timeout_secs.clamp(1, 86400).to_string(),
            "--file".into(),
            script.to_string_lossy().into_owned(),
        ];
        self.run(&args)
    }

    pub fn remove_remote(&self, session_id: &str, remote: &str) -> Result<(), String> {
        if !validate_remote_path(session_id, remote) {
            return Err(format!("Invalid remote path '{remote}'."));
        }
        let args = vec![
            "rm".into(),
            "--session".into(),
            session_name(session_id),
            remote.to_string(),
        ];
        self.run(&args).map(|_| ())
    }
}

pub fn is_advisory_line(line: &str) -> bool {
    let t = line.trim();
    t.starts_with("[colab] A new version")
        || t.starts_with("[colab] You can run 'colab update")
        || t.starts_with("[colab] Run 'pip install")
        || t.starts_with("[colab] Notice:")
        || t.starts_with("[colab] To silence this check")
        || t.starts_with("[colab] Pruned ")
}

pub fn strip_advisory_lines(raw: &str) -> Vec<&str> {
    raw.lines()
        .map(|l| l.trim())
        .filter(|l| !l.is_empty() && !is_advisory_line(l))
        .collect()
}

pub fn extract_identity_email(output: &str) -> Option<String> {
    let prompt_prefix = "Enter the authorization code:";
    let mut is_oauth2 = false;
    let mut emails = Vec::new();
    for raw in output.lines() {
        let line = raw
            .strip_prefix(prompt_prefix)
            .map(str::trim_start)
            .unwrap_or(raw)
            .trim();
        if line == "Auth provider: oauth2" {
            is_oauth2 = true;
        } else if line.starts_with("Auth provider:") {
            return None;
        } else if let Some(email) = line.strip_prefix("Email:") {
            let e = email.trim();
            if e.contains('@') && !e.chars().any(char::is_whitespace) {
                emails.push(e.to_string());
            } else {
                return None;
            }
        }
    }
    if is_oauth2 && emails.len() == 1 {
        emails.pop()
    } else {
        None
    }
}

pub fn parse_usage(raw: &str) -> Result<AccountUsage, String> {
    let mut balance: Option<f64> = None;
    let mut rate: Option<f64> = None;
    let mut active: Option<u32> = None;
    for line in strip_advisory_lines(raw) {
        if let Some(rest) = line.strip_prefix("Current balance:") {
            let num = rest.trim().split_whitespace().next().unwrap_or("");
            balance = Some(num.parse::<f64>().map_err(|_| format!("Invalid balance line: {line}"))?);
        } else if let Some(rest) = line.strip_prefix("Usage rate:") {
            let num = rest.trim().split('/').next().unwrap_or("").trim();
            rate = Some(num.parse::<f64>().map_err(|_| format!("Invalid rate line: {line}"))?);
        } else if let Some(rest) = line.strip_prefix("Active assignments:") {
            active = Some(rest.trim().parse::<u32>().map_err(|_| format!("Invalid assignments line: {line}"))?);
        } else {
            return Err(format!("Unexpected usage line: {line}"));
        }
    }
    Ok(AccountUsage {
        balance: balance.ok_or_else(|| "Missing balance in usage output.".to_string())?,
        units_per_hour: rate.ok_or_else(|| "Missing usage rate in usage output.".to_string())?,
        active_assignments: active.ok_or_else(|| "Missing active assignments in usage output.".to_string())?,
        observed_at: Utc::now().to_rfc3339(),
    })
}

pub fn parse_sessions(raw: &str) -> Result<Vec<Assignment>, String> {
    let mut out = Vec::new();
    for line in strip_advisory_lines(raw) {
        if line == "[colab] No active sessions found on server." || line == "[colab] No active sessions." {
            continue;
        }
        if line.starts_with('[') && line.contains(" | Hardware:") {
            let Some((left, right)) = line.split_once(']') else {
                return Err(format!("Malformed session line: {line}"));
            };
            let name = left.trim_start_matches('[').trim().to_string();
            let mut parts = right.split('|').map(str::trim);
            let endpoint = parts.next().unwrap_or("").to_string();
            let hardware = parts
                .find_map(|p| p.strip_prefix("Hardware:").map(|h| h.trim().to_string()))
                .unwrap_or_default();
            out.push(Assignment { name, endpoint, hardware });
        } else if line.starts_with("[colab]") {
            return Err(format!("Unexpected session line: {line}"));
        }
    }
    Ok(out)
}

pub fn is_allocation_ready(raw: &str) -> bool {
    strip_advisory_lines(raw)
        .iter()
        .any(|l| l.contains("Session READY."))
}

fn sanitize_detail(stderr: &str) -> Option<String> {
    for line in stderr.lines().rev() {
        let t = line.trim();
        if t.is_empty() {
            continue;
        }
        let cleaned: String = t.chars().take(240).collect();
        return Some(cleaned);
    }
    None
}
