"""Check every source directory, including plugins omitted from the catalog."""
from __future__ import annotations

import json
import subprocess
import xml.etree.ElementTree as ET
from changelogs import CHANGELOG_FILENAME, validate_package_changelog
from package_sources import native_library
from shared_pose import ASSET, pose_asset
from pathlib import Path

# Studio's GamePackManifest.MaximumRuntimeBytes applies per runtime DLL,
# including the primary assembly and any native policy companion.
MAX_RUNTIME_BYTES = 16 * 1024 * 1024


def check_runtime_size(name: str, size: int) -> None:
    if type(size) is not int or not 0 < size <= MAX_RUNTIME_BYTES:
        raise ValueError(f'{name} must be a nonempty runtime DLL no larger than 16 MiB.')


def read_asset_bytes(source: Path, kind: str) -> bytes:
    if kind != 'runtime':
        return source.read_bytes()
    size = source.stat().st_size
    check_runtime_size(source.name, size)
    with source.open('rb') as stream:
        data = stream.read(size + 1)
    if len(data) != size:
        raise ValueError(f'{source.name} changed size while reading the runtime DLL.')
    return data


def export_index(repo: Path, dest: Path) -> None:
    """Export only staged sources and current releases. Skip historical binary packages."""
    def git(*args: str, data: bytes | None = None) -> bytes:
        return subprocess.run(['git', *args], cwd=repo, input=data, stdout=subprocess.PIPE, check=True).stdout

    catalogs = ('catalog.json', 'themes.json')
    releases = set()
    for name in catalogs:
        for item in json.loads(git('show', ':' + name))['entries']:
            releases.add(f"packages/{item['id']}/{item['version']}")
    paths = []
    files_to_export = [*catalogs, 'changelogs.json', 'plugins', 'shared', 'themes', 'packages']
    for record in git('ls-files', '--stage', '-z', '--', *files_to_export).split(b'\0'):
        if not record:
            continue
        header, path = record.split(b'\t', 1)
        name = path.decode('utf-8')
        if name.startswith('packages/') and not name.startswith('packages/.shared/vision/') and '/'.join(name.split('/')[:3]) not in releases:
            continue
        mode, _, stage = header.split()
        if mode not in (b'100644', b'100755') or stage != b'0':
            raise SystemExit(f'Expected an ordinary staged file: {name}')
        paths.append(path)
    git('checkout-index', '--prefix=' + dest.as_posix() + '/', '-z', '--stdin', data=b'\0'.join(paths) + b'\0')


def _is_plugin_dir(folder: Path) -> bool:
    return (folder / 'pack-spec.json').is_file() or any(folder.glob('*.csproj')) or (folder / 'src').is_dir() or (folder / 'ui').is_dir()


def discover_plugin_dirs(root: Path) -> dict[str, Path]:
    """Discover plugin directories under plugins/<id>/ and grouped plugins/<group>/<id>/."""
    plugins_root = root / 'plugins'
    found: dict[str, Path] = {}
    if not plugins_root.is_dir():
        return found
    for entry in sorted(p for p in plugins_root.iterdir() if p.is_dir()):
        if _is_plugin_dir(entry):
            if entry.name in found:
                raise SystemExit(f'Duplicate plugin directory name: {entry.name}')
            found[entry.name] = entry
        else:
            for nested in sorted(p for p in entry.iterdir() if p.is_dir()):
                if nested.name in found:
                    raise SystemExit(f'Duplicate plugin directory name: {nested.name}')
                found[nested.name] = nested
    return found


def check_plugin(root: Path, folder: Path, entry: dict | None) -> None:
    def require(condition, message: str) -> None:
        if not condition:
            raise ValueError(message)

    def source(name: str) -> Path:
        path = folder / name
        require(path.resolve().is_relative_to(folder.resolve()) and path.is_file() and path.stat().st_size,
                f'missing or empty {name}')
        return path

    shared_prefix = '../../../shared/' if folder.parents[1].name == 'plugins' else '../../shared/'
    shared_root = (root / 'shared').resolve()

    spec = json.loads(source('pack-spec.json').read_bytes())
    require(spec['schemaVersion'] == 1 and spec['id'] == folder.name, 'spec ID must match the plugin folder')
    build, runtime, assets = spec['build'], spec['runtime'], spec['assets']
    if 'cargo' in build:
        import tomllib
        project = None
        require(build['cargo'] == 'native/Cargo.toml' and 'csproj' not in build, 'invalid native build layout')
        crate = tomllib.loads(source(build['cargo']).read_text(encoding='utf-8'))
        source('native/Cargo.lock')
        source('native/src/lib.rs')
        version = crate['package']['version']
        binary = crate['lib']['name'] + '.dll'
        require('cdylib' in crate['lib']['crate-type'] and build['assembly'] == 'native/target/release/' + binary
                and runtime['assembly'] == 'runtime/' + binary and runtime['factory'] == 'AccessRelayNativeV2'
                and runtime['contractVersion'] == 38 and spec.get('gameId'), 'invalid native game interface')
    else:
        project = ET.parse(source(build['csproj']))
        version = (project.findtext('PropertyGroup/Version') or '').strip()
        if not version:
            raise ValueError('missing project version')
        assembly = project.findtext('PropertyGroup/AssemblyName')
        require(assembly and Path(build['assembly']).name == f'{assembly}.dll'
                and runtime['assembly'] == f'runtime/{assembly}.dll', 'inconsistent project and runtime assemblies')
        require(runtime['factory'] and any((folder / 'src').rglob('*.cs')), 'missing factory or C# source')
    if 'motion' in build:
        import tomllib
        require(project is not None and build['motion'] == 'native/Cargo.toml' and spec.get('gameId'),
                'motion requires a managed game plugin')
        policy = tomllib.loads(source(build['motion']).read_text(encoding='utf-8'))
        source('native/Cargo.lock')
        source('native/src/lib.rs')
        expected = folder.name + '-motion'
        require(policy['package']['name'] == expected and 'cdylib' in policy['lib']['crate-type']
                and policy['lib'].get('name', expected.replace('-', '_')) == expected.replace('-', '_'),
                'policy crate does not produce the expected native companion')
    library = native_library(folder, build)
    source(CHANGELOG_FILENAME)
    validate_package_changelog(folder, folder.name, version)
    require(any((folder / 'tests').rglob('*.csproj')) and any((folder / 'tests').rglob('*.cs')),
            'missing verification project or tests')
    game = spec.get('gameId')
    sidebar = runtime.get('sidebarPage')
    if game or sidebar:
        for name in (build['uiBuildScript'], 'tsconfig.json', 'vitest.config.ts', 'ui/host.ts', 'ui/index.ts',
                     'ui/pluginStyles.ts', 'tests/ui/ui-guardrails.test.tsx'):
            source(name)
        require(json.loads(source('package.json').read_bytes())['version'] == version, 'package.json and project versions differ')
        require(assets['uiDir'] and runtime['uiEntry'] == 'ui/index.js', 'missing UI bundle or entry point')
    if game:
        require(game == folder.name and spec.get('gameName', '').strip(), 'game plugins need a matching gameId and gameName')
        source('ui/VisionWorkspace.tsx')
        require(assets['trainingGlob'] and runtime['modelDirectory'] == 'capture-models', 'missing game workflow configuration')
        workflow = assets['trainingGlob']
        if workflow.startswith(shared_prefix):
            script = (folder / workflow).resolve()
            require(script.is_relative_to(shared_root) and script.is_file()
                    and runtime['trainingEntry'] == 'training/' + script.name, 'invalid shared training entry')
        else:
            source(runtime['trainingEntry'])
        for key in ('auditEntry', 'experimentsEntry'):
            if runtime.get(key):
                source(runtime[key])
    models = assets.get('captureModels', {}).get('files', {})
    if models:
        require(game and spec.get('visionAdapter') == 'temporal-release-v1', 'capture models require a supported vision adapter')
    require(not any(name.lower() == 'pose.onnx' for name in models), 'declare assets.sharedPose instead of a private pose model')
    if 'sharedPose' in assets:
        require(assets['sharedPose'] is True and game and runtime['contractVersion'] >= 32, 'invalid shared pose dependency')
    for item in project.iter() if project is not None else ():
        if item.tag not in ('Compile', 'EmbeddedResource'):
            continue
        for raw_pattern in item.get('Include', '').split(';'):
            pattern = raw_pattern.strip().replace('\\', '/')
            if not pattern:
                continue
            require(not pattern.startswith(shared_prefix + 'vision/') and pattern != shared_prefix + 'vision',
                    f'do not link {shared_prefix}vision/ in .csproj; use AccessRelayStudio.Core.VisionSharedModels and assets.sharedPose')
            if pattern.startswith(shared_prefix):
                rel = pattern.removeprefix(shared_prefix)
                require(bool(rel) and '..' not in Path(rel).parts and not Path(rel).is_absolute(),
                        f'invalid shared include path in .csproj: {pattern}')
            else:
                require('..' not in Path(pattern).parts and not Path(pattern).is_absolute(),
                        f'cross-plugin or external include path forbidden in .csproj: {pattern}')
    for name in assets.get('dataFiles', []):
        source(name)
    if spec.get('controllerTrainerFile'):
        source(spec['controllerTrainerFile'])

    if entry is None:
        raise ValueError('missing catalog.json listing. Run tools/package_plugin.py for this plugin')
    require(entry['version'] == version and entry['kind'] == spec['kind'], 'catalog version or kind differs from source')
    require(entry['manifestPath'] == f'packages/{folder.name}/{version}/pack.json', 'incorrect package path')
    manifest = json.loads((root / entry['manifestPath']).read_bytes())
    for key in ('id', 'name', 'gameId', 'gameName', 'xboxTitleId', 'visionAdapter', 'trainingAdapter', 'runtime'):
        require(manifest.get(key) == spec.get(key), f'packaged {key} differs from pack-spec.json')
    packaged = {item['path']: item for item in manifest['assets']}
    for item in manifest['assets']:
        if item.get('kind') == 'runtime':
            check_runtime_size(item['path'], item['bytes'])
    if 'motion' in build:
        policy_path = 'runtime/' + folder.name + '-motion.dll'
        require(packaged.get(policy_path, {}).get('kind') == 'runtime',
                'missing verified native policy companion')
    if library:
        require(packaged.get('runtime/' + library, {}).get('kind') == 'runtime', f'missing packaged runtime/{library}')
    for name in assets.get('dataFiles', []):
        require('data/' + Path(name).name in packaged, f'missing packaged data file {name}')
    require((ASSET in packaged) == bool(assets.get('sharedPose')), 'shared pose dependency differs from source')
    if assets.get('sharedPose'):
        require(packaged[ASSET] == pose_asset(root), 'incorrect shared pose model pin')
    for name, digest in models.items():
        item = packaged.get('capture-models/' + name, {})
        require(item.get('kind') == 'captureModel' and item.get('sha256') == digest, f'missing or mismatched model {name}')


def check_structure(root: Path, entries: list[dict], selected: str | None = None) -> None:
    plugins = discover_plugin_dirs(root)
    listed = {item['id']: item for item in entries if item['kind'] in ('plugin', 'training-plugin')}
    errors = []
    for name in sorted(plugins.keys() | listed.keys()):
        if selected and name != selected:
            continue
        if name not in plugins:
            errors.append(f'{name}: missing plugin directory')
            continue
        try:
            check_plugin(root, plugins[name], listed.get(name))
        except (ValueError, KeyError, TypeError, AttributeError, OSError, ET.ParseError) as error:
            rel = plugins[name].relative_to(root).as_posix()
            errors.append(f'{rel}: {error}')
    if errors:
        raise SystemExit('Plugin structure check failed:\n  ' + '\n  '.join(errors))
