"""Shared rules for building a Lua script pack from scripts/<game>/<pack>/."""
import hashlib
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FIELDS = {'id', 'version', 'name', 'gameId', 'license', 'description', 'scripts', 'tuning', 'presets', 'listing'}


def script_pack_folders():
    return sorted(file.parent for file in (ROOT / 'scripts').glob('*/*/pack.source.json'))


def build(folder):
    """Return the source description and every package file as bytes. Output does not depend on local line endings."""
    source = json.loads((folder / 'pack.source.json').read_text(encoding='utf-8'))
    assert set(source) == FIELDS, 'pack.source.json fields: ' + ', '.join(sorted(set(source) ^ FIELDS))
    assert source['gameId'] == folder.parent.name, 'The pack must be in its game folder.'
    for key in ('id', 'version'):
        assert re.fullmatch(r'[a-z0-9][a-z0-9._-]{0,39}', source[key]), key
    written = {file.stem for file in (folder / 'scripts').glob('*.lua')}
    assert written == set(source['scripts']) and len(written) == len(source['scripts']), \
        'Scripts listed and present must match: ' + ', '.join(sorted(written ^ set(source['scripts'])))
    files = {f'scripts/{name}.lua': (folder / 'scripts' / f'{name}.lua').read_bytes().replace(b'\r\n', b'\n')
             for name in source['scripts']}
    manifest = dict(schemaVersion=1, apiVersion=1, id=source['id'], version=source['version'], name=source['name'],
        description=source['description'], license=source['license'], gameId=source['gameId'], visionAdapter='none',
        assets=[dict(path=path, kind='lua', bytes=len(data), sha256=hashlib.sha256(data).hexdigest()) for path, data in files.items()],
        # Players choose their own buttons in Studio.
        bindings=[], tuning=source['tuning'], presets=source['presets'])
    files['pack.json'] = (json.dumps(manifest, indent=2, ensure_ascii=False) + '\n').encode('utf-8')
    return source, files


def package_path(source):
    return ROOT / 'packages' / source['id'] / source['version']


def listing(source, files):
    return dict(id=source['id'], name=source['name'], description=source['description'], author=source['listing']['author'],
        version=source['version'], kind='script', gameId=source['gameId'], license=source['license'],
        manifestPath=f"packages/{source['id']}/{source['version']}/pack.json",
        manifestSha256=hashlib.sha256(files['pack.json']).hexdigest(), tags=source['listing']['tags'])


def check(folder):
    """The committed package must be exactly what its source builds."""
    source, files = build(folder)
    package = package_path(source)
    present = {file.relative_to(package).as_posix(): file.read_bytes() for file in package.rglob('*') if file.is_file()}
    assert present == files, f'{package.relative_to(ROOT).as_posix()} does not match its source. Run tools/package_scripts.py.'
    return source, files
