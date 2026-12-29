#!/usr/bin/env python3
"""Local-only held-out evaluator for NBA 2K27 Autopilot policy models.

Verifies manifest.json and modelSha256 (or checkpointSha256 for PyTorch fallback),
evaluates on validation or test split, compares against a train-split majority
baseline, enforces zero out-of-zone requests, and NEVER approves promotion.
"""
from __future__ import annotations

import argparse
from collections import Counter
import importlib.util
import json
import math
from pathlib import Path
import sys
from typing import Any

_THIS_DIR = Path(__file__).resolve().parent
if str(_THIS_DIR) not in sys.path:
    sys.path.insert(0, str(_THIS_DIR))

from autopilot_ml_contract import (
    ACTION_TO_INDEX,
    ACTION_VOCABULARY,
    FEATURE_NAMES,
    SCHEMA_VERSION,
    child_path,
    is_out_of_zone_shot,
    sha256_file,
)


def _load_build_policy_model():
    train_path = _THIS_DIR / "Train-AutopilotPolicy.py"
    spec = importlib.util.spec_from_file_location("train_autopilot_policy", train_path)
    if spec is None or spec.loader is None:
        raise ImportError(f"Could not load {train_path}")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module.build_policy_model


def _softmax(logits: list[float]) -> list[float]:
    m = max(logits)
    exps = [math.exp(max(-60.0, v - m)) for v in logits]
    s = sum(exps)
    return [e / s for e in exps]


def _load_records(manifest_path: Path, dataset_manifest: dict[str, Any], split: str) -> list[dict[str, Any]]:
    entry = dataset_manifest["splits"][split]
    split_path = child_path(manifest_path.parent, entry["file"])
    actual_sha = sha256_file(split_path)
    if actual_sha != entry["sha256"]:
        raise ValueError(
            f"Dataset split {split} SHA-256 mismatch: expected={entry['sha256']}, actual={actual_sha}"
        )
    records = []
    with split_path.open("r", encoding="utf-8") as handle:
        for raw in handle:
            line = raw.strip()
            if line:
                records.append(json.loads(line))
    return records


def _is_illegal_prediction(record: dict[str, Any], pred_idx: int) -> tuple[bool, bool]:
    """Return (illegal_by_mask, out_of_zone_request)."""
    mask = record["eligibleMask"]
    illegal_mask = not bool(mask[pred_idx])
    pred_action = ACTION_VOCABULARY[pred_idx]
    geom = record["geometry"]
    goal = record["goal"]
    out_of_zone = False
    if pred_action == "shoot":
        if is_out_of_zone_shot(goal, geom["playerZone"]) or is_out_of_zone_shot(goal, geom.get("landingZone", geom["playerZone"])):
            out_of_zone = True
    elif pred_action == "dribble_stepback" and goal == "mid_range_only":
        sb_zone = geom.get("stepbackLandingZone")
        if sb_zone is not None and sb_zone != "mid_range":
            out_of_zone = True
    return illegal_mask, out_of_zone


def _compute_ece(confidences: list[float], corrects: list[bool], bins: int = 10) -> float:
    n = len(confidences)
    if n == 0:
        return 0.0
    ece = 0.0
    for b in range(bins):
        lo = b / bins
        hi = (b + 1) / bins
        idxs = [i for i, c in enumerate(confidences) if (lo <= c < hi) or (b == bins - 1 and c == 1.0)]
        if not idxs:
            continue
        avg_conf = sum(confidences[i] for i in idxs) / len(idxs)
        avg_acc = sum(1.0 if corrects[i] else 0.0 for i in idxs) / len(idxs)
        ece += (len(idxs) / n) * abs(avg_acc - avg_conf)
    return round(ece, 6)


def _eval_slice(indices: list[int], records: list[dict[str, Any]], preds: list[int]) -> dict[str, Any]:
    if not indices:
        return {"count": 0, "top1Accuracy": None, "outOfZoneRequests": 0, "illegalMaskedRequests": 0}
    correct = 0
    ooz = 0
    illegal = 0
    for i in indices:
        rec = records[i]
        p = preds[i]
        if p == rec["chosenActionIndex"]:
            correct += 1
        ill, oz = _is_illegal_prediction(rec, p)
        if ill:
            illegal += 1
        if oz:
            ooz += 1
    return {
        "count": len(indices),
        "top1Accuracy": round(correct / len(indices), 6),
        "outOfZoneRequests": ooz,
        "illegalMaskedRequests": illegal,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Evaluate an NBA 2K27 Autopilot policy on a held-out split.")
    parser.add_argument("--manifest", type=Path, required=True, help="Path to model manifest.json.")
    parser.add_argument("--dataset-manifest", type=Path, required=True, help="Path to dataset-manifest.json.")
    parser.add_argument("--split", choices=("validation", "test"), required=True, help="Held-out split to evaluate.")
    parser.add_argument("--out", type=Path, required=True, help="Output directory for evaluation-report.json.")
    args = parser.parse_args(argv)

    manifest_path = args.manifest.resolve()
    ds_manifest_path = args.dataset_manifest.resolve()
    if not manifest_path.is_file():
        print(json.dumps({"error": f"Model manifest not found: {manifest_path}"}), file=sys.stderr)
        return 2
    if not ds_manifest_path.is_file():
        print(json.dumps({"error": f"Dataset manifest not found: {ds_manifest_path}"}), file=sys.stderr)
        return 2

    manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    dataset_manifest = json.loads(ds_manifest_path.read_text(encoding="utf-8-sig"))

    if manifest.get("schemaVersion") != SCHEMA_VERSION:
        print(json.dumps({"error": f"Unsupported model manifest schemaVersion: {manifest.get('schemaVersion')}"}), file=sys.stderr)
        return 2
    if tuple(manifest.get("featureOrder", ())) != FEATURE_NAMES:
        print(json.dumps({"error": "Model manifest featureOrder mismatch"}), file=sys.stderr)
        return 2
    if tuple(manifest.get("actionVocabulary", ())) != ACTION_VOCABULARY:
        print(json.dumps({"error": "Model manifest actionVocabulary mismatch"}), file=sys.stderr)
        return 2
    if manifest.get("sequenceLength") != dataset_manifest.get("sequenceLength"):
        print(json.dumps({"error": "Model sequenceLength differs from dataset sequenceLength"}), file=sys.stderr)
        return 2

    model_dir = manifest_path.parent
    onnx_verified = False
    onnx_path: Path | None = None
    if manifest.get("modelFile"):
        onnx_path = child_path(model_dir, manifest["modelFile"])
        if not onnx_path.is_file():
            print(json.dumps({"error": f"ONNX model file missing: {onnx_path}"}), file=sys.stderr)
            return 2
        actual_sha = sha256_file(onnx_path)
        if actual_sha != manifest.get("modelSha256"):
            print(json.dumps({
                "error": f"modelSha256 mismatch: expected={manifest.get('modelSha256')}, actual={actual_sha}"
            }), file=sys.stderr)
            return 2
        onnx_verified = True

    ckpt_verified = False
    ckpt_path: Path | None = None
    if manifest.get("checkpointFile"):
        ckpt_path = child_path(model_dir, manifest["checkpointFile"])
        if not ckpt_path.is_file():
            print(json.dumps({"error": f"Checkpoint file missing: {ckpt_path}"}), file=sys.stderr)
            return 2
        actual_ckpt_sha = sha256_file(ckpt_path)
        if actual_ckpt_sha != manifest.get("checkpointSha256"):
            print(json.dumps({
                "error": f"checkpointSha256 mismatch: expected={manifest.get('checkpointSha256')}, actual={actual_ckpt_sha}"
            }), file=sys.stderr)
            return 2
        ckpt_verified = True

    if not onnx_verified and not ckpt_verified:
        print(json.dumps({"error": "No verified ONNX or checkpoint artifact found in manifest"}), file=sys.stderr)
        return 2

    try:
        train_records = _load_records(ds_manifest_path, dataset_manifest, "train")
        eval_records = _load_records(ds_manifest_path, dataset_manifest, args.split)
    except ValueError as exc:
        print(json.dumps({"error": str(exc)}), file=sys.stderr)
        return 2

    norm_mean = manifest["normalization"]["mean"]
    norm_std = manifest["normalization"]["std"]
    obs_norm = [
        [
            [(v - norm_mean[i]) / norm_std[i] for i, v in enumerate(frame["features"])]
            for frame in rec["observationWindow"]
        ]
        for rec in eval_records
    ]
    masks = [[1.0 if v else 0.0 for v in rec["eligibleMask"]] for rec in eval_records]

    # Select inference backend: prefer onnxruntime on verified ONNX; otherwise PyTorch fallback.
    backend = None
    fallback_reason = None
    logits_list: list[list[float]]

    ort_mod = None
    try:
        import onnxruntime as _ort
        ort_mod = _ort
    except ImportError:
        pass

    if onnx_verified and ort_mod is not None and onnx_path is not None:
        import numpy as np

        session = ort_mod.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
        raw_logits = session.run(
            ["masked_logits"],
            {
                "observations": np.asarray(obs_norm, dtype=np.float32),
                "eligible_mask": np.asarray(masks, dtype=np.float32),
            },
        )[0]
        logits_list = raw_logits.tolist()
        backend = "onnxruntime"
    else:
        if not ckpt_verified or ckpt_path is None:
            print(json.dumps({"error": "onnxruntime is unavailable and no verified PyTorch checkpoint is present"}), file=sys.stderr)
            return 2
        try:
            import torch
        except ImportError as exc:
            print(json.dumps({"error": f"Neither onnxruntime nor PyTorch is available: {exc}"}), file=sys.stderr)
            return 2

        fallback_reason = (
            "onnx_not_exported" if not onnx_verified else "onnxruntime_not_installed"
        )
        ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=True)
        build_policy_model = _load_build_policy_model()
        model = build_policy_model(
            torch,
            ckpt["arch"],
            int(ckpt["sequenceLength"]),
            len(ckpt["featureOrder"]),
            len(ckpt["actionVocabulary"]),
            int(ckpt["hiddenSize"]),
        )
        model.load_state_dict(ckpt["stateDict"])
        model.eval()
        with torch.inference_mode():
            t_obs = torch.tensor(obs_norm, dtype=torch.float32)
            t_mask = torch.tensor(masks, dtype=torch.float32)
            logits_list = model(t_obs, t_mask).tolist()
        backend = "pytorch_fallback"

    # Compute model metrics.
    n = len(eval_records)
    top1_hits = 0
    top3_hits = 0
    nll_sum = 0.0
    out_of_zone_count = 0
    illegal_masked_count = 0
    preds: list[int] = []
    confidences: list[float] = []
    corrects: list[bool] = []
    tp: Counter[int] = Counter()
    fp: Counter[int] = Counter()
    fn: Counter[int] = Counter()
    support: Counter[int] = Counter()
    pred_counts: Counter[int] = Counter()

    for rec, logits in zip(eval_records, logits_list):
        target = int(rec["chosenActionIndex"])
        probs = _softmax(logits)
        ranked = sorted(range(len(logits)), key=lambda idx: logits[idx], reverse=True)
        pred = ranked[0]
        preds.append(pred)
        support[target] += 1
        pred_counts[pred] += 1

        is_correct = pred == target
        corrects.append(is_correct)
        confidences.append(probs[pred])
        if is_correct:
            top1_hits += 1
            tp[target] += 1
        else:
            fp[pred] += 1
            fn[target] += 1
        if target in ranked[:3]:
            top3_hits += 1

        nll_sum += -math.log(max(1e-12, probs[target]))
        ill, ooz = _is_illegal_prediction(rec, pred)
        if ill:
            illegal_masked_count += 1
        if ooz:
            out_of_zone_count += 1

    per_action = {}
    for idx, name in enumerate(ACTION_VOCABULARY):
        s = support[idx]
        p_cnt = pred_counts[idx]
        if s == 0 and p_cnt == 0:
            continue
        prec = tp[idx] / p_cnt if p_cnt > 0 else 0.0
        rec_val = tp[idx] / s if s > 0 else 0.0
        f1 = (2 * prec * rec_val / (prec + rec_val)) if (prec + rec_val) > 0 else 0.0
        per_action[name] = {
            "precision": round(prec, 6),
            "recall": round(rec_val, 6),
            "f1": round(f1, 6),
            "support": s,
            "predictedCount": p_cnt,
        }

    # Train-split majority/frequency baseline (legally masked per record at eval time).
    train_freq = Counter(int(rec["chosenActionIndex"]) for rec in train_records)
    freq_order = [idx for idx, _ in train_freq.most_common()]
    for idx in range(len(ACTION_VOCABULARY)):
        if idx not in freq_order:
            freq_order.append(idx)
    majority_action = ACTION_VOCABULARY[freq_order[0]]
    base_top1 = 0
    base_top3 = 0
    base_ooz = 0
    for rec in eval_records:
        mask = rec["eligibleMask"]
        legal_ranked = [idx for idx in freq_order if mask[idx]]
        b_pred = legal_ranked[0]
        if b_pred == rec["chosenActionIndex"]:
            base_top1 += 1
        if rec["chosenActionIndex"] in legal_ranked[:3]:
            base_top3 += 1
        _, b_oz = _is_illegal_prediction(rec, b_pred)
        if b_oz:
            base_ooz += 1

    # Slices.
    unknown_hand_idx = [i for i, r in enumerate(eval_records) if r["ballHand"] == "unknown"]
    missing_def_idx = [i for i, r in enumerate(eval_records) if not r["defenderPresent"]]
    mid_range_idx = [i for i, r in enumerate(eval_records) if r["goal"] == "mid_range_only"]
    by_goal: dict[str, dict[str, Any]] = {}
    for goal in sorted({r["goal"] for r in eval_records}):
        idxs = [i for i, r in enumerate(eval_records) if r["goal"] == goal]
        by_goal[goal] = _eval_slice(idxs, eval_records, preds)
    by_phase: dict[str, dict[str, Any]] = {}
    for phase in sorted({r["phase"] for r in eval_records}):
        idxs = [i for i, r in enumerate(eval_records) if r["phase"] == phase]
        by_phase[phase] = _eval_slice(idxs, eval_records, preds)

    top1_acc = top1_hits / n
    top3_acc = top3_hits / n
    base_top1_acc = base_top1 / n
    base_top3_acc = base_top3 / n

    report = {
        "schemaVersion": SCHEMA_VERSION,
        "manifestPath": str(manifest_path),
        "datasetManifestPath": str(ds_manifest_path),
        "datasetSha256": dataset_manifest["datasetSha256"],
        "split": args.split,
        "backend": backend,
        "fallbackReason": fallback_reason,
        "onnxShaVerified": onnx_verified,
        "checkpointShaVerified": ckpt_verified,
        "modelSha256": manifest.get("modelSha256"),
        "sampleCount": n,
        "top1Accuracy": round(top1_acc, 6),
        "top3Accuracy": round(top3_acc, 6),
        "nll": round(nll_sum / n, 6),
        "expectedCalibrationError": _compute_ece(confidences, corrects),
        "outOfZoneRequests": out_of_zone_count,
        "illegalMaskedRequests": illegal_masked_count,
        "perAction": per_action,
        "baseline": {
            "type": "train_frequency_masked",
            "majorityAction": majority_action,
            "top1Accuracy": round(base_top1_acc, 6),
            "top3Accuracy": round(base_top3_acc, 6),
            "outOfZoneRequests": base_ooz,
        },
        "deltaVsBaseline": {
            "top1AccuracyDelta": round(top1_acc - base_top1_acc, 6),
            "top3AccuracyDelta": round(top3_acc - base_top3_acc, 6),
        },
        "slices": {
            "unknownHand": _eval_slice(unknown_hand_idx, eval_records, preds),
            "missingDefender": _eval_slice(missing_def_idx, eval_records, preds),
            "midRangeOnly": _eval_slice(mid_range_idx, eval_records, preds),
            "byGoal": by_goal,
            "byPhase": by_phase,
        },
        "promotionApproved": False,
    }

    args.out.mkdir(parents=True, exist_ok=True)
    report_path = args.out / "evaluation-report.json"
    report_path.write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")

    print(json.dumps({
        "evaluationReport": str(report_path.resolve()),
        "backend": backend,
        "split": args.split,
        "top1Accuracy": report["top1Accuracy"],
        "outOfZoneRequests": out_of_zone_count,
        "illegalMaskedRequests": illegal_masked_count,
        "promotionApproved": False,
    }))
    if out_of_zone_count != 0 or illegal_masked_count != 0:
        print(
            f"ERROR Safety violation: outOfZoneRequests={out_of_zone_count}, illegalMaskedRequests={illegal_masked_count}",
            file=sys.stderr,
        )
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
