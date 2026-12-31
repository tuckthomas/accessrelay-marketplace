"""Unit tests for the single-session restricted active-ball scorer."""
import importlib.util
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np

PLUGIN_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(PLUGIN_ROOT / "training"))
import ball_data as data

spec = importlib.util.spec_from_file_location("score_active_ball", PLUGIN_ROOT / "tools" / "score_active_ball.py")
scorer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(scorer)


def make_session(root, *, court="open-run-athletics", mode="open-run", split="validation",
                 review="assistant", state="visible", balls=None, tamper_hash=False):
    folder = Path(root) / "open-run-test"
    folder.mkdir(parents=True, exist_ok=True)
    frames = np.zeros((1, 3, 360, 640, 3), dtype=np.uint8)
    frames[0, 2, 10, 10] = (200, 100, 50)
    np.savez(folder / "frames.npz", index=np.array([30]), frames=frames)
    digest = "0" * 64 if tamper_hash else data.sha256(frames[0, -1].tobytes())
    data.write_json(folder / "session.json", {
        "schemaVersion": 1,
        "sessionId": "open-run-test",
        "gameId": "game-test",
        "mode": mode,
        "court": court,
        "ballSkin": "classic-orange",
        "camera": "2K",
        "source": {"name": "game-test", "width": 2560, "height": 1440, "fromSeconds": 1656.0, "seconds": 2.0, "rate": 30},
        "imageSha256": {"30": digest},
    })
    if balls is None:
        balls = [[0.5, 0.5, 0.02, 0.03]] if state in ("visible", "occluded") else []
    data.write_json(folder / "labels.json", {
        "schemaVersion": 1,
        "split": split,
        "frames": [{"i": 30, "state": state, "balls": balls, "rim": None, "rimChecked": False, "hand": None, "review": review}],
    })
    return folder


class ScoreActiveBallTests(unittest.TestCase):
    def test_wrong_court_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_session(tmp, court="mycourt")
            with self.assertRaisesRegex(ValueError, "court"):
                scorer.validate_session(folder, expected_court="open-run-athletics")

    def test_unreviewed_labels_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_session(tmp, review="none", state="hidden", balls=[])
            with self.assertRaisesRegex(ValueError, "zero reviewed"):
                scorer.validate_session(folder, expected_court="open-run-athletics")

    def test_image_hash_mismatch_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_session(tmp, tamper_hash=True)
            with self.assertRaisesRegex(ValueError, "hash mismatch"):
                scorer.validate_session(folder, expected_court="open-run-athletics")

    def test_missing_prediction_cache_key_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_session(tmp)
            session, _, _ = scorer.validate_session(folder, expected_court="open-run-athletics")
            with self.assertRaisesRegex(ValueError, "missing keys"):
                scorer.validate_predictions_cache(session, {})

    def test_stationary_graphic_rejected_by_motion_support(self):
        size = (640, 360)
        box = [0.50, 0.50, 0.02, 0.03]
        clip = [[[0.25, box]], [[0.25, box]], [[0.25, box]]]
        self.assertEqual(scorer.motion_support(clip[-1][0], clip[:2], size), 0.0)
        self.assertEqual(scorer.select(clip, size, 0.45, temporal=True), [])

    def test_hidden_ball_excluded_and_empty_denominators_are_none(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_session(tmp, state="hidden", balls=[])
            session, _, _ = scorer.validate_session(folder, expected_court="open-run-athletics")
            clip = [[], [], [[0.80, [0.50, 0.50, 0.02, 0.03]]]]
            result = scorer.score_samples(session, session.items, [clip], [(640, 360)], 0.45, False)
            self.assertEqual(result["activeBall"]["visible"], {
                "detected": {"hits": 0, "total": 0, "recall": None},
                "selected": {"hits": 0, "total": 0, "recall": None},
            })
            self.assertEqual(result["activeBall"]["occluded"], {
                "detected": {"hits": 0, "total": 0, "recall": None},
                "selected": {"hits": 0, "total": 0, "recall": None},
            })
            self.assertEqual(result["hidden"], {"frames": 1, "framesWithPredictions": 1, "totalPredictions": 1})
            self.assertEqual(len(result["falseSelections"]), 1)
            self.assertEqual(result["falseSelections"][0]["reason"], "prediction_during_hidden_frame")

    def test_load_candidate_manifest_allows_1_and_3_frames_only(self):
        for frames, should_pass in ((1, True), (3, True), (2, False), (4, False)):
            with tempfile.TemporaryDirectory() as tmp:
                cand = Path(tmp)
                weights = b"FAKE_ONNX"
                model_path = cand / "objects-fp32.onnx"
                model_path.write_bytes(weights)
                data.write_json(cand / "manifest.json", {
                    "input": {"frames": frames},
                    "fp32": {"file": "objects-fp32.onnx", "sha256": data.sha256(weights)},
                })
                if should_pass:
                    manifest, _, _ = scorer.load_candidate_manifest(cand, "fp32")
                    self.assertEqual(manifest["input"]["frames"], frames)
                else:
                    with self.assertRaisesRegex(ValueError, "one-picture or three-picture"):
                        scorer.load_candidate_manifest(cand, "fp32")


if __name__ == "__main__":
    unittest.main()
