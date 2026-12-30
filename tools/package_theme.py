"""Build a theme package from themes/<id>. It is written to artifacts/ unless --publish is given."""
import argparse, hashlib, json, re, shutil, subprocess
from pathlib import Path
from changelogs import validate_package_changelog, write_changelogs_catalog

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('id', help='Folder name in themes/.')
parser.add_argument('--publish', action='store_true', help='Write to packages/ and list the theme in themes.json, which offers it to every Studio user.')
args = parser.parse_args()
if not re.fullmatch(r'[a-z0-9][a-z0-9_-]{0,59}', args.id):
    raise SystemExit('Use a folder name from themes/.')
source = ROOT / 'themes' / args.id
listing = json.loads((source / 'listing.json').read_text(encoding='utf-8'))
colors = json.dumps(json.loads((source / 'theme.json').read_text(encoding='utf-8')), indent=2).encode() + b'\n'
cover = (source / 'cover.jpg').read_bytes()
version = listing['version']
relative = f'packages/{args.id}/{version}'
if args.publish:
    if subprocess.run(['git', 'cat-file', '-e', f'HEAD:{relative}/pack.json'], cwd=ROOT, capture_output=True).returncode == 0:
        raise SystemExit('This version is already committed. Increase the version in listing.json before packaging a change.')
    try:
        validate_package_changelog(source, args.id, version)
    except ValueError as error:
        raise SystemExit(str(error)) from None

manifest = json.dumps({
    'schemaVersion': 1, 'apiVersion': 1, 'id': args.id, 'version': version, 'name': listing['name'],
    'description': listing['description'], 'license': listing['license'],
    'assets': [{'path': 'theme/theme.json', 'kind': 'theme', 'bytes': len(colors), 'sha256': hashlib.sha256(colors).hexdigest()}],
}, indent=2).encode() + b'\n'
target = (ROOT if args.publish else ROOT / 'artifacts') / relative
if target.exists(): shutil.rmtree(target)
for path, data in (('theme/theme.json', colors), ('data/cover.jpg', cover), ('pack.json', manifest)):
    (target / path).parent.mkdir(parents=True, exist_ok=True)
    (target / path).write_bytes(data)

if args.publish:
    file = ROOT / 'themes.json'
    themes = json.loads(file.read_text(encoding='utf-8'))
    entry = {
        'id': args.id, 'name': listing['name'], 'description': listing['description'], 'author': listing['author'], 'version': version,
        'kind': 'theme', 'license': listing['license'], 'manifestPath': f'{relative}/pack.json',
        'manifestSha256': hashlib.sha256(manifest).hexdigest(), 'tags': listing['tags'],
        'coverPath': f'{relative}/data/cover.jpg', 'coverSha256': hashlib.sha256(cover).hexdigest(),
    }
    themes['entries'] = sorted([item for item in themes['entries'] if item['id'] != args.id] + [entry], key=lambda item: item['id'])
    file.write_text(json.dumps(themes, indent=2) + '\n', encoding='utf-8', newline='\n')
    write_changelogs_catalog(ROOT)
print(f'Packaged {listing["name"]} {version} in {target.relative_to(ROOT).as_posix()}.')
