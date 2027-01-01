"""Validate catalog/package identities and exact source hashes without executing scripts."""
import argparse
import hashlib
import json
import re
import tempfile
from pathlib import Path
from check_modularity import check_modularity
from changelogs import validate_changelogs_catalog
from package_sources import implementation_files, shared_sources
from plugin_structure import check_runtime_size, check_structure, discover_plugin_dirs, export_index, read_asset_bytes
from shared_pose import model_path, pose_asset

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--catalog-only', action='store_true', help='Validate immutable package assets without comparing historical source hashes to the working tree.')
parser.add_argument('--package', help='Validate only this package id.')
parser.add_argument('--staged', action='store_true', help='Validate the Git index, ignoring unstaged changes.')
args = parser.parse_args()

root = Path(__file__).resolve().parents[1]
if not __debug__:
    raise SystemExit('Run validation without Python optimization so all checks execute.')
if args.staged:
    snapshot = tempfile.TemporaryDirectory(prefix='accessrelay-index-')
    export_index(root, Path(snapshot.name))
    root = Path(snapshot.name)
catalog = json.loads((root / 'catalog.json').read_text(encoding='utf-8'))
# Studio 1.9.0-beta.64 and earlier reject a whole catalog that names an unknown kind, so themes have their own list.
themes = json.loads((root / 'themes.json').read_text(encoding='utf-8'))
assert catalog['schemaVersion'] == themes['schemaVersion'] == 1
assert all(item['kind'] != 'theme' for item in catalog['entries']) and all(item['kind'] == 'theme' for item in themes['entries'])
assert not {item['id'] for item in catalog['entries']} & {item['id'] for item in themes['entries']}
catalog_ids = {item['id'] for item in catalog['entries']}
if not args.catalog_only:
    check_structure(root, catalog['entries'], args.package)
    check_modularity(root)
try:
    validate_changelogs_catalog(root, catalog['entries'], themes['entries'], catalog_only=args.catalog_only, package_filter=args.package)
except ValueError as error:
    raise SystemExit(str(error)) from None
seen = set()
for item in catalog['entries'] + themes['entries']:
    for key in ('id', 'version'):
        assert re.fullmatch(r'[a-z0-9][a-z0-9._-]{0,59}', item[key])
    identity = (item['id'], item['version'])
    assert identity not in seen
    seen.add(identity)
    if args.package and item['id'] != args.package: continue
    assert item['kind'] in ('script', 'plugin', 'controller-profile', 'training-plugin', 'theme')
    assert item['manifestPath'] == f"packages/{item['id']}/{item['version']}/pack.json"
    path = root / item['manifestPath']
    assert hashlib.sha256(path.read_bytes()).hexdigest() == item['manifestSha256']
    if item.get('coverPath'):
        assert item['coverPath'].startswith(f"packages/{item['id']}/{item['version']}/data/")
        cover_file = root / item['coverPath']
        assert cover_file.suffix.lower() in ('.jpg', '.jpeg', '.png', '.webp')
        assert hashlib.sha256(cover_file.read_bytes()).hexdigest() == item['coverSha256']
    manifest = json.loads(path.read_text(encoding='utf-8'))
    assert manifest['schemaVersion'] == manifest['apiVersion'] and manifest['schemaVersion'] in (1, 2)
    assert item.get('nativeCode', False) == ('runtime' in manifest)
    for key in ('id', 'version', 'name', 'license'):
        assert item[key] == manifest[key], key
    assert item.get('gameId', '') == manifest.get('gameId', '')
    assert item.get('gameName', '') == manifest.get('gameName', '')
    assert item.get('xboxTitleId') == manifest.get('xboxTitleId'), 'Catalog and package Xbox title IDs differ.'
    if 'xboxTitleId' in item or 'xboxTitleId' in manifest:
        title_id = item.get('xboxTitleId')
        assert item.get('gameId') and type(title_id) is int and 0 < title_id <= 0xffffffff
    if item.get('gameId'):
        assert 'coverPath' not in item and 'coverSha256' not in item, 'Game covers come from the player library.'
        assert not any(re.fullmatch(r'data/cover\.(jpe?g|png|webp)', a['path'], re.I) for a in manifest['assets'])
    item_prereqs = item.get('prerequisites', [])
    manifest_prereqs = manifest.get('prerequisites', [])
    assert item_prereqs == manifest_prereqs, 'Catalog and manifest prerequisites differ.'
    if item_prereqs:
        assert item['kind'] != 'theme'
        assert isinstance(item_prereqs, list) and len(item_prereqs) <= 16
        assert len(set(item_prereqs)) == len(item_prereqs)
        for req in item_prereqs:
            assert isinstance(req, str) and re.fullmatch(r'[a-z0-9][a-z0-9._-]{0,59}', req)
            assert req != item['id'] and req in catalog_ids, f'Invalid or missing prerequisite {req!r} for {item["id"]!r}.'
    if item.get('gameName'):
        assert isinstance(item['gameName'], str) and 1 <= len(item['gameName']) <= 80
    assert (item['kind'] == 'training-plugin') == (manifest.get('trainingAdapter', 'none') != 'none')
    if item['kind'] == 'theme':
        assert set(manifest) == {'schemaVersion', 'apiVersion', 'id', 'version', 'name', 'description', 'license', 'assets'}
        assert [(asset['path'], asset['kind']) for asset in manifest['assets']] == [('theme/theme.json', 'theme')]
        theme = json.loads((path.parent / 'theme/theme.json').read_text(encoding='utf-8'))
        assert set(theme) == {'schemaVersion', 'base', 'colors'} and theme['schemaVersion'] == 1 and theme['base'] in ('light', 'dark')
        assert theme['colors'] and all(re.fullmatch(r'#[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?', color) for color in theme['colors'].values())
        if not args.catalog_only:
            assert theme == json.loads((root / 'themes' / item['id'] / 'theme.json').read_text(encoding='utf-8')), 'Theme source changed. Publish a new version.'
    if item['kind'] == 'training-plugin':
        assert manifest['gameId'] and not manifest['bindings']
    assert len(manifest['assets']) <= 128
    if 'controllerTrainer' in manifest:
        trainer = manifest['controllerTrainer']
        assert manifest.get('gameId')
        assert 1 <= len(trainer['shots']) <= 8
        assert len({shot['id'] for shot in trainer['shots']}) == len(trainer['shots'])
        for group in ('timingFeedback', 'tempoFeedback'):
            choices = trainer[group]
            assert 1 <= len(choices) <= 16 and len({choice['id'] for choice in choices}) == len(choices)
            assert all(isinstance(choice['adjustmentMs'], int) and abs(choice['adjustmentMs']) <= 100 for choice in choices)
            assert any(choice['id'] == 'none' and choice['adjustmentMs'] == 0 for choice in choices)
        if not args.catalog_only:
            game = manifest['gameId']
            assert re.fullmatch(r'[a-z0-9][a-z0-9._-]{0,59}', game)
            plugin_dirs = discover_plugin_dirs(root)
            assert game in plugin_dirs, f'Missing plugin directory for {game}'
            assert trainer == json.loads((plugin_dirs[game] / 'controller-trainer.json').read_text(encoding='utf-8'))
    for asset in manifest['assets']:
        parts = Path(asset['path']).parts
        assert not Path(asset['path']).is_absolute() and '..' not in parts and ':' not in asset['path']
        assert asset['kind'] in ('lua', 'model', 'visionManifest', 'runtime', 'ui', 'workflow', 'captureModel', 'data', 'theme')
        if manifest['schemaVersion'] == 1: assert asset['kind'] in ('lua', 'model', 'visionManifest', 'theme')
        if asset.get('shared'):
            assert manifest.get('gameId') and manifest['runtime']['contractVersion'] >= 32
            assert asset['shared'] is True and asset == pose_asset(root)
            assert all(any(a['kind'] == 'data' and a['path'] == 'data/pose-' + name
                           and a['sha256'] == hashlib.sha256((root / 'shared/vision' / name).read_bytes().replace(b'\r\n', b'\n')).hexdigest()
                           for a in manifest['assets']) for name in ('APACHE-2.0.txt', 'NOTICE.txt'))
            resource = model_path(root / 'packages', asset)
            assert not (path.parent / asset['path']).exists(), 'Shared pose must not have a private copy.'
        else:
            resource = path.parent / asset['path']
            assert resource.resolve().is_relative_to(path.parent.resolve()) and not resource.is_symlink()
        try:
            if asset['kind'] == 'runtime':
                check_runtime_size(asset['path'], asset['bytes'])
            data = read_asset_bytes(resource, asset['kind'])
        except ValueError as error:
            raise SystemExit(str(error)) from None
        assert len(data) == asset['bytes']
        assert hashlib.sha256(data).hexdigest() == asset['sha256']
    if 'runtime' in manifest:
        runtime = manifest['runtime']
        assert runtime['contractVersion'] in range(1, 41)
        if runtime['factory'] == 'AccessRelayNativeV2':
            assert runtime['contractVersion'] == 38 and manifest.get('gameId')
        declared = {a['path']: a['kind'] for a in manifest['assets']}
        assert declared[runtime['assembly']] == 'runtime'
        if manifest.get('gameId'):
            for key, kind in [('uiEntry','ui'), ('trainingEntry','workflow'), ('auditEntry','workflow'), ('experimentsEntry','workflow')]:
                if key in ('auditEntry', 'experimentsEntry') and not runtime.get(key): continue
                assert declared[runtime[key]] == kind
            assert runtime['modelDirectory'] == 'capture-models'
            assert 'sidebarPage' not in runtime and not runtime.get('aiProvider')
        elif runtime.get('aiProvider') is True:
            # Non-game AI provider plugin (contract 35+).
            assert runtime['contractVersion'] >= 35 and item['kind'] == 'plugin'
            assert 'sidebarPage' not in runtime or runtime['sidebarPage'] is None
            assert all(runtime.get(key, '') == '' for key in ('uiEntry', 'trainingEntry', 'auditEntry', 'experimentsEntry', 'modelDirectory'))
            assert set(declared.values()) <= {'runtime', 'data'} and not manifest['bindings']
        elif 'sidebarPage' in runtime and runtime['sidebarPage'] is not None:
            # Non-game sidebar workspace plugin (contract 24+).
            page = runtime['sidebarPage']
            assert runtime['contractVersion'] >= 24 and item['kind'] == 'plugin'
            assert re.fullmatch(r'[a-z0-9][a-z0-9._-]{0,39}', page['id'])
            assert isinstance(page['label'], str) and 1 <= len(page['label']) <= 40
            assert re.fullmatch(r'[a-z0-9][a-z0-9._-]{0,39}', page['icon'])
            assert isinstance(page.get('order', 100), int) and 0 <= page.get('order', 100) <= 10000
            assert declared[runtime['uiEntry']] == 'ui'
            assert all(runtime.get(key, '') == '' for key in ('trainingEntry', 'auditEntry', 'experimentsEntry', 'modelDirectory'))
            assert set(declared.values()) <= {'runtime', 'ui', 'data'} and not manifest['bindings']
        else:
            # Supplies audio to the Voice page and belongs to no game.
            assert runtime['contractVersion'] >= 21 and item['kind'] == 'plugin'
            assert all(runtime.get(key, '') == '' for key in ('uiEntry', 'trainingEntry', 'auditEntry', 'experimentsEntry', 'modelDirectory'))
            assert set(declared.values()) <= {'runtime', 'data'} and not manifest['bindings']
        provenance = json.loads((path.parent / 'data/source.json').read_text())
        assert provenance['contractVersion'] == runtime['contractVersion']
        expected_name = manifest.get('gameId') or manifest['id']
        plugin = (root / provenance['plugin']).resolve()
        plugins_root = (root / 'plugins').resolve()
        assert plugin.name == expected_name and (plugin.parent == plugins_root or plugin.parents[1] == plugins_root), provenance['plugin']
        assert provenance['sources']
        if not args.catalog_only:
            spec = json.loads((plugin / 'pack-spec.json').read_text(encoding='utf-8'))
            assert spec.get('xboxTitleId') == manifest.get('xboxTitleId'), 'Repackage the changed Xbox title ID.'
            expected = {file.relative_to(root).as_posix() for file in implementation_files(plugin)}
            assert set(provenance['sources']) == expected, f"{item['id']}: package source inventory changed. Publish a new immutable version."
            if (plugin / 'package.json').is_file():
                source_version = json.loads((plugin / 'package.json').read_text(encoding='utf-8'))['version']
            else:
                match = re.search(r'<Version>([^<]+)</Version>', next(plugin.glob('*.csproj')).read_text(encoding='utf-8'))
                assert match is not None
                source_version = match[1]
            assert source_version == manifest['version']
        for name, digest in provenance['sources'].items():
            source = (root / name).resolve()
            assert source.is_relative_to(plugin) or source in shared_sources(plugin), name
            assert re.fullmatch(r'[a-f0-9]{64}', digest), name
            if not args.catalog_only:
                assert hashlib.sha256(source.read_bytes().replace(b'\r\n', b'\n')).hexdigest() == digest, name
        ui_files = [path.parent / a['path'] for a in manifest['assets'] if a['kind'] == 'ui']
        for file in ui_files:
            text = file.read_text(encoding='utf-8')
            assert not re.search(r"from\s+['\"]react(?:/|['\"])", text), file
        files = {str(f.relative_to(path.parent)).replace('\\','/') for f in path.parent.rglob('*') if f.is_file()}
        assert files == {a['path'] for a in manifest['assets'] if not a.get('shared')} | {'pack.json'}, 'Unlisted package resources'
scope = "catalog assets" if args.catalog_only else "catalog assets and current source hashes"
# Verify prerequisite graph across catalog entries is acyclic.
deps = {item['id']: item.get('prerequisites', []) for item in catalog['entries']}
visiting, visited = set(), set()
def check_cycle(node: str) -> None:
    if node in visited:
        return
    assert node not in visiting, f'Circular prerequisite dependency involving {node!r}.'
    visiting.add(node)
    for req in deps.get(node, []):
        check_cycle(req)
    visiting.remove(node)
    visited.add(node)
for entry_id in deps:
    check_cycle(entry_id)
checked = sum(not args.package or package == args.package for package, _ in seen)
assert checked or not args.package, 'That package is not listed.'
print(f"SUCCESS: {checked} versioned marketplace packages validated ({scope}).")
