"""Check the quick-stop script library embedded in this package. No model training is used."""
import json
from pathlib import Path

if __name__ == "__main__":
    base = Path(__file__).resolve().parents[1]
    candidates = [base / "ui/quickStopScripts.js", base / "dist/ui/quickStopScripts.js"]
    target = next((path for path in candidates if path.is_file()), None)
    if target is None:
        raise SystemExit("Missing quickStopScripts.js.")
    module = target.read_text(encoding="utf8")
    moves, _ = json.JSONDecoder().raw_decode(module.split("export const moves = ", 1)[1])
    if not moves or len({move["id"] for move in moves}) != len(moves) or not all(move["source"].strip() for move in moves):
        raise SystemExit("Missing or duplicate quick-stop scripts.")
    print(f"Checked {len(moves)} quick-stop scripts. Insta-Stop / Quick Stop uses controller scripts and does not train a model.")
