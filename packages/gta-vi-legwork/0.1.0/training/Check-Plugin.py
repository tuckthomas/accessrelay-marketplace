"""Check the packaged pose model used for leg tracking."""
from hashlib import file_digest
from pathlib import Path


def main() -> int:
    model = Path(__file__).resolve().parents[1] / "capture-models" / "pose.onnx"
    with model.open("rb") as source:
        digest = file_digest(source, "sha256").hexdigest()
    if digest != "20aad6e2e42359cac1c5b4a0b2da00e29bfe91a72a782fdcf287d273a04c1b24":
        raise ValueError("Legwork requires Studio's 17-keypoint pose model.")
    print("Legwork pose model verified. No training required.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
