"""Parse, validate, and build per-package changelogs for AccessRelay Marketplace."""
from __future__ import annotations

import argparse
from datetime import date
import json
from pathlib import Path
import re
from typing import Any

CHANGELOG_FILENAME = 'CHANGELOG.md'
CHANGELOGS_CATALOG = 'changelogs.json'
MAX_RELEASES_PER_PACKAGE = 20
MAX_NOTES_LENGTH = 4000
MAX_PACKAGES = 500

ID_PATTERN = re.compile(r'^[a-z0-9][a-z0-9._-]{0,59}$')
VERSION_PATTERN = re.compile(r'^[a-z0-9][a-z0-9._-]{0,39}$')
HEADING_PATTERN = re.compile(
    r'^##\s+(?:v)?([a-z0-9][a-z0-9._-]{0,39})\s*(?:(?:-|—|–|·)\s*(\d{4}-\d{2}-\d{2})|\((\d{4}-\d{2}-\d{2})\))\s*$'
)
PLACEHOLDER_VALUES = frozenset({
    'todo',
    'tbd',
    'placeholder',
    'coming soon',
    'wip',
    'none',
    'n/a',
    'no changes',
})


def _has_disallowed_control_chars(text: str) -> bool:
    return any(ord(ch) < 0x20 and ch not in ('\n', '\t') or ord(ch) == 0x7F for ch in text)


def _is_placeholder_notes(notes: str) -> bool:
    stripped = notes.strip()
    if not stripped:
        return True
    normalized = re.sub(r'^[\s\-*#]+', '', stripped).rstrip('.!?:').strip().lower()
    if normalized in PLACEHOLDER_VALUES:
        return True
    lines = [re.sub(r'^[\s\-*]+', '', line).rstrip('.!?:').strip().lower() for line in stripped.splitlines() if line.strip()]
    return bool(lines) and all(line in PLACEHOLDER_VALUES for line in lines)


def _validate_iso_date(date_str: str, context: str) -> None:
    try:
        date.fromisoformat(date_str)
    except ValueError as exc:
        raise ValueError(f'{context}: invalid date {date_str!r} (expected YYYY-MM-DD).') from exc


def parse_changelog(path: Path) -> list[dict[str, str]]:
    """Parse a CHANGELOG.md file into newest-first [{version, date, notes}] entries."""
    if not path.is_file():
        raise ValueError(
            f'Missing {path.name} at {path}. Add a "## <version> - YYYY-MM-DD" section describing the release.'
        )
    raw = path.read_text(encoding='utf-8').replace('\r\n', '\n').replace('\r', '\n')
    if not raw.strip():
        raise ValueError(f'{path}: changelog is empty.')

    entries: list[dict[str, str]] = []
    seen_versions: set[str] = set()
    current_version: str | None = None
    current_date: str | None = None
    buffer: list[str] = []

    def flush() -> None:
        if current_version is None or current_date is None:
            return
        notes = '\n'.join(buffer).strip()
        context = f'{path} ({current_version})'
        if not notes:
            raise ValueError(f'{context}: release notes cannot be empty.')
        if len(notes) > MAX_NOTES_LENGTH:
            raise ValueError(f'{context}: release notes exceed {MAX_NOTES_LENGTH} characters ({len(notes)}).')
        if _has_disallowed_control_chars(notes):
            raise ValueError(f'{context}: release notes contain disallowed control characters.')
        if _is_placeholder_notes(notes):
            raise ValueError(f'{context}: release notes appear to be placeholder text ({notes!r}).')
        entries.append({'version': current_version, 'date': current_date, 'notes': notes})

    for line_no, line in enumerate(raw.splitlines(), start=1):
        if line.startswith('## '):
            match = HEADING_PATTERN.match(line)
            if match is None:
                raise ValueError(
                    f'{path}:{line_no}: invalid version heading {line!r}. Expected "## <version> - YYYY-MM-DD".'
                )
            flush()
            version = match.group(1)
            date_str = match.group(2) or match.group(3)
            _validate_iso_date(date_str, f'{path}:{line_no}')
            if version in seen_versions:
                raise ValueError(f'{path}:{line_no}: duplicate changelog section for version {version!r}.')
            seen_versions.add(version)
            current_version = version
            current_date = date_str
            buffer = []
        elif current_version is not None:
            buffer.append(line)

    flush()
    if not entries:
        raise ValueError(
            f'{path}: no version sections found. Add a "## <version> - YYYY-MM-DD" heading and release notes.'
        )
    return entries


def validate_package_changelog(package_dir: Path, package_id: str, expected_version: str) -> list[dict[str, str]]:
    """Validate that package_dir/CHANGELOG.md exists, parses cleanly, and starts with expected_version."""
    changelog_path = package_dir / CHANGELOG_FILENAME
    if not changelog_path.is_file():
        raise ValueError(
            f'{package_id}: missing {CHANGELOG_FILENAME} at {changelog_path}. '
            f'Create it with a "## {expected_version} - YYYY-MM-DD" heading and release notes.'
        )
    entries = parse_changelog(changelog_path)
    latest = entries[0]['version']
    if latest != expected_version:
        raise ValueError(
            f'{package_id}: {CHANGELOG_FILENAME} top version is {latest!r}, expected {expected_version!r}. '
            f'Add a "## {expected_version} - YYYY-MM-DD" section at the top of {changelog_path}.'
        )
    return entries


def _package_source_dir(root: Path, item: dict[str, Any], plugin_dirs: dict[str, Path]) -> Path:
    pkg_id = str(item['id'])
    if item.get('kind') == 'theme':
        return root / 'themes' / pkg_id
    if pkg_id not in plugin_dirs:
        raise ValueError(f'{pkg_id}: could not locate plugin source directory under plugins/.')
    return plugin_dirs[pkg_id]


def build_changelogs_catalog(
    root: Path,
    catalog_entries: list[dict[str, Any]],
    theme_entries: list[dict[str, Any]],
) -> dict[str, Any]:
    """Build the changelogs.json payload from every listed package's CHANGELOG.md."""
    from plugin_structure import discover_plugin_dirs

    plugin_dirs = discover_plugin_dirs(root)
    packages: dict[str, list[dict[str, str]]] = {}
    for item in sorted(catalog_entries + theme_entries, key=lambda entry: str(entry['id'])):
        pkg_id = str(item['id'])
        version = str(item['version'])
        source_dir = _package_source_dir(root, item, plugin_dirs)
        entries = validate_package_changelog(source_dir, pkg_id, version)
        packages[pkg_id] = entries[:MAX_RELEASES_PER_PACKAGE]
    return {'schemaVersion': 1, 'packages': packages}


def write_changelogs_catalog(root: Path, *, package_filter: str | None = None) -> Path:
    """Refresh the published notes for one package or regenerate the full catalog."""
    catalog = json.loads((root / 'catalog.json').read_text(encoding='utf-8'))
    themes = json.loads((root / 'themes.json').read_text(encoding='utf-8'))
    output = root / CHANGELOGS_CATALOG
    if package_filter is None or not output.is_file():
        payload = build_changelogs_catalog(root, catalog['entries'], themes['entries'])
    else:
        # A single release must not publish draft notes from another package.
        selected = [item for item in catalog['entries'] + themes['entries'] if item['id'] == package_filter]
        if len(selected) != 1:
            raise ValueError(f'Expected a single catalog entry for {package_filter!r}.')
        payload = json.loads(output.read_text(encoding='utf-8'))
        if payload.get('schemaVersion') != 1 or not isinstance(payload.get('packages'), dict):
            raise ValueError(f'Invalid {CHANGELOGS_CATALOG}.')
        payload['packages'].update(build_changelogs_catalog(root, selected, [])['packages'])
        payload['packages'] = dict(sorted(payload['packages'].items()))
    output.write_text(json.dumps(payload, indent=2) + '\n', encoding='utf-8', newline='\n')
    return output


def _validate_note_list(pkg_id: str, notes_list: Any) -> None:
    if not isinstance(notes_list, list) or not notes_list:
        raise ValueError(f'{CHANGELOGS_CATALOG}: {pkg_id!r} must have a non-empty list of release notes.')
    if len(notes_list) > MAX_RELEASES_PER_PACKAGE:
        raise ValueError(f'{CHANGELOGS_CATALOG}: {pkg_id!r} exceeds {MAX_RELEASES_PER_PACKAGE} releases.')
    seen: set[str] = set()
    for index, entry in enumerate(notes_list):
        context = f'{CHANGELOGS_CATALOG}: {pkg_id}[{index}]'
        if not isinstance(entry, dict) or set(entry.keys()) != {'version', 'date', 'notes'}:
            raise ValueError(f'{context}: expected object with keys version, date, notes.')
        version = entry['version']
        date_str = entry['date']
        notes = entry['notes']
        if not isinstance(version, str) or not VERSION_PATTERN.fullmatch(version):
            raise ValueError(f'{context}: invalid version {version!r}.')
        if version in seen:
            raise ValueError(f'{context}: duplicate version {version!r}.')
        seen.add(version)
        if not isinstance(date_str, str) or not re.fullmatch(r'\d{4}-\d{2}-\d{2}', date_str):
            raise ValueError(f'{context}: invalid date {date_str!r}.')
        _validate_iso_date(date_str, context)
        if not isinstance(notes, str) or not notes.strip():
            raise ValueError(f'{context}: release notes cannot be empty.')
        if len(notes) > MAX_NOTES_LENGTH:
            raise ValueError(f'{context}: release notes exceed {MAX_NOTES_LENGTH} characters.')
        if _has_disallowed_control_chars(notes):
            raise ValueError(f'{context}: release notes contain disallowed control characters.')
        if _is_placeholder_notes(notes):
            raise ValueError(f'{context}: release notes appear to be placeholder text ({notes!r}).')


def validate_changelogs_catalog(
    root: Path,
    catalog_entries: list[dict[str, Any]],
    theme_entries: list[dict[str, Any]],
    *,
    catalog_only: bool = False,
    package_filter: str | None = None,
) -> None:
    """Validate changelogs.json schema, coverage, latest version parity, and source sync."""
    changelogs_path = root / CHANGELOGS_CATALOG
    if not changelogs_path.is_file():
        raise ValueError(f'Missing {CHANGELOGS_CATALOG} at {changelogs_path}. Run "python tools/changelogs.py --write".')
    data = json.loads(changelogs_path.read_text(encoding='utf-8'))
    if not isinstance(data, dict) or data.get('schemaVersion') != 1:
        raise ValueError(f'{CHANGELOGS_CATALOG}: unsupported or missing schemaVersion (expected 1).')
    packages = data.get('packages')
    if not isinstance(packages, dict) or len(packages) > MAX_PACKAGES:
        raise ValueError(f'{CHANGELOGS_CATALOG}: invalid packages mapping.')
    for pkg_id, notes_list in packages.items():
        if not isinstance(pkg_id, str) or not ID_PATTERN.fullmatch(pkg_id):
            raise ValueError(f'{CHANGELOGS_CATALOG}: invalid package id {pkg_id!r}.')
        _validate_note_list(pkg_id, notes_list)

    all_items = catalog_entries + theme_entries
    expected_ids = {str(item['id']) for item in all_items}
    if package_filter is None and set(packages.keys()) != expected_ids:
        missing = sorted(expected_ids - set(packages.keys()))
        extra = sorted(set(packages.keys()) - expected_ids)
        raise ValueError(
            f'{CHANGELOGS_CATALOG}: package set mismatch (missing={missing}, extra={extra}). '
            'Run "python tools/changelogs.py --write".'
        )

    from plugin_structure import discover_plugin_dirs

    plugin_dirs = discover_plugin_dirs(root) if not catalog_only else {}
    for item in all_items:
        pkg_id = str(item['id'])
        if package_filter and pkg_id != package_filter:
            continue
        if pkg_id not in packages:
            raise ValueError(f'{CHANGELOGS_CATALOG}: missing changelog entry for {pkg_id!r}. Run "python tools/changelogs.py --write".')
        expected_version = str(item['version'])
        actual_version = packages[pkg_id][0]['version']
        if actual_version != expected_version:
            raise ValueError(
                f'{CHANGELOGS_CATALOG}: {pkg_id!r} latest version is {actual_version!r}, expected {expected_version!r}. '
                'Run "python tools/changelogs.py --write".'
            )
        if not catalog_only:
            source_dir = _package_source_dir(root, item, plugin_dirs)
            expected_notes = validate_package_changelog(source_dir, pkg_id, expected_version)[:MAX_RELEASES_PER_PACKAGE]
            if packages[pkg_id] != expected_notes:
                raise ValueError(
                    f'{CHANGELOGS_CATALOG}: entry for {pkg_id!r} is out of sync with {source_dir / CHANGELOG_FILENAME}. '
                    'Run "python tools/changelogs.py --write".'
                )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument('--write', action='store_true', help='Regenerate changelogs.json from package CHANGELOG.md files.')
    group.add_argument('--check', action='store_true', help='Validate changelogs.json against catalog.json, themes.json, and CHANGELOG.md files.')
    parser.add_argument('--root', type=Path, default=Path(__file__).resolve().parents[1], help='Marketplace repository root.')
    args = parser.parse_args(argv)
    root = args.root.resolve()
    if args.write:
        output = write_changelogs_catalog(root)
        print(f'Wrote {output.relative_to(root).as_posix()}.')
        return 0
    catalog = json.loads((root / 'catalog.json').read_text(encoding='utf-8'))
    themes = json.loads((root / 'themes.json').read_text(encoding='utf-8'))
    validate_changelogs_catalog(root, catalog['entries'], themes['entries'])
    print(f'SUCCESS: {CHANGELOGS_CATALOG} is valid and in sync with all package changelogs.')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
