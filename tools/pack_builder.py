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

from package_sources import implementation_files

MARKETPLACE_ROOT = Path(__file__).resolve().parents[1]
SPEC_FILENAME = 'pack-spec.json'
BINARY_IMAGE_SUFFIXES = ('.jpg', '.jpeg', '.png', '.webp')


def discover_plugin_specs(marketplace_root: Path = MARKETPLACE_ROOT) -> dict[str, tuple[Path, dict[str, Any]]]:
    """Return {pack_id: (plugin_dir, spec)} for every plugins/*/pack-spec.json."""
    plugins_root = marketplace_root / 'plugins'
    found: dict[str, tuple[Path, dict[str, Any]]] = {}
    if not plugins_root.is_dir():
        return found
    for spec_path in sorted(plugins_root.glob(f'*/{SPEC_FILENAME}')):
        plugin_dir = spec_path.parent
        spec = json.loads(spec_path.read_text(encoding='utf-8'))
        if spec.get('schemaVersion') != 1:
            raise SystemExit(f'Unsupported schemaVersion in {spec_path}: {spec.get("schemaVersion")!r}')
        pack_id = spec.get('id')
        if not isinstance(pack_id, str) or pack_id != plugin_dir.name:
            raise SystemExit(f'Plugin spec id {pack_id!r} in {spec_path} must match folder name {plugin_dir.name!r}.')
        found[pack_id] = (plugin_dir, spec)
    return dict(sorted(found.items()))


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


def build_plugin_artifacts(plugin_dir: Path, spec: dict[str, Any], sdk: Path) -> None:
    """Build the plugin .NET runtime assembly and optional UI bundle."""
    resolved_sdk = sdk.resolve()
    env = dict(os.environ, ACCESSRELAY_SDK_ROOT=str(resolved_sdk))
    build_cfg: dict[str, Any] = spec['build']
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
        raw = source.read_bytes()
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

    # 7. Capture models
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
    provenance_path = target / 'data/source.json'
    provenance_path.parent.mkdir(parents=True, exist_ok=True)
    provenance = {
        'plugin': f'plugins/{plugin_dir.name}',
        'contractVersion': contract_version,
        'sources': {
            file.relative_to(marketplace_root).as_posix(): hashlib.sha256(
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
    pack_id: str,
    *,
    marketplace_root: Path = MARKETPLACE_ROOT,
    sdk: Path,
    skip_build: bool = False,
    runtime_override: Path | None = None,
    model_cache: Path | None = None,
    publish: bool = True,
) -> Path:
    """Build and package a plugin into packages/ (updating catalog.json) or artifacts/packages/."""
    if runtime_override is not None and not skip_build:
        raise SystemExit('--runtime requires --skip-build.')
    plugin_dir, spec = load_plugin_spec(pack_id, marketplace_root)
    version = read_plugin_version(plugin_dir, spec)
    base_dir = (marketplace_root if publish else marketplace_root / 'artifacts') / 'packages'
    target = base_dir / pack_id / version
    assert target.resolve().is_relative_to(base_dir.resolve())

    relative_manifest = f'packages/{pack_id}/{version}/pack.json'
    if publish:
        committed = subprocess.run(
            ['git', 'cat-file', '-e', f'HEAD:{relative_manifest}'],
            cwd=marketplace_root,
            capture_output=True,
            check=False,
        )
        if committed.returncode == 0:
            raise SystemExit(f'{pack_id}@{version} is already committed. Increment the plugin version before packaging a change.')
    elif target.exists():
        shutil.rmtree(target)

    if not skip_build:
        build_plugin_artifacts(plugin_dir, spec, sdk)

    target.mkdir(parents=True, exist_ok=True)
    manifest, cover_entry = stage_plugin_package(
        marketplace_root,
        plugin_dir,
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

    total_bytes = sum(int(asset['bytes']) for asset in manifest['assets'])
    suffix = ' (listed in catalog.json)' if publish else ' (not published)'
    print(f'SUCCESS {pack_id}@{version}: {len(manifest["assets"])} checked implementation assets, {total_bytes / 1024**2:.1f} MiB.{suffix}')
    return target
