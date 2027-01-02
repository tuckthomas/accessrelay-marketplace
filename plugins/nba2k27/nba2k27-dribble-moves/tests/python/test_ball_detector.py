"""Run from the plugin folder: python -m unittest discover -s tests/python -p "test_*.py"
Needs numpy, torch, onnx and onnxruntime. Uses the processor only."""
import importlib.util
import json
import math
import sys
import tempfile
import unittest
from argparse import Namespace
from pathlib import Path
from unittest import mock

import numpy as np
import torch

TRAINING = Path(__file__).resolve().parents[2] / "training"
sys.path.insert(0, str(TRAINING))
import ball_data as data
import ball_metrics as metrics
from ball_augment import augment
from ball_model import BallNet, Exported, ResNet18BallNet, boxes_from, build_model, detections, loss_for, make_grid, targets_for


def script(name):
    spec = importlib.util.spec_from_file_location(name.replace("-", "_"), TRAINING / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


audit_tool, train_tool, evaluate_tool, label_tool, collect_tool, backfill_tool = map(script, (
    "Audit-BallDataset", "Train-BallDetector", "Evaluate-BallDetector", "Label-Ball", "Collect-BallFrames", "Backfill-EarlierBalls"))


def session(root, name, split, game=None, skin="orange", mode="park", count=4, seed=0, review="person", frames=3, empty=0):
    """A small session of flat pictures with one round ball each."""
    random = np.random.default_rng(seed + sum(name.encode()))
    folder = Path(root) / name
    folder.mkdir(parents=True)
    pictures, items = [], []
    for i in range(count):
        picture = np.full((frames, 360, 640, 3), random.integers(40, 90), np.uint8)
        picture += random.integers(0, 12, picture.shape, dtype=np.uint8)
        x, y, r = random.integers(40, 600), random.integers(40, 320), 8
        blank = i < empty
        if not blank:
            yy, xx = np.mgrid[:360, :640]
            picture[:, (xx + .5 - x) ** 2 + (yy + .5 - y) ** 2 <= r * r] = (230, 120, 40)
        pictures.append(picture)
        items.append({"i": i * 24, "state": "none" if blank else "visible", "balls": [] if blank else [[(x - r) / 640, (y - r) / 360, 2 * r / 640, 2 * r / 360]],
                      "rim": None, "rimChecked": True, "hand": None, "review": review})
    pictures = np.stack(pictures)
    np.savez(folder / "frames.npz", index=np.array([i["i"] for i in items]), frames=pictures)
    data.write_json(folder / "session.json", {
        "schemaVersion": 1, "sessionId": name, "gameId": game or name, "mode": mode, "court": "c", "ballSkin": skin, "camera": "2K",
        "source": {"name": name, "width": 2560, "height": 1440, "fromSeconds": 0, "seconds": 3, "rate": 30},
        "imageSha256": {str(i["i"]): data.sha256(p[-1].tobytes()) for i, p in zip(items, pictures)}})
    data.write_json(folder / "labels.json", {"schemaVersion": 1, "split": split, "frames": items})
    return folder


class DataTests(unittest.TestCase):
    def test_scaling_matches_studio(self):
        self.assertEqual(data.fit(2560, 1440), (640, 360))
        self.assertEqual(data.fit(1920, 1200), (614, 384))
        image = np.arange(2560 * 1440, dtype=np.int64).reshape(1440, 2560)
        small = data.shrink(image)
        # Studio reads the pixel under the center of each model pixel.
        self.assertEqual(small[0, 0], image[2, 2])
        self.assertEqual(small[359, 639], image[1438, 2558])

    def test_canvas_keeps_order_and_padding(self):
        clip = np.stack([np.full((360, 640, 3), v, np.uint8) for v in (10, 20, 30)])
        x = data.canvas(clip)
        self.assertEqual(x.shape, (9, 384, 640))
        self.assertAlmostEqual(float(x[0, 0, 0]), 10 / 255, 5)
        self.assertAlmostEqual(float(x[8, 0, 0]), 30 / 255, 5)
        self.assertAlmostEqual(float(x[8, 383, 0]), 114 / 255, 5)

    def test_label_rules(self):
        with tempfile.TemporaryDirectory() as root:
            folder = session(root, "a", "train")
            info, labels = data.read_json(folder / "session.json"), data.read_json(folder / "labels.json")
            data.check_session(info, labels)
            for change in ({"state": "none"}, {"balls": []}, {"balls": [[.99, .5, .1, .1]]}, {"review": "me"}, {"hand": "both"}):
                broken = json.loads(json.dumps(labels))
                broken["frames"][0].update(change)
                with self.assertRaises(ValueError, msg=str(change)):
                    data.check_session(info, broken)

    def test_labels_are_saved_as_reviewed_by_a_person(self):
        with tempfile.TemporaryDirectory() as root:
            folder = session(Path(root) / "sessions", "a", "train", review="none")
            labels = label_tool.Labels(root)
            labels.save("a", {"i": 24, "state": "hidden", "balls": [], "rim": None, "hand": None})
            saved = data.Session(folder).items
            self.assertEqual([i["review"] for i in saved], ["none", "person", "none", "none"])
            with self.assertRaises(ValueError):
                labels.save("a", {"i": 24, "state": "visible", "balls": [], "rim": None, "hand": None})
            self.assertEqual(data.Session(folder).items[1]["state"], "hidden")

    def test_moving_a_ball_drops_where_it_was_before(self):
        with tempfile.TemporaryDirectory() as root:
            folder = session(Path(root) / "sessions", "a", "train")
            labels = data.read_json(folder / "labels.json")
            item = labels["frames"][1]
            item["earlierBalls"] = [[item["balls"][0]], [item["balls"][0]]]
            data.write_json(folder / "labels.json", labels)
            tool = label_tool.Labels(root)
            same = {k: item[k] for k in ("i", "state", "balls", "rim", "hand")}
            tool.save("a", same)
            self.assertIn("earlierBalls", data.Session(folder).items[1])
            left, top, wide, high = item["balls"][0]
            tool.save("a", {**same, "balls": [[left + .05, top, wide, high]]})
            self.assertNotIn("earlierBalls", data.Session(folder).items[1])

    def test_dataset_studio_offers_every_state_the_trainer_knows(self):
        schema = data.read_json(TRAINING.parent / "dataset-schema.json")
        self.assertEqual([s["id"] for s in schema["frameStates"]], list(data.STATES))

    def test_first_guess_is_a_valid_box(self):
        for x, y in ((0, 0), (1, 1), (.5, .5)):
            boxes, _ = collect_tool.guess({"ball": [x, y], "people": [{"box": [.4, .4, .1, .3], "hand": -1}]})
            self.assertTrue(data.valid_box(boxes[0]), (x, y, boxes))


class AuditTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name)
        self.addCleanup(self.temporary.cleanup)
        self.train = session(self.root / "sessions", "a", "train", empty=1)
        self.validation = session(self.root / "sessions", "b", "validation", empty=1)
        self.test = session(self.root / "test", "c", "test", skin="black", empty=1)

    def report(self):
        return audit_tool.audit([data.Session(f) for f in (self.train, self.validation, self.test)], whole=True)

    def test_good_dataset(self):
        report = self.report()
        self.assertTrue(report["passed"], report["problems"])
        self.assertEqual(report["unseenTestSkins"], ["black"])

    def change(self, folder, name, value):
        info = data.read_json(folder / "session.json")
        info[name] = value
        data.write_json(folder / "session.json", info)

    def test_game_in_two_splits(self):
        self.change(self.test, "gameId", "a")
        self.assertIn("Game a is in", " ".join(self.report()["problems"]))

    def test_no_unseen_skin(self):
        self.change(self.test, "ballSkin", "orange")
        self.assertIn("no ball skin", " ".join(self.report()["problems"]))

    def test_same_picture_in_two_splits(self):
        with np.load(self.train / "frames.npz") as f:
            index, frames = f["index"], f["frames"]
        np.savez(self.test / "frames.npz", index=index, frames=frames)
        self.change(self.test, "imageSha256", data.read_json(self.train / "session.json")["imageSha256"])
        self.assertIn("identical pictures", " ".join(self.report()["problems"]))

    def test_changed_picture(self):
        with np.load(self.train / "frames.npz") as f:
            index, frames = f["index"], f["frames"].copy()
        frames[0, -1, 0, 0] ^= 1
        np.savez(self.train / "frames.npz", index=index, frames=frames)
        with self.assertRaises(ValueError):
            self.report()

    def test_upload_form_refuses_held_out_games(self):
        held = {"games": ["a"], "imageSha256": []}
        report = audit_tool.audit([data.Session(self.train), data.Session(self.validation)], held_out=held)
        self.assertFalse(report["passed"])
        held = {"games": [], "imageSha256": list(data.read_json(self.train / "session.json")["imageSha256"].values())}
        self.assertFalse(audit_tool.audit([data.Session(self.train), data.Session(self.validation)], held_out=held)["passed"])

    def test_first_guesses_do_not_pass(self):
        labels = data.read_json(self.train / "labels.json")
        labels["frames"][0]["review"] = "none"
        data.write_json(self.train / "labels.json", labels)
        self.assertIn("nobody reviewed", " ".join(self.report()["problems"]))


class AugmentTests(unittest.TestCase):
    def clip(self, frames=3):
        x = torch.full((frames, 3, 384, 640), .3)
        yy, xx = torch.meshgrid(torch.arange(384), torch.arange(640), indexing="ij")
        x[:, :, (xx + .5 - 300) ** 2 + (yy + .5 - 200) ** 2 <= 64] = torch.tensor([.9, .5, .2])[None, :, None]
        return x

    def test_boxes_follow_the_ball(self):
        for seed in range(40):
            generator = torch.Generator().manual_seed(seed)
            box = [292., 192., 308., 208.]
            out, targets = augment(self.clip(1), {"ball": [[box]], "rim": [], "ignore": []}, generator, (640, 360), local=False)
            new = targets["ball"][0][0]
            if new is None:
                continue
            x, y = int((new[0] + new[2]) / 2), int((new[1] + new[3]) / 2)
            corner = out[0, :, max(0, int(new[1]) - 6), min(639, max(0, int(new[0]) - 6))]
            self.assertGreater(float((out[0, :, y, x] - corner).abs().sum()), .02, seed)

    def test_a_clip_is_changed_the_same_way(self):
        box = [292., 192., 308., 208.]
        for seed in range(20):
            out, _ = augment(self.clip(), {"ball": [[box] * 3], "rim": [], "ignore": []}, torch.Generator().manual_seed(seed), (640, 360))
            self.assertLess(float((out - out[:1]).abs().max()), 1e-5, seed)

    def test_ball_is_not_recolored_when_an_earlier_box_is_unknown(self):
        box = [292., 192., 308., 208.]
        for seed in range(20):
            out, _ = augment(self.clip(), {"ball": [[None, None, box]], "rim": [], "ignore": []}, torch.Generator().manual_seed(seed), (640, 360))
            self.assertLess(float((out - out[:1]).abs().max()), 1e-5, seed)

    def test_new_skins_leave_the_picture_outside_the_ball(self):
        from ball_augment import _skin
        clip = torch.rand(1, 3, 384, 640)
        for seed in range(12):
            out = _skin(clip, [[292., 192., 308., 208.]], torch.Generator().manual_seed(seed))
            self.assertTrue(torch.equal(out[:, :, :170], clip[:, :, :170]) and torch.isfinite(out).all())
            self.assertGreater(float((out - clip).abs().max()), .05)

    def test_extra_balls_are_labeled_and_leave_the_real_ball_visible(self):
        from ball_augment import add_balls
        clip, real, seen = self.clip(), [292., 192., 308., 208.], 0
        donor = torch.zeros(3, 12, 12); donor[0] = 1
        for seed in range(40):
            generator = torch.Generator().manual_seed(seed)
            out, targets = add_balls(clip, {"ball": [[None, None, real]], "rim": [], "ignore": []}, generator, (640, 360), 3, [donor])
            self.assertEqual(targets["ball"][0], [None, None, real])
            self.assertLessEqual(len(targets["ball"]), 4)
            self.assertTrue(torch.equal(out[-1, :, 192:208, 292:308], clip[-1, :, 192:208, 292:308]), seed)
            for track in targets["ball"][1:]:
                self.assertEqual(len(track), 3)
                x, y = int((track[-1][0] + track[-1][2]) / 2), int((track[-1][1] + track[-1][3]) / 2)
                self.assertTrue(0 <= x < 640 and 0 <= y < 360)
                around = out[-1, :, max(0, y - 1):y + 2, max(0, x - 1):x + 2] - .3
                self.assertGreater(float(around.abs().max()), .02, seed)
                seen += 1
            changed = ((out[-1] - clip[-1]).abs().sum(0) > 1e-4).nonzero()
            for yy, xx in changed.tolist():
                self.assertTrue(any(b[-1][0] - 2 <= xx <= b[-1][2] + 2 and b[-1][1] - 2 <= yy <= b[-1][3] + 2 for b in targets["ball"][1:]), seed)
        self.assertGreater(seen, 30)


class ModelTests(unittest.TestCase):
    def test_perfect_answers_decode_to_the_labels(self):
        sample = {"ball": [[101., 57., 109., 65.]], "rim": [[300., 80., 318., 88.]], "ignore": [], "skip": []}
        heat, _, goal, near = targets_for([sample], torch.device("cpu"))
        output = torch.cat((goal, heat), 1).flatten(2).numpy()
        found = detections(output, .5, (640, 360))
        self.assertEqual((len(found["ball"]), len(found["rim"])), (1, 1))
        np.testing.assert_allclose(found["ball"][0][1], [101 / 640, 57 / 360, 8 / 640, 8 / 360], atol=1e-6)

    def test_box_decoding(self):
        inverse = lambda v: math.log(math.exp(v / 4) - 1)
        raw = torch.tensor([inverse(v) for v in (3., 5., 7., 9.)])[None, :, None, None].expand(1, 4, 96, 160)
        box = boxes_from(raw, make_grid(96, 160))[0, :, 10, 20]
        torch.testing.assert_close(box, torch.tensor([82 + 2., 42 + 2., 10., 14.]))

    def test_unknown_areas_have_no_loss(self):
        score, box = torch.zeros(1, 2, 96, 160, requires_grad=True), torch.zeros(1, 4, 96, 160)
        targets = targets_for([{"ball": [], "rim": [], "ignore": [[0., 0., 640., 384.]], "skip": []}], torch.device("cpu"))
        self.assertEqual(float(loss_for(score, box, targets)[0].detach()), 0)
        targets = targets_for([{"ball": [], "rim": [], "ignore": [], "skip": ["ball"]}], torch.device("cpu"))
        loss_for(score, box, targets)[0].backward()
        self.assertEqual(float(score.grad[0, 0].abs().sum()), 0)
        self.assertGreater(float(score.grad[0, 1].abs().sum()), 0)

    def test_export_shape_and_one_cell_per_peak(self):
        torch.manual_seed(1)
        output = Exported(BallNet(width=8).eval())(torch.rand(1, 3, 384, 640))
        self.assertEqual(tuple(output.shape), (1, 6, 15360))
        scores = output[0, 4].reshape(96, 160)
        peak = torch.nn.functional.max_pool2d(scores[None, None], 3, 1, 1)[0, 0]
        self.assertTrue(((scores == 0) | (scores == peak)).all())


class MetricTests(unittest.TestCase):
    def test_match_rule(self):
        ball = [.5, .5, 16 / 640, 16 / 360]
        def shifted(x): return [(.9, [ball[0] + x / 640, *ball[1:]])]
        self.assertEqual(len(metrics.match([ball], shifted(7.9), (640, 360))), 1)
        self.assertEqual(len(metrics.match([ball], shifted(8.1), (640, 360))), 0)

    def test_missing_values_stay_missing_and_never_pass(self):
        empty = metrics.summarize([])
        self.assertIsNone(empty["visibleRecall"])
        self.assertIsNone(empty["falseBallsPerThousandEmptyFrames"])
        self.assertFalse(any(g["passed"] for name, g in metrics.gates(empty, None, None, None).items()))


class CheckpointTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        root = Path(temporary.name)
        self.path = root / "cache" / "run.pt"
        self.args = Namespace(train=[session(root, "a", "train", frames=1, count=2)],
                              validation=[session(root, "b", "validation", frames=1, count=1)],
                              epochs=3, repeat=1, batch=2, rate=.002, width=4, frames=1, check=2, seed=13,
                              backbone="ballnet", no_pretrained=False,
                              extra_balls=0, person_only=False, no_local=False, checkpoint=None, resume=None)
        self.device = torch.device("cpu")

    def test_interrupted_run_preserves_optimizer_sampler_and_best_epoch(self):
        baseline, best, history, *_ = train_tool.train(self.args, self.device)
        self.args.checkpoint = self.path
        original = train_tool.save_checkpoint
        def save_then_interrupt(*args):
            original(*args)
            raise InterruptedError()
        with mock.patch.object(train_tool, "save_checkpoint", side_effect=save_then_interrupt):
            # Interrupt once before validation and once after validating an epoch.
            for completed in (1, 2):
                with self.assertRaises(InterruptedError):
                    train_tool.train(self.args, self.device)
                state = torch.load(self.path, map_location="cpu", weights_only=True)
                self.assertEqual(state["epoch"], completed)
                self.assertEqual(bool(state["best"]), completed == 2)
                self.args.resume = self.path
        for _ in range(2):  # A completed checkpoint can also retry export without repeating training.
            resumed, result, audit, *_ = train_tool.train(self.args, self.device)
            self.assertEqual((result, audit), (best, history))
            for key, value in baseline.state_dict().items():
                self.assertTrue(torch.equal(value, resumed.state_dict()[key]), key)
        self.args.seed += 1
        with self.assertRaisesRegex(ValueError, "does not match"):
            train_tool.train(self.args, self.device)
        self.args.seed -= 1
        labels = self.args.train[0] / "labels.json"
        labels.write_bytes(labels.read_bytes() + b" ")
        with self.assertRaisesRegex(ValueError, "does not match"):
            train_tool.train(self.args, self.device)

    def test_partial_write_keeps_previous_checkpoint(self):
        self.path.parent.mkdir()
        self.path.write_bytes(b"previous")
        self.args.checkpoint = self.path
        with mock.patch.object(torch, "save", side_effect=OSError("simulated disk failure")):
            with self.assertRaisesRegex(OSError, "disk failure"):
                train_tool.train(self.args, self.device)
        self.assertEqual(self.path.read_bytes(), b"previous")
        self.assertEqual(list(self.path.parent.iterdir()), [self.path])


class EndToEndTests(unittest.TestCase):
    def test_train_export_and_score(self):
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            folders = {name: session(root / ("test" if split == "test" else "sessions"), name, split, skin=skin, count=6, empty=2)
                       for name, split, skin in (("a", "train", "orange"), ("b", "validation", "orange"), ("c", "test", "black"), ("d", "test", "orange"))}
            sys.argv = ["train", "--train", str(folders["a"]), "--validation", str(folders["b"]), "--out", str(root / "out"),
                        "--epochs", "1", "--width", "8", "--batch", "3", "--extra-balls", "2", "--cpu"]
            train_tool.main()
            manifest, run = data.read_json(root / "out/manifest.json"), data.read_json(root / "out/training-run.json")
            for part in ("fp16", "fp32"):
                content = (root / "out" / manifest[part]["file"]).read_bytes()
                self.assertEqual((len(content), data.sha256(content)), (manifest[part]["bytes"], manifest[part]["sha256"]))
                self.assertTrue(run["parity"][part]["passed"])
            self.assertFalse(run["promotionApproved"])
            (root / "logs").mkdir()
            for name in "cd":
                lines = [{"i": i["i"], "ball": None, "people": []} for i in data.Session(folders[name]).items]
                (root / "logs" / f"{name}.jsonl").write_text("\n".join(map(json.dumps, lines)))
            sys.argv = ["evaluate", "--candidate", str(root / "out"), "--data", str(root), "--logs", str(root / "logs"), "--out", str(root / "score")]
            evaluate_tool.main()
            report = data.read_json(root / "score/evaluation.json")
            self.assertEqual(report["unseenSkins"], ["black"])
            self.assertEqual(report["colorSearch"]["visibleRecall"], 0)
            self.assertFalse(report["passed"])
            sys.argv = ["train", "--train", str(folders["c"]), "--validation", str(folders["b"]), "--out", str(root / "x"), "--cpu"]
            with self.assertRaises(ValueError):
                train_tool.main()

    def test_resnet18_shapes_and_3f_export_parity(self):
        for frames in (1, 3):
            net = build_model("resnet18", frames=frames, width=64, pretrained=False).eval()
            out = Exported(net)(torch.rand(1, 3 * frames, 384, 640))
            self.assertEqual(tuple(out.shape), (1, 6, 15360))
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            train_dir = session(root / "sessions", "a", "train", count=2, empty=0, frames=3)
            val_dir = session(root / "sessions", "b", "validation", count=2, empty=1, frames=3)
            sys.argv = ["train", "--train", str(train_dir), "--validation", str(val_dir), "--out", str(root / "out"),
                        "--backbone", "resnet18", "--no-pretrained", "--frames", "3", "--width", "64",
                        "--epochs", "1", "--batch", "2", "--cpu"]
            train_tool.main()
            manifest, run = data.read_json(root / "out/manifest.json"), data.read_json(root / "out/training-run.json")
            self.assertEqual(run["architecture"]["name"], "ResNet18FPN")
            self.assertEqual(run["architecture"]["backbone"], "resnet18")
            self.assertFalse(run["architecture"]["pretrained"])
            self.assertEqual(manifest["input"]["frames"], 3)
            for part in ("fp16", "fp32"):
                self.assertTrue(run["parity"][part]["passed"])
            # Also verify Collect-BallFrames --detector loads this candidate cleanly and returns valid boxes.
            detect = collect_tool.load_detector(root / "out", threshold_override=0.01)
            clip = data.Session(val_dir).frames()[0]
            boxes = detect(list(clip))
            self.assertTrue(all(data.valid_box(b) for b in boxes))

    def test_backfill_earlier_balls_tracks_moving_ball_and_enables_local_aug(self):
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            folder = root / "move"
            folder.mkdir()
            yy, xx = np.mgrid[:360, :640]
            frames = []
            rng = np.random.default_rng(5)
            bg = rng.integers(30, 60, (360, 640, 3), dtype=np.uint8)
            for cx, cy in ((200, 180), (210, 182), (220, 184)):
                img = bg.copy()
                r = 10
                mask = (xx - cx) ** 2 + (yy - cy) ** 2 <= r * r
                img[mask] = (235, 110, 30)
                stripe = mask & (np.abs(yy - cy) <= 2)
                img[stripe] = (30, 30, 30)
                frames.append(img)
            clip = np.stack(frames)[None]
            cur_box = [(220 - 10) / 640, (184 - 10) / 360, 20 / 640, 20 / 360]
            np.savez(folder / "frames.npz", index=np.array([0]), frames=clip)
            data.write_json(folder / "session.json", {
                "schemaVersion": 1, "sessionId": "move", "gameId": "move", "mode": "park", "court": "c", "ballSkin": "orange", "camera": "2K",
                "source": {"name": "move", "width": 2560, "height": 1440, "fromSeconds": 0, "seconds": 1, "rate": 30},
                "imageSha256": {"0": data.sha256(clip[0, -1].tobytes())}})
            data.write_json(folder / "labels.json", {
                "schemaVersion": 1, "split": "train",
                "frames": [{"i": 0, "state": "visible", "balls": [cur_box], "rim": None, "rimChecked": True, "hand": None, "review": "person"}]})
            tracked, total, updated = backfill_tool.backfill_session(data.Session(folder))
            self.assertEqual((tracked, total, updated), (1, 1, 1))
            saved = data.Session(folder).items[0]
            self.assertEqual(len(saved["earlierBalls"]), 2)
            self.assertAlmostEqual(saved["earlierBalls"][0][0][0], (200 - 10) / 640, delta=0.01)
            self.assertAlmostEqual(saved["earlierBalls"][1][0][0], (210 - 10) / 640, delta=0.01)


if __name__ == "__main__":
    unittest.main()
