"""Regression checks for missing listings, stale manifests and staged-only validation."""
import json
from pathlib import Path
import re
import subprocess
import tempfile
import unittest

from new_plugin import scaffold_plugin
from plugin_structure import check_structure, export_index, read_asset_bytes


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

    def test_runtime_limit_is_per_dll_and_does_not_limit_capture_models(self):
        limit = 16 * 1024 * 1024
        manifest = json.loads(self.manifest.read_bytes())
        companion = {'path': 'runtime/assist-motion.dll', 'kind': 'runtime', 'bytes': limit}
        manifest['assets'].extend([
            {'path': self.spec['runtime']['assembly'], 'kind': 'runtime', 'bytes': limit},
            companion,
            {'path': 'capture-models/text-det.onnx', 'kind': 'captureModel', 'bytes': limit + 1},
        ])
        self.manifest.write_text(json.dumps(manifest))
        check_structure(self.root, [self.entry])
        for size in (0, limit + 1):
            companion['bytes'] = size
            self.manifest.write_text(json.dumps(manifest))
            with self.assertRaisesRegex(SystemExit, 'assist-motion.dll.*16 MiB'):
                check_structure(self.root, [self.entry])
            image = self.root / 'assist-motion.dll'
            with image.open('wb') as stream:
                stream.truncate(size)
            with self.assertRaisesRegex(ValueError, '16 MiB'):
                read_asset_bytes(image, 'runtime')

    def test_missing_spec_is_discovered_by_directory(self):
        self.spec_path.unlink()
        with self.assertRaisesRegex(SystemExit, 'assist: missing or empty pack-spec'):
            check_structure(self.root, [])

    def test_declared_capture_model_requires_adapter(self):
        self.spec['assets']['captureModels'] = {'files': {'pose.onnx': '0' * 64}}
        self.spec_path.write_text(json.dumps(self.spec))
        with self.assertRaisesRegex(SystemExit, 'vision adapter'):
            check_structure(self.root, [self.entry])

    def test_native_library_needs_its_source_and_its_packaged_file(self):
        self.spec['build']['nativeLibrary'] = 'native/Cargo.toml'
        self.spec_path.write_text(json.dumps(self.spec))
        with self.assertRaisesRegex(SystemExit, 'native/Cargo.toml'):
            check_structure(self.root, [self.entry])
        native = self.folder / 'native'
        (native / 'src').mkdir(parents=True)
        (native / 'Cargo.toml').write_text('[package]\nname = "tool"\nversion = "0.1.0"\n[lib]\nname = "tool"\ncrate-type = ["cdylib"]\n')
        (native / 'Cargo.lock').write_text('version = 4\n')
        (native / 'src/lib.rs').write_text('pub fn run() {}\n')
        with self.assertRaisesRegex(SystemExit, 'runtime/tool.dll'):
            check_structure(self.root, [self.entry])
        manifest = json.loads(self.manifest.read_bytes())
        manifest['assets'].append({'path': 'runtime/tool.dll', 'kind': 'runtime', 'bytes': 1})
        self.manifest.write_text(json.dumps(manifest))
        check_structure(self.root, [self.entry])

    def test_missing_title_and_stale_package(self):
        for title, expected in [('', 'gameName'), ('Changed', 'packaged gameName')]:
            with self.subTest(title=title):
                self.spec_path.write_text(json.dumps({**self.spec, 'gameName': title}))
                with self.assertRaisesRegex(SystemExit, expected):
                    check_structure(self.root, [self.entry])

    def test_missing_project_version_is_rejected(self):
        csproj = self.folder / self.spec['build']['csproj']
        content = csproj.read_text(encoding='utf-8')
        csproj.write_text(re.sub(r'<Version>.*?</Version>', '', content), encoding='utf-8')
        with self.assertRaisesRegex(SystemExit, 'missing project version'):
            check_structure(self.root, [self.entry])

    def test_missing_or_stale_changelog_is_rejected(self):
        changelog = self.folder / 'CHANGELOG.md'
        changelog.unlink()
        with self.assertRaisesRegex(SystemExit, 'CHANGELOG.md'):
            check_structure(self.root, [self.entry])
        changelog.write_text('# Changelog\n\n## 0.0.9 - 2026-12-30\n- Old notes.\n', encoding='utf-8')
        with self.assertRaisesRegex(SystemExit, "top version is '0.0.9', expected '0.1.0'"):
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
