"""Score a single explicit validation session for active-ball detection and motion-supported selection.

Does not scan sibling directories, load historical validation rosters, or open held-out test splits.
A fully hidden ball is excluded from detection recall denominators and reported separately.
A current-frame detection is always required to earn a detection hit.
"""
import argparse
import json
import math
import sys
from collections import Counter
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "training"))
import ball_data as data
import ball_metrics as metrics

MOTION_FLOOR = 0.15
MOTION_MIN_SUPPORT = 0.20
MOTION_RANK_BONUS = 0.50


def center(detection, size):
    x, y, w, h = detection[1]
    return (x + w / 2) * size[0], (y + h / 2) * size[1], (w * size[0] + h * size[1]) / 2


def motion_support(current, past, size):
    """Check consistent motion and diameter over 67 ms (3 frames @ 30 Hz). Ignore stationary graphics."""
    x, y, d = center(current, size)
    if d <= 0:
        return 0.0
    best = 0.0
    for middle in past[1]:
        u, v, e = center(middle, size)
        if not 0.6 * d <= e <= 1.6 * d or math.hypot(x - u, y - v) > 2 * d:
            continue
        for first in past[0]:
            a, b, f = center(first, size)
            if not 0.6 * d <= f <= 1.6 * d or math.hypot(x - a, y - b) < max(1.5, 0.25 * d):
                continue
            if math.hypot(a - u, b - v) > 2 * d or math.hypot(x - 2 * u + a, y - 2 * v + b) > max(2.0, 0.55 * d):
                continue
            best = max(best, (first[0] + middle[0] + current[0]) / 3.0)
    return best


def select(clip, size, threshold, temporal):
    """Produce ordered candidate selections for the current frame before consulting any label."""
    choices = []
    for obj in clip[-1]:
        confidence = float(obj[0])
        support = motion_support(obj, clip[:2], size) if temporal else 0.0
        if confidence >= threshold or (temporal and confidence >= MOTION_FLOOR and support >= MOTION_MIN_SUPPORT):
            choices.append((confidence + (MOTION_RANK_BONUS if temporal and support >= MOTION_MIN_SUPPORT else 0.0), obj))
    return [obj for _, obj in sorted(choices, key=lambda pair: -pair[0])]


def quotient(hits, total):
    return {"hits": hits, "total": total, "recall": round(hits / total, 4) if total else None}


def format_video_time(from_seconds, rate, index):
    total_s = float(from_seconds) + float(index) / float(rate)
    minutes = int(total_s // 60)
    seconds = total_s - minutes * 60
    return round(total_s, 3), f"{minutes:02d}:{seconds:04.1f}"


def validate_session(
    session_path,
    *,
    expected_game=None,
    expected_source=None,
    expected_session_id=None,
    expected_mode=None,
    expected_court=None,
    expected_split="validation",
):
    """Load a single named session and enforce scope, hash, and review guards."""
    session = data.Session(session_path)
    info = session.info
    checks = (
        ("split", session.split, expected_split),
        ("sessionId", session.id, expected_session_id),
        ("gameId", info["gameId"], expected_game),
        ("source.name", info["source"]["name"], expected_source),
        ("mode", info["mode"], expected_mode),
        ("court", info["court"], expected_court),
    )
    for label, actual, expected in checks:
        if expected is not None and actual != expected:
            raise ValueError(f"Scope mismatch for {label}: expected {expected!r}, got {actual!r}.")

    indices = [item["i"] for item in session.items]
    if len(indices) != len(set(indices)):
        raise ValueError("Duplicate frame indices in labels.json.")

    frames = session.frames()
    if frames.ndim != 5 or frames.shape[1] < 3:
        raise ValueError("Three consecutive pictures per sample are required in frames.npz.")
    hashes = info.get("imageSha256")
    if not isinstance(hashes, dict):
        raise ValueError("Missing imageSha256 table in session.json.")
    for k, item in enumerate(session.items):
        key = str(item["i"])
        expected_sha = hashes.get(key)
        if not expected_sha:
            raise ValueError(f"Missing imageSha256 entry for frame {key}.")
        actual_sha = data.sha256(frames[k, -1].tobytes())
        if actual_sha != expected_sha:
            raise ValueError(f"Image hash mismatch for frame {key}.")

    reviewed_indices = data.reviewed(session)
    if not reviewed_indices:
        raise ValueError("Session has zero reviewed frames.")

    return session, frames, reviewed_indices


def validate_predictions_cache(session, cache):
    """Verify exact key alignment and 3-frame clip structure for cached predictions."""
    if not isinstance(cache, dict):
        raise ValueError("Predictions cache must be a JSON object.")
    expected_keys = {str(item["i"]) for item in session.items}
    actual_keys = set(cache.keys())
    missing = sorted(expected_keys - actual_keys)
    extra = sorted(actual_keys - expected_keys)
    if missing:
        raise ValueError(f"Predictions cache is missing keys (first: {missing[0]}).")
    if extra:
        raise ValueError(f"Predictions cache has unexpected keys (first: {extra[0]}).")
    for key in sorted(expected_keys, key=int):
        clip = cache[key]
        if not isinstance(clip, list) or len(clip) != 3:
            raise ValueError(f"Predictions cache entry {key} must have exactly 3 frame lists.")
        for t, frame_dets in enumerate(clip):
            if not isinstance(frame_dets, list):
                raise ValueError(f"Predictions cache entry {key}[{t}] must be a list.")
            for det in frame_dets:
                if (not isinstance(det, list) or len(det) != 2
                        or not isinstance(det[0], (int, float))
                        or not isinstance(det[1], list) or len(det[1]) != 4):
                    raise ValueError(f"Malformed detection in predictions cache entry {key}[{t}].")
                if not data.valid_box(det[1]):
                    raise ValueError(f"Invalid detection box in predictions cache entry {key}[{t}].")


def load_candidate_manifest(candidate_path, precision):
    manifest = data.read_json(candidate_path / "manifest.json")
    if manifest["input"]["frames"] not in (1, 3):
        raise ValueError("This scorer requires a one-picture or three-picture model.")
    part = manifest[precision]
    model = (candidate_path / part["file"]).resolve()
    if model.parent != candidate_path.resolve():
        raise ValueError("Candidate model path escapes candidate directory.")
    if not model.is_file() or data.sha256(model.read_bytes()) != part["sha256"]:
        raise ValueError(f"Candidate {precision} model hash mismatch or missing file.")
    return manifest, part, model


def score_samples(session, items, clips, sizes, threshold, temporal):
    from_s = session.info["source"]["fromSeconds"]
    rate = session.info["source"]["rate"]
    per_frame = []
    false_selections = []
    standard_rows = []
    hidden_frames = hidden_with_preds = hidden_total_preds = 0
    empty_frames = empty_with_preds = empty_total_preds = 0

    for item, clip, size in zip(items, clips, sizes):
        i = item["i"]
        state = item["state"]
        review = item["review"]
        t_sec, t_text = format_video_time(from_s, rate, i)
        if review not in ("person", "assistant"):
            per_frame.append({
                "i": i, "videoTimeSec": t_sec, "videoTimeText": t_text,
                "state": state, "review": review, "scored": False,
            })
            continue

        found = select(clip, size, threshold, temporal)
        box_count = len(found)
        top_pred = ({"score": round(float(found[0][0]), 4), "box": [round(v, 4) for v in found[0][1]]}
                    if found else None)
        entry = {
            "i": i, "videoTimeSec": t_sec, "videoTimeText": t_text,
            "state": state, "review": review, "scored": True,
            "boxCount": box_count, "topPrediction": top_pred,
        }

        if state == "hidden":
            hidden_frames += 1
            if box_count > 0:
                hidden_with_preds += 1
                hidden_total_preds += box_count
                false_selections.append({**entry, "reason": "prediction_during_hidden_frame"})
            per_frame.append(entry)
            continue

        if state == "none":
            empty_frames += 1
            standard_rows.extend(metrics.rows_for(session, [item], [found], size))
            if box_count > 0:
                empty_with_preds += 1
                empty_total_preds += box_count
                false_selections.append({**entry, "reason": "false_detection_on_empty_frame"})
            per_frame.append(entry)
            continue

        if len(item["balls"]) != 1:
            raise ValueError(f"Active-ball frame {i} must have exactly 1 labeled ball box.")

        scored_any = metrics.rows_for(session, [item], [found], size)
        scored_top = metrics.rows_for(session, [item], [found[:1]], size)
        standard_rows.extend(scored_any)
        any_hit = bool(scored_any[0]["hit"])
        top_hit = bool(scored_top[0]["hit"])
        entry.update({
            "detected": any_hit,
            "selected": top_hit,
            "centerErrorDiameters": round(float(scored_any[0]["error"]), 4) if scored_any[0]["error"] is not None else None,
            "topCenterErrorDiameters": round(float(scored_top[0]["error"]), 4) if scored_top[0]["error"] is not None else None,
        })
        if not top_hit:
            false_selections.append({
                **entry,
                "reason": "missed_detection" if not any_hit else "wrong_top_selection",
            })
        per_frame.append(entry)

    scored_active = [r for r in per_frame if r.get("scored") and r["state"] in ("visible", "occluded")]
    groups = {}
    for group in ("visible", "occluded"):
        subset = [r for r in scored_active if r["state"] == group]
        groups[group] = {
            "detected": quotient(sum(1 for r in subset if r["detected"]), len(subset)),
            "selected": quotient(sum(1 for r in subset if r["selected"]), len(subset)),
        }

    return {
        "activeBall": groups,
        "hidden": {
            "frames": hidden_frames,
            "framesWithPredictions": hidden_with_preds,
            "totalPredictions": hidden_total_preds,
        },
        "empty": {
            "frames": empty_frames,
            "framesWithFalseDetections": empty_with_preds,
            "totalFalseDetections": empty_total_preds,
        },
        "allObjectSummary": metrics.summarize(standard_rows) if standard_rows else None,
        "falseSelections": false_selections,
        "perFrame": per_frame,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--session", type=Path, required=True, help="Single explicit session folder.")
    parser.add_argument("--candidate", type=Path, required=True, help="Candidate model directory.")
    parser.add_argument("--predictions", type=Path, help="Optional cached predictions JSON for this session.")
    parser.add_argument("--precision", choices=("fp32", "fp16"), default="fp32")
    parser.add_argument("--out", type=Path, required=True, help="New output JSON path.")
    parser.add_argument("--expected-game")
    parser.add_argument("--expected-source")
    parser.add_argument("--expected-session-id")
    parser.add_argument("--expected-mode")
    parser.add_argument("--expected-court")
    parser.add_argument("--expected-split", default="validation")
    args = parser.parse_args()

    if args.out.exists():
        raise ValueError("Choose a new output file.")

    session, frames, _ = validate_session(
        args.session.resolve(),
        expected_game=args.expected_game,
        expected_source=args.expected_source,
        expected_session_id=args.expected_session_id,
        expected_mode=args.expected_mode,
        expected_court=args.expected_court,
        expected_split=args.expected_split,
    )
    manifest, part, model = load_candidate_manifest(args.candidate.resolve(), args.precision)

    input_frames = manifest["input"]["frames"]
    sizes = [(frames.shape[3], frames.shape[2])] * len(session.items)
    predictions_sha = None
    if args.predictions is not None:
        raw_bytes = args.predictions.read_bytes()
        predictions_sha = data.sha256(raw_bytes)
        cache = json.loads(raw_bytes.decode("utf-8-sig"))
        validate_predictions_cache(session, cache)
        clips = [cache[str(item["i"])] for item in session.items]
    else:
        import onnxruntime as ort
        from ball_model import detections

        opt = ort.SessionOptions()
        opt.intra_op_num_threads = 2
        opt.inter_op_num_threads = 1
        runtime = ort.InferenceSession(str(model), sess_options=opt, providers=["CPUExecutionProvider"])
        clips = []
        for k, size in enumerate(sizes):
            clip_imgs = frames[k, -3:]
            if input_frames == 3:
                current_dets = detections(
                    runtime.run(None, {"image": data.canvas(clip_imgs)[None]})[0],
                    0.10, size, manifest["output"]["iouThreshold"], manifest["output"]["maximumObjects"],
                )["ball"]
                clips.append([[], [], current_dets])
            else:
                clips.append([
                    detections(
                        runtime.run(None, {"image": data.canvas(img[None])[None]})[0],
                        0.10, size, manifest["output"]["iouThreshold"], manifest["output"]["maximumObjects"],
                    )["ball"]
                    for img in clip_imgs
                ])

    threshold = manifest["output"]["scoreThreshold"]
    review_counts = dict(Counter(item["review"] for item in session.items))
    unreviewed_count = sum(1 for item in session.items if item["review"] not in ("person", "assistant"))
    state_counts = dict(Counter(item["state"] for item in session.items if item["review"] in ("person", "assistant")))
    report = {
        "schemaVersion": 1,
        "sourceId": session.info["gameId"],
        "sourceName": session.info["source"]["name"],
        "sessionId": session.id,
        "mode": session.info["mode"],
        "court": session.info["court"],
        "split": session.split,
        "modelId": f"{manifest['id']}@{manifest['version']}",
        "inputFrames": input_frames,
        "precision": args.precision,
        "weightsSha256": part["sha256"],
        "reviewedLabelsSha256": data.sha256((session.folder / "labels.json").read_bytes()),
        "predictionsSha256": predictions_sha,
        "threshold": threshold,
        "iouThreshold": manifest["output"]["iouThreshold"],
        "maximumObjects": manifest["output"]["maximumObjects"],
        "motionExperiment": {
            "applicable": input_frames == 1,
            "floor": MOTION_FLOOR,
            "minMeanSupport": MOTION_MIN_SUPPORT,
            "rankBonus": MOTION_RANK_BONUS,
            "requiresCurrentDetection": True,
        },
        "reviewCounts": review_counts,
        "reviewedStateCounts": state_counts,
        "unreviewedCount": unreviewed_count,
        "promotionApproved": False,
        "limitations": [
            "Active-ball evaluation only; sideline basketballs and HUD icons cannot earn an active-ball hit.",
            "Hidden balls are excluded from detection recall denominators and counted separately.",
            "Single validation excerpt is insufficient for the three-game held-out test requirement.",
            "Three-frame clips cover ~67 ms and do not establish longer-occlusion continuity.",
        ],
        "baseline": score_samples(session, session.items, clips, sizes, threshold, False),
        "motion": score_samples(session, session.items, clips, sizes, threshold, True) if input_frames == 1 else None,
    }
    if review_counts.get("assistant", 0) > 0:
        report["limitations"].append("Labels include AI assistant reviews (review='assistant'), not final human review.")
    if input_frames == 3:
        report["limitations"].append("Motion post-processing experiment is N/A for native 3-frame models (motion is inside the network input).")

    args.out.parent.mkdir(parents=True, exist_ok=True)
    with args.out.open("x", encoding="utf-8") as out:
        json.dump(report, out, indent=2)
    for name in ("baseline", "motion"):
        s = report[name]
        if s is None:
            print(name, args.precision, "N/A (native 3-frame model)", flush=True)
            continue
        print(name, args.precision, "visible:", s["activeBall"]["visible"],
              "occluded:", s["activeBall"]["occluded"],
              "hidden:", s["hidden"], "empty:", s["empty"], flush=True)


if __name__ == "__main__":
    main()
