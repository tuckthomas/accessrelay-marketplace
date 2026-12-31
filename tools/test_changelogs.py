"""Unit tests for tools/changelogs.py."""
from __future__ import annotations

import json
from pathlib import Path
import tempfile
import unittest

from changelogs import (
    CHANGELOG_FILENAME,
    CHANGELOGS_CATALOG,
    parse_changelog,
    validate_changelogs_catalog,
    validate_package_changelog,
    write_changelogs_catalog,
)


class ChangelogTests(unittest.TestCase):
    def _write(self, root: Path, rel: str, content: str) -> Path:
        path = root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding='utf-8', newline='\n')
        return path

    def test_parses_multi_version_changelog_newest_first(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            path = self._write(
                Path(tmp),
                CHANGELOG_FILENAME,
                '# Changelog\n\n## v1.2.0 - 2026-12-30\n- Added ball detector.\n- Fixed fallback.\n\n## 1.1.0 (2026-12-20)\n- Initial feature.\n',
            )
            entries = parse_changelog(path)
            self.assertEqual(
                entries,
                [
                    {'version': '1.2.0', 'date': '2026-12-30', 'notes': '- Added ball detector.\n- Fixed fallback.'},
                    {'version': '1.1.0', 'date': '2026-12-20', 'notes': '- Initial feature.'},
                ],
            )

    def test_rejects_missing_empty_placeholder_duplicate_and_bad_dates(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            with self.assertRaisesRegex(ValueError, 'Missing CHANGELOG.md'):
                parse_changelog(root / CHANGELOG_FILENAME)
            with self.assertRaisesRegex(ValueError, 'missing CHANGELOG.md'):
                validate_package_changelog(root, 'sample', '1.0.0')

            bad_cases = [
                ('', 'empty'),
                ('# Changelog\n\nJust text\n', 'no version sections'),
                ('## 1.0.0\n- Missing date.\n', 'invalid version heading'),
                ('## 1.0.0 - 2026-13-40\n- Bad date.\n', 'invalid date'),
                ('## 1.0.0 - 2026-12-30\n\n## 0.9.0 - 2026-12-01\n- Older.\n', 'cannot be empty'),
                ('## 1.0.0 - 2026-12-30\n- TBD\n', 'placeholder'),
                ('## 1.0.0 - 2026-12-30\n- First.\n\n## 1.0.0 - 2026-12-29\n- Dup.\n', 'duplicate'),
                ('## 1.0.0 - 2026-12-30\n- Has bad\x07char.\n', 'control characters'),
            ]
            for index, (content, pattern) in enumerate(bad_cases):
                with self.subTest(pattern=pattern):
                    path = self._write(root / f'case-{index}', CHANGELOG_FILENAME, content)
                    with self.assertRaisesRegex(ValueError, pattern):
                        parse_changelog(path)

    def test_rejects_mismatched_top_version(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            pkg_dir = Path(tmp)
            self._write(pkg_dir, CHANGELOG_FILENAME, '# Changelog\n\n## 1.0.0 - 2026-12-30\n- First release.\n')
            with self.assertRaisesRegex(ValueError, "top version is '1.0.0', expected '1.0.1'"):
                validate_package_changelog(pkg_dir, 'sample', '1.0.1')

    def test_write_and_validate_catalog_sync(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            catalog_entries = [{'id': 'alpha', 'version': '1.1.0', 'kind': 'plugin'}]
            theme_entries = [{'id': 'ember', 'version': '1.0.0', 'kind': 'theme'}]
            self._write(root, 'catalog.json', json.dumps({'schemaVersion': 1, 'entries': catalog_entries}))
            self._write(root, 'themes.json', json.dumps({'schemaVersion': 1, 'entries': theme_entries}))
            self._write(root, 'plugins/alpha/pack-spec.json', json.dumps({'schemaVersion': 1, 'id': 'alpha'}))
            self._write(root, 'plugins/alpha/CHANGELOG.md', '# Changelog\n\n## 1.1.0 - 2026-12-30\n- New thing.\n')
            self._write(root, 'themes/ember/CHANGELOG.md', '# Changelog\n\n## 1.0.0 - 2026-12-30\n- Dark orange theme.\n')

            out = write_changelogs_catalog(root)
            self.assertEqual(out.name, CHANGELOGS_CATALOG)
            validate_changelogs_catalog(root, catalog_entries, theme_entries)

            # Out-of-sync source changelog fails validation unless catalog_only is set.
            self._write(root, 'plugins/alpha/CHANGELOG.md', '# Changelog\n\n## 1.1.0 - 2026-12-30\n- Updated note.\n')
            validate_changelogs_catalog(root, catalog_entries, theme_entries, catalog_only=True)
            with self.assertRaisesRegex(ValueError, 'out of sync'):
                validate_changelogs_catalog(root, catalog_entries, theme_entries)

            # Releasing alpha preserves the last published notes of an unrelated theme.
            original = json.loads(out.read_bytes())['packages']['ember']
            self._write(root, 'themes/ember/CHANGELOG.md', '# Changelog\n\n## 1.1.0 - 2026-12-30\n- Draft theme release.\n')
            write_changelogs_catalog(root, package_filter='alpha')
            validate_changelogs_catalog(root, catalog_entries, theme_entries, package_filter='alpha')
            self.assertEqual(json.loads(out.read_bytes())['packages']['ember'], original)
            with self.assertRaisesRegex(ValueError, 'top version'):
                write_changelogs_catalog(root)


if __name__ == '__main__':
    unittest.main()
