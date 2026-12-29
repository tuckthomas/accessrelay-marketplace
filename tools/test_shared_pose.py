"""Local builds and release packages must use the same pinned body model."""
import hashlib
import json
import tempfile
import unittest
from pathlib import Path

from shared_pose import model_path, pose_asset, stage_pose


class SharedPoseTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.library = self.root / 'installed'
        self.content = b'pose fixture'
        self.pin = self.root / 'shared/vision/pose.json'
        self.pin.parent.mkdir(parents=True)
        self.pin.write_text(json.dumps(dict(inputSize=416, keypoints=17, bytes=len(self.content),
                                            sha256=hashlib.sha256(self.content).hexdigest())))
        self.source = model_path(self.root / 'packages', pose_asset(self.root))
        self.source.parent.mkdir(parents=True)
        self.source.write_bytes(self.content)

    def test_reuse_and_repair(self):
        descriptor = stage_pose(self.root, self.library)
        path = model_path(self.library, descriptor)
        original = path.stat()
        self.assertEqual(stage_pose(self.root, self.library), descriptor)
        self.assertEqual([path], list(self.library.rglob('pose.onnx')))
        self.assertEqual(path.stat().st_mtime_ns, original.st_mtime_ns)
        path.write_bytes(b'wrong digest')
        stage_pose(self.root, self.library)
        self.assertEqual(path.read_bytes(), self.content)
        self.assertEqual(list(path.parent.glob('*.tmp')), [])

    def test_bad_source_cannot_overwrite_the_working_model(self):
        path = model_path(self.library, stage_pose(self.root, self.library))
        self.source.write_bytes(b'invalid file')
        with self.assertRaisesRegex(ValueError, 'changed shared pose'):
            stage_pose(self.root, self.library)
        self.assertEqual(path.read_bytes(), self.content)

    def test_pin_must_match_the_decoder(self):
        spec = json.loads(self.pin.read_bytes())
        for key, value in [('keypoints', 21), ('inputSize', 640), ('sha256', '../escape'), ('bytes', 0)]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.pin.write_text(json.dumps({**spec, key: value}))
                stage_pose(self.root, self.library)
        self.assertFalse(self.library.exists())
