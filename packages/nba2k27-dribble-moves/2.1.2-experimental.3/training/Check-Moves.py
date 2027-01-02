"""Check the script libraries embedded in this package. No model training is used."""
import json
from pathlib import Path

if __name__ == "__main__":
    base = Path(__file__).resolve().parents[1]
    for name in ("dribbleScripts.js", "quickStopScripts.js"):
        module = next((path for path in (base / "ui" / name, base / "dist/ui" / name) if path.is_file()), None)
        if module is None:
            raise SystemExit(f"Missing {name}.")
        moves, _ = json.JSONDecoder().raw_decode(module.read_text(encoding="utf8").split("export const moves = ", 1)[1])
        if not moves or len({move["id"] for move in moves}) != len(moves) or not all(move["source"].strip() for move in moves):
            raise SystemExit(f"Missing or duplicate scripts in {name}.")
        print(f"Checked {len(moves)} scripts in {name}. Dribble Moves uses controller scripts and does not train a model.")
