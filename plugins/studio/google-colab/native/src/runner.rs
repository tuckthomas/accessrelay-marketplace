use crate::cli_bridge::{AccountUsage, Assignment, ColabCli, session_name};
use crate::config::{HostConfig, account_id_for};
use crate::ledger::{Ledger, PendingEntry, acquire_owner_lock, is_owner_running, read_status_snapshot, write_status_snapshot};
use crate::recipes::{catalog, find_recipe, resolve_training_dir};
use crate::staging::{extract_and_verify_candidate, run_local_audit, stage_bundle};
use chrono::Utc;
use serde_json::{Map, Value, json};
use std::fs;
use std::path::{Path, PathBuf};
use uuid::Uuid;

pub struct ColabService {
    pub config: HostConfig,
}

pub trait SessionCli {
    fn stop(&self, session_id: &str) -> Result<(), String>;
    fn sessions(&self) -> Result<Vec<Assignment>, String>;
    fn usage(&self) -> Result<AccountUsage, String>;
}

impl SessionCli for ColabCli {
    fn stop(&self, session_id: &str) -> Result<(), String> {
        ColabCli::stop(self, session_id)
    }
    fn sessions(&self) -> Result<Vec<Assignment>, String> {
        ColabCli::sessions(self)
    }
    fn usage(&self) -> Result<AccountUsage, String> {
        ColabCli::usage(self)
    }
}

/// Stops the session and closes its record, but only once Colab no longer lists it.
/// Until then the record stays, which blocks new jobs and lets colab_stop_session try again.
pub fn settle(ledger: &Ledger, pending: &PendingEntry, cli: &dyn SessionCli) -> Result<Option<AccountUsage>, String> {
    let stopped = cli.stop(&pending.id);
    let name = session_name(&pending.id);
    let listed = cli.sessions().map(|all| all.iter().any(|a| a.name == name));
    if listed != Ok(false) {
        let reason = listed.err().or(stopped.err()).unwrap_or_else(|| "Colab still lists it.".into());
        return Err(format!(
            "Could not confirm that the Colab session stopped. It may still use compute units. Run colab_stop_session, or end it on colab.research.google.com. {reason}"
        ));
    }
    let usage = cli.usage().ok();
    // Without a balance, count all that was set aside instead of nothing.
    let spent = usage.as_ref().map_or(pending.reserved, |u| (pending.opening_balance - u.balance).max(0.0));
    ledger.close(&pending.account, spent)?;
    Ok(usage)
}

struct RemoveOnDrop(PathBuf);

impl Drop for RemoveOnDrop {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

impl ColabService {
    pub fn new(config: HostConfig) -> Self {
        Self { config }
    }

    pub fn status(&self, refresh_balance: bool) -> Result<Value, String> {
        let settings = self.config.load_settings()?;
        let signed_in = !settings.subscriber_email_label.trim().is_empty();
        let owner_running = is_owner_running(&self.config.data_dir);
        let snap = read_status_snapshot(&self.config.data_dir);
        let mp_configured = self.config.effective_marketplace(&settings).is_some();

        let (state_str, session_id, active_job_id, cleanup_str, failure_str, mut usage) =
            parse_snapshot_fields(snap.as_ref());

        let mut last_refreshed_at: Option<String> = None;
        let mut live_state = state_str;
        let mut live_failure = failure_str;

        if refresh_balance && !settings.local_only && signed_in {
            let venv = self.config.effective_venv(&settings);
            let cli = ColabCli::new(&venv, &self.config.data_dir);
            cli.verify_version()?;
            cli.verify_identity(&settings.subscriber_email_label)?;
            let live_usage = cli.usage()?;
            last_refreshed_at = Some(Utc::now().to_rfc3339());
            usage = Some(live_usage);
            if session_id.is_none() {
                live_state = "Ready".to_string();
                live_failure = "None".to_string();
            }
        }

        let job = snap.as_ref().and_then(|s| s.get("Job"));
        let phase = snap.as_ref().and_then(|s| s.get("Phase"));
        let job_state = job.and_then(|j| j.get("State")).and_then(map_job_state);
        let job_failure = job.and_then(|j| j.get("Failure")).and_then(map_failure);
        let phase_name = phase.and_then(|p| p.get("Phase")).and_then(map_phase);

        Ok(json!({
            "providerId": "google-colab",
            "providerName": "Google Colab",
            "signedIn": signed_in,
            "localOnly": settings.local_only,
            "accelerator": settings.accelerator,
            "includedAllowanceConfirmed": settings.included_allowance_confirmed,
            "includedUnitsAllowance": settings.included_units_allowance,
            "sessionUnitCeiling": settings.session_unit_ceiling,
            "reserveUnits": settings.reserve_units,
            "maxDurationMinutes": settings.max_duration_minutes,
            "state": live_state,
            "sessionId": session_id,
            "activeJobId": active_job_id,
            "cleanup": cleanup_str,
            "failure": live_failure,
            "accountUsage": usage,
            "lastRefreshedAt": last_refreshed_at,
            "ownerRunning": owner_running,
            "standaloneMcp": true,
            "runtime": "rust",
            "studioUnaffected": true,
            "marketplaceRootConfigured": mp_configured,
            "jobSessionId": snap.as_ref().and_then(|s| s.get("JobSessionId")).cloned().unwrap_or(Value::Null),
            "jobRecipeId": snap.as_ref().and_then(|s| s.get("JobRecipeId")).cloned().unwrap_or(Value::Null),
            "jobId": job.and_then(|j| j.get("JobId")).cloned().unwrap_or(Value::Null),
            "jobState": job_state,
            "jobFailure": job_failure,
            "percent": job.and_then(|j| j.get("Percent")).cloned().unwrap_or(json!(0)),
            "checkpointEpoch": snap.as_ref().and_then(|s| s.get("CheckpointEpoch")).cloned().unwrap_or(Value::Null),
            "phase": phase_name,
            "phaseMessage": phase.and_then(|p| p.get("Message")).cloned().unwrap_or(json!("")),
            "usesExistingUnitsOnly": true,
            "noAutomaticPurchases": true
        }))
    }

    pub fn list_recipes(&self) -> Result<Value, String> {
        let settings = self.config.load_settings()?;
        let mp = self.config.effective_marketplace(&settings);
        let recipes: Vec<Value> = catalog()
            .iter()
            .map(|r| {
                let avail = resolve_training_dir(mp.as_deref(), r.plugin_id)
                    .map(|d| d.join(r.audit_script).is_file() && d.join(r.entry_script).is_file())
                    .unwrap_or(false);
                json!({
                    "recipeId": r.recipe_id,
                    "pluginId": r.plugin_id,
                    "title": r.title,
                    "workload": r.workload,
                    "description": r.description,
                    "maxEpochs": r.max_epochs,
                    "minimumFreeMiB": r.minimum_free_mib,
                    "available": avail
                })
            })
            .collect();
        Ok(json!({
            "count": recipes.len(),
            "marketplaceRootConfigured": mp.is_some(),
            "recipes": recipes
        }))
    }

    pub fn list_candidates(&self) -> Result<Value, String> {
        let root = self.config.data_dir.join("candidates");
        let mut items: Vec<(std::time::SystemTime, Value)> = Vec::new();
        if root.is_dir()
            && let Ok(entries) = fs::read_dir(&root)
        {
            for entry in entries.flatten() {
                let p = entry.path();
                if !p.is_dir() {
                    continue;
                }
                let meta = fs::metadata(&p).ok();
                let mtime = meta
                    .and_then(|m| m.modified().ok())
                    .unwrap_or(std::time::SystemTime::UNIX_EPOCH);
                let name = entry.file_name().to_string_lossy().into_owned();
                let has_onnx = fs::read_dir(&p)
                    .map(|rd| {
                        rd.flatten().any(|f| {
                            f.path()
                                .extension()
                                .and_then(|e| e.to_str())
                                .is_some_and(|e| e.eq_ignore_ascii_case("onnx"))
                        })
                    })
                    .unwrap_or(false);
                let has_manifest = p.join("manifest.json").is_file();
                let run_path = p.join("training-run.json");
                let has_training_run = run_path.is_file();
                let summary = if has_training_run {
                    read_training_run_summary(&run_path)
                } else {
                    Value::Null
                };
                items.push((
                    mtime,
                    json!({
                        "name": name,
                        "path": p.to_string_lossy(),
                        "hasOnnx": has_onnx,
                        "hasManifest": has_manifest,
                        "hasTrainingRun": has_training_run,
                        "summary": summary
                    }),
                ));
            }
        }
        items.sort_by(|a, b| b.0.cmp(&a.0));
        let candidates: Vec<Value> = items.into_iter().map(|(_, v)| v).collect();
        Ok(json!({
            "candidateDirectory": root.to_string_lossy(),
            "count": candidates.len(),
            "candidates": candidates
        }))
    }

    pub fn preview_job(
        &self,
        recipe_id: &str,
        dataset_path: &str,
        epochs: u32,
        max_minutes: u32,
        max_units: f64,
        cache_in_drive: bool,
    ) -> Result<Value, String> {
        let settings = self.config.load_settings()?;
        validate_limits(&settings, recipe_id, epochs, max_minutes, max_units)?;
        let recipe = find_recipe(recipe_id).ok_or_else(|| format!("Unknown recipe '{recipe_id}'."))?;
        let mp = self
            .config
            .effective_marketplace(&settings)
            .ok_or_else(|| "Marketplace root not configured.".to_string())?;
        let training_dir = resolve_training_dir(Some(&mp), recipe.plugin_id)
            .ok_or_else(|| format!("Training directory missing for '{}'.", recipe.plugin_id))?;
        let ds_path = Path::new(dataset_path);
        if !ds_path.exists() {
            return Err(format!("Dataset path does not exist: {dataset_path}"));
        }
        let python = self.config.effective_python(&settings);
        let audit_summary = run_local_audit(&python, &training_dir, recipe, ds_path)?;
        let staging_root = self.config.data_dir.join("staging");
        let staged = stage_bundle(
            recipe,
            &training_dir,
            ds_path,
            &staging_root,
            &settings.subscriber_email_label,
            epochs,
            audit_summary,
            cache_in_drive,
        )?;
        let _ = fs::remove_dir_all(&staged.staging_dir);

        Ok(json!({
            "recipeId": staged.recipe_id,
            "workload": staged.workload,
            "auditPassed": staged.audit_passed,
            "auditSummary": staged.audit_summary,
            "fileCount": staged.file_count,
            "totalBytes": staged.total_bytes,
            "categories": staged.categories,
            "signedIn": !settings.subscriber_email_label.trim().is_empty(),
            "manifestSha256": staged.manifest_sha256,
            "epochs": epochs,
            "maxDurationMinutes": max_minutes,
            "maxComputeUnits": max_units,
            "candidateOnly": true,
            "note": "Candidates download to a separate folder and never replace active models automatically."
        }))
    }

    pub fn reconcile(&self, _manual: bool) -> Result<Value, String> {
        let settings = self.config.load_settings()?;
        let _lock = acquire_owner_lock(&self.config.data_dir)?;
        let ledger = Ledger::new(&self.config.data_dir);
        let state = ledger.load()?;
        if let Some(pending) = state.pending {
            let venv = self.config.effective_venv(&settings);
            let cli = ColabCli::new(&venv, &self.config.data_dir);
            cli.verify_version()?;
            cli.verify_identity(&settings.subscriber_email_label)?;
            settle(&ledger, &pending, &cli)?;
        }
        self.status(true)
    }

    #[allow(clippy::too_many_arguments)]
    pub fn run_job(
        &self,
        recipe_id: &str,
        dataset_path: &str,
        manifest_sha256: &str,
        epochs: u32,
        max_minutes: u32,
        max_units: f64,
        upload_consent: bool,
        cache_in_drive: bool,
    ) -> Result<Value, String> {
        if !upload_consent {
            return Err("Set uploadConsent=true after reviewing preview before running a Colab GPU job.".into());
        }
        let settings = self.config.load_settings()?;
        if settings.local_only {
            return Err("Google Colab is in local-only mode.".into());
        }
        validate_limits(&settings, recipe_id, epochs, max_minutes, max_units)?;
        let account_id = account_id_for(&settings.subscriber_email_label)
            .ok_or_else(|| "Google Colab account is not signed in.".to_string())?;
        let recipe = find_recipe(recipe_id).ok_or_else(|| format!("Unknown recipe '{recipe_id}'."))?;
        let mp = self
            .config
            .effective_marketplace(&settings)
            .ok_or_else(|| "Marketplace root not configured.".to_string())?;
        let training_dir = resolve_training_dir(Some(&mp), recipe.plugin_id)
            .ok_or_else(|| format!("Training directory missing for '{}'.", recipe.plugin_id))?;
        let ds_path = Path::new(dataset_path);
        let python = self.config.effective_python(&settings);
        let audit_summary = run_local_audit(&python, &training_dir, recipe, ds_path)?;
        let staging_root = self.config.data_dir.join("staging");
        let staged = stage_bundle(
            recipe,
            &training_dir,
            ds_path,
            &staging_root,
            &settings.subscriber_email_label,
            epochs,
            audit_summary,
            cache_in_drive,
        )?;
        let _staging = RemoveOnDrop(staged.staging_dir.clone());
        if !staged.manifest_sha256.eq_ignore_ascii_case(manifest_sha256.trim()) {
            return Err("Approval digest mismatch. Re-run preview on the current dataset/settings.".into());
        }

        let _lock = acquire_owner_lock(&self.config.data_dir)?;
        let ledger = Ledger::new(&self.config.data_dir);
        let venv = self.config.effective_venv(&settings);
        let cli = ColabCli::new(&venv, &self.config.data_dir);
        cli.verify_version()?;
        cli.verify_identity(&settings.subscriber_email_label)?;
        let before = cli.usage()?;
        if before.balance - settings.reserve_units < max_units {
            return Err("Insufficient compute units above configured reserve.".into());
        }

        let session_id = Uuid::new_v4().to_string();
        let job_id = Uuid::new_v4().to_string();
        let pending = PendingEntry {
            account: account_id.clone(),
            id: session_id.clone(),
            reserved: max_units,
            opening_balance: before.balance,
            endpoint: None,
        };
        ledger.reserve(pending.clone())?;

        let run_result = (|| -> Result<Value, String> {
            cli.allocate(&session_id, &settings.accelerator)?;
            let sessions = cli.sessions()?;
            let expected_name = session_name(&session_id);
            if let Some(a) = sessions.iter().find(|a| a.name == expected_name) {
                ledger.bind_endpoint(a.endpoint.clone())?;
            }
            let remote_prefix = format!("/content/{expected_name}-job-{}", job_id.replace('-', ""));
            let remote_in = format!("{remote_prefix}-inputs.zip");
            let remote_out = format!("{remote_prefix}-outputs.zip");
            let local_runner = staged.staging_dir.join("runner.py");
            let local_out = staged.staging_dir.join("outputs.zip");

            let _ = write_status_snapshot(
                &self.config.data_dir,
                &json!({
                    "Account": account_id,
                    "ProcessId": std::process::id(),
                    "UpdatedAt": Utc::now().to_rfc3339(),
                    "Status": { "State": 3, "SessionId": session_id, "ActiveJobId": job_id, "Cleanup": 1, "Failure": 0 },
                    "JobSessionId": session_id,
                    "JobRecipeId": recipe_id,
                    "Job": { "JobId": job_id, "State": 1, "Failure": 0, "Percent": 15 },
                    "Phase": { "JobId": job_id, "Phase": 2, "Percent": 15, "Message": "Uploading dataset." }
                }),
            );

            cli.upload(&session_id, &staged.archive_path, &remote_in)?;
            let mut opts_json = serde_json::to_string(&recipe.options).unwrap_or_else(|_| "[]".into());
            if opts_json.is_empty() {
                opts_json = "[]".into();
            }
            let script = format!(
                "import json, pathlib, subprocess, sys, zipfile\n\
                 work = pathlib.Path('/content/ar_work_{jid}')\n\
                 work.mkdir(parents=True, exist_ok=True)\n\
                 with zipfile.ZipFile('{rin}') as z: z.extractall(work)\n\
                 out_dir = work / 'out'\n\
                 out_dir.mkdir(exist_ok=True)\n\
                 cmd = [sys.executable, str(work / '{entry}'), '--sessions', str(work / 'dataset'), '--epochs', '{epochs}', '--out', str(out_dir)] + {opts}\n\
                 res = subprocess.run(cmd, cwd=work)\n\
                 if res.returncode != 0: raise RuntimeError(f'Recipe exited {{res.returncode}}')\n\
                 with zipfile.ZipFile('{rout}', 'w', zipfile.ZIP_DEFLATED) as z:\n\
                     for p in out_dir.rglob('*'):\n\
                         if p.is_file(): z.write(p, p.relative_to(out_dir))\n\
                 print('AR_COLAB_DONE')\n",
                jid = job_id.replace('-', ""),
                rin = remote_in,
                entry = recipe.entry_script,
                epochs = epochs,
                opts = opts_json,
                rout = remote_out
            );
            fs::write(&local_runner, script).map_err(|e| e.to_string())?;
            cli.exec_file(&session_id, &local_runner, (max_minutes as u64) * 60)?;
            cli.download(&session_id, &remote_out, &local_out)?;
            let _ = cli.remove_remote(&session_id, &remote_in);
            let _ = cli.remove_remote(&session_id, &remote_out);

            let published = extract_and_verify_candidate(
                &local_out,
                &self.config.data_dir.join("quarantine"),
                &self.config.data_dir.join("candidates"),
                &job_id,
                recipe,
            )?;
            Ok(json!({
                "sessionId": session_id,
                "jobId": job_id,
                "recipeId": recipe_id,
                "state": "Completed",
                "publishedDirectory": published.to_string_lossy()
            }))
        })();

        // Whatever happened above, the session must stop.
        let settled = settle(&ledger, &pending, &cli);

        let final_state = if run_result.is_ok() { 2 } else { 3 };
        let final_msg = if run_result.is_ok() {
            "Candidate downloaded and validated."
        } else {
            "Training failed."
        };
        let _ = write_status_snapshot(
            &self.config.data_dir,
            &json!({
                "Account": account_id,
                "ProcessId": std::process::id(),
                "UpdatedAt": Utc::now().to_rfc3339(),
                // 6, 3 and 13 are CleanupUnconfirmed, Unconfirmed and CleanupRequired in ColabContracts.cs.
                "Status": match &settled {
                    Ok(after) => json!({ "State": 1, "SessionId": Value::Null, "ActiveJobId": Value::Null, "AccountUsage": after, "Cleanup": 0, "Failure": 0 }),
                    Err(_) => json!({ "State": 6, "SessionId": session_id, "ActiveJobId": Value::Null, "Cleanup": 3, "Failure": 13 }),
                },
                "JobSessionId": session_id,
                "JobRecipeId": recipe_id,
                "Job": { "JobId": job_id, "State": final_state, "Failure": 0, "Percent": if run_result.is_ok() { 100 } else { 0 } },
                "Phase": { "JobId": job_id, "Phase": 7, "Percent": if run_result.is_ok() { 100 } else { 0 }, "Message": final_msg }
            }),
        );
        match (run_result, settled) {
            (result, Ok(_)) => result,
            (Ok(done), Err(warning)) => Err(format!("{warning} The training result was saved: {}", done["publishedDirectory"].as_str().unwrap_or(""))),
            (Err(error), Err(warning)) => Err(format!("{warning} The job itself also failed: {error}")),
        }
    }
}

pub fn validate_limits(
    settings: &crate::config::ColabSettings,
    recipe_id: &str,
    epochs: u32,
    max_minutes: u32,
    max_units: f64,
) -> Result<(), String> {
    let recipe = find_recipe(recipe_id).ok_or_else(|| format!("Unknown recipe '{recipe_id}'."))?;
    if epochs == 0 || epochs > recipe.max_epochs {
        return Err(format!("Epochs must be between 1 and {}.", recipe.max_epochs));
    }
    if max_minutes == 0 || max_minutes > settings.max_duration_minutes.max(1) {
        return Err(format!(
            "Requested maxDurationMinutes ({max_minutes}) exceeds configured limit ({}).",
            settings.max_duration_minutes
        ));
    }
    if !max_units.is_finite() || max_units <= 0.0 || max_units > settings.session_unit_ceiling {
        return Err(format!(
            "Requested maxComputeUnits ({max_units}) exceeds configured ceiling ({}).",
            settings.session_unit_ceiling
        ));
    }
    Ok(())
}

fn parse_snapshot_fields(
    snap: Option<&Value>,
) -> (String, Option<String>, Option<String>, String, String, Option<AccountUsage>) {
    let Some(s) = snap else {
        return ("Disconnected".into(), None, None, "None".into(), "None".into(), None);
    };
    let st = s.get("Status");
    let state = st
        .and_then(|x| x.get("State"))
        .and_then(map_session_state)
        .unwrap_or("Disconnected")
        .to_string();
    let sid = st
        .and_then(|x| x.get("SessionId"))
        .and_then(|v| v.as_str())
        .map(str::to_string);
    let jid = st
        .and_then(|x| x.get("ActiveJobId"))
        .and_then(|v| v.as_str())
        .map(str::to_string);
    let cleanup = st
        .and_then(|x| x.get("Cleanup"))
        .and_then(map_cleanup)
        .unwrap_or("None")
        .to_string();
    let failure = st
        .and_then(|x| x.get("Failure"))
        .and_then(map_failure)
        .unwrap_or("None")
        .to_string();
    let usage = st.and_then(|x| x.get("AccountUsage")).and_then(|u| {
        Some(AccountUsage {
            balance: u.get("Balance")?.as_f64()?,
            units_per_hour: u.get("UnitsPerHour")?.as_f64()?,
            active_assignments: u.get("ActiveAssignments")?.as_u64()? as u32,
            observed_at: u.get("ObservedAt")?.as_str()?.to_string(),
        })
    });
    (state, sid, jid, cleanup, failure, usage)
}

fn map_session_state(v: &Value) -> Option<&'static str> {
    match v.as_u64()? {
        0 => Some("Disconnected"),
        1 => Some("Ready"),
        2 => Some("Starting"),
        3 => Some("Running"),
        4 => Some("Stopping"),
        5 => Some("Stopped"),
        6 => Some("CleanupUnconfirmed"),
        _ => Some("Disconnected"),
    }
}

fn map_cleanup(v: &Value) -> Option<&'static str> {
    match v.as_u64()? {
        0 => Some("None"),
        1 => Some("Pending"),
        2 => Some("Confirmed"),
        3 => Some("Unconfirmed"),
        _ => Some("None"),
    }
}

fn map_job_state(v: &Value) -> Option<&'static str> {
    match v.as_u64()? {
        0 => Some("Pending"),
        1 => Some("Running"),
        2 => Some("Completed"),
        3 => Some("Failed"),
        4 => Some("Cancelled"),
        _ => None,
    }
}

fn map_phase(v: &Value) -> Option<&'static str> {
    match v.as_u64()? {
        0 => Some("Idle"),
        2 => Some("Uploading"),
        3 => Some("Executing"),
        7 => Some("Completed"),
        _ => Some("Working"),
    }
}

fn map_failure(v: &Value) -> Option<&'static str> {
    match v.as_u64()? {
        0 => Some("None"),
        _ => Some("Error"),
    }
}

fn read_training_run_summary(path: &Path) -> Value {
    let Ok(raw) = fs::read_to_string(path) else {
        return Value::Null;
    };
    let Ok(root) = serde_json::from_str::<Value>(&raw) else {
        return Value::Null;
    };
    let mut out = Map::new();
    if let Some(arch) = root.get("architecture") {
        for k in ["backbone", "frames", "width", "name"] {
            if let Some(v) = arch.get(k) {
                out.insert(k.to_string(), v.clone());
            }
        }
    }
    if let Some(best) = root.get("best") {
        if let Some(ep) = best.get("epoch") {
            out.insert("bestEpoch".to_string(), ep.clone());
        }
        if let Some(val) = best.get("validation") {
            for k in [
                "visibleRecall",
                "occludedRecall",
                "precision",
                "falseBallsPerThousandEmptyFrames",
                "medianCenterErrorDiameters",
            ] {
                if let Some(v) = val.get(k) {
                    out.insert(k.to_string(), v.clone());
                }
            }
        }
    }
    Value::Object(out)
}
