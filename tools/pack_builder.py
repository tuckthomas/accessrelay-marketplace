"""Shared declarative plugin builder for Marketplace releases and local Studio installs."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import subprocess
from pathlib import Path
from typing import Any

from changelogs import validate_package_changelog, write_changelogs_catalog
from package_sources import implementation_files, native_library
from plugin_structure import read_asset_bytes
from shared_pose import stage_pose

MARKETPLACE_ROOT = Path(__file__).resolve().parents[1]
SPEC_FILENAME = 'pack-spec.json'
BINARY_IMAGE_SUFFIXES = ('.jpg', '.jpeg', '.png', '.webp')


def discover_plugin_specs(marketplace_root: Path = MARKETPLACE_ROOT) -> dict[str, tuple[Path, dict[str, Any]]]:
    """Return {pack_id: (plugin_dir, spec)} for every plugins/<id>/ or plugins/<group>/<id>/ pack-spec.json."""
    plugins_root = marketplace_root / 'plugins'
    found: dict[str, tuple[Path, dict[str, Any]]] = {}
    if not plugins_root.is_dir():
        return found
    spec_paths = sorted(plugins_root.glob(f'*/{SPEC_FILENAME}')) + sorted(plugins_root.glob(f'*/*/{SPEC_FILENAME}'))
    for spec_path in spec_paths:
        plugin_dir = spec_path.parent
        spec = json.loads(spec_path.read_text(encoding='utf-8'))
        if spec.get('schemaVersion') != 1:
            raise SystemExit(f'Unsupported schemaVersion in {spec_path}: {spec.get("schemaVersion")!r}')
        pack_id = spec.get('id')
        if not isinstance(pack_id, str) or pack_id != plugin_dir.name:
            raise SystemExit(f'Plugin spec id {pack_id!r} in {spec_path} must match folder name {plugin_dir.name!r}.')
        if pack_id in found:
            raise SystemExit(f'Duplicate plugin id {pack_id!r} found at {found[pack_id][0]} and {plugin_dir}.')
        found[pack_id] = (plugin_dir, spec)
    return dict(sorted(found.items()))


def load_standalone_plugin_spec(plugin_dir: Path) -> tuple[Path, dict[str, Any]]:
    """Load and validate pack-spec.json for a standalone plugin folder outside Marketplace."""
    resolved = plugin_dir.resolve()
    spec_path = resolved / SPEC_FILENAME
    if not spec_path.is_file():
        raise SystemExit(f'Missing {SPEC_FILENAME} in standalone plugin directory: {resolved}')
    spec = json.loads(spec_path.read_text(encoding='utf-8'))
    if spec.get('schemaVersion') != 1:
        raise SystemExit(f'Unsupported schemaVersion in {spec_path}: {spec.get("schemaVersion")!r}')
    pack_id = spec.get('id')
    if not isinstance(pack_id, str) or pack_id != resolved.name:
        raise SystemExit(f'Plugin spec id {pack_id!r} in {spec_path} must match folder name {resolved.name!r}.')
    return resolved, spec


def load_plugin_spec(pack_id: str, marketplace_root: Path = MARKETPLACE_ROOT) -> tuple[Path, dict[str, Any]]:
    """Load and validate pack-spec.json for a single plugin id."""
    specs = discover_plugin_specs(marketplace_root)
    if pack_id not in specs:
        available = ', '.join(sorted(specs)) or '(none)'
        raise SystemExit(f'Unknown plugin {pack_id!r}. Available plugins: {available}.')
    return specs[pack_id]


def read_plugin_version(plugin_dir: Path, spec: dict[str, Any]) -> str:
    """Read plugin version from package.json if present, else <Version> in its .csproj."""
    package_json = plugin_dir / 'package.json'
    if package_json.is_file():
        version = json.loads(package_json.read_text(encoding='utf-8')).get('version')
        if isinstance(version, str) and version.strip():
            return version.strip()
        raise SystemExit(f'Missing or empty version in {package_json}.')
    csproj = plugin_dir / str(spec['build']['csproj'])
    match = re.search(r'<Version>([^<]+)</Version>', csproj.read_text(encoding='utf-8'))
    if match is None:
        raise SystemExit(f'Could not find <Version> in {csproj}.')
    return match.group(1).strip()


def cargo_environment(env: dict[str, str], home: Path | None = None) -> dict[str, str]:
    """Rust keeps source paths for its error messages. Leave the builder's home folder, and so their name, out of them."""
    flags = env['CARGO_ENCODED_RUSTFLAGS'].split('\x1f') if env.get('CARGO_ENCODED_RUSTFLAGS') else env.get('RUSTFLAGS', '').split()
    return {**env, 'CARGO_ENCODED_RUSTFLAGS': '\x1f'.join([*flags, f'--remap-path-prefix={home or Path.home()}=home'])}


def build_plugin_artifacts(plugin_dir: Path, spec: dict[str, Any], sdk: Path) -> None:
    """Build the managed or native plugin runtime and optional UI bundle."""
    resolved_sdk = sdk.resolve()
    env = dict(os.environ, ACCESSRELAY_SDK_ROOT=str(resolved_sdk))
    build_cfg: dict[str, Any] = spec['build']
    if 'cargo' in build_cfg:
        manifest = (plugin_dir / build_cfg['cargo']).resolve()
        if not manifest.is_relative_to(plugin_dir.resolve()) or manifest.name != 'Cargo.toml':
            raise ValueError('Invalid native manifest.')
        subprocess.run(['cargo', 'build', '--locked', '--release', '--manifest-path', str(manifest),
                        '--target-dir', str(manifest.parent / 'target')], cwd=plugin_dir, check=True, env=cargo_environment(env))
    else:
        csproj = plugin_dir / str(build_cfg['csproj'])
        subprocess.run(
            [
                'dotnet',
                'build',
                str(csproj),
                '-c',
                'Release',
                '--nologo',
                '-v',
                'minimal',
                f'-p:HostSdkRoot={resolved_sdk}',
            ],
            check=True,
            env=env,
        )
    if 'motion' in build_cfg:
        if 'cargo' in build_cfg or build_cfg['motion'] != 'native/Cargo.toml':
            raise ValueError('Invalid native policy manifest.')
        native = (plugin_dir / 'native').resolve()
        if not native.is_relative_to(plugin_dir.resolve()):
            raise ValueError('Native policy must be part of the plugin.')
        subprocess.run(['cargo', 'build', '--locked', '--release', '--manifest-path', str(native / 'Cargo.toml'),
                        '--target-dir', str(native / 'target')], cwd=plugin_dir, check=True, env=cargo_environment(env))
    if native_library(plugin_dir, build_cfg):
        subprocess.run(['cargo', 'build', '--locked', '--release', '--lib', '--manifest-path', str(plugin_dir / 'native/Cargo.toml'),
                        '--target-dir', str(plugin_dir / 'native/target')], cwd=plugin_dir, check=True, env=cargo_environment(env))
    ui_script = build_cfg.get('uiBuildScript')
    if ui_script:
        subprocess.run(['node', str(plugin_dir / str(ui_script))], cwd=plugin_dir, check=True, env=env)


def _link_or_copy(source: Path, destination: Path, installed_library: Path | None) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    if installed_library is not None and source.is_relative_to(installed_library):
        try:
            os.link(source, destination)
            return
        except OSError:
            pass
    shutil.copyfile(source, destination)


def _sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def stage_plugin_package(
    marketplace_root: Path,
    plugin_dir: Path,
    spec: dict[str, Any],
    target: Path,
    *,
    sdk: Path,
    version: str | None = None,
    runtime_override: Path | None = None,
    model_cache: Path | None = None,
    installed_library: Path | None = None,
) -> tuple[dict[str, Any], dict[str, Any] | None]:
    """Stage all plugin assets and provenance into target and return (manifest, cover_entry)."""
    pack_id = str(spec['id'])
    resolved_version = version if version is not None else read_plugin_version(plugin_dir, spec)
    build_cfg: dict[str, Any] = spec['build']
    runtime_cfg: dict[str, Any] = dict(spec['runtime'])
    assets_cfg: dict[str, Any] = spec.get('assets', {})
    if 'xboxTitleId' in spec:
        title_id = spec['xboxTitleId']
        if not spec.get('gameId') or type(title_id) is not int or not 0 < title_id <= 0xffffffff:
            raise SystemExit(f'{pack_id}: xboxTitleId requires a game plugin and a positive 32-bit Xbox title ID.')
    if spec.get('gameId') and assets_cfg.get('coverBase'):
        raise SystemExit(f'{pack_id}: game covers come from the player library. Set xboxTitleId instead of coverBase.')

    assets: list[dict[str, Any]] = []

    def add(source: Path, relative: str, kind: str) -> dict[str, Any]:
        destination = target / relative
        if spec.get('gameId') and destination.stem.lower() == 'cover' and destination.suffix.lower() in BINARY_IMAGE_SUFFIXES:
            raise SystemExit(f'{pack_id}: do not package game cover art.')
        destination.parent.mkdir(parents=True, exist_ok=True)
        try:
            raw = read_asset_bytes(source, kind)
        except ValueError as error:
            raise SystemExit(str(error)) from None
        data = raw
        if kind not in ('runtime', 'captureModel', 'model') and destination.suffix.lower() not in BINARY_IMAGE_SUFFIXES:
            data = raw.replace(b'\r\n', b'\n')
        if kind == 'captureModel':
            _link_or_copy(source, destination, installed_library)
        elif not destination.exists() or destination.read_bytes() != data:
            destination.write_bytes(data)
        entry: dict[str, Any] = {
            'path': relative,
            'kind': kind,
            'bytes': len(data),
            'sha256': hashlib.sha256(data).hexdigest(),
        }
        assets.append(entry)
        return entry

    # 1. Runtime assembly
    runtime_source = runtime_override if runtime_override is not None else (plugin_dir / str(build_cfg['assembly']))
    if not runtime_source.is_file():
        raise SystemExit(f'Missing built runtime assembly: {runtime_source}')
    add(runtime_source, str(runtime_cfg['assembly']), 'runtime')
    if 'motion' in build_cfg:
        name = pack_id.replace('-', '_') + '_motion.dll'
        companion = (plugin_dir / 'native/target/release' / name).resolve()
        if not companion.is_relative_to(plugin_dir.resolve()) or not companion.is_file():
            raise SystemExit(f'Missing native policy for {pack_id}.')
        add(companion, f'runtime/{pack_id}-motion.dll', 'runtime')
    library = native_library(plugin_dir, build_cfg)
    if library:
        library_source = plugin_dir / 'native/target/release' / library
        if not library_source.is_file():
            raise SystemExit(f'Missing built native library: {library_source}')
        add(library_source, 'runtime/' + library, 'runtime')

    # 2. UI bundles
    ui_dir = assets_cfg.get('uiDir')
    if ui_dir:
        for file in sorted((plugin_dir / str(ui_dir)).glob('*.js')):
            add(file, 'ui/' + file.name, 'ui')

    # 3. Training workflows
    training_glob = assets_cfg.get('trainingGlob')
    if training_glob:
        for file in sorted(plugin_dir.glob(str(training_glob))):
            if file.is_file():
                add(file, 'training/' + file.name, 'workflow')

    # 4. Notices
    if 'motion' in build_cfg:
        add(marketplace_root / 'shared/engine-policy/RUST-NOTICES.txt', 'data/RUST-NOTICES.txt', 'data')
    notices_dir = assets_cfg.get('noticesDir')
    if notices_dir:
        notices_path = plugin_dir / str(notices_dir)
        if notices_path.is_dir():
            for file in sorted(notices_path.glob('*')):
                if file.is_file():
                    add(file, 'data/' + file.name, 'data')

    # 5. Extra data files
    for rel in assets_cfg.get('dataFiles', []):
        data_file = plugin_dir / str(rel)
        if data_file.is_file():
            add(data_file, 'data/' + Path(str(rel)).name, 'data')

    # 6. Optional cover for non-game add-ons
    cover_entry: dict[str, Any] | None = None
    cover_base = assets_cfg.get('coverBase')
    if cover_base:
        cover_source = next(
            (plugin_dir / f'{cover_base}{ext}' for ext in BINARY_IMAGE_SUFFIXES if (plugin_dir / f'{cover_base}{ext}').is_file()),
            None,
        )
        if cover_source is not None:
            cover_entry = add(cover_source, 'data/cover' + cover_source.suffix.lower(), 'data')

    # 7. Publish the dependency descriptor, never a per-plugin copy. Local
    # installs and standalone artifact libraries materialize their store once.
    if assets_cfg.get('sharedPose'):
        if not spec.get('gameId') or runtime_cfg['contractVersion'] < 32:
            raise ValueError('Shared pose requires a contract 32 game plugin.')
        assets.append(stage_pose(marketplace_root, installed_library or target.parents[1]))
        for filename in ('APACHE-2.0.txt', 'NOTICE.txt'):
            add(marketplace_root / 'shared/vision' / filename, 'data/pose-' + filename, 'data')

    # Game-specific capture models
    capture_cfg = assets_cfg.get('captureModels')
    if isinstance(capture_cfg, dict):
        expected_files: dict[str, str] = capture_cfg.get('files', {})
        install_hint = str(capture_cfg.get('installHint', f'Provide required capture models for {pack_id}.'))
        candidates: list[Path] = []
        if model_cache is not None:
            candidates.append(model_cache)
        if installed_library is not None:
            candidates.extend(sorted(folder / 'capture-models' for folder in installed_library.glob(f'{pack_id}@*')))
        candidates.append(sdk.resolve() / 'artifacts/AutoCaptureModels')
        candidates.append(marketplace_root / 'artifacts/AutoCaptureModels')
        candidates.append(target / 'capture-models')
        legacy_cache = capture_cfg.get('legacyCache')
        if legacy_cache:
            candidates.append(marketplace_root / str(legacy_cache))

        for name, digest in expected_files.items():
            if name.lower() == 'pose.onnx':
                raise ValueError('Use assets.sharedPose instead of packaging pose.onnx.')
            source = next(
                (
                    candidate / name
                    for candidate in candidates
                    if (candidate / name).is_file() and _sha256_file(candidate / name) == digest
                ),
                None,
            )
            if source is None:
                raise SystemExit(f'Missing capture model {name} (expected sha256 {digest}). {install_hint}')
            add(source, 'capture-models/' + name, 'captureModel')

    # 8. Source provenance
    contract_version = int(runtime_cfg['contractVersion'])
    sources = implementation_files(plugin_dir)
    resolved_root = marketplace_root.resolve()
    resolved_plugin = plugin_dir.resolve()
    in_marketplace = resolved_plugin.is_relative_to(resolved_root)
    provenance_path = target / 'data/source.json'
    provenance_path.parent.mkdir(parents=True, exist_ok=True)
    provenance = {
        'plugin': resolved_plugin.relative_to(resolved_root).as_posix() if in_marketplace else pack_id,
        'contractVersion': contract_version,
        'sources': {
            (file.relative_to(resolved_root) if in_marketplace else file.relative_to(resolved_plugin)).as_posix(): hashlib.sha256(
                file.read_bytes().replace(b'\r\n', b'\n')
            ).hexdigest()
            for file in sources
        },
    }
    provenance_path.write_text(json.dumps(provenance, indent=2) + '\n', encoding='utf-8', newline='\n')
    add(provenance_path, 'data/source.json', 'data')

    manifest: dict[str, Any] = {
        'schemaVersion': 2,
        'apiVersion': 2,
        'id': pack_id,
        'version': resolved_version,
        'name': str(spec['name']),
        'description': str(spec['description']),
        'license': str(spec['license']),
    }
    for optional_key in ('gameId', 'gameName', 'xboxTitleId', 'trainingAdapter', 'visionAdapter'):
        if optional_key in spec:
            manifest[optional_key] = spec[optional_key]
    if spec.get('prerequisites'):
        manifest['prerequisites'] = list(spec['prerequisites'])
    manifest['runtime'] = runtime_cfg
    trainer_file = spec.get('controllerTrainerFile')
    if trainer_file:
        manifest['controllerTrainer'] = json.loads((plugin_dir / str(trainer_file)).read_text(encoding='utf-8'))
    manifest['assets'] = assets
    manifest['bindings'] = []
    manifest['tuning'] = []
    manifest['presets'] = []
    return manifest, cover_entry


def publish_plugin_package(
    pack_id: str | None = None,
    *,
    plugin_dir: Path | None = None,
    output_root: Path | None = None,
    marketplace_root: Path = MARKETPLACE_ROOT,
    sdk: Path,
    skip_build: bool = False,
    runtime_override: Path | None = None,
    model_cache: Path | None = None,
    publish: bool = True,
) -> Path:
    """Build and package a plugin into packages/ (updating catalog.json) or an artifacts directory."""
    if runtime_override is not None and not skip_build:
        raise SystemExit('--runtime requires --skip-build.')
    if plugin_dir is not None:
        if publish:
            raise SystemExit('Standalone --plugin-dir packaging requires --artifacts-only (publish=False).')
        resolved_plugin_dir, spec = load_standalone_plugin_spec(plugin_dir)
        pack_id = str(spec['id'])
        in_marketplace = resolved_plugin_dir.is_relative_to(marketplace_root.resolve())
        base_dir = (output_root.resolve() if output_root is not None else (resolved_plugin_dir / 'artifacts/packages'))
        if not in_marketplace:
            # Verify standalone plugin projects do not escape outside their own directory.
            _ = implementation_files(resolved_plugin_dir)
    else:
        if not pack_id:
            raise SystemExit('pack_id is required when --plugin-dir is not provided.')
        resolved_plugin_dir, spec = load_plugin_spec(pack_id, marketplace_root)
        base_dir = output_root.resolve() if output_root is not None else ((marketplace_root if publish else marketplace_root / 'artifacts') / 'packages')
    version = read_plugin_version(resolved_plugin_dir, spec)
    target = base_dir / pack_id / version
    assert target.resolve().is_relative_to(base_dir.resolve())

    relative_manifest = f'packages/{pack_id}/{version}/pack.json'
    # Even --skip-build must pair the live extension with the matching host SDK.
    # Read as text so different Git line-ending policies are harmless.
    if 'motion' in spec['build']:
        if (not resolved_plugin_dir.is_relative_to(marketplace_root.resolve())
                or spec['build']['motion'] != 'native/Cargo.toml' or 'cargo' in spec['build']):
            raise ValueError('A policy companion requires a managed Marketplace plugin.')
        for name in ('live_v3.rs', 'motion_v1.rs'):
            policy = marketplace_root / 'shared/engine-policy/src' / name
            host = sdk.resolve() / 'src/AccessRelayStudio/RemotePlay/MediaEngine/src' / name
            if not host.is_file() or policy.read_text(encoding='utf-8') != host.read_text(encoding='utf-8'):
                raise SystemExit(f'Native policy ABI differs from the selected Studio SDK at {host}')
    contract = resolved_plugin_dir / 'native/src/live_v3.rs'
    if contract.is_file():
        canonical = sdk.resolve() / 'src/AccessRelayStudio/RemotePlay/MediaEngine/src/live_v3.rs'
        if not canonical.is_file() or canonical.read_text(encoding='utf-8') != contract.read_text(encoding='utf-8'):
            raise SystemExit(f'Live vision ABI differs from the selected Studio SDK at {canonical}')

    if publish:
        committed = subprocess.run(
            ['git', 'cat-file', '-e', f'HEAD:{relative_manifest}'],
            cwd=marketplace_root,
            capture_output=True,
            check=False,
        )
        if committed.returncode == 0:
            raise SystemExit(f'{pack_id}@{version} is already committed. Increment the plugin version before packaging a change.')
        try:
            validate_package_changelog(resolved_plugin_dir, pack_id, version)
        except ValueError as error:
            raise SystemExit(str(error)) from None
    elif target.exists():
        shutil.rmtree(target)

    if not skip_build:
        build_plugin_artifacts(resolved_plugin_dir, spec, sdk)

    target.mkdir(parents=True, exist_ok=True)
    manifest, cover_entry = stage_plugin_package(
        marketplace_root,
        resolved_plugin_dir,
        spec,
        target,
        sdk=sdk,
        version=version,
        runtime_override=runtime_override,
        model_cache=model_cache,
    )
    manifest_file = target / 'pack.json'
    manifest_bytes = (json.dumps(manifest, indent=2) + '\n').encode('utf-8')
    manifest_file.write_bytes(manifest_bytes)

    if publish:
        catalog_file = marketplace_root / 'catalog.json'
        catalog = json.loads(catalog_file.read_text(encoding='utf-8'))
        catalog_entry: dict[str, Any] = {
            'id': pack_id,
            'name': str(spec['name']),
            'description': str(spec['description']),
            'author': str(spec.get('author', 'AccessRelay')),
            'version': version,
            'kind': str(spec['kind']),
            'license': str(spec['license']),
            'manifestPath': relative_manifest,
            'manifestSha256': hashlib.sha256(manifest_bytes).hexdigest(),
            'tags': list(spec.get('tags', [])),
            'nativeCode': True,
        }
        for key in ('gameId', 'gameName', 'xboxTitleId'):
            if key in manifest:
                catalog_entry[key] = manifest[key]
        if spec.get('prerequisites'):
            catalog_entry['prerequisites'] = list(spec['prerequisites'])
        if cover_entry is not None:
            catalog_entry['coverPath'] = f'packages/{pack_id}/{version}/{cover_entry["path"]}'
            catalog_entry['coverSha256'] = cover_entry['sha256']

        entries: list[dict[str, Any]] = catalog['entries']
        for index, existing in enumerate(entries):
            if existing['id'] == pack_id:
                entries[index] = catalog_entry
                break
        else:
            entries.append(catalog_entry)
        catalog_file.write_text(json.dumps(catalog, indent=2) + '\n', encoding='utf-8', newline='\n')
        write_changelogs_catalog(marketplace_root, package_filter=pack_id)

    private = [a for a in manifest['assets'] if not a.get('shared')]
    total_bytes = sum(int(asset['bytes']) for asset in private)
    shared = ' plus the shared pose model' if len(private) != len(manifest['assets']) else ''
    suffix = ' (listed in catalog.json)' if publish else ' (not published)'
    size = f'{total_bytes / 1024:.1f} KiB' if total_bytes < 1024**2 else f'{total_bytes / 1024**2:.1f} MiB'
    print(f'SUCCESS {pack_id}@{version}: {len(private)} package assets, {size}{shared}.{suffix}')
    return target
