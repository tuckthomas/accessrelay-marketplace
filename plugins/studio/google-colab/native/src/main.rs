mod cli_bridge;
mod config;
mod ledger;
mod mcp;
mod recipes;
mod runner;
mod staging;

use config::HostConfig;
use mcp::{McpHandler, ResourceDef, ToolDef};
use runner::ColabService;
use serde_json::{Value, json};
use std::env;
use std::path::PathBuf;

struct ColabMcpServer {
    service: ColabService,
}

impl McpHandler for ColabMcpServer {
    fn server_name(&self) -> &str {
        "ar-colab-mcp"
    }

    fn server_version(&self) -> &str {
        env!("CARGO_PKG_VERSION")
    }

    fn tools(&self) -> Vec<ToolDef> {
        vec![
            ToolDef {
                name: "colab_status",
                description: "Read Google Colab account status, active/last job state, cleanup state, and owner lock status (pure Rust, zero GPU spend). Set refreshBalance=true for live balance.",
                input_schema: json!({
                    "type": "object",
                    "properties": { "refreshBalance": { "type": "boolean", "default": false } }
                }),
                read_only: true,
                idempotent: true,
            },
            ToolDef {
                name: "colab_list_recipes",
                description: "List all approved Google Colab training recipes and script availability.",
                input_schema: json!({ "type": "object", "properties": {} }),
                read_only: true,
                idempotent: true,
            },
            ToolDef {
                name: "colab_preview_job",
                description: "Run local dataset audit and staging validation without uploading or spending GPU units. Returns manifestSha256 approval digest.",
                input_schema: json!({
                    "type": "object",
                    "required": ["recipeId", "datasetPath"],
                    "properties": {
                        "recipeId": { "type": "string" },
                        "datasetPath": { "type": "string" },
                        "epochs": { "type": "integer", "default": 10 },
                        "maxDurationMinutes": { "type": "integer", "default": 30 },
                        "maxComputeUnits": { "type": "number", "default": 2.0 },
                        "cacheInDrive": { "type": "boolean", "default": false }
                    }
                }),
                read_only: true,
                idempotent: true,
            },
            ToolDef {
                name: "colab_start_session",
                description: "Use colab_submit_job (with uploadConsent=true) or --cli run-job to run an owned end-to-end Colab session safely without leaving orphaned GPUs.",
                input_schema: json!({ "type": "object", "properties": {} }),
                read_only: false,
                idempotent: false,
            },
            ToolDef {
                name: "colab_submit_job",
                description: "Run an approved previewed training job end-to-end on Colab (allocate -> upload -> execute -> download -> verify -> stop). Requires uploadConsent=true and exact manifestSha256.",
                input_schema: json!({
                    "type": "object",
                    "required": ["recipeId", "datasetPath", "manifestSha256"],
                    "properties": {
                        "recipeId": { "type": "string" },
                        "datasetPath": { "type": "string" },
                        "manifestSha256": { "type": "string" },
                        "epochs": { "type": "integer", "default": 10 },
                        "maxDurationMinutes": { "type": "integer", "default": 30 },
                        "maxComputeUnits": { "type": "number", "default": 2.0 },
                        "uploadConsent": { "type": "boolean", "default": false },
                        "cacheInDrive": { "type": "boolean", "default": false }
                    }
                }),
                read_only: false,
                idempotent: false,
            },
            ToolDef {
                name: "colab_observe_job",
                description: "Read latest job progress, phase, checkpoint epoch, and published candidate path.",
                input_schema: json!({
                    "type": "object",
                    "properties": {
                        "sessionId": { "type": "string" },
                        "jobId": { "type": "string" }
                    }
                }),
                read_only: true,
                idempotent: true,
            },
            ToolDef {
                name: "colab_cancel_job",
                description: "Stop and reconcile an owned Colab session.",
                input_schema: json!({ "type": "object", "properties": {} }),
                read_only: false,
                idempotent: true,
            },
            ToolDef {
                name: "colab_stop_session",
                description: "Stop the owned Google Colab GPU session and verify cleanup.",
                input_schema: json!({ "type": "object", "properties": {} }),
                read_only: false,
                idempotent: true,
            },
            ToolDef {
                name: "colab_reconcile",
                description: "Reconcile unconfirmed Colab session cleanup state and close ledger.",
                input_schema: json!({
                    "type": "object",
                    "properties": { "manualCleanupConfirmed": { "type": "boolean", "default": false } }
                }),
                read_only: false,
                idempotent: true,
            },
            ToolDef {
                name: "colab_list_candidates",
                description: "List downloaded candidate model folders under candidates/ with validation summaries.",
                input_schema: json!({ "type": "object", "properties": {} }),
                read_only: true,
                idempotent: true,
            },
        ]
    }

    fn resources(&self) -> Vec<ResourceDef> {
        vec![
            ResourceDef {
                uri: "colab://status",
                name: "colab_status",
                description: "Redacted Google Colab status snapshot.",
                mime_type: "application/json",
            },
            ResourceDef {
                uri: "colab://recipes",
                name: "colab_recipes",
                description: "Approved Google Colab training recipes.",
                mime_type: "application/json",
            },
            ResourceDef {
                uri: "colab://candidates",
                name: "colab_candidates",
                description: "Downloaded candidate models and validation metrics.",
                mime_type: "application/json",
            },
        ]
    }

    fn call_tool(&mut self, name: &str, args: Value) -> Result<Value, String> {
        match name {
            "colab_status" => {
                let refresh = args.get("refreshBalance").and_then(|v| v.as_bool()).unwrap_or(false);
                self.service.status(refresh)
            }
            "colab_list_recipes" => self.service.list_recipes(),
            "colab_list_candidates" => self.service.list_candidates(),
            "colab_observe_job" => self.service.status(false),
            "colab_preview_job" => self.service.preview_job(
                req_str(&args, "recipeId")?,
                req_str(&args, "datasetPath")?,
                args.get("epochs").and_then(|v| v.as_u64()).unwrap_or(10) as u32,
                args.get("maxDurationMinutes").and_then(|v| v.as_u64()).unwrap_or(30) as u32,
                args.get("maxComputeUnits").and_then(|v| v.as_f64()).unwrap_or(2.0),
                args.get("cacheInDrive").and_then(|v| v.as_bool()).unwrap_or(false),
            ),
            "colab_submit_job" => self.service.run_job(
                req_str(&args, "recipeId")?,
                req_str(&args, "datasetPath")?,
                req_str(&args, "manifestSha256")?,
                args.get("epochs").and_then(|v| v.as_u64()).unwrap_or(10) as u32,
                args.get("maxDurationMinutes").and_then(|v| v.as_u64()).unwrap_or(30) as u32,
                args.get("maxComputeUnits").and_then(|v| v.as_f64()).unwrap_or(2.0),
                args.get("uploadConsent").and_then(|v| v.as_bool()).unwrap_or(false),
                args.get("cacheInDrive").and_then(|v| v.as_bool()).unwrap_or(false),
            ),
            "colab_start_session" => Err(
                "Standalone Rust ar-colab-mcp runs GPU sessions atomically via colab_submit_job (with uploadConsent=true) to prevent orphaned runtimes."
                    .into(),
            ),
            "colab_cancel_job" | "colab_stop_session" => self.service.reconcile(false),
            "colab_reconcile" => {
                let manual = args.get("manualCleanupConfirmed").and_then(|v| v.as_bool()).unwrap_or(false);
                self.service.reconcile(manual)
            }
            other => Err(format!("Unknown tool '{other}'.")),
        }
    }

    fn read_resource(&mut self, uri: &str) -> Result<Value, String> {
        match uri {
            "colab://status" => self.service.status(false),
            "colab://recipes" => self.service.list_recipes(),
            "colab://candidates" => self.service.list_candidates(),
            _ => Err(format!("Resource not found: {uri}")),
        }
    }
}

fn req_str<'a>(args: &'a Value, key: &str) -> Result<&'a str, String> {
    args.get(key)
        .and_then(|v| v.as_str())
        .filter(|s| !s.trim().is_empty())
        .ok_or_else(|| format!("Missing required parameter '{key}'."))
}

fn main() {
    let args: Vec<String> = env::args().skip(1).collect();
    let mut data_dir: Option<PathBuf> = None;
    let mut marketplace_root: Option<PathBuf> = None;
    let mut python_exe: Option<String> = None;
    let mut rest: Vec<String> = Vec::new();

    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--data-dir" if i + 1 < args.len() => {
                data_dir = Some(PathBuf::from(&args[i + 1]));
                i += 2;
            }
            "--marketplace-root" if i + 1 < args.len() => {
                marketplace_root = Some(PathBuf::from(&args[i + 1]));
                i += 2;
            }
            "--python" if i + 1 < args.len() => {
                python_exe = Some(args[i + 1].clone());
                i += 2;
            }
            _ => {
                rest.push(args[i].clone());
                i += 1;
            }
        }
    }

    let service = ColabService::new(HostConfig::resolve(data_dir, marketplace_root, python_exe));

    if rest.first().map(String::as_str) == Some("--cli") {
        let cli_args = &rest[1..];
        let cmd = cli_args.first().map(String::as_str).unwrap_or("help");
        let res = run_cli(&service, cmd, &cli_args[1..]);
        match res {
            Ok(val) => {
                println!("{}", serde_json::to_string_pretty(&val).unwrap_or_else(|_| "{}".into()));
                std::process::exit(0);
            }
            Err(msg) => {
                eprintln!("{}", json!({ "error": "ColabError", "message": msg }));
                std::process::exit(1);
            }
        }
    }

    let mut server = ColabMcpServer { service };
    if let Err(e) = mcp::run_stdio(&mut server) {
        eprintln!("MCP stdio error: {e}");
        std::process::exit(1);
    }
}

fn run_cli(service: &ColabService, cmd: &str, args: &[String]) -> Result<Value, String> {
    let has = |flag: &str| args.iter().any(|a| a == flag);
    let get = |flag: &str| -> Option<&str> {
        args.iter()
            .position(|a| a == flag)
            .and_then(|i| args.get(i + 1))
            .map(String::as_str)
    };
    let req = |flag: &str| get(flag).ok_or_else(|| format!("Missing required option {flag}."));
    match cmd {
        "status" => service.status(has("--refresh")),
        "recipes" => service.list_recipes(),
        "candidates" => service.list_candidates(),
        "preview" => service.preview_job(
            req("--recipe")?,
            req("--dataset")?,
            get("--epochs").unwrap_or("10").parse().map_err(|_| "Invalid --epochs")?,
            get("--max-minutes").unwrap_or("30").parse().map_err(|_| "Invalid --max-minutes")?,
            get("--max-units").unwrap_or("2").parse().map_err(|_| "Invalid --max-units")?,
            has("--cache-in-drive"),
        ),
        "run-job" | "submit" => service.run_job(
            req("--recipe")?,
            req("--dataset")?,
            req("--manifest-sha256")?,
            get("--epochs").unwrap_or("10").parse().map_err(|_| "Invalid --epochs")?,
            get("--max-minutes").unwrap_or("30").parse().map_err(|_| "Invalid --max-minutes")?,
            get("--max-units").unwrap_or("2").parse().map_err(|_| "Invalid --max-units")?,
            has("--upload-consent"),
            has("--cache-in-drive"),
        ),
        "reconcile" | "stop-session" | "cancel" => service.reconcile(has("--manual")),
        "observe" => service.status(false),
        _ => Err("Commands: status [--refresh] | recipes | candidates | preview --recipe <id> --dataset <path> | run-job --recipe <id> --dataset <path> --manifest-sha256 <hex> --upload-consent | reconcile [--manual]".into()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use sha2::{Digest, Sha256};
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn make_temp(name: &str) -> PathBuf {
        let ts = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
        let d = std::env::temp_dir().join(format!("ar-colab-rs-{name}-{ts}"));
        fs::create_dir_all(&d).unwrap();
        d
    }

    #[test]
    fn cli_allowlist_blocks_forbidden_commands_and_args() {
        assert!(cli_bridge::validate_args(&["usage".into()]).is_ok());
        assert!(cli_bridge::validate_args(&["pay".into()]).is_err());
        assert!(cli_bridge::validate_args(&["stop".into(), "--all".into()]).is_err());
        assert!(cli_bridge::validate_args(&["exec".into(), "drivemount".into()]).is_err());
        assert!(!cli_bridge::validate_remote_path("abc", "/content/drive/MyDrive/secret"));
        assert!(!cli_bridge::validate_remote_path("abc", "/content/ar-abc/../other"));
    }

    struct FakeColab {
        running: bool,
        online: bool,
    }

    impl runner::SessionCli for FakeColab {
        fn stop(&self, _: &str) -> Result<(), String> {
            Err("The stop command failed.".into())
        }
        fn sessions(&self) -> Result<Vec<cli_bridge::Assignment>, String> {
            if !self.online {
                return Err("No connection.".into());
            }
            let owned = cli_bridge::Assignment { name: cli_bridge::session_name("s1"), ..Default::default() };
            Ok(if self.running { vec![owned] } else { Vec::new() })
        }
        fn usage(&self) -> Result<cli_bridge::AccountUsage, String> {
            Ok(cli_bridge::AccountUsage { balance: 97.5, ..Default::default() })
        }
    }

    // A session that may still run costs compute units. It must stay on record until Colab says it is gone.
    #[test]
    fn a_session_stays_on_record_until_colab_confirms_it_stopped() {
        let root = make_temp("settle");
        let ledger = ledger::Ledger::new(&root);
        let pending = ledger::PendingEntry { account: "a".into(), id: "s1".into(), reserved: 5.0, opening_balance: 100.0, endpoint: None };
        ledger.reserve(pending.clone()).unwrap();
        for fake in [FakeColab { running: true, online: true }, FakeColab { running: false, online: false }] {
            assert!(runner::settle(&ledger, &pending, &fake).is_err());
            assert!(ledger.load().unwrap().pending.is_some());
        }
        runner::settle(&ledger, &pending, &FakeColab { running: false, online: true }).unwrap();
        let state = ledger.load().unwrap();
        assert!(state.pending.is_none());
        assert_eq!(state.spent["a"], 2.5);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn parses_usage_and_sessions_with_advisory_banners() {
        let raw = "[colab] Pruned 1 stale local session(s).\n\
                   [colab] A new version of Colab CLI is available: 0.9.0\n\
                   Current balance: 398.15 compute units\n\
                   Usage rate: 0/hr\n\
                   Active assignments: 0\n";
        let usage = cli_bridge::parse_usage(raw).unwrap();
        assert!((usage.balance - 398.15).abs() < 1e-6);
        assert_eq!(usage.active_assignments, 0);

        let empty_sess = cli_bridge::parse_sessions("[colab] Notice: Minor fix\n[colab] No active sessions.\n").unwrap();
        assert!(empty_sess.is_empty());

        let one = cli_bridge::parse_sessions("[personal] ep-1 | Hardware: T4 | Shape: Standard | Variant: GPU\n").unwrap();
        assert_eq!(one.len(), 1);
        assert_eq!(one[0].hardware, "T4");
    }

    #[test]
    fn rejects_traversal_executables_and_secrets_in_staging() {
        let recipe = recipes::find_recipe("ball-detector-resnet18-3f-v1").unwrap();
        assert!(staging::validate_stage_file("dataset/session/labels.json", recipe).is_ok());
        assert!(staging::validate_stage_file("../evil.py", recipe).is_err());
        assert!(staging::validate_stage_file("dataset/bad.exe", recipe).is_err());
        assert!(staging::validate_stage_file("dataset/sessions.json", recipe).is_err());
        assert!(staging::validate_stage_file("dataset/oauth_token.json", recipe).is_err());
    }

    #[test]
    fn status_redacts_email_and_never_mutates_settings_and_enforces_ceilings() {
        let root = make_temp("status");
        let settings_path = root.join("colab-settings.json");
        let content = serde_json::to_string_pretty(&json!({
            "localOnly": false,
            "subscriberEmailLabel": "secret@example.invalid",
            "sessionUnitCeiling": 5.0,
            "reserveUnits": 10.0,
            "maxDurationMinutes": 45,
            "accelerator": "T4"
        }))
        .unwrap();
        fs::write(&settings_path, &content).unwrap();
        let before = hex::encode(Sha256::digest(fs::read(&settings_path).unwrap()));

        let svc = ColabService::new(HostConfig::resolve(Some(root.clone()), None, None));
        let st = svc.status(false).unwrap();
        assert_eq!(st["signedIn"], true);
        assert_eq!(st["runtime"], "rust");
        assert!(!serde_json::to_string(&st).unwrap().contains("secret@example.invalid"));

        assert!(svc.run_job("ball-detector-resnet18-3f-v1", root.to_str().unwrap(), "abc", 10, 30, 1.0, false, false).is_err());
        let s = svc.config.load_settings().unwrap();
        assert!(runner::validate_limits(&s, "ball-detector-resnet18-3f-v1", 10, 30, 99.0).is_err());

        // Candidate summary parsing
        let cdir = root.join("candidates").join("candidate-abc");
        fs::create_dir_all(&cdir).unwrap();
        fs::write(cdir.join("objects-fp16.onnx"), b"onnx").unwrap();
        fs::write(cdir.join("manifest.json"), b"{}").unwrap();
        fs::write(
            cdir.join("training-run.json"),
            serde_json::to_string(&json!({
                "architecture": { "backbone": "resnet18", "frames": 3 },
                "best": { "epoch": 15, "validation": { "visibleRecall": 0.7742, "precision": 0.8617 } }
            }))
            .unwrap(),
        )
        .unwrap();
        let cands = svc.list_candidates().unwrap();
        assert_eq!(cands["count"], 1);
        assert_eq!(cands["candidates"][0]["summary"]["backbone"], "resnet18");

        let after = hex::encode(Sha256::digest(fs::read(&settings_path).unwrap()));
        assert_eq!(before, after);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn account_id_matches_dotnet_sha256_guid_format() {
        let id = config::account_id_for("Test@Example.Invalid").unwrap();
        assert_eq!(id.len(), 36);
        assert_eq!(id, config::account_id_for("test@example.invalid").unwrap());
    }
}
