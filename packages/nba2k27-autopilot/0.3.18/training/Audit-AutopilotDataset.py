#!/usr/bin/env python3
"""Local-only dataset auditor for NBA 2K27 Autopilot ML training datasets.

Validates Stage 0 schema version, SHA-256 hashes, game/session split isolation,
causal observation windows, legal-action masks, and class/edge-case distributions.
Exits 0 on pass, 2 on any audit error.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path
import sys
from typing import Any

# Support running directly as a script from any working directory.
_THIS_DIR = Path(__file__).resolve().parent
if str(_THIS_DIR) not in sys.path:
    sys.path.insert(0, str(_THIS_DIR))

from autopilot_ml_contract import (
    ACTION_TO_INDEX,
    SCHEMA_VERSION,
    SPLITS,
    child_path,
    compute_dataset_sha256,
    is_out_of_zone_shot,
    sha256_file,
    validate_manifest_structure,
    validate_record,
    validate_split_isolation,
)


def audit_dataset(manifest_path: Path) -> dict[str, Any]:
    errors: list[str] = []
    warnings: list[str] = []
    split_counts: dict[str, int] = {}
    game_ids_by_split: dict[str, set[str]] = {}
    session_ids_by_split: dict[str, set[str]] = {}
    action_counts: Counter[str] = Counter()
    goal_counts: Counter[str] = Counter()
    phase_counts: Counter[str] = Counter()
    hand_counts: Counter[str] = Counter()
    seen_record_ids: set[str] = set()
    edge_counts = {
        "unknownHand": 0,
        "missingDefender": 0,
        "maskedOutOfZoneShots": 0,
        "maskedIllegalStepbacks": 0,
    }
    dataset_sha: str | None = None

    manifest_path = manifest_path.resolve()
    if not manifest_path.is_file():
        return _build_report(
            manifest_path, False, [f"Dataset manifest not found: {manifest_path}"], warnings,
            dataset_sha, split_counts, game_ids_by_split, session_ids_by_split,
            action_counts, goal_counts, phase_counts, hand_counts, edge_counts,
        )

    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError) as exc:
        return _build_report(
            manifest_path, False, [f"Failed to parse manifest JSON: {exc}"], warnings,
            dataset_sha, split_counts, game_ids_by_split, session_ids_by_split,
            action_counts, goal_counts, phase_counts, hand_counts, edge_counts,
        )

    errors.extend(validate_manifest_structure(manifest))
    if errors:
        return _build_report(
            manifest_path, False, errors, warnings,
            manifest.get("datasetSha256") if isinstance(manifest, dict) else None,
            split_counts, game_ids_by_split, session_ids_by_split,
            action_counts, goal_counts, phase_counts, hand_counts, edge_counts,
        )

    dataset_dir = manifest_path.parent
    seq_len = manifest["sequenceLength"]
    splits_meta = manifest["splits"]
    declared_dataset_sha = manifest["datasetSha256"]
    recomputed_dataset_sha = compute_dataset_sha256(splits_meta, seq_len)
    dataset_sha = declared_dataset_sha
    if recomputed_dataset_sha != declared_dataset_sha:
        errors.append(
            f"datasetSha256 mismatch: manifest={declared_dataset_sha}, recomputed={recomputed_dataset_sha}"
        )

    shoot_idx = ACTION_TO_INDEX["shoot"]
    stepback_idx = ACTION_TO_INDEX["dribble_stepback"]

    for split_name, entry in sorted(splits_meta.items()):
        if split_name not in SPLITS:
            warnings.append(f"Unexpected extra split {split_name!r}")
        game_ids: set[str] = set()
        session_ids: set[str] = set()
        count = 0

        try:
            split_path = child_path(dataset_dir, entry["file"])
        except ValueError as exc:
            errors.append(f"Split {split_name}: {exc}")
            game_ids_by_split[split_name] = game_ids
            session_ids_by_split[split_name] = session_ids
            split_counts[split_name] = 0
            continue

        if not split_path.is_file():
            errors.append(f"Split {split_name} file not found: {split_path}")
            game_ids_by_split[split_name] = game_ids
            session_ids_by_split[split_name] = session_ids
            split_counts[split_name] = 0
            continue

        actual_sha = sha256_file(split_path)
        if actual_sha != entry["sha256"]:
            errors.append(
                f"SHA-256 mismatch for split {split_name} ({entry['file']}): "
                f"expected={entry['sha256']}, actual={actual_sha}"
            )

        with split_path.open("r", encoding="utf-8") as handle:
            for line_no, raw_line in enumerate(handle, start=1):
                line = raw_line.strip()
                if not line:
                    continue
                count += 1
                try:
                    record = json.loads(line)
                except json.JSONDecodeError as exc:
                    errors.append(f"{entry['file']}:{line_no}: invalid JSON: {exc}")
                    continue

                rec_errors, rec_warnings = validate_record(record, split_name, seq_len)
                for msg in rec_errors:
                    errors.append(f"{entry['file']}:{line_no}: {msg}")
                for msg in rec_warnings:
                    warnings.append(f"{entry['file']}:{line_no}: {msg}")

                if isinstance(record, dict):
                    rec_id = record.get("recordId")
                    if isinstance(rec_id, str):
                        if rec_id in seen_record_ids:
                            errors.append(f"{entry['file']}:{line_no}: duplicate recordId {rec_id!r}")
                        seen_record_ids.add(rec_id)
                    if isinstance(record.get("gameId"), str):
                        game_ids.add(record["gameId"])
                    if isinstance(record.get("sessionId"), str):
                        session_ids.add(record["sessionId"])
                    if isinstance(record.get("chosenAction"), str):
                        action_counts[record["chosenAction"]] += 1
                    if isinstance(record.get("goal"), str):
                        goal_counts[record["goal"]] += 1
                    if isinstance(record.get("phase"), str):
                        phase_counts[record["phase"]] += 1
                    if isinstance(record.get("ballHand"), str):
                        hand_counts[record["ballHand"]] += 1
                        if record["ballHand"] == "unknown":
                            edge_counts["unknownHand"] += 1
                    if record.get("defenderPresent") is False:
                        edge_counts["missingDefender"] += 1

                    mask = record.get("eligibleMask")
                    geom = record.get("geometry")
                    goal = record.get("goal")
                    if isinstance(mask, list) and len(mask) > max(shoot_idx, stepback_idx) and isinstance(geom, dict):
                        pzone = geom.get("playerZone")
                        if goal in ("mid_range_only", "three_point_only", "sequential") and isinstance(pzone, str):
                            if not mask[shoot_idx] and is_out_of_zone_shot(goal, pzone):
                                edge_counts["maskedOutOfZoneShots"] += 1
                        sb_zone = geom.get("stepbackLandingZone")
                        if goal == "mid_range_only" and sb_zone is not None and sb_zone != "mid_range" and not mask[stepback_idx]:
                            edge_counts["maskedIllegalStepbacks"] += 1

        split_counts[split_name] = count
        game_ids_by_split[split_name] = game_ids
        session_ids_by_split[split_name] = session_ids

        if count != entry["recordCount"]:
            errors.append(
                f"Split {split_name} recordCount mismatch: manifest={entry['recordCount']}, actual={count}"
            )
        if count == 0:
            errors.append(f"Split {split_name} is empty")
        if "gameIds" in entry and sorted(game_ids) != sorted(entry["gameIds"]):
            errors.append(f"Split {split_name} gameIds disagree with manifest metadata")
        if "sessionIds" in entry and sorted(session_ids) != sorted(entry["sessionIds"]):
            errors.append(f"Split {split_name} sessionIds disagree with manifest metadata")

    errors.extend(validate_split_isolation(game_ids_by_split, session_ids_by_split))

    if edge_counts["unknownHand"] == 0:
        warnings.append("Dataset contains no unknown-hand examples")
    if edge_counts["missingDefender"] == 0:
        warnings.append("Dataset contains no missing-defender examples")

    return _build_report(
        manifest_path, len(errors) == 0, errors, warnings,
        dataset_sha, split_counts, game_ids_by_split, session_ids_by_split,
        action_counts, goal_counts, phase_counts, hand_counts, edge_counts,
    )


def _build_report(
    manifest_path: Path,
    passed: bool,
    errors: list[str],
    warnings: list[str],
    dataset_sha: str | None,
    split_counts: dict[str, int],
    game_ids_by_split: dict[str, set[str]],
    session_ids_by_split: dict[str, set[str]],
    action_counts: Counter[str],
    goal_counts: Counter[str],
    phase_counts: Counter[str],
    hand_counts: Counter[str],
    edge_counts: dict[str, int],
) -> dict[str, Any]:
    total = sum(split_counts.values())
    return {
        "schemaVersion": SCHEMA_VERSION,
        "datasetManifest": str(manifest_path),
        "passed": passed,
        "errors": errors,
        "warnings": warnings,
        "datasetSha256": dataset_sha,
        "totalRecords": total,
        "splitCounts": dict(sorted(split_counts.items())),
        "gameIdsBySplit": {k: sorted(v) for k, v in sorted(game_ids_by_split.items())},
        "sessionIdsBySplit": {k: sorted(v) for k, v in sorted(session_ids_by_split.items())},
        "actionCounts": dict(sorted(action_counts.items())),
        "goalCounts": dict(sorted(goal_counts.items())),
        "phaseCounts": dict(sorted(phase_counts.items())),
        "handCounts": dict(sorted(hand_counts.items())),
        "edgeCaseCounts": edge_counts,
        "coverageSummary": {
            "distinctActionsObserved": len(action_counts),
            "distinctGames": len({g for gs in game_ids_by_split.values() for g in gs}),
            "distinctSessions": len({s for ss in session_ids_by_split.values() for s in ss}),
        },
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Audit an NBA 2K27 Autopilot ML dataset manifest.")
    parser.add_argument("--dataset-manifest", type=Path, required=True, help="Path to dataset-manifest.json.")
    parser.add_argument("--out", type=Path, default=None, help="Output path for audit-report.json.")
    parser.add_argument("--out-dir", type=Path, default=None, help="Output directory (writes audit-report.json inside).")
    args = parser.parse_args(argv)

    if args.out is not None and args.out_dir is not None:
        parser.error("Specify at most one of --out and --out-dir")

    report = audit_dataset(args.dataset_manifest)
    out_path = (
        args.out
        if args.out is not None
        else (args.out_dir / "audit-report.json" if args.out_dir is not None else args.dataset_manifest.resolve().parent / "audit-report.json")
    )
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")

    summary = {
        "passed": report["passed"],
        "auditReport": str(out_path),
        "errorCount": len(report["errors"]),
        "warningCount": len(report["warnings"]),
        "datasetSha256": report["datasetSha256"],
    }
    print(json.dumps(summary))
    if not report["passed"]:
        for err in report["errors"][:10]:
            print(f"ERROR {err}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
