#!/usr/bin/env python3
"""Check a ball dataset before training. Reads only. Finds structural problems, not wrong labels.

  python Audit-BallDataset.py --data D:/ball-data --out D:/ball-data/audit-1       everything, including the test split
  python Audit-BallDataset.py --sessions <folder> [<folder> ...] --out <folder>    chosen training and validation folders

The first form also writes held-out.json beside the training sessions: the games and picture hashes of the test split,
without its pictures or labels. The second form uses it to prove that nothing from the test is about to be trained on.
"""
import argparse
import hashlib
import json
from collections import Counter
from pathlib import Path

import numpy as np

import ball_data as data

HARD_NEGATIVES = (.05, .6)  # Share of pictures with no ball in view.


def picture_hashes(session):
    """Recomputed from the pictures, then compared with what the collector wrote."""
    with np.load(session.frames_path, allow_pickle=False) as stored:
        index, frames = stored["index"], stored["frames"]
    width, height = data.fit(session.info["source"]["width"], session.info["source"]["height"])
    if frames.dtype != np.uint8 or frames.ndim != 5 or frames.shape[2:] != (height, width, 3):
        raise ValueError(f"{session.id}: pictures have the wrong shape {frames.shape}")
    hashes = {str(int(i)): data.sha256(picture[-1].tobytes()) for i, picture in zip(index, frames, strict=True)}
    if hashes != session.info.get("imageSha256"):
        raise ValueError(f"{session.id}: the pictures do not match the hashes in session.json")
    missing = [item["i"] for item in session.items if str(item["i"]) not in hashes]
    if missing:
        raise ValueError(f"{session.id}: no picture for sample {missing[0]}")
    return hashes


def audit(sessions, held_out=None, whole=False):
    problems, warnings = [], []
    ids = Counter(s.id for s in sessions)
    problems += [f"Session ID {name} is used {count} times." for name, count in ids.items() if count > 1]
    games, images = {}, {}
    for s in sessions:
        games.setdefault(s.game, set()).add(s.split)
        for i, value in picture_hashes(s).items():
            images.setdefault(value, set()).add(s.split)
    problems += [f"Game {game} is in {' and '.join(sorted(splits))}." for game, splits in games.items() if len(splits) > 1]
    shared = sum(len(splits) > 1 for splits in images.values())
    if shared:
        problems.append(f"{shared} identical pictures are in more than one split.")
    if held_out:
        leaked = sorted({s.game for s in sessions if s.split != "test"} & set(held_out["games"]))
        problems += [f"Game {game} is held out for the test." for game in leaked]
        copies = len({value for value, splits in images.items() if splits - {"test"}} & set(held_out["imageSha256"]))
        if copies:
            problems.append(f"{copies} pictures are held out for the test.")
    elif not whole:
        warnings.append("No held-out.json beside the sessions, so overlap with the test split was not checked. Run the audit with --data first.")

    splits = {}
    for split in data.SPLITS:
        chosen = [s for s in sessions if s.split == split]
        items = [item for s in chosen for item in s.items]
        states, reviews = Counter(i["state"] for i in items), Counter(i["review"] for i in items)
        splits[split] = {
            "sessions": len(chosen), "games": len({s.game for s in chosen}), "samples": len(items), "balls": sum(len(i["balls"]) for i in items),
            "states": dict(states), "reviews": dict(reviews), "skins": dict(Counter(s.info["ballSkin"] for s in chosen)),
            "modes": dict(Counter(s.info["mode"] for s in chosen)), "courts": dict(Counter(s.info["court"] for s in chosen)),
            "emptyShare": round(states["none"] / len(items), 4) if items else None, "rims": sum(bool(i.get("rim")) for i in items)}
        if items and reviews["none"]:
            problems.append(f"{reviews['none']} {split} samples are first guesses that nobody reviewed.")
        if items and reviews["assistant"]:
            warnings.append(f"{reviews['assistant']} {split} samples were reviewed by an AI assistant and not by a person.")
        if items and split != "test" and not HARD_NEGATIVES[0] <= states["none"] / len(items) <= HARD_NEGATIVES[1]:
            warnings.append(f"{split}: {states['none'] / len(items):.0%} of the pictures have no ball. Aim for {HARD_NEGATIVES[0]:.0%} to {HARD_NEGATIVES[1]:.0%}.")
    for split in ("train", "validation"):
        if not splits[split]["sessions"]:
            problems.append(f"No {split} session.")

    unseen = None
    if whole:
        known = {s.info["ballSkin"] for s in sessions if s.split != "test"}
        unseen = sorted({s.info["ballSkin"] for s in sessions if s.split == "test"} - known)
        if not splits["test"]["sessions"]:
            problems.append("No test session.")
        elif not unseen:
            problems.append("The test split has no ball skin that is missing from training and validation.")
        for skin in unseen:
            modes = {s.info["mode"] for s in sessions if s.split == "test" and s.info["ballSkin"] == skin}
            if len(modes) == 1 and not any(s.split == "test" and s.info["mode"] in modes and s.info["ballSkin"] in known for s in sessions):
                warnings.append(f"Skin {skin} is tested only in {next(iter(modes))}. Add a familiar skin there, or the court and camera could explain a difference.")
    identity = [[s.id, s.split, data.sha256((s.folder / "labels.json").read_bytes()), sorted(s.info["imageSha256"].values())] for s in sorted(sessions, key=lambda s: s.id)]
    return {"schemaVersion": 1, "passed": not problems, "problems": problems, "warnings": warnings, "splits": splits, "unseenTestSkins": unseen,
            "datasetSha256": hashlib.sha256(json.dumps(identity, separators=(",", ":")).encode()).hexdigest(),
            "note": "A passed audit says that the dataset is well formed and that no game crosses a split. It does not say that the labels are right."}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--data", type=Path)
    source.add_argument("--sessions", type=Path, nargs="+")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if args.out.exists():
        raise ValueError("Choose a new --out folder.")
    if args.data:
        sessions = [s for part in ("sessions", "test") for s in data.find_sessions(args.data / part)]
        report = audit(sessions, whole=True)
        test = [s for s in sessions if s.split == "test"]
        if any(s.folder.is_relative_to(args.data / "sessions") for s in test):
            report["problems"].append("A test session is inside the sessions folder and could be uploaded for training.")
            report["passed"] = False
        if test and (args.data / "sessions").is_dir():
            data.write_json(args.data / "sessions" / "held-out.json", {"schemaVersion": 1, "games": sorted({s.game for s in test}),
                            "imageSha256": sorted({h for s in test for h in s.info["imageSha256"].values()})})
    else:
        sessions = [data.Session(folder) for folder in args.sessions]
        if any(s.split == "test" for s in sessions):
            raise ValueError("Test sessions stay out of training audits.")
        near = next((p for folder in args.sessions for p in (folder / "held-out.json", folder.parent / "held-out.json") if p.is_file()), None)
        report = audit(sessions, held_out=data.read_json(near) if near else None)
    args.out.mkdir(parents=True)
    data.write_json(args.out / "audit.json", report)
    for line in report["warnings"]:
        print("WARNING", line)
    for line in report["problems"]:
        print("PROBLEM", line)
    if not report["passed"]:
        raise ValueError(f"{len(report['problems'])} problems. See {args.out / 'audit.json'}.")
    print("Audit passed. " + report["note"])


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError) as error:
        raise SystemExit(f"FAILURE {error}")
