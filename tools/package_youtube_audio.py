"""Build the YouTube links add-on package. It is written to artifacts/ unless --publish is given."""
import argparse, hashlib, json, os, re, shutil, subprocess
from pathlib import Path
from package_sources import implementation_files

ROOT = Path(__file__).resolve().parents[1]
PLUGIN = ROOT / 'plugins/youtube-audio'
RUNTIME_CONTRACT = 21
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--sdk', type=Path, default=Path(os.environ.get('ACCESSRELAY_SDK_ROOT', ROOT.parent / 'AccessRelayStudio-Source')))
parser.add_argument('--publish', action='store_true', help='Write to packages/ and list the add-on in catalog.json, which offers it to every Studio user.')
args = parser.parse_args()
project = PLUGIN / 'accessrelay.youtube-audio.csproj'
version = re.search(r'<Version>([^<]+)</Version>', project.read_text(encoding='utf-8'))[1]
relative = f'packages/youtube-audio/{version}'
if args.publish and subprocess.run(['git', 'cat-file', '-e', f'HEAD:{relative}/pack.json'], cwd=ROOT, capture_output=True).returncode == 0:
    raise SystemExit('This version is already committed. Increment the plugin version before packaging a change.')
subprocess.run(['dotnet', 'build', str(project), '-c', 'Release', '--nologo', '-v', 'minimal', f'-p:HostSdkRoot={args.sdk.resolve()}'], check=True)

target = (ROOT if args.publish else ROOT / 'artifacts') / relative
if target.exists(): shutil.rmtree(target)
assets = []
def add(data: bytes, path: str, kind: str):
    destination = target / path
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_bytes(data)
    assets.append(dict(path=path, kind=kind, bytes=len(data), sha256=hashlib.sha256(data).hexdigest()))
def text(path: Path) -> bytes: return path.read_bytes().replace(b'\r\n', b'\n')

add((PLUGIN / 'bin/Release/net10.0/accessrelay.youtube-audio.dll').read_bytes(), 'runtime/accessrelay.youtube-audio.dll', 'runtime')
for file in sorted((PLUGIN / 'notices').glob('*')): add(text(file), 'data/' + file.name, 'data')
sources = {file.relative_to(ROOT).as_posix(): hashlib.sha256(text(file)).hexdigest() for file in implementation_files(PLUGIN)}
add((json.dumps(dict(plugin='plugins/youtube-audio', contractVersion=RUNTIME_CONTRACT, sources=sources), indent=2) + '\n').encode(), 'data/source.json', 'data')

manifest = dict(
    schemaVersion=2, apiVersion=2, id='youtube-audio', version=version, name='YouTube links for Voice',
    description='Paste a YouTube link to use its audio for a voice. Use your own videos or ones you have permission to use. '
        "YouTube's terms restrict downloading. The first use downloads yt-dlp and Deno (68 MB). Needs a Studio version newer than 1.9.0-beta.63. Not affiliated with YouTube.",
    license='0BSD',
    runtime=dict(assembly='runtime/accessrelay.youtube-audio.dll', factory='AccessRelay.YouTubeAudio.YouTubeAudioFactory',
        uiEntry='', trainingEntry='', modelDirectory='', contractVersion=RUNTIME_CONTRACT),
    assets=assets, bindings=[], tuning=[], presets=[]
)
manifest_bytes = (json.dumps(manifest, indent=2) + '\n').encode()
(target / 'pack.json').write_bytes(manifest_bytes)
if args.publish:
    catalog_file = ROOT / 'catalog.json'
    catalog = json.loads(catalog_file.read_text(encoding='utf-8'))
    entry = dict(id=manifest['id'], name=manifest['name'], description=manifest['description'], author='AccessRelay', version=version,
        kind='plugin', license=manifest['license'], manifestPath=relative + '/pack.json',
        manifestSha256=hashlib.sha256(manifest_bytes).hexdigest(), tags=['voice', 'youtube', 'audio'], nativeCode=True)
    catalog['entries'] = [item for item in catalog['entries'] if item['id'] != entry['id']] + [entry]
    catalog_file.write_text(json.dumps(catalog, indent=2) + '\n', encoding='utf-8', newline='\n')
print(f'SUCCESS youtube-audio@{version}: {target.relative_to(ROOT).as_posix()}' + (' (listed in catalog.json)' if args.publish else ' (not published)'))
