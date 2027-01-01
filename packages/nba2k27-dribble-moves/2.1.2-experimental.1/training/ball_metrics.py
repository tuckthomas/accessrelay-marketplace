"""Scores ball detections against labels. The match rule and the limits are fixed before a test is opened."""
import numpy as np

# A detection is right when its center is within half the labeled diameter. Two model pixels is the labeling error.
MATCH = {"diameterShare": .5, "minimumModelPixels": 2.0}
# What a candidate must reach on the test split. Change these only before the test split is scored.
LIMITS = {
    "visibleRecall": .90, "unseenSkinRecall": .85, "recallGainOverHeuristics": .05,
    "falseBallsPerThousandEmptyFrames": 20, "medianCenterErrorDiameters": .15, "minimumTestGames": 3,
}
SIZES = ((0, 6), (6, 9), (9, 14), (14, 1000))  # Ball diameter in model pixels.


def size_name(diameter):
    low, high = next(s for s in SIZES if s[0] <= diameter < s[1])
    return f"{low}-{high} px" if high < 1000 else f"{low}+ px"


def pixels(box, scale):
    return np.array([(box[0] + box[2] / 2) * scale[0], (box[1] + box[3] / 2) * scale[1]]), (box[2] * scale[0] + box[3] * scale[1]) / 2


def match(labels, found, scale):
    """Pairs each detection, best first, with one label. Returns [(label, detection, distance in diameters)]."""
    free, pairs = set(range(len(labels))), []
    for d, (score, box) in sorted(enumerate(found), key=lambda item: -item[1][0]):
        at, _ = pixels(box, scale)
        best = None
        for k in free:
            center, diameter = pixels(labels[k], scale)
            distance = float(np.hypot(*(at - center)))
            if distance <= max(MATCH["diameterShare"] * diameter, MATCH["minimumModelPixels"]) and (best is None or distance < best[1]):
                best = (k, distance, diameter)
        if best:
            free.remove(best[0])
            pairs.append((best[0], d, best[1] / best[2]))
    return pairs


def rows_for(session, items, detections, scale):
    """One row per labeled ball and one per false ball. `detections` holds [(score, box)] per item."""
    rows = []
    for item, found in zip(items, detections, strict=True):
        ignored = [d for d in found if any(_inside(d[1], box) for box in item.get("ignore", []))]
        found = [d for d in found if d not in ignored]
        pairs = match(item.get("balls", []), found, scale)
        by_label = {k: (d, distance) for k, d, distance in pairs}
        base = {"game": session.game, "session": session.id, "skin": session.info["ballSkin"], "mode": session.info["mode"],
                "camera": session.info["camera"], "i": item["i"], "state": item["state"]}
        for k, box in enumerate(item.get("balls", [])):
            _, diameter = pixels(box, scale)
            hit = by_label.get(k)
            rows.append({**base, "kind": "ball", "hit": hit is not None, "error": hit[1] if hit else None, "size": size_name(diameter)})
        rows.append({**base, "kind": "frame", "false": len(found) - len(pairs), "found": len(found)})
    return rows


def _inside(box, area):
    x, y = box[0] + box[2] / 2, box[1] + box[3] / 2
    return area[0] <= x <= area[0] + area[2] and area[1] <= y <= area[1] + area[3]


def _share(values):
    return round(float(np.mean(values)), 4) if len(values) else None


def summarize(rows):
    """Unknown values stay null. They are never reported as zero."""
    balls, frames = [r for r in rows if r["kind"] == "ball"], [r for r in rows if r["kind"] == "frame"]
    visible, empty = [r for r in balls if r["state"] == "visible"], [r for r in frames if r["state"] == "none"]
    hits, false = sum(r["hit"] for r in balls), sum(r["false"] for r in frames)
    errors = [r["error"] for r in balls if r["hit"]]
    return {
        "frames": len(frames), "games": len({r["game"] for r in frames}), "balls": len(balls),
        "visibleRecall": _share([r["hit"] for r in visible]),
        "occludedRecall": _share([r["hit"] for r in balls if r["state"] == "occluded"]),
        "precision": round(hits / (hits + false), 4) if hits + false else None,
        "emptyFrames": len(empty),
        "falseBallsPerThousandEmptyFrames": round(1000 * sum(r["false"] for r in empty) / len(empty), 1) if empty else None,
        "falseBallsPerThousandFrames": round(1000 * false / len(frames), 1) if frames else None,
        "medianCenterErrorDiameters": round(float(np.median(errors)), 4) if errors else None,
        "p95CenterErrorDiameters": round(float(np.percentile(errors, 95)), 4) if errors else None,
    }


def breakdown(rows, key):
    names = sorted({r[key] for r in rows if key in r})
    return {name: summarize([r for r in rows if r.get(key) == name]) for name in names}


def recall_interval(rows, other=None, seed=0, rounds=2000):
    """95% interval of visible recall, or of the gain over `other`, resampling whole games.
    Frames of one game are not independent, so single frames would make it look too certain."""
    def per_game(source):
        games = {}
        for r in source:
            if r["kind"] == "ball" and r["state"] == "visible":
                games.setdefault(r["game"], []).append(r["hit"])
        return games
    a, b = per_game(rows), per_game(other) if other is not None else None
    names = sorted(a if b is None else a.keys() & b.keys())
    if len(names) < 2:
        return None
    random = np.random.default_rng(seed)
    values = []
    for _ in range(rounds):
        chosen = [names[k] for k in random.integers(len(names), size=len(names))]
        value = np.mean(np.concatenate([a[n] for n in chosen]))
        values.append(value - np.mean(np.concatenate([b[n] for n in chosen])) if b is not None else value)
    return [round(float(v), 4) for v in np.percentile(values, [2.5, 97.5])]


def gates(candidate, baseline, unseen, gain):
    """Each limit with the measured value. A missing value never passes."""
    def at_least(value, limit): return {"value": value, "limit": limit, "passed": value is not None and value >= limit}
    def at_most(value, limit): return {"value": value, "limit": limit, "passed": value is not None and value <= limit}
    difference = None if candidate["visibleRecall"] is None or baseline is None or baseline["visibleRecall"] is None \
        else round(candidate["visibleRecall"] - baseline["visibleRecall"], 4)
    result = {
        "testGames": at_least(candidate["games"], LIMITS["minimumTestGames"]),
        "visibleRecall": at_least(candidate["visibleRecall"], LIMITS["visibleRecall"]),
        "unseenSkinRecall": at_least(unseen["visibleRecall"] if unseen else None, LIMITS["unseenSkinRecall"]),
        "recallGainOverHeuristics": at_least(difference, LIMITS["recallGainOverHeuristics"]),
        "gainIsNotChance": {"value": gain[0] if gain else None, "limit": "above 0", "passed": bool(gain) and gain[0] > 0},
        "falseBallsPerThousandEmptyFrames": at_most(candidate["falseBallsPerThousandEmptyFrames"], LIMITS["falseBallsPerThousandEmptyFrames"]),
        "medianCenterErrorDiameters": at_most(candidate["medianCenterErrorDiameters"], LIMITS["medianCenterErrorDiameters"]),
    }
    return result
