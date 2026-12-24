"""Build the independent NBA 2K27 Dribble Moves workspace."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
from package_sources import implementation_files

root = Path(__file__).resolve().parents[1]
identity = 'nba2k27-dribble-moves'
plugin = root / 'plugins' / identity
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--sdk', type=Path, default=Path(os.environ.get('ACCESSRELAY_SDK_ROOT', root.parent / 'AccessRelayStudio-Source')))
parser.add_argument('--skip-build', action='store_true')
args = parser.parse_args()
version = json.loads((plugin / 'package.json').read_text())['version']
target = root / 'packages' / identity / version
assert target.resolve().parent == root / 'packages' / identity
manifest = target / 'pack.json'
if subprocess.run(['git', 'cat-file', '-e', 'HEAD:' + manifest.relative_to(root).as_posix()], cwd=root, capture_output=True).returncode == 0:
    raise SystemExit('Increment the plugin version before changing a published build.')
if not args.skip_build:
    sdk = args.sdk.resolve()
    subprocess.run(['dotnet', 'build', '-c', 'Release', f'-p:HostSdkRoot={sdk}'], cwd=plugin, check=True)
    subprocess.run(['node', 'build-ui.mjs'], cwd=plugin, env=dict(os.environ, ACCESSRELAY_SDK_ROOT=str(sdk)), check=True)


def encode(value):
    return (json.dumps(value, indent=2) + chr(10)).encode()


def normalized(path):
    return path.read_bytes().replace(b'\r\n', b'\n')


assets = []
def add(path, kind, data):
    resource = target / path
    resource.parent.mkdir(parents=True, exist_ok=True)
    resource.write_bytes(data)
    assets.append(dict(path=path, kind=kind, bytes=len(data), sha256=hashlib.sha256(data).hexdigest()))


contract = 23
assembly = 'runtime/accessrelay.dribble.dll'
workflow = 'training/Check-Moves.py'
add(assembly, 'runtime', (plugin / 'bin/Release/net10.0/accessrelay.dribble.dll').read_bytes())
for file in sorted((plugin / 'dist/ui').glob('*.js')):
    add('ui/' + file.name, 'ui', normalized(file))
add(workflow, 'workflow', normalized(plugin / workflow))
sources = {p.relative_to(root).as_posix(): hashlib.sha256(normalized(p)).hexdigest() for p in implementation_files(plugin)}
add('data/source.json', 'data', encode(dict(plugin=plugin.relative_to(root).as_posix(), contractVersion=contract, sources=sources)))
metadata = dict(id=identity, gameId=identity, version=version, name='NBA 2K27 Dribble Moves', license='0BSD',
    description='Assign dribble moves to buttons, build combos and adjust timing in your controller profile. Works without Auto-Green. Intended for offline practice. Input scripts carry an account ban risk.')
runtime = dict(assembly=assembly, factory='AccessRelay.Dribble.DribbleFactory', uiEntry='ui/index.js',
    trainingEntry=workflow, modelDirectory='capture-models', contractVersion=contract)
manifest.write_bytes(encode(dict(schemaVersion=2, apiVersion=2, **metadata, visionAdapter='none', trainingAdapter='none',
    runtime=runtime, assets=assets, bindings=[], tuning=[], presets=[])))
catalog = root / 'catalog.json'
data = json.loads(catalog.read_bytes())
entry = dict(**metadata, author='AccessRelay', kind='plugin', nativeCode=True, tags=['nba2k27', 'dribble', 'lua', 'controller'],
    manifestPath=manifest.relative_to(root).as_posix(), manifestSha256=hashlib.sha256(manifest.read_bytes()).hexdigest())
data['entries'] = [item for item in data['entries'] if item['id'] != identity] + [entry]
catalog.write_bytes(encode(data))
print(f'SUCCESS {identity}@{version}: {len(assets)} assets.')
