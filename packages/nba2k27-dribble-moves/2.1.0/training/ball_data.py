"""The ball detector's dataset format, picture scaling and match rule. Shared by every script in this folder.

A session folder holds one excerpt of one game:
  session.json   where the pictures come from: game, mode, court, ball skin, camera
  labels.json    split and one entry per sample
  frames.npz     the pictures at model size, oldest to newest per sample, RGB
Boxes are [left, top, width, height] from 0 to 1 in the full game picture.
"""
import hashlib
import json
from pathlib import Path

import numpy as np

CLASSES = ("ball", "rim")
WIDTH, HEIGHT, PADDING = 640, 384, 114  # 384 is the smallest multiple of 32 that holds a 16:9 picture.
RATE = 30  # Pictures per second. BallLog.cs reads the same grid, so index i is the same picture in both.
SPLITS = ("train", "validation", "test")
STATES = ("visible", "occluded", "hidden", "none")  # hidden: in play but not to be seen. none: no ball in the picture.
REVIEWS = ("person", "assistant", "none")
HANDS = (None, "left", "right", "neither")


def fit(width, height, model_width=WIDTH, model_height=HEIGHT):
    """The content size Studio uses. The picture starts at the top left and padding fills the rest."""
    scale = min(model_width / width, model_height / height)
    return max(1, min(model_width, round(width * scale))), max(1, min(model_height, round(height * scale)))


def shrink(image, model_width=WIDTH, model_height=HEIGHT):
    """Nearest-pixel sampling, exactly as Studio's capture copy. Another scaler changes how a small ball looks."""
    height, width = image.shape[:2]
    w, h = fit(width, height, model_width, model_height)
    columns = np.clip(((np.arange(w) + .5) * width / w).astype(int), 0, width - 1)
    rows = np.clip(((np.arange(h) + .5) * height / h).astype(int), 0, height - 1)
    return image[rows[:, None], columns]


def canvas(frames, model_width=WIDTH, model_height=HEIGHT):
    """[frames, h, w, 3] pictures to one [3 * frames, height, width] float input from 0 to 1."""
    frames = np.asarray(frames)
    out = np.full((len(frames), model_height, model_width, 3), PADDING, np.uint8)
    out[:, :frames.shape[1], :frames.shape[2]] = frames
    return out.transpose(0, 3, 1, 2).reshape(-1, model_height, model_width).astype(np.float32) / 255


def read_json(path):
    path = Path(path)
    if path.stat().st_size > 16 * 1024 ** 2:
        raise ValueError(f"{path.name} is larger than 16 MiB")
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path, value):
    path = Path(path)
    temporary = path.with_name(path.name + ".new")
    temporary.write_text(json.dumps(value, indent=1, ensure_ascii=False, allow_nan=False) + "\n", encoding="utf-8")
    temporary.replace(path)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def valid_box(box):
    return (isinstance(box, list) and len(box) == 4 and all(isinstance(v, (int, float)) and np.isfinite(v) for v in box)
            and box[2] > 0 and box[3] > 0 and box[0] >= -1e-6 and box[1] >= -1e-6 and box[0] + box[2] <= 1 + 1e-6 and box[1] + box[3] <= 1 + 1e-6)


def check_session(session, labels):
    """Every rule a session must meet before any script uses it. Raises ValueError with the first problem."""
    name = session.get("sessionId", "?")
    def need(ok, message):
        if not ok:
            raise ValueError(f"{name}: {message}")
    need(session.get("schemaVersion") == 1 and labels.get("schemaVersion") == 1, "unsupported schema version")
    for key in ("sessionId", "gameId", "mode", "court", "ballSkin", "camera"):
        need(isinstance(session.get(key), str) and 0 < len(session[key]) <= 80, f"missing {key}")
    source = session.get("source", {})
    need(source.get("rate") == RATE and source.get("width", 0) > 0 and source.get("height", 0) > 0 and source.get("name"), "missing source")
    need(labels.get("split") in SPLITS, "split must be train, validation or test")
    seen = set()
    for item in labels.get("frames", []):
        i = item.get("i")
        need(isinstance(i, int) and i >= 0 and i not in seen, f"sample {i} is repeated or invalid")
        seen.add(i)
        need(item.get("state") in STATES, f"sample {i} has no valid state")
        need(item.get("review") in REVIEWS, f"sample {i} does not say who reviewed it")
        need(item.get("hand") in HANDS, f"sample {i} has an unknown hand")
        balls = item.get("balls", [])
        need(all(valid_box(box) for box in balls + item.get("ignore", []) + [b for b in [item.get("rim")] if b]), f"sample {i} has an invalid box")
        # A box means the ball can be seen at least in part.
        need(bool(balls) == (item["state"] in ("visible", "occluded")), f"sample {i}: state {item['state']} does not fit {len(balls)} boxes")
    need(seen, "no samples")


class Session:
    def __init__(self, folder):
        self.folder = Path(folder)
        self.info, self.labels = read_json(self.folder / "session.json"), read_json(self.folder / "labels.json")
        check_session(self.info, self.labels)
        self.split, self.id, self.game = self.labels["split"], self.info["sessionId"], self.info["gameId"]
        self.items = self.labels["frames"]
        self.frames_path = self.folder / "frames.npz"

    def frames(self):
        """[samples, frames, h, w, 3] in the order of the labels."""
        with np.load(self.frames_path, allow_pickle=False) as data:
            index = {int(i): k for k, i in enumerate(data["index"])}
            missing = [item["i"] for item in self.items if item["i"] not in index]
            if missing:
                raise ValueError(f"{self.id}: no picture for sample {missing[0]}")
            return data["frames"][[index[item["i"]] for item in self.items]]


def find_sessions(folder, splits=SPLITS):
    folders = sorted(p.parent for p in Path(folder).rglob("labels.json") if (p.parent / "session.json").is_file())
    return [s for s in map(Session, folders) if s.split in splits]


def reviewed(session, minimum=("person", "assistant")):
    return [k for k, item in enumerate(session.items) if item["review"] in minimum]
