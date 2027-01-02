#!/usr/bin/env python3
"""Take evenly spaced pictures from one recording and start a session folder for labeling.

  python Collect-BallFrames.py --video game.mp4 --from 60 --seconds 30 --out D:/ball-data --split train \\
      --session-id theater-01 --game-id 2026-12-29-theater --mode theater-1v1 --court theater --ball-skin classic-orange

Pictures are spaced evenly on purpose. Picking only the ones where the old color search found a ball would leave out
exactly the balls a detector is for. Use one --game-id for everything cut from one game, so it stays in one split.
--log takes the output of the baseline logger (Autopilot's tests/Windows, --ball-log) as a first guess.
Recordings and labels are private. Keep --out outside the repositories.
"""
import argparse
import json
import subprocess
from pathlib import Path

import cv2
import numpy as np

import ball_data as data

HISTORY = 3  # The newest picture and the two before it, for the comparison with several pictures.


def pictures(video, start, seconds, width, height, step):
    """Every sample and the pictures before it, with their places on the full grid."""
    wanted = "+".join(f"not(mod(n+{k},{step}))" for k in range(HISTORY))
    command = ["ffmpeg", "-nostdin", "-v", "error", "-threads", "2", "-hwaccel", "auto", "-protocol_whitelist", "file", "-ss", f"{start:.3f}", "-t", f"{seconds:.3f}",
               "-i", str(video), "-vf", f"fps={data.RATE},select='{wanted}'", "-fps_mode", "passthrough", "-pix_fmt", "bgr24", "-f", "rawvideo", "pipe:1"]
    with subprocess.Popen(command, stdout=subprocess.PIPE) as decoder:
        i, size = 0, width * height * 3
        while len(raw := decoder.stdout.read(size)) == size:
            yield i, np.frombuffer(raw, np.uint8).reshape(height, width, 3)
            i += 1
            while all((i + k) % step for k in range(HISTORY)):
                i += 1


def guess(line):
    """A box from the color search's point. A ball is about an eighth of the nearest player's height."""
    if not line or not line.get("ball"):
        return [], None
    x, y = line["ball"]
    people = sorted(line["people"], key=lambda p: abs(p["box"][0] + p["box"][2] / 2 - x) + abs(p["box"][1] + p["box"][3] / 2 - y))
    tall = people[0]["box"][3] * .125 if people else .02
    wide = tall * 9 / 16
    hand = {-1: "left", 1: "right"}.get(int(people[0]["hand"])) if people else None
    return [[max(0, x - wide / 2), max(0, y - tall / 2), min(wide, 1 - x + wide / 2), min(tall, 1 - y + tall / 2)]], hand


def load_detector(candidate_dir, threshold_override=None):
    """Load an existing ONNX ball detector candidate on CPU for pre-labeling new clips."""
    import onnxruntime as ort
    from ball_model import detections

    manifest = data.read_json(candidate_dir / "manifest.json")
    part = manifest.get("fp32") or manifest.get("fp16")
    if not part:
        raise ValueError("Candidate manifest has no ONNX weights.")
    model_path = (candidate_dir / part["file"]).resolve()
    if model_path.parent != candidate_dir.resolve() or not model_path.is_file():
        raise ValueError("Candidate model file is missing or escapes its directory.")
    if data.sha256(model_path.read_bytes()) != part["sha256"]:
        raise ValueError("Candidate model SHA-256 mismatch.")
    opts = ort.SessionOptions()
    opts.intra_op_num_threads = 2
    opts.inter_op_num_threads = 1
    session = ort.InferenceSession(str(model_path), sess_options=opts, providers=["CPUExecutionProvider"])
    frames_needed = int(manifest["input"]["frames"])
    threshold = float(threshold_override if threshold_override is not None else manifest["output"]["scoreThreshold"])
    iou = float(manifest["output"]["iouThreshold"])
    limit = int(manifest["output"]["maximumObjects"])
    input_name = session.get_inputs()[0].name

    def detect(recent_rgb):
        if len(recent_rgb) < frames_needed:
            return []
        clip = np.stack(recent_rgb[-frames_needed:])
        x = data.canvas(clip)[None]
        out = session.run(None, {input_name: x})[0]
        content = (clip.shape[2], clip.shape[1])
        found = detections(out, threshold, content, iou, limit)["ball"]
        return [box for _, box in found if data.valid_box(box)]

    return detect


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--video", type=Path, required=True)
    parser.add_argument("--from", dest="start", type=float, default=0)
    parser.add_argument("--seconds", type=float, default=30)
    parser.add_argument("--every", type=float, default=.8, help="Seconds between samples")
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--split", choices=data.SPLITS, required=True)
    for name in ("session-id", "game-id", "mode", "court", "ball-skin"):
        parser.add_argument("--" + name, required=True)
    parser.add_argument("--camera", default="2K")
    parser.add_argument("--source-name", help="How to name the recording in session.json. Defaults to its folder.")
    parser.add_argument("--log", type=Path)
    parser.add_argument("--detector", type=Path, help="Optional candidate folder to pre-label balls with ONNX Runtime on CPU")
    parser.add_argument("--detector-threshold", type=float, help="Override the candidate score threshold for pre-labeling")
    args = parser.parse_args()
    # The test pictures stay apart, so a training upload cannot include them.
    folder = args.out / ("test" if args.split == "test" else "sessions") / args.session_id
    review = args.out / "review" / args.session_id
    if folder.exists():
        raise ValueError(f"{folder} exists. Choose another session ID.")
    probe = json.loads(subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "json",
                                       str(args.video)], capture_output=True, check=True).stdout)["streams"][0]
    width, height = probe["width"], probe["height"]
    log = {}
    if args.log:
        log = {line["i"]: line for line in map(json.loads, args.log.read_text(encoding="utf-8").splitlines())}
    detect = load_detector(args.detector.resolve(), args.detector_threshold) if args.detector else None
    step = max(2, round(args.every * data.RATE / 2) * 2)  # Even, because the baseline looks at every second picture.
    review.mkdir(parents=True, exist_ok=True)
    recent, index, kept, frames = [], [], [], []
    for i, picture in pictures(args.video, args.start, args.seconds, width, height, step):
        recent = (recent + [data.shrink(picture)[..., ::-1].copy()])[-HISTORY:]
        if i % step or i < HISTORY - 1:
            continue
        if detect is not None:
            balls, hand = detect(recent), None
        else:
            balls, hand = guess(log.get(i))
        hoop = log.get(i, {}).get("hoop")
        rim = [hoop[0] - hoop[2] / 2, hoop[1] - hoop[2] * .2, hoop[2], hoop[2] * .4] if hoop else None
        if rim and not data.valid_box(rim):
            rim = None
        index.append(i)
        kept.append(np.stack(recent))
        frames.append({"i": i, "state": "visible" if balls else "hidden", "balls": balls, "rim": rim, "rimChecked": False, "hand": hand, "review": "none"})
        cv2.imwrite(str(review / f"{i:06}.jpg"), picture, [cv2.IMWRITE_JPEG_QUALITY, 93])
    if not frames:
        raise ValueError("The excerpt has no pictures.")
    folder.mkdir(parents=True)
    kept = np.stack(kept)
    np.savez_compressed(folder / "frames.npz", index=np.array(index), frames=kept)
    session = {"schemaVersion": 1, "sessionId": args.session_id, "gameId": args.game_id, "mode": args.mode, "court": args.court,
               "ballSkin": args.ball_skin, "camera": args.camera,
               "source": {"name": args.source_name or args.video.resolve().parent.name, "width": width, "height": height,
                          "fromSeconds": args.start, "seconds": args.seconds, "rate": data.RATE},
               "imageSha256": {str(i): data.sha256(picture[-1].tobytes()) for i, picture in zip(index, kept)}}
    labels = {"schemaVersion": 1, "split": args.split, "frames": frames}
    data.check_session(session, labels)
    data.write_json(folder / "session.json", session)
    data.write_json(folder / "labels.json", labels)
    print(f"{args.session_id}: {len(frames)} pictures, {sum(bool(f['balls']) for f in frames)} with a first guess. None are reviewed yet.")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, subprocess.CalledProcessError) as error:
        raise SystemExit(f"FAILURE {error}")
