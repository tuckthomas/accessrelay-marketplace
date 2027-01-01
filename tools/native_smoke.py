"""Smoke-test the six trusted local Experimental packages on Windows x64.

From Marketplace run python tools/native_smoke.py --sdk ../AccessRelayStudio-Source
after building the six artifacts-only packages. This never installs a package,
updates a catalog, opens a device, or reads Studio user profiles. It does run
the native binaries, so only use a checkout and release builds you trust.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from pack_builder import MARKETPLACE_ROOT, discover_plugin_specs, read_plugin_version
from plugin_structure import read_asset_bytes


CANDIDATES = {
    'nba2k27-auto-green': 38,
    'nba2k27-autopilot': 40,
    'nba2k27-lockdown-defender': 36,
    'nba2k27-dribble-moves': 36,
    'gta-vi-deadeye': 32,
    'gta-vi-legwork': 32,
}


def copy_interfaces(sdk: Path, scratch: Path, auto_green: Path) -> None:
    engine = sdk / 'src/AccessRelayStudio/RemotePlay/MediaEngine/src'
    for name in ('live_v3.rs', 'motion_v1.rs'):
        expected = (engine / name).read_text(encoding='utf-8')
        copies = [MARKETPLACE_ROOT / 'shared/engine-policy/src' / name]
        if name == 'live_v3.rs':
            copies.append(auto_green / 'native/src' / name)
        for path in copies:
            if path.read_text(encoding='utf-8') != expected:
                raise ValueError(f'{path} differs from the paired Studio SDK.')
        (scratch / name).write_text(expected, encoding='utf-8', newline='\n')


def copy_native(plugin: Path, spec: dict, packages: Path, scratch: Path) -> None:
    pack_id = spec['id']
    version = read_plugin_version(plugin, spec)
    package = (packages / pack_id / version).resolve()
    if package.parent != (packages / pack_id) or package.name != version:
        raise ValueError(f'Invalid package location for {pack_id}.')
    manifest = json.loads((package / 'pack.json').read_bytes())
    runtime = spec['runtime']
    if (manifest['schemaVersion'] != 2 or manifest['apiVersion'] != 2
            or manifest['id'] != pack_id or manifest['version'] != version
            or manifest.get('gameId') != pack_id or spec.get('gameId') != pack_id
            or manifest['runtime'] != runtime or runtime['contractVersion'] != CANDIDATES[pack_id]):
        raise ValueError(f'{pack_id} has a stale or incompatible runtime declaration.')
    name = runtime['assembly']
    data = checked_runtime(package, manifest, plugin, name, plugin / spec['build']['assembly'])
    if 'motion' in spec['build']:
        name = f'runtime/{pack_id}-motion.dll'
        built = plugin / 'native/target/release' / (pack_id.replace('-', '_') + '_motion.dll')
        data = checked_runtime(package, manifest, plugin, name, built)
    (scratch / f'{pack_id}.dll').write_bytes(data)
    print(f'VERIFIED {pack_id}@{version} {name} ({len(data)} bytes)', flush=True)


def checked_runtime(package: Path, manifest: dict, plugin: Path, name: str, built: Path) -> bytes:
    if (not name.startswith('runtime/') or not name.endswith('.dll')
            or (package / name).resolve().parent != package / 'runtime'
            or not built.resolve().is_relative_to(plugin.resolve())):
        raise ValueError(f'Invalid runtime location for {manifest["id"]}.')
    assets = [item for item in manifest['assets'] if item['path'].casefold() == name.casefold()]
    if (len(assets) != 1 or assets[0]['path'] != name
            or assets[0]['kind'] != 'runtime' or assets[0].get('shared')):
        raise ValueError(f'Expected a single private runtime for {name}.')
    data = read_asset_bytes(package / name, 'runtime')
    if (type(assets[0]['bytes']) is not int or len(data) != assets[0]['bytes']
            or hashlib.sha256(data).hexdigest() != assets[0]['sha256']):
        raise ValueError(f'Package verification failed for {name}.')
    if data != read_asset_bytes(built, 'runtime'):
        raise ValueError(f'Rebuild or repackage {name} to match the local release image.')
    return data


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', type=Path, default=Path(os.environ.get(
        'ACCESSRELAY_SDK_ROOT', MARKETPLACE_ROOT.parent / 'AccessRelayStudio-Source')))
    parser.add_argument('--packages', type=Path, default=MARKETPLACE_ROOT / 'artifacts/packages')
    parser.add_argument('--abi-only', action='store_true',
                        help='Check load, identity, open, close, unload and reopen without any frames.')
    args = parser.parse_args()
    if os.name != 'nt':
        parser.error('This fixture loads Windows DLLs.')
    rustc = shutil.which('rustc')
    if rustc is None:
        parser.error('A Windows x64 Rust toolchain is required.')
    plugins = discover_plugin_specs()
    with tempfile.TemporaryDirectory(prefix='native-smoke-') as folder:
        scratch = Path(folder).resolve()
        copy_interfaces(args.sdk.resolve(), scratch, plugins['nba2k27-auto-green'][0])
        for candidate in CANDIDATES:
            copy_native(*plugins[candidate], args.packages.resolve(), scratch)
        shutil.copyfile(Path(__file__).with_suffix('.rs'), scratch / 'native_smoke.rs')
        subprocess.run([rustc, '--edition', '2024', '-C', 'codegen-units=1', 'native_smoke.rs'],
                       cwd=scratch, check=True)
        command = [str(scratch / 'native_smoke.exe')]
        if args.abi_only:
            command.append('--abi-only')
        subprocess.run(command, cwd=scratch, check=True)


if __name__ == '__main__':
    main()
