use ar_dataset::{DatasetServer, detect_marketplace_root, mcp};
use serde_json::{Value, json};
use std::env;
use std::path::PathBuf;

fn main() {
    let args: Vec<String> = env::args().skip(1).collect();
    let mut marketplace_root: Option<PathBuf> = None;
    let mut default_dataset: Option<PathBuf> = None;
    let mut cli_op: Option<String> = None;
    let mut cli_json: String = "{}".to_string();

    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--marketplace-root" if i + 1 < args.len() => {
                marketplace_root = Some(PathBuf::from(&args[i + 1]));
                i += 2;
            }
            "--default-dataset" if i + 1 < args.len() => {
                default_dataset = Some(PathBuf::from(&args[i + 1]));
                i += 2;
            }
            "--cli" if i + 1 < args.len() => {
                cli_op = Some(args[i + 1].clone());
                i += 2;
            }
            "--json" if i + 1 < args.len() => {
                cli_json = args[i + 1].clone();
                i += 2;
            }
            _ => {
                eprintln!(
                    "Usage: ar-dataset-studio [--marketplace-root <dir>] [--default-dataset <dir>] [--cli <op> --json <json>]"
                );
                std::process::exit(2);
            }
        }
    }

    let mut server = DatasetServer {
        marketplace_root: marketplace_root.unwrap_or_else(detect_marketplace_root),
        default_dataset,
    };

    if let Some(op) = cli_op {
        let payload: Value = match serde_json::from_str(&cli_json) {
            Ok(v) => v,
            Err(e) => {
                eprintln!("{}", json!({ "error": "InvalidJson", "message": e.to_string() }));
                std::process::exit(2);
            }
        };
        match server.dispatch(&op, &payload) {
            Ok(val) => {
                println!("{}", serde_json::to_string(&val).unwrap_or_else(|_| "{}".into()));
                std::process::exit(0);
            }
            Err(msg) => {
                eprintln!("{}", json!({ "error": "DatasetError", "message": msg }));
                std::process::exit(1);
            }
        }
    }

    if let Err(e) = mcp::run_stdio(&mut server) {
        eprintln!("MCP stdio error: {e}");
        std::process::exit(1);
    }
}
