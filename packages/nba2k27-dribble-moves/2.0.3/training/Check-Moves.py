"""Check the move library embedded in this package. No model training is used."""
import json
from pathlib import Path

if __name__ == "__main__":
    module = (Path(__file__).resolve().parents[1] / "ui/dribbleScripts.js").read_text(encoding="utf8")
    moves, _ = json.JSONDecoder().raw_decode(module.split("export const moves = ", 1)[1])
    if not moves or len({move["id"] for move in moves}) != len(moves) or not all(move["source"].strip() for move in moves):
        raise SystemExit("Missing or duplicate moves.")
    print(f"Checked {len(moves)} moves. Dribble Moves uses controller scripts and does not train a model.")
