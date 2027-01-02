use serde::Serialize;
use std::fs;
use std::path::{Path, PathBuf};

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Recipe {
    pub recipe_id: &'static str,
    pub plugin_id: &'static str,
    pub title: &'static str,
    pub workload: &'static str,
    pub description: &'static str,
    pub audit_script: &'static str,
    pub entry_script: &'static str,
    pub minimum_free_mib: u32,
    pub max_epochs: u32,
    pub max_duration_minutes: u32,
    pub max_file_count: usize,
    pub max_total_bytes: u64,
    pub max_output_bytes: u64,
    pub allowed_extensions: &'static [&'static str],
    pub expected_outputs: &'static [&'static str],
    pub options: &'static [&'static str],
    pub license: &'static str,
}

const POLICY_EXTS: &[&str] = &[".json", ".jsonl", ".csv", ".parquet", ".npy", ".npz", ".py", ".yaml", ".yml"];
const VISION_EXTS: &[&str] = &[".json", ".jsonl", ".csv", ".npy", ".npz", ".png", ".jpg", ".jpeg", ".bgra", ".py", ".yaml", ".yml"];
const BALL_EXTS: &[&str] = &[".json", ".npz", ".py"];
const MODEL_OUTS: &[&str] = &["manifest.json", "training-run.json"];
const EXP_OUTS: &[&str] = &["experiment-results.json"];

pub fn catalog() -> &'static [Recipe] {
    &[
        Recipe {
            recipe_id: "policy-imitation-v1",
            plugin_id: "nba2k27-autopilot",
            title: "Autopilot ML imitation policy training",
            workload: "PolicyTraining",
            description: "Behavioral cloning on game-split possessions; exports ONNX candidate and manifest only.",
            audit_script: "Audit-AutopilotDataset.py",
            entry_script: "Train-AutopilotPolicy.py",
            minimum_free_mib: 2048,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 256,
            max_total_bytes: 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: POLICY_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &[],
            license: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)",
        },
        Recipe {
            recipe_id: "policy-experiment-v1",
            plugin_id: "nba2k27-autopilot",
            title: "Autopilot ML policy experiment",
            workload: "PolicyExperiment",
            description: "Bounded architecture/seed experiment comparing imitation policy variants.",
            audit_script: "Audit-AutopilotDataset.py",
            entry_script: "Train-AutopilotPolicy.py",
            minimum_free_mib: 2048,
            max_epochs: 100,
            max_duration_minutes: 120,
            max_file_count: 256,
            max_total_bytes: 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: POLICY_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &[],
            license: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)",
        },
        Recipe {
            recipe_id: "vision-train-v1",
            plugin_id: "nba2k27-auto-green",
            title: "Auto-Green vision model training",
            workload: "VisionTraining",
            description: "Reviewed vision dataset trained remotely with CUDA, evaluated and promoted locally.",
            audit_script: "Audit-VisionDataset.py",
            entry_script: "Train-VisionModel.py",
            minimum_free_mib: 4096,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 512 * 1024 * 1024,
            allowed_extensions: VISION_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &[],
            license: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)",
        },
        Recipe {
            recipe_id: "vision-experiments-v1",
            plugin_id: "nba2k27-auto-green",
            title: "Auto-Green vision experiments",
            workload: "VisionExperiment",
            description: "Bounded vision experiments returning metrics and optional candidate bundle.",
            audit_script: "Audit-VisionDataset.py",
            entry_script: "Run-VisionExperiments.py",
            minimum_free_mib: 4096,
            max_epochs: 100,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 512 * 1024 * 1024,
            allowed_extensions: VISION_EXTS,
            expected_outputs: EXP_OUTS,
            options: &[],
            license: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)",
        },
        Recipe {
            recipe_id: "ball-detector-train-v1",
            plugin_id: "nba2k27-dribble-moves",
            title: "NBA 2K27 ball detector training",
            workload: "VisionTraining",
            description: "Trains the ball and rim detector on reviewed pictures. The held-out test stays on this PC.",
            audit_script: "Audit-BallDataset.py",
            entry_script: "Train-BallDetector.py",
            minimum_free_mib: 4096,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: BALL_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &["--repeat", "4"],
            license: "Own network, no outside checkpoint. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
        },
        Recipe {
            recipe_id: "ball-detector-more-balls-v1",
            plugin_id: "nba2k27-dribble-moves",
            title: "NBA 2K27 ball detector: extra drawn balls",
            workload: "VisionTraining",
            description: "The same training with up to three extra balls placed in each picture. Compare both on the validation games.",
            audit_script: "Audit-BallDataset.py",
            entry_script: "Train-BallDetector.py",
            minimum_free_mib: 4096,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: BALL_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &["--repeat", "4", "--extra-balls", "3"],
            license: "Own network, no outside checkpoint. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
        },
        Recipe {
            recipe_id: "ball-detector-three-pictures-v1",
            plugin_id: "nba2k27-dribble-moves",
            title: "NBA 2K27 ball detector: three pictures",
            workload: "VisionTraining",
            description: "The same training with the two pictures before each one. Compare both on the validation games.",
            audit_script: "Audit-BallDataset.py",
            entry_script: "Train-BallDetector.py",
            minimum_free_mib: 4096,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: BALL_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &["--repeat", "4", "--frames", "3"],
            license: "Own network, no outside checkpoint. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
        },
        Recipe {
            recipe_id: "ball-detector-plain-balls-v1",
            plugin_id: "nba2k27-dribble-moves",
            title: "NBA 2K27 ball detector: without ball color changes",
            workload: "VisionTraining",
            description: "The same training without new colors and patterns on the ball. It shows whether those changes help.",
            audit_script: "Audit-BallDataset.py",
            entry_script: "Train-BallDetector.py",
            minimum_free_mib: 4096,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: BALL_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &["--repeat", "4", "--no-local"],
            license: "Own network, no outside checkpoint. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
        },
        Recipe {
            recipe_id: "ball-detector-resnet18-v1",
            plugin_id: "nba2k27-dribble-moves",
            title: "NBA 2K27 ball detector: ResNet-18 pretrained (1 picture + extra balls)",
            workload: "VisionTraining",
            description: "Pretrained BSD-3-Clause ResNet-18 encoder with a stride-4 FPN head and up to three extra balls.",
            audit_script: "Audit-BallDataset.py",
            entry_script: "Train-BallDetector.py",
            minimum_free_mib: 4096,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: BALL_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &["--repeat", "4", "--backbone", "resnet18", "--width", "96", "--extra-balls", "3", "--rate", "0.001"],
            license: "Torchvision ResNet-18 (BSD-3-Clause) + 0BSD FPN head. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
        },
        Recipe {
            recipe_id: "ball-detector-resnet18-3f-v1",
            plugin_id: "nba2k27-dribble-moves",
            title: "NBA 2K27 ball detector: ResNet-18 pretrained (3 pictures + extra balls)",
            workload: "VisionTraining",
            description: "Pretrained BSD-3-Clause ResNet-18 encoder with 3-frame input, stride-4 FPN head, and up to three extra balls.",
            audit_script: "Audit-BallDataset.py",
            entry_script: "Train-BallDetector.py",
            minimum_free_mib: 4096,
            max_epochs: 200,
            max_duration_minutes: 120,
            max_file_count: 512,
            max_total_bytes: 2 * 1024 * 1024 * 1024,
            max_output_bytes: 256 * 1024 * 1024,
            allowed_extensions: BALL_EXTS,
            expected_outputs: MODEL_OUTS,
            options: &["--repeat", "4", "--backbone", "resnet18", "--width", "96", "--frames", "3", "--extra-balls", "3", "--rate", "0.001"],
            license: "Torchvision ResNet-18 (BSD-3-Clause) + 0BSD FPN head. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
        },
    ]
}

pub fn find_recipe(id: &str) -> Option<&'static Recipe> {
    catalog().iter().find(|r| r.recipe_id == id)
}

pub fn resolve_training_dir(marketplace_root: Option<&Path>, plugin_id: &str) -> Option<PathBuf> {
    let mp = marketplace_root?;
    let plugins_dir = mp.join("plugins");
    let direct = plugins_dir.join(plugin_id).join("training");
    if direct.is_dir() {
        return Some(direct);
    }
    if let Ok(entries) = fs::read_dir(&plugins_dir) {
        for entry in entries.flatten() {
            let nested = entry.path().join(plugin_id).join("training");
            if nested.is_dir() {
                return Some(nested);
            }
        }
    }
    None
}
