"""Regression checks for missing listings, stale manifests and staged-only validation."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from new_plugin import scaffold_plugin
from plugin_structure import check_structure, export_index


class StructureTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.folder = scaffold_plugin('assist', game_name='Example Game', output_dir=self.root / 'plugins/assist')
        self.spec_path = self.folder / 'pack-spec.json'
        self.spec = json.loads(self.spec_path.read_bytes())
        self.entry = {'id': 'assist', 'kind': 'plugin', 'version': '0.1.0',
                      'manifestPath': 'packages/assist/0.1.0/pack.json'}
        self.manifest = self.root / self.entry['manifestPath']
        self.manifest.parent.mkdir(parents=True)
        self.manifest.write_text(json.dumps({**self.spec, 'assets': [{'path': 'data/xbox-title-ids.json'}]}))

    def test_complete_and_unlisted(self):
        check_structure(self.root, [self.entry])
        with self.assertRaisesRegex(SystemExit, 'assist: missing catalog'):
            check_structure(self.root, [])

    def test_missing_spec_is_discovered_by_directory(self):
        self.spec_path.unlink()
        with self.assertRaisesRegex(SystemExit, 'assist: missing or empty pack-spec'):
            check_structure(self.root, [])

    def test_declared_capture_model_requires_adapter(self):
        self.spec['assets']['captureModels'] = {'files': {'pose.onnx': '0' * 64}}
        self.spec_path.write_text(json.dumps(self.spec))
        with self.assertRaisesRegex(SystemExit, 'vision adapter'):
            check_structure(self.root, [self.entry])

    def test_missing_title_and_stale_package(self):
        for title, expected in [('', 'gameName'), ('Changed', 'packaged gameName')]:
            with self.subTest(title=title):
                self.spec_path.write_text(json.dumps({**self.spec, 'gameName': title}))
                with self.assertRaisesRegex(SystemExit, expected):
                    check_structure(self.root, [self.entry])

    def test_unstaged_repairs_do_not_mask_missing_index_files(self):
        def git(*args):
            subprocess.run(['git', *args], cwd=self.root, check=True, capture_output=True)
        git('init', '-q')
        (self.root / 'catalog.json').write_text(json.dumps({'entries': [self.entry]}))
        (self.root / 'themes.json').write_text('{"entries":[]}')
        git('add', '.')
        git('update-index', '--force-remove', '--', 'plugins/assist/ui/index.ts')
        snapshot = self.root / 'snapshot'
        snapshot.mkdir()
        export_index(self.root, snapshot)
        check_structure(self.root, [self.entry])
        with self.assertRaisesRegex(SystemExit, 'ui/index.ts'):
            check_structure(snapshot, [self.entry])

    def test_nested_group_folder_is_discovered_and_validated(self):
        nested_dir = scaffold_plugin('grouped-assist', game_name='Grouped Game', output_dir=self.root / 'plugins/example-game/grouped-assist')
        spec = json.loads((nested_dir / 'pack-spec.json').read_bytes())
        entry = {'id': 'grouped-assist', 'kind': 'plugin', 'version': '0.1.0',
                 'manifestPath': 'packages/grouped-assist/0.1.0/pack.json'}
        manifest = self.root / entry['manifestPath']
        manifest.parent.mkdir(parents=True)
        manifest.write_text(json.dumps({**spec, 'assets': [{'path': 'data/xbox-title-ids.json'}]}))
        check_structure(self.root, [self.entry, entry])
        with self.assertRaisesRegex(SystemExit, 'grouped-assist: missing catalog'):
            check_structure(self.root, [self.entry])


if __name__ == '__main__':
    unittest.main()
