"""Exercise the exact generated bootstrap offline with a synthetic executable and checkpoint."""
import hashlib
import json
import sys
import zipfile
from pathlib import Path
from unittest.mock import patch

root = Path(sys.argv[1])
namespace = {"__name__": "fixture"}
exec(compile(sys.stdin.buffer.read().decode("utf-8"), "bootstrap_runner.py", "exec"), namespace)
config = root / "config.json"
namespace["CONFIG_PATH"] = config
archive = root / "archive.zip"
trainer = """
import json, sys
from pathlib import Path
def arg(key):
    return Path(sys.argv[sys.argv.index(key)+1])
checkpoint = arg("--checkpoint")
assert checkpoint == arg("--resume")
assert checkpoint.read_bytes() == b"test-resume"
checkpoint.write_bytes(b"new-checkpoint")
print("CHECKPOINT 6", flush=True)
print("PROGRESS 10", flush=True)
(arg("--out") / "training-run.json").write_text(json.dumps({"epoch": 6}))
"""
with zipfile.ZipFile(archive, "w") as z:
    z.writestr("Train-BallDetector.py", trainer)
    for split in ("train", "validation"):
        z.writestr(f"dataset/{split}/labels.json", json.dumps({"split": split}))
        z.writestr(f"dataset/{split}/session.json", "{}")

parts = [root / "part-0", root / "part-1"]
parts[0].write_bytes(b"test-")
parts[1].write_bytes(b"resume")
cfg = {
    "recipeId": "ball-detector-train-v1",
    "remoteBase": str(root / "work"),
    "inputArchive": str(archive),
    "inputSha256": hashlib.sha256(archive.read_bytes()).hexdigest(),
    "keepInputs": True,
    "saveDriveCache": False,
    "outputArchive": str(root / "results.zip"),
    "entryScript": "Train-BallDetector.py",
    "requiresCuda": False,
    "checkpoint": str(root / "checkpoint"),
    "resumeParts": [str(p) for p in parts],
    "resumeSha256": hashlib.sha256(b"test-resume").hexdigest(),
    "parameters": {"epochs": "60"},
}
config.write_text(json.dumps(cfg))
# The synthetic script uses only Python's standard library. Suppress package installation.
with patch("importlib.util.find_spec", return_value=True):
    namespace["main"]()
assert archive.is_file()
assert json.loads((root / "checkpoint.json").read_text()) == {
    "Epoch": 6, "Bytes": 14, "Sha256": hashlib.sha256(b"new-checkpoint").hexdigest()
}
with zipfile.ZipFile(cfg["outputArchive"]) as z:
    assert set(z.namelist()) == {"training-run.json", "outputs-manifest.json"}
    assert json.loads(z.read("outputs-manifest.json"))["status"] == "ok"
cfg["inputSha256"] = "0" * 64
config.write_text(json.dumps(cfg))
try:
    namespace["main"]()
except RuntimeError as exc:
    assert str(exc) == "INPUT_ARCHIVE_SHA_MISMATCH"
else:
    raise AssertionError("Corrupt cache accepted by bootstrap")
print("PASS actual bootstrap checkpoint resume, export and digest rejection.")
