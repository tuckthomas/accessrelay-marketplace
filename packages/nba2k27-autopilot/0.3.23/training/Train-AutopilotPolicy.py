#!/usr/bin/env python3
"""Reproducible PyTorch behavioral-cloning trainer for NBA 2K27 Autopilot.

Offline only: audits the dataset before training, enforces bounded epochs and
wall-clock limits, masks illegal actions in logits/loss, computes train-only
feature normalization, and exports into a fresh output directory.

Exit codes:
  0: completed successfully (promotionApproved is always false)
  2: invalid arguments, failed dataset audit, missing CUDA, or missing ONNX
  3: CUDA out-of-memory (no automatic retries)
"""
from __future__ import annotations

import argparse
import json
import math
from pathlib import Path
import random
import sys
import time
from typing import Any

_THIS_DIR = Path(__file__).resolve().parent
if str(_THIS_DIR) not in sys.path:
    sys.path.insert(0, str(_THIS_DIR))

from autopilot_ml_contract import (
    ACTION_VOCABULARY,
    CONTRACT_ID,
    COORDINATE_FRAME,
    FEATURE_NAMES,
    SCHEMA_VERSION,
    child_path,
    sha256_file,
)


def _load_audit_dataset():
    import importlib.util

    audit_path = _THIS_DIR / "Audit-AutopilotDataset.py"
    spec = importlib.util.spec_from_file_location("audit_autopilot_dataset", audit_path)
    if spec is None or spec.loader is None:
        raise ImportError(f"Could not load {audit_path}")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module.audit_dataset


def _ensure_fresh_dir(out_dir: Path) -> None:
    if out_dir.exists():
        if not out_dir.is_dir():
            raise ValueError(f"--out must be a directory path, not a file: {out_dir}")
        existing = list(out_dir.iterdir())
        if existing:
            raise ValueError(
                f"Refusing to overwrite non-empty output directory {out_dir}; pass a fresh directory"
            )
    else:
        out_dir.mkdir(parents=True, exist_ok=True)


def _load_split_arrays(manifest_path: Path, manifest: dict[str, Any], split: str):
    entry = manifest["splits"][split]
    split_path = child_path(manifest_path.parent, entry["file"])
    obs_rows: list[list[list[float]]] = []
    masks: list[list[float]] = []
    targets: list[int] = []
    with split_path.open("r", encoding="utf-8") as handle:
        for raw in handle:
            line = raw.strip()
            if not line:
                continue
            record = json.loads(line)
            obs_rows.append([frame["features"] for frame in record["observationWindow"]])
            masks.append([1.0 if v else 0.0 for v in record["eligibleMask"]])
            targets.append(int(record["chosenActionIndex"]))
    return obs_rows, masks, targets


def _compute_normalization(obs_train: list[list[list[float]]]) -> tuple[list[float], list[float]]:
    num_features = len(FEATURE_NAMES)
    count = 0
    mean = [0.0] * num_features
    m2 = [0.0] * num_features
    for seq in obs_train:
        for frame in seq:
            count += 1
            for i, val in enumerate(frame):
                delta = val - mean[i]
                mean[i] += delta / count
                delta2 = val - mean[i]
                m2[i] += delta * delta2
    std = []
    for i in range(num_features):
        variance = m2[i] / max(1, count)
        s = math.sqrt(max(0.0, variance))
        std.append(1.0 if s < 1e-6 else s)
    return mean, std


def _normalize_sequences(obs: list[list[list[float]]], mean: list[float], std: list[float]) -> list[list[list[float]]]:
    return [
        [[(val - mean[i]) / std[i] for i, val in enumerate(frame)] for frame in seq]
        for seq in obs
    ]


def build_policy_model(torch, arch: str, sequence_length: int, num_features: int, num_actions: int, hidden_size: int):
    nn = torch.nn

    class MlpPolicy(nn.Module):
        def __init__(self) -> None:
            super().__init__()
            self.net = nn.Sequential(
                nn.Flatten(start_dim=1),
                nn.Linear(sequence_length * num_features, hidden_size),
                nn.LayerNorm(hidden_size),
                nn.ReLU(),
                nn.Dropout(p=0.1),
                nn.Linear(hidden_size, hidden_size),
                nn.ReLU(),
                nn.Linear(hidden_size, num_actions),
            )

        def forward(self, observations, eligible_mask):
            logits = self.net(observations)
            return logits.masked_fill(eligible_mask < 0.5, -1e9)

    class GruPolicy(nn.Module):
        def __init__(self) -> None:
            super().__init__()
            self.gru = nn.GRU(
                input_size=num_features,
                hidden_size=hidden_size,
                num_layers=1,
                batch_first=True,
            )
            self.head = nn.Sequential(
                nn.Linear(hidden_size, hidden_size),
                nn.ReLU(),
                nn.Linear(hidden_size, num_actions),
            )

        def forward(self, observations, eligible_mask):
            output, _ = self.gru(observations)
            logits = self.head(output[:, -1, :])
            return logits.masked_fill(eligible_mask < 0.5, -1e9)

    if arch == "mlp":
        return MlpPolicy()
    if arch == "gru":
        return GruPolicy()
    raise ValueError(f"Unsupported architecture: {arch!r}")


def _write_json(path: Path, payload: dict[str, Any]) -> None:
    path.write_text(json.dumps(payload, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def _is_oom_error(torch, exc: BaseException) -> bool:
    oom_cls = getattr(torch.cuda, "OutOfMemoryError", None)
    if oom_cls is not None and isinstance(exc, oom_cls):
        return True
    return isinstance(exc, RuntimeError) and "out of memory" in str(exc).lower()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Train NBA 2K27 Autopilot behavioral-cloning policy.")
    parser.add_argument("--dataset-manifest", type=Path, required=True, help="Path to dataset-manifest.json.")
    parser.add_argument("--out", type=Path, required=True, help="Fresh output directory for artifacts.")
    parser.add_argument("--epochs", type=int, default=10, help="Number of epochs (1..200).")
    parser.add_argument("--arch", choices=("mlp", "gru"), default="mlp", help="Policy architecture.")
    parser.add_argument("--device", choices=("cpu", "cuda"), default="cpu", help="Compute device.")
    parser.add_argument("--seed", type=int, default=42, help="Deterministic RNG seed.")
    parser.add_argument("--max-seconds", type=float, default=600.0, help="Wall-clock training limit in seconds.")
    parser.add_argument("--batch-size", type=int, default=32, help="Mini-batch size.")
    parser.add_argument("--hidden-size", type=int, default=64, help="Hidden dimension size.")
    parser.add_argument("--lr", type=float, default=1e-3, help="AdamW learning rate.")
    parser.add_argument(
        "--allow-no-onnx",
        action="store_true",
        help="Allow saving PyTorch checkpoint without ONNX export if the onnx package is unavailable.",
    )
    args = parser.parse_args(argv)

    if not (1 <= args.epochs <= 200):
        print(json.dumps({"error": f"--epochs must be in 1..200, got {args.epochs}"}), file=sys.stderr)
        return 2
    if not math.isfinite(args.max_seconds) or args.max_seconds <= 0.0:
        print(json.dumps({"error": f"--max-seconds must be > 0, got {args.max_seconds}"}), file=sys.stderr)
        return 2
    if args.batch_size < 1:
        print(json.dumps({"error": f"--batch-size must be >= 1, got {args.batch_size}"}), file=sys.stderr)
        return 2
    if args.hidden_size < 8:
        print(json.dumps({"error": f"--hidden-size must be >= 8, got {args.hidden_size}"}), file=sys.stderr)
        return 2
    if not math.isfinite(args.lr) or args.lr <= 0.0:
        print(json.dumps({"error": f"--lr must be > 0, got {args.lr}"}), file=sys.stderr)
        return 2

    try:
        _ensure_fresh_dir(args.out)
    except (ValueError, OSError) as exc:
        print(json.dumps({"error": str(exc)}), file=sys.stderr)
        return 2

    config = {
        "datasetManifest": str(args.dataset_manifest.resolve()),
        "arch": args.arch,
        "device": args.device,
        "epochs": args.epochs,
        "seed": args.seed,
        "maxSeconds": args.max_seconds,
        "batchSize": args.batch_size,
        "hiddenSize": args.hidden_size,
        "lr": args.lr,
        "allowNoOnnx": args.allow_no_onnx,
    }

    # Pre-flight dataset integrity audit (refuses overlapping splits, bad hashes, leakage).
    audit_dataset = _load_audit_dataset()
    audit_report = audit_dataset(args.dataset_manifest)
    _write_json(args.out / "dataset-audit.json", audit_report)
    if not audit_report["passed"]:
        _write_json(args.out / "training-run.json", {
            "schemaVersion": SCHEMA_VERSION,
            "status": "failed_audit",
            "config": config,
            "errors": audit_report["errors"],
            "promotionApproved": False,
        })
        print(json.dumps({"error": "Dataset audit failed", "errors": audit_report["errors"][:5]}), file=sys.stderr)
        return 2

    try:
        import torch
    except ImportError as exc:
        _write_json(args.out / "training-run.json", {
            "schemaVersion": SCHEMA_VERSION,
            "status": "failed_dependency",
            "config": config,
            "error": f"PyTorch is required: {exc}",
            "promotionApproved": False,
        })
        print(json.dumps({"error": f"PyTorch is required: {exc}"}), file=sys.stderr)
        return 2

    onnx_mod = None
    onnx_version = None
    try:
        import onnx as _onnx
        onnx_mod = _onnx
        onnx_version = getattr(_onnx, "__version__", "unknown")
    except ImportError:
        if not args.allow_no_onnx:
            msg = "onnx package is not installed; install onnx (or pass --allow-no-onnx for PyTorch-only smoke tests)."
            _write_json(args.out / "training-run.json", {
                "schemaVersion": SCHEMA_VERSION,
                "status": "failed_dependency",
                "config": config,
                "error": msg,
                "promotionApproved": False,
            })
            print(json.dumps({"error": msg}), file=sys.stderr)
            return 2

    ort_mod = None
    ort_version = None
    try:
        import onnxruntime as _ort
        ort_mod = _ort
        ort_version = getattr(_ort, "__version__", "unknown")
    except ImportError:
        pass

    cuda_available = bool(torch.cuda.is_available())
    if args.device == "cuda" and not cuda_available:
        msg = "Requested --device cuda, but torch.cuda.is_available() is False. Refusing silent CPU fallback."
        _write_json(args.out / "training-run.json", {
            "schemaVersion": SCHEMA_VERSION,
            "status": "failed_device_unavailable",
            "config": config,
            "device": args.device,
            "cudaAvailable": False,
            "error": msg,
            "promotionApproved": False,
        })
        print(json.dumps({"error": msg}), file=sys.stderr)
        return 2

    # Determinism.
    random.seed(args.seed)
    torch.manual_seed(args.seed)
    if cuda_available:
        torch.cuda.manual_seed_all(args.seed)
    try:
        torch.use_deterministic_algorithms(True, warn_only=True)
    except Exception:
        pass

    manifest_path = args.dataset_manifest.resolve()
    dataset_manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    seq_len = int(dataset_manifest["sequenceLength"])
    num_features = len(FEATURE_NAMES)
    num_actions = len(ACTION_VOCABULARY)

    train_obs_raw, train_masks_raw, train_targets_raw = _load_split_arrays(manifest_path, dataset_manifest, "train")
    val_obs_raw, val_masks_raw, val_targets_raw = _load_split_arrays(manifest_path, dataset_manifest, "validation")

    norm_mean, norm_std = _compute_normalization(train_obs_raw)
    train_obs = _normalize_sequences(train_obs_raw, norm_mean, norm_std)
    val_obs = _normalize_sequences(val_obs_raw, norm_mean, norm_std)

    train_x = torch.tensor(train_obs, dtype=torch.float32)
    train_m = torch.tensor(train_masks_raw, dtype=torch.float32)
    train_y = torch.tensor(train_targets_raw, dtype=torch.long)

    val_x = torch.tensor(val_obs, dtype=torch.float32)
    val_m = torch.tensor(val_masks_raw, dtype=torch.float32)
    val_y = torch.tensor(val_targets_raw, dtype=torch.long)

    device = torch.device(args.device)
    model = build_policy_model(torch, args.arch, seq_len, num_features, num_actions, args.hidden_size).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.lr)
    criterion = torch.nn.CrossEntropyLoss()

    gen = torch.Generator().manual_seed(args.seed)
    train_ds = torch.utils.data.TensorDataset(train_x, train_m, train_y)
    train_loader = torch.utils.data.DataLoader(
        train_ds, batch_size=args.batch_size, shuffle=True, generator=gen, num_workers=0
    )

    losses: list[dict[str, Any]] = []
    start_time = time.monotonic()
    stopped_early_reason: str | None = None
    epochs_completed = 0

    try:
        for epoch in range(1, args.epochs + 1):
            if epoch > 1 and (time.monotonic() - start_time) >= args.max_seconds:
                stopped_early_reason = "max_seconds_reached"
                break

            model.train()
            running_loss = 0.0
            seen = 0
            for bx, bm, by in train_loader:
                if (time.monotonic() - start_time) >= args.max_seconds and epochs_completed >= 1:
                    stopped_early_reason = "max_seconds_reached"
                    break
                bx, bm, by = bx.to(device), bm.to(device), by.to(device)
                optimizer.zero_grad(set_to_none=True)
                logits = model(bx, bm)
                loss = criterion(logits, by)
                loss.backward()
                optimizer.step()
                running_loss += float(loss.item()) * bx.size(0)
                seen += bx.size(0)

            if seen == 0:
                stopped_early_reason = "max_seconds_reached"
                break

            train_loss = running_loss / seen

            model.eval()
            with torch.inference_mode():
                v_logits = model(val_x.to(device), val_m.to(device))
                val_loss = float(criterion(v_logits, val_y.to(device)).item())
                v_pred = v_logits.argmax(dim=-1).cpu()
                val_acc = float((v_pred == val_y).float().mean().item())
                val_illegal = int((val_m[torch.arange(val_y.size(0)), v_pred] < 0.5).sum().item())

            epochs_completed = epoch
            entry = {
                "epoch": epoch,
                "trainLoss": round(train_loss, 6),
                "valLoss": round(val_loss, 6),
                "valAcc": round(val_acc, 6),
                "valIllegalRequests": val_illegal,
            }
            losses.append(entry)
            pct = int(round((epoch / args.epochs) * 100.0))
            print(
                f"PROGRESS {pct} epoch={epoch}/{args.epochs} loss={train_loss:.6f} val_loss={val_loss:.6f} val_acc={val_acc:.4f}",
                flush=True,
            )
            if stopped_early_reason is not None:
                break

    except Exception as exc:
        elapsed = time.monotonic() - start_time
        is_oom = _is_oom_error(torch, exc)
        status = "failed_oom" if is_oom else "failed"
        _write_json(args.out / "training-run.json", {
            "schemaVersion": SCHEMA_VERSION,
            "status": status,
            "seed": args.seed,
            "config": config,
            "device": args.device,
            "cudaAvailable": cuda_available,
            "torchVersion": torch.__version__,
            "epochsRequested": args.epochs,
            "epochsCompleted": epochs_completed,
            "elapsedSeconds": round(elapsed, 4),
            "losses": losses,
            "error": str(exc),
            "promotionApproved": False,
        })
        print(json.dumps({"error": str(exc), "status": status}), file=sys.stderr)
        return 3 if is_oom else 2

    elapsed_seconds = round(time.monotonic() - start_time, 4)
    if epochs_completed == 0:
        msg = "Wall-clock limit expired before completing epoch 1"
        _write_json(args.out / "training-run.json", {
            "schemaVersion": SCHEMA_VERSION,
            "status": "failed_timeout",
            "config": config,
            "elapsedSeconds": elapsed_seconds,
            "error": msg,
            "promotionApproved": False,
        })
        print(json.dumps({"error": msg}), file=sys.stderr)
        return 2

    model_cpu = model.cpu().eval()

    # Save PyTorch checkpoint (supports reproducible fallback evaluation / inspection).
    ckpt_path = args.out / "autopilot-policy.pt"
    torch.save({
        "schemaVersion": SCHEMA_VERSION,
        "arch": args.arch,
        "hiddenSize": args.hidden_size,
        "sequenceLength": seq_len,
        "featureOrder": list(FEATURE_NAMES),
        "actionVocabulary": list(ACTION_VOCABULARY),
        "normalization": {"mean": norm_mean, "std": norm_std},
        "stateDict": model_cpu.state_dict(),
    }, ckpt_path)
    ckpt_sha = sha256_file(ckpt_path)

    # Export ONNX model when onnx is available.
    model_file: str | None = None
    model_sha: str | None = None
    onnx_exported = False
    model_path = args.out / "autopilot-policy.onnx"
    if onnx_mod is not None:
        dummy_obs = torch.zeros(1, seq_len, num_features, dtype=torch.float32)
        dummy_mask = torch.ones(1, num_actions, dtype=torch.float32)
        with torch.inference_mode():
            torch.onnx.export(
                model_cpu,
                (dummy_obs, dummy_mask),
                str(model_path),
                input_names=["observations", "eligible_mask"],
                output_names=["masked_logits"],
                dynamic_axes={
                    "observations": {0: "batch"},
                    "eligible_mask": {0: "batch"},
                    "masked_logits": {0: "batch"},
                },
                opset_version=17,
                dynamo=False,
                external_data=False,
            )
        onnx_mod.checker.check_model(onnx_mod.load(str(model_path)))
        model_file = model_path.name
        model_sha = sha256_file(model_path)
        onnx_exported = True

    # Build deterministic golden IO vectors (+ ONNX parity check if onnxruntime is installed).
    golden_count = min(4, val_x.size(0))
    g_obs = val_x[:golden_count]
    g_mask = val_m[:golden_count]
    with torch.inference_mode():
        g_logits = model_cpu(g_obs, g_mask)
        g_probs = torch.softmax(g_logits, dim=-1)
    g_preds = g_logits.argmax(dim=-1).tolist()

    onnx_parity_checked = False
    onnx_max_abs_diff: float | None = None
    if onnx_exported and ort_mod is not None:
        import numpy as np

        session = ort_mod.InferenceSession(str(model_path), providers=["CPUExecutionProvider"])
        ort_out = session.run(
            ["masked_logits"],
            {
                "observations": g_obs.numpy().astype(np.float32),
                "eligible_mask": g_mask.numpy().astype(np.float32),
            },
        )[0]
        onnx_max_abs_diff = float(np.max(np.abs(ort_out - g_logits.numpy())))
        onnx_parity_checked = True

    golden_io = {
        "schemaVersion": SCHEMA_VERSION,
        "datasetSha256": dataset_manifest["datasetSha256"],
        "split": "validation",
        "sampleCount": golden_count,
        "observations": g_obs.tolist(),
        "eligibleMask": g_mask.tolist(),
        "expectedActions": [ACTION_VOCABULARY[i] for i in val_y[:golden_count].tolist()],
        "pytorchLogits": g_logits.tolist(),
        "pytorchProbs": g_probs.tolist(),
        "pytorchPredictedActions": [ACTION_VOCABULARY[i] for i in g_preds],
        "onnxParityChecked": onnx_parity_checked,
        "onnxMaxAbsDiff": onnx_max_abs_diff,
    }
    _write_json(args.out / "golden-io.json", golden_io)

    final_val = losses[-1]
    manifest = {
        "schemaVersion": SCHEMA_VERSION,
        "contractId": CONTRACT_ID,
        "coordinateFrame": COORDINATE_FRAME,
        "modelFile": model_file,
        "modelSha256": model_sha,
        "onnxExported": onnx_exported,
        "checkpointFile": ckpt_path.name,
        "checkpointSha256": ckpt_sha,
        "inputNames": ["observations", "eligible_mask"],
        "outputNames": ["masked_logits"],
        "featureOrder": list(FEATURE_NAMES),
        "normalization": {
            "mean": norm_mean,
            "std": norm_std,
            "computedOnSplit": "train",
        },
        "actionVocabulary": list(ACTION_VOCABULARY),
        "sequenceLength": seq_len,
        "arch": args.arch,
        "hiddenSize": args.hidden_size,
        "datasetSha256": dataset_manifest["datasetSha256"],
        "supportedProfiles": ["nba2k27:offline-street-kings"],
        "runtimeRequirements": {
            "opsetVersion": 17,
            "onnxRuntime": True,
            "dynamicBatch": True,
            "maskValue": -1e9,
            "temporalResetRules": [
                "possession_change",
                "camera_cut",
                "goal_change",
                "profile_change",
                "manual_override",
                "stale_capture",
            ],
        },
        "validationResults": {
            "valLoss": final_val["valLoss"],
            "valAcc": final_val["valAcc"],
            "valIllegalRequests": final_val["valIllegalRequests"],
            "onnxParityChecked": onnx_parity_checked,
            "onnxMaxAbsDiff": onnx_max_abs_diff,
        },
        "promotionApproved": False,
    }
    _write_json(args.out / "manifest.json", manifest)

    status = "stopped_max_seconds" if stopped_early_reason else "completed"
    training_run = {
        "schemaVersion": SCHEMA_VERSION,
        "status": status,
        "stoppedEarlyReason": stopped_early_reason,
        "seed": args.seed,
        "config": config,
        "device": args.device,
        "cudaAvailable": cuda_available,
        "torchVersion": torch.__version__,
        "onnxVersion": onnx_version,
        "onnxRuntimeVersion": ort_version,
        "onnxExported": onnx_exported,
        "epochsRequested": args.epochs,
        "epochsCompleted": epochs_completed,
        "elapsedSeconds": elapsed_seconds,
        "losses": losses,
        "datasetSha256": dataset_manifest["datasetSha256"],
        "modelSha256": model_sha,
        "checkpointSha256": ckpt_sha,
        "parameterCount": sum(p.numel() for p in model_cpu.parameters()),
        "promotionApproved": False,
    }
    _write_json(args.out / "training-run.json", training_run)

    print(json.dumps({
        "status": status,
        "out": str(args.out.resolve()),
        "onnxExported": onnx_exported,
        "modelFile": model_file,
        "modelSha256": model_sha,
        "checkpointSha256": ckpt_sha,
        "epochsCompleted": epochs_completed,
        "valAcc": final_val["valAcc"],
        "promotionApproved": False,
    }))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
