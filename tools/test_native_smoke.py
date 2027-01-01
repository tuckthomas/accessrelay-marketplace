"""Check native smoke inputs without loading a DLL or using Studio data."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from native_smoke import copy_native


class SmokeImageTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.plugin = self.root / 'source'
        self.built = self.plugin / 'native/target/release/nba2k27_autopilot_motion.dll'
        self.built.parent.mkdir(parents=True)
        self.built.write_bytes(b'fixture')
        (self.plugin / 'package.json').write_text('{"version":"1.0.0"}')
        pack_id = 'nba2k27-autopilot'
        self.spec = {'id': pack_id, 'runtime': {'contractVersion': 40},
                     'build': {'motion': 'native/Cargo.toml'}}
        self.packages = self.root / 'packages'
        folder = self.packages / pack_id / '1.0.0'
        asset = 'runtime/nba2k27-autopilot-motion.dll'
        self.packaged = folder / asset
        self.packaged.parent.mkdir(parents=True)
        self.packaged.write_bytes(self.built.read_bytes())
        self.manifest = folder / 'pack.json'
        self.manifest.write_text(json.dumps({
            'schemaVersion': 2, 'apiVersion': 2, 'id': pack_id, 'version': '1.0.0',
            'runtime': self.spec['runtime'],
            'assets': [{'path': asset, 'kind': 'runtime', 'bytes': 7,
                        'sha256': hashlib.sha256(b'fixture').hexdigest()}]
        }))
        self.image = self.root / f'{pack_id}.dll'

    def test_companion_is_loaded_from_a_checked_copy(self):
        copy_native(self.plugin, self.spec, self.packages, self.root)
        self.assertEqual(self.image.read_bytes(), b'fixture')

    def test_tampered_dll_is_rejected_before_copy(self):
        self.packaged.write_bytes(b'changed')
        with self.assertRaisesRegex(ValueError, 'verification failed'):
            copy_native(self.plugin, self.spec, self.packages, self.root)
        self.assertFalse(self.image.exists())

    def test_rebuild_requires_repackaging(self):
        self.built.write_bytes(b'changed')
        with self.assertRaisesRegex(ValueError, 'Rebuild or repackage'):
            copy_native(self.plugin, self.spec, self.packages, self.root)
        self.assertFalse(self.image.exists())

    def test_stale_runtime_is_rejected_before_copy(self):
        pack = json.loads(self.manifest.read_bytes())
        pack['runtime']['contractVersion'] = 39
        self.manifest.write_text(json.dumps(pack))
        with self.assertRaisesRegex(ValueError, 'stale or incompatible runtime'):
            copy_native(self.plugin, self.spec, self.packages, self.root)
        self.assertFalse(self.image.exists())


if __name__ == '__main__':
    unittest.main()
