"""Verify this add-on's declared pose dependency without running training."""
from hashlib import file_digest
import json
from pathlib import Path
import re


def main() -> int:
    package = Path(__file__).resolve().parents[1]
    manifest = json.loads((package / "pack.json").read_bytes())
    pose, = (a for a in manifest["assets"] if a.get("shared") and a["path"] == "capture-models/pose.onnx")
    digest = pose["sha256"]
    if not re.fullmatch("[0-9a-f]{64}", digest):
        raise ValueError("Invalid shared pose model identifier.")
    library = package.parent
    if package.name == manifest["version"] and library.name == manifest["id"] and library.parent.name == "packages":
        library = library.parent
    model = library / ".shared/vision" / digest / "pose.onnx"
    with model.open("rb") as source:
        if model.stat().st_size != pose["bytes"] or file_digest(source, "sha256").hexdigest() != digest:
            raise ValueError("Shared pose model verification failed.")
    print(f"{manifest['name']} pose model verified. No training required.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
