#!/usr/bin/env python3
"""Backfill earlierBalls across 3-frame training samples using template matching.

When 3-frame labels lack earlierBalls, ball_augment.py skips all local skin, blur,
and occlusion augmentations so recoloring cannot look like artificial motion.
This script tracks each labeled ball backwards from frame t -> t-1 -> t-2 inside
a bounded search window using normalized cross-correlation (cv2.TM_CCOEFF_NORMED).
It only writes earlierBalls when every step clears the confidence threshold, and
never modifies balls, state, review, or frames.npz.
"""
import argparse
from pathlib import Path

import cv2
import numpy as np

import ball_data as data


def track_backwards(clip, box, threshold=0.72, search_radii=2.5):
    """Track a normalized [left, top, width, height] box backwards through a [T, H, W, 3] clip.

    Returns [box_0, ..., box_{T-2}] (oldest first) when all steps pass threshold, else None.
    """
    if clip.ndim != 4 or clip.shape[0] < 2:
        return None
    height, width = clip.shape[1], clip.shape[2]
    left, top, bw, bh = box
    x0 = max(0, int(round(left * width)))
    y0 = max(0, int(round(top * height)))
    x1 = min(width, int(round((left + bw) * width)))
    y1 = min(height, int(round((top + bh) * height)))
    tw, th = x1 - x0, y1 - y0
    if tw < 3 or th < 3:
        return None

    diameter = max(tw, th)
    margin = max(6, int(round(diameter * search_radii)))
    cur_x, cur_y = x0, y0
    found = []
    for t in range(clip.shape[0] - 1, 0, -1):
        tpl = clip[t, cur_y:cur_y + th, cur_x:cur_x + tw]
        if tpl.shape[0] != th or tpl.shape[1] != tw or float(tpl.std()) < 1.0:
            return None
        sx0 = max(0, cur_x - margin)
        sy0 = max(0, cur_y - margin)
        sx1 = min(width, cur_x + tw + margin)
        sy1 = min(height, cur_y + th + margin)
        search = clip[t - 1, sy0:sy1, sx0:sx1]
        if search.shape[0] < th or search.shape[1] < tw:
            return None
        result = cv2.matchTemplate(search, tpl, cv2.TM_CCOEFF_NORMED)
        _, max_val, _, max_loc = cv2.minMaxLoc(result)
        if not np.isfinite(max_val) or max_val < threshold:
            return None
        cur_x, cur_y = sx0 + max_loc[0], sy0 + max_loc[1]
        prev_box = [
            round(cur_x / width, 6),
            round(cur_y / height, 6),
            round(tw / width, 6),
            round(th / height, 6),
        ]
        if not data.valid_box(prev_box):
            return None
        found.append(prev_box)
    found.reverse()
    return found


def backfill_session(session, threshold=0.72, search_radii=2.5, dry_run=False):
    """Populate earlierBalls for confident train-split ball tracks. Returns (tracked, total, updated_frames)."""
    if session.split != "train":
        raise ValueError(f"Refusing to modify non-train session {session.id} ({session.split}).")
    frames = session.frames()
    if frames.shape[1] < 2:
        return 0, 0, 0
    total_balls = 0
    tracked_balls = 0
    updated_frames = 0
    changed = False
    n_past = frames.shape[1] - 1
    labels = data.read_json(session.folder / "labels.json")
    for k, item in enumerate(labels["frames"]):
        balls = item.get("balls", [])
        if not balls or item.get("state") not in ("visible", "occluded"):
            continue
        earlier = [[None] * len(balls) for _ in range(n_past)]
        any_hit = False
        for bi, box in enumerate(balls):
            total_balls += 1
            track = track_backwards(frames[k], box, threshold=threshold, search_radii=search_radii)
            if track is not None:
                tracked_balls += 1
                any_hit = True
                for ti, prev_box in enumerate(track):
                    earlier[ti][bi] = prev_box
        if any_hit:
            updated_frames += 1
            if item.get("earlierBalls") != earlier:
                item["earlierBalls"] = earlier
                changed = True
        elif "earlierBalls" in item:
            del item["earlierBalls"]
            changed = True
    if changed and not dry_run:
        data.check_session(session.info, labels)
        data.write_json(session.folder / "labels.json", labels)
    return tracked_balls, total_balls, updated_frames


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--sessions", type=Path, required=True, help="Root folder containing train sessions")
    parser.add_argument("--threshold", type=float, default=0.72)
    parser.add_argument("--search-radii", type=float, default=2.5)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    sessions = data.find_sessions(args.sessions, splits=("train",))
    if not sessions:
        raise ValueError("No train sessions found.")
    total_tracked = total_balls = total_frames = 0
    for s in sessions:
        tracked, total, updated = backfill_session(s, threshold=args.threshold, search_radii=args.search_radii, dry_run=args.dry_run)
        total_tracked += tracked
        total_balls += total
        total_frames += updated
        print(f"{s.id}: {tracked}/{total} balls tracked across {updated} frames", flush=True)
    pct = (100.0 * total_tracked / total_balls) if total_balls else 0.0
    print(f"TOTAL: {total_tracked}/{total_balls} train balls ({pct:.1f}%) across {total_frames} frames{' (dry-run)' if args.dry_run else ''}")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError) as error:
        raise SystemExit(f"FAILURE {error}")
