#!/usr/bin/env python3
"""Score one finished candidate against the current color search on the held-out games.

  python Evaluate-BallDetector.py --candidate <training output> --data D:/ball-data --logs D:/ball-data/logs --out <new folder>

--logs holds one <session>.jsonl per test session from the baseline logger. Both sides see the same pictures.
Every run is written to <data>/test/opened.jsonl. A test that many candidates have seen is no longer unseen, so finish
the candidate and its threshold on validation first.
"""
import argparse
import datetime
import hashlib
import json
import time
from pathlib import Path

import numpy as np
import onnxruntime as ort

import ball_data as data
import ball_metrics as metrics
from ball_model import detections


def load_candidate(folder, precision):
    manifest = data.read_json(folder / "manifest.json")
    part = manifest[precision]
    path = folder / part["file"]
    if path.parent != folder or path.stat().st_size != part["bytes"] or data.sha256(path.read_bytes()) != part["sha256"]:
        raise ValueError(f"{part['file']} does not match the manifest.")
    if manifest["classes"][0] != "ball" or (manifest["input"]["width"], manifest["input"]["height"]) != (data.WIDTH, data.HEIGHT):
        raise ValueError("This script scores the ball detector with its own input size only.")
    return manifest, ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])


def read_log(path):
    lines = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line]
    return {line["i"]: line for line in lines}


def nearest(people, box):
    """The person whose body is closest to the labeled ball."""
    x, y = box[0] + box[2] / 2, box[1] + box[3] / 2
    def gap(p):
        left, top, width, height = p["box"]
        return max(left - x, 0, x - left - width) * 16 / 9 + max(top - y, 0, y - top - height)
    return min(people, key=gap, default=None)


def hands(session, log, key):
    """Right, wrong and no answer, over the pictures whose label names a hand."""
    counts = {"right": 0, "wrong": 0, "noAnswer": 0}
    for item in session.items:
        line = log.get(item["i"]) if log else None
        if item.get("hand") not in ("left", "right") or not item["balls"] or line is None:
            continue
        person = nearest(line["people"], item["balls"][0])
        if person is not None and key not in person:
            return None
        answer = {-1: "left", 1: "right"}.get(int(person[key]) if person else 0)
        counts["noAnswer" if answer is None else "right" if answer == item["hand"] else "wrong"] += 1
    return counts


def total(parts):
    parts = [p for p in parts if p]
    if not parts:
        return None
    result = {k: sum(p[k] for p in parts) for k in parts[0]}
    answered, count = result["right"] + result["wrong"], sum(result.values())
    return {**result, "accuracy": round(result["right"] / answered, 4) if answered else None, "coverage": round(answered / count, 4) if count else None}


def evaluate(manifest, runtime, sessions, logs, known_skins, reviews):
    frames = manifest["input"]["frames"]
    threshold = manifest["output"]["scoreThreshold"]
    detector, color, times, detector_hands, color_hands, per_session = [], [], [], [], [], {}
    for s in sessions:
        keep = data.reviewed(s, reviews)
        items = [s.items[k] for k in keep]
        if not items:
            continue
        pictures = s.frames()[keep][:, -frames:]
        content = (pictures.shape[3], pictures.shape[2])
        found = []
        for picture in pictures:
            x = data.canvas(picture)[None]
            started = time.perf_counter()
            output = runtime.run(None, {runtime.get_inputs()[0].name: x})[0]
            times.append((time.perf_counter() - started) * 1000)
            found.append(detections(output, threshold, content, manifest["output"]["iouThreshold"], manifest["output"]["maximumObjects"])["ball"])
        mine = metrics.rows_for(s, items, found, content)
        detector += mine
        log = logs.get(s.id)
        if log is not None:
            # The color search reports one point. Give it a tiny box so that one match rule scores both.
            points = [[(1., [min(max(p[0], 0), .999), min(max(p[1], 0), .999), 1e-3, 1e-3])] if (p := log.get(item["i"], {}).get("ball")) else [] for item in items]
            missing = [item["i"] for item in items if item["i"] not in log]
            if missing:
                raise ValueError(f"The log of {s.id} has no line for sample {missing[0]}.")
            color += metrics.rows_for(s, items, points, content)
            color_hands.append(hands(s, log, "hand")); detector_hands.append(hands(s, log, "detectedHand"))
        per_session[s.id] = {"skin": s.info["ballSkin"], "mode": s.info["mode"], "detector": metrics.summarize(mine)}
    unseen_skins = sorted({s.info["ballSkin"] for s in sessions} - set(known_skins))
    unseen = [r for r in detector if r["skin"] in unseen_skins]
    modes = {r["mode"] for r in unseen}
    control = [r for r in detector if r["mode"] in modes and r["skin"] not in unseen_skins]
    paired = bool(color) and len(logs.keys() & {s.id for s in sessions}) == len(per_session)
    gain = metrics.recall_interval(detector, color) if paired else None
    summary, base = metrics.summarize(detector), metrics.summarize(color) if paired else None
    unseen_summary = metrics.summarize(unseen) if unseen else None
    limits = metrics.gates(summary, base, unseen_summary, gain)
    return {
        "detector": summary, "colorSearch": base, "recallInterval95": metrics.recall_interval(detector), "gainInterval95": gain,
        "unseenSkins": unseen_skins, "unseenSkin": unseen_summary, "sameModeFamiliarSkin": metrics.summarize(control) if control else None,
        "byBallSize": metrics.breakdown(detector, "size"), "bySkin": metrics.breakdown(detector, "skin"), "byMode": metrics.breakdown(detector, "mode"),
        "colorSearchBySkin": metrics.breakdown(color, "skin") if paired else None, "bySession": per_session,
        "hand": {"colorSearch": total(color_hands), "detector": total(detector_hands)},
        "cpuMilliseconds": {f"p{p}": round(float(np.percentile(times, p)), 2) for p in (50, 95, 99)} if times else None,
        "gates": limits, "passed": all(g["passed"] for g in limits.values())}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--data", type=Path, required=True)
    parser.add_argument("--logs", type=Path)
    parser.add_argument("--precision", choices=("fp32", "fp16"), default="fp16")
    parser.add_argument("--person-only", action="store_true", help="Score only samples that a person reviewed")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if args.out.exists():
        raise ValueError("Choose a new --out folder.")
    manifest, runtime = load_candidate(args.candidate, args.precision)
    run = data.read_json(args.candidate / "training-run.json")
    sessions = data.find_sessions(args.data / "test", ("test",))
    if not sessions:
        raise ValueError("No test sessions.")
    trained = {g for part in run["splits"].values() for g in part["games"]}
    if leaked := sorted(trained & {s.game for s in sessions}):
        raise ValueError(f"The candidate was trained or tuned on game {leaked[0]}.")
    logs = {s.id: read_log(args.logs / f"{s.id}.jsonl") for s in sessions if args.logs and (args.logs / f"{s.id}.jsonl").is_file()}
    reviews = ("person",) if args.person_only else ("person", "assistant")
    known = {skin for part in run["splits"].values() for skin in part["skins"]}
    report = evaluate(manifest, runtime, sessions, logs, known, reviews)
    used = [item["review"] for s in sessions for item in s.items if item["review"] in reviews]
    test = hashlib.sha256("".join(data.sha256((s.folder / "labels.json").read_bytes()) for s in sessions).encode()).hexdigest()
    history = args.data / "test" / "opened.jsonl"
    before = [json.loads(line) for line in history.read_text(encoding="utf-8").splitlines()] if history.is_file() else []
    digest = manifest[args.precision]["sha256"]
    others = len({line["weightsSha256"] for line in before} - {digest})
    report = {"schemaVersion": 1, "modelId": f"{manifest['id']}@{manifest['version']}", "weightsSha256": digest, "precision": args.precision,
              "threshold": manifest["output"]["scoreThreshold"], "testLabelsSha256": test, "reviews": {r: used.count(r) for r in set(used)},
              "otherCandidatesScoredBefore": others, "limits": metrics.LIMITS, "match": metrics.MATCH, **report,
              "note": "Passing these limits allows a trial in Shadow compare. It does not show that possession, steals or passes are right in play."}
    if used.count("assistant"):
        report["note"] += " Some labels were reviewed by an AI assistant only, so this is not final evidence."
        report["passed"] = False
    args.out.mkdir(parents=True)
    data.write_json(args.out / "evaluation.json", report)
    with history.open("a", encoding="utf-8") as stream:
        stream.write(json.dumps({"utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"), "weightsSha256": digest, "testLabelsSha256": test}) + "\n")
    for name, gate in report["gates"].items():
        print("PASS" if gate["passed"] else "FAIL", name, gate["value"], "limit", gate["limit"])
    print(f"Report: {args.out / 'evaluation.json'}")
    if others:
        print(f"WARNING {others} other candidates were scored on this test before. Collect new test games before a final decision.")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError) as error:
        raise SystemExit(f"FAILURE {error}")
