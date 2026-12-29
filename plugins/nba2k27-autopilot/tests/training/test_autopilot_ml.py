#!/usr/bin/env python3
"""Unit and smoke tests for NBA 2K27 Autopilot Stage 0/3/4 ML training scripts."""
from __future__ import annotations

import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

REPO_PLUGIN_DIR = Path(__file__).resolve().parents[2]
TRAINING_DIR = REPO_PLUGIN_DIR / "training"
CONTRACT_SCRIPT = TRAINING_DIR / "autopilot_ml_contract.py"
AUDIT_SCRIPT = TRAINING_DIR / "Audit-AutopilotDataset.py"
TRAIN_SCRIPT = TRAINING_DIR / "Train-AutopilotPolicy.py"
EVAL_SCRIPT = TRAINING_DIR / "Evaluate-AutopilotPolicy.py"

if str(TRAINING_DIR) not in sys.path:
    sys.path.insert(0, str(TRAINING_DIR))

import autopilot_ml_contract as contract  # noqa: E402


def _has_module(name: str) -> bool:
    return importlib.util.find_spec(name) is not None


def _run_py(script: Path, args: list[str]) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(script), *args],
        capture_output=True,
        text=True,
        check=False,
    )


def _rewrite_split_hashes(manifest_path: Path) -> None:
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    for split, entry in manifest["splits"].items():
        file_path = manifest_path.parent / entry["file"]
        entry["sha256"] = contract.sha256_file(file_path)
    manifest["datasetSha256"] = contract.compute_dataset_sha256(
        manifest["splits"], manifest["sequenceLength"]
    )
    manifest_path.write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8")


class AutopilotMlContractTests(unittest.TestCase):
    def test_synthetic_generation_is_deterministic(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            dir_a = Path(tmp) / "a"
            dir_b = Path(tmp) / "b"
            man_a = contract.generate_synthetic_dataset(dir_a, seed=123)
            man_b = contract.generate_synthetic_dataset(dir_b, seed=123)
            self.assertEqual(man_a.read_text(encoding="utf-8"), man_b.read_text(encoding="utf-8"))
            data_a = json.loads(man_a.read_text(encoding="utf-8"))
            data_b = json.loads(man_b.read_text(encoding="utf-8"))
            self.assertEqual(data_a["datasetSha256"], data_b["datasetSha256"])
            for split in contract.SPLITS:
                self.assertEqual(
                    (dir_a / f"{split}.jsonl").read_bytes(),
                    (dir_b / f"{split}.jsonl").read_bytes(),
                )

    def test_legal_action_masking_mid_range_only(self) -> None:
        # Three-point zone under mid_range_only must disallow shoot.
        self.assertEqual(contract.classify_zone(0.0, 25.0), "three_point")
        self.assertTrue(contract.is_out_of_zone_shot("mid_range_only", "three_point"))
        self.assertTrue(contract.is_out_of_zone_shot("mid_range_only", "paint"))
        self.assertTrue(contract.is_out_of_zone_shot("mid_range_only", "backcourt"))
        self.assertFalse(contract.is_out_of_zone_shot("mid_range_only", "mid_range"))

        mask, reasons = contract.build_eligible_mask(
            goal="mid_range_only",
            phase="offense_live",
            ball_hand="right",
            player_zone="three_point",
            stepback_landing_zone="three_point",
        )
        self.assertFalse(mask[contract.ACTION_TO_INDEX["shoot"]])
        self.assertFalse(mask[contract.ACTION_TO_INDEX["dribble_stepback"]])
        self.assertIn("shoot", reasons)
        self.assertIn("dribble_stepback", reasons)

        # Mid-range player whose stepback lands across the 3pt arc must disallow stepback only.
        mask2, _ = contract.build_eligible_mask(
            goal="mid_range_only",
            phase="offense_live",
            ball_hand="left",
            player_zone="mid_range",
            stepback_landing_zone="three_point",
        )
        self.assertTrue(mask2[contract.ACTION_TO_INDEX["shoot"]])
        self.assertFalse(mask2[contract.ACTION_TO_INDEX["dribble_stepback"]])

        # Unknown hand must disallow all hand-dependent dribble moves.
        mask3, _ = contract.build_eligible_mask(
            goal="mid_range_only",
            phase="offense_live",
            ball_hand="unknown",
            player_zone="mid_range",
            stepback_landing_zone="mid_range",
        )
        for act in contract.HAND_DEPENDENT_ACTIONS:
            self.assertFalse(mask3[contract.ACTION_TO_INDEX[act]], f"{act} should be masked for unknown hand")

        # Disabled pass/steal must stay masked.
        mask4, _ = contract.build_eligible_mask(
            goal="mid_range_only",
            phase="defense_live",
            ball_hand="unknown",
            player_zone="mid_range",
            allow_pass=False,
            allow_steal=False,
        )
        self.assertFalse(mask4[contract.ACTION_TO_INDEX["steal"]])
        self.assertFalse(mask4[contract.ACTION_TO_INDEX["shoot"]])
        self.assertTrue(mask4[contract.ACTION_TO_INDEX["defend"]])

    def test_audit_passes_clean_synthetic(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            ds_dir = Path(tmp) / "ds"
            report_path = Path(tmp) / "audit-report.json"
            contract.generate_synthetic_dataset(ds_dir, seed=42)
            proc = _run_py(
                AUDIT_SCRIPT,
                ["--dataset-manifest", str(ds_dir / "dataset-manifest.json"), "--out", str(report_path)],
            )
            self.assertEqual(proc.returncode, 0, msg=proc.stderr + proc.stdout)
            report = json.loads(report_path.read_text(encoding="utf-8"))
            self.assertTrue(report["passed"])
            self.assertEqual(report["errors"], [])
            self.assertGreater(report["edgeCaseCounts"]["unknownHand"], 0)
            self.assertGreater(report["edgeCaseCounts"]["missingDefender"], 0)
            self.assertGreater(report["edgeCaseCounts"]["maskedOutOfZoneShots"], 0)
            self.assertGreater(report["edgeCaseCounts"]["maskedIllegalStepbacks"], 0)

    def test_audit_rejects_overlapping_splits(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            ds_dir = Path(tmp) / "ds_overlap"
            gen = _run_py(
                CONTRACT_SCRIPT,
                ["--generate-synthetic", str(ds_dir), "--seed", "7", "--overlap-test"],
            )
            self.assertEqual(gen.returncode, 0, msg=gen.stderr)
            report_path = Path(tmp) / "audit.json"
            proc = _run_py(
                AUDIT_SCRIPT,
                ["--dataset-manifest", str(ds_dir / "dataset-manifest.json"), "--out", str(report_path)],
            )
            self.assertEqual(proc.returncode, 2)
            report = json.loads(report_path.read_text(encoding="utf-8"))
            self.assertFalse(report["passed"])
            self.assertTrue(any("overlap" in err.lower() for err in report["errors"]))

    def test_audit_rejects_tampered_hash(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            ds_dir = Path(tmp) / "ds"
            manifest_path = contract.generate_synthetic_dataset(ds_dir, seed=42)
            train_path = ds_dir / "train.jsonl"
            train_path.write_text(train_path.read_text(encoding="utf-8") + "\n ", encoding="utf-8")
            proc = _run_py(AUDIT_SCRIPT, ["--dataset-manifest", str(manifest_path)])
            self.assertEqual(proc.returncode, 2)
            report = json.loads((ds_dir / "audit-report.json").read_text(encoding="utf-8"))
            self.assertFalse(report["passed"])
            self.assertTrue(any("sha-256" in err.lower() for err in report["errors"]))

    def test_audit_rejects_future_timestamp_leakage(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            ds_dir = Path(tmp) / "ds"
            manifest_path = contract.generate_synthetic_dataset(ds_dir, seed=42)
            train_path = ds_dir / "train.jsonl"
            lines = [json.loads(l) for l in train_path.read_text(encoding="utf-8").splitlines() if l.strip()]
            lines[0]["observationWindow"][-1]["captureTicks"] = lines[0]["decisionTimestampTicks"] + 1
            train_path.write_text("\n".join(json.dumps(r) for r in lines) + "\n", encoding="utf-8")
            _rewrite_split_hashes(manifest_path)

            proc = _run_py(AUDIT_SCRIPT, ["--dataset-manifest", str(manifest_path)])
            self.assertEqual(proc.returncode, 2)
            report = json.loads((ds_dir / "audit-report.json").read_text(encoding="utf-8"))
            self.assertFalse(report["passed"])
            self.assertTrue(any("future frame leakage" in err.lower() for err in report["errors"]))

    def test_audit_rejects_illegal_chosen_action(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            ds_dir = Path(tmp) / "ds"
            manifest_path = contract.generate_synthetic_dataset(ds_dir, seed=42)
            train_path = ds_dir / "train.jsonl"
            lines = [json.loads(l) for l in train_path.read_text(encoding="utf-8").splitlines() if l.strip()]
            # Pick a record in mid_range_only & three_point zone and force chosenAction='shoot'.
            target_rec = next(
                r for r in lines if r["goal"] == "mid_range_only" and r["geometry"]["playerZone"] == "three_point"
            )
            shoot_idx = contract.ACTION_TO_INDEX["shoot"]
            target_rec["chosenAction"] = "shoot"
            target_rec["chosenActionIndex"] = shoot_idx
            train_path.write_text("\n".join(json.dumps(r) for r in lines) + "\n", encoding="utf-8")
            _rewrite_split_hashes(manifest_path)

            proc = _run_py(AUDIT_SCRIPT, ["--dataset-manifest", str(manifest_path)])
            self.assertEqual(proc.returncode, 2)
            report = json.loads((ds_dir / "audit-report.json").read_text(encoding="utf-8"))
            self.assertFalse(report["passed"])
            self.assertTrue(any("illegal chosenaction" in err.lower() for err in report["errors"]))


class AutopilotMlTrainingSmokeTests(unittest.TestCase):
    def test_train_and_eval_smoke_cpu(self) -> None:
        has_torch = _has_module("torch")
        has_onnx = _has_module("onnx")
        has_ort = _has_module("onnxruntime")
        if not has_torch:
            self.skipTest(f"torch not installed (onnx={has_onnx}, onnxruntime={has_ort})")

        import torch

        with tempfile.TemporaryDirectory() as tmp:
            ds_dir = Path(tmp) / "ds"
            manifest_path = contract.generate_synthetic_dataset(ds_dir, seed=42, records_per_game=24)

            if not torch.cuda.is_available():
                cuda_out = Path(tmp) / "cuda_fail"
                cuda_proc = _run_py(
                    TRAIN_SCRIPT,
                    [
                        "--dataset-manifest", str(manifest_path),
                        "--out", str(cuda_out),
                        "--epochs", "1",
                        "--device", "cuda",
                        *([] if has_onnx else ["--allow-no-onnx"]),
                    ],
                )
                self.assertEqual(cuda_proc.returncode, 2)
                run_meta = json.loads((cuda_out / "training-run.json").read_text(encoding="utf-8"))
                self.assertEqual(run_meta["status"], "failed_device_unavailable")
                self.assertFalse(run_meta["promotionApproved"])

            if not has_onnx:
                no_flag_out = Path(tmp) / "refuse_no_onnx"
                refuse = _run_py(
                    TRAIN_SCRIPT,
                    [
                        "--dataset-manifest", str(manifest_path),
                        "--out", str(no_flag_out),
                        "--epochs", "1",
                        "--device", "cpu",
                    ],
                )
                self.assertEqual(refuse.returncode, 2)

            for arch in ("mlp", "gru"):
                out_dir = Path(tmp) / f"run_{arch}"
                train_args = [
                    "--dataset-manifest", str(manifest_path),
                    "--out", str(out_dir),
                    "--epochs", "2",
                    "--arch", arch,
                    "--device", "cpu",
                    "--seed", "42",
                    "--max-seconds", "60",
                    "--batch-size", "16",
                ]
                if not has_onnx:
                    train_args.append("--allow-no-onnx")

                train_proc = _run_py(TRAIN_SCRIPT, train_args)
                self.assertEqual(train_proc.returncode, 0, msg=train_proc.stderr + train_proc.stdout)
                self.assertIn("PROGRESS 100 epoch=2/2", train_proc.stdout)

                model_manifest = json.loads((out_dir / "manifest.json").read_text(encoding="utf-8"))
                training_run = json.loads((out_dir / "training-run.json").read_text(encoding="utf-8"))
                golden_io = json.loads((out_dir / "golden-io.json").read_text(encoding="utf-8"))

                self.assertEqual(model_manifest["schemaVersion"], 1)
                self.assertFalse(model_manifest["promotionApproved"])
                self.assertFalse(training_run["promotionApproved"])
                self.assertEqual(training_run["status"], "completed")
                self.assertEqual(training_run["epochsCompleted"], 2)
                self.assertEqual(
                    model_manifest["checkpointSha256"],
                    contract.sha256_file(out_dir / "autopilot-policy.pt"),
                )
                self.assertGreater(golden_io["sampleCount"], 0)
                if has_onnx:
                    self.assertTrue(model_manifest["onnxExported"])
                    self.assertEqual(model_manifest["modelFile"], "autopilot-policy.onnx")
                    self.assertEqual(
                        model_manifest["modelSha256"],
                        contract.sha256_file(out_dir / "autopilot-policy.onnx"),
                    )
                    if has_ort:
                        self.assertTrue(golden_io["onnxParityChecked"])
                        self.assertLess(golden_io["onnxMaxAbsDiff"], 1e-4)
                else:
                    self.assertFalse(model_manifest["onnxExported"])
                    self.assertIsNone(model_manifest["modelFile"])

                # Evaluate on held-out test split.
                eval_dir = Path(tmp) / f"eval_{arch}"
                eval_proc = _run_py(
                    EVAL_SCRIPT,
                    [
                        "--manifest", str(out_dir / "manifest.json"),
                        "--dataset-manifest", str(manifest_path),
                        "--split", "test",
                        "--out", str(eval_dir),
                    ],
                )
                self.assertEqual(eval_proc.returncode, 0, msg=eval_proc.stderr + eval_proc.stdout)
                eval_report = json.loads((eval_dir / "evaluation-report.json").read_text(encoding="utf-8"))
                self.assertEqual(eval_report["outOfZoneRequests"], 0)
                self.assertEqual(eval_report["illegalMaskedRequests"], 0)
                self.assertFalse(eval_report["promotionApproved"])
                self.assertEqual(
                    eval_report["backend"],
                    "onnxruntime" if (has_onnx and has_ort) else "pytorch_fallback",
                )
                self.assertIn("unknownHand", eval_report["slices"])
                self.assertIn("missingDefender", eval_report["slices"])


if __name__ == "__main__":
    print(json.dumps({
        "installedPackages": {
            "torch": _has_module("torch"),
            "onnx": _has_module("onnx"),
            "onnxruntime": _has_module("onnxruntime"),
        }
    }), flush=True)
    unittest.main(verbosity=2)
