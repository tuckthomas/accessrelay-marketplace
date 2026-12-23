"""Build a Lua script pack from scripts/<game>/<pack>/ and optionally list it in the catalog."""
import argparse
import json
import shutil
from pathlib import Path
from script_packs import ROOT, build, listing, package_path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('folder', type=Path, help='The folder that contains pack.source.json.')
parser.add_argument('--list', action='store_true', help='Add or replace the catalog listing. This makes the pack public once pushed.')
args = parser.parse_args()

source, files = build(args.folder.resolve())
catalog_file = ROOT / 'catalog.json'
catalog = json.loads(catalog_file.read_text(encoding='utf-8'))
entry = listing(source, files)
package = package_path(source)
listed = next((item for item in catalog['entries'] if item['id'] == source['id']), None)
if listed and listed['version'] == source['version'] and listed['manifestSha256'] != entry['manifestSha256']:
    raise SystemExit(f"{source['id']} {source['version']} is already listed with other contents. Choose a new version.")

if package.exists(): shutil.rmtree(package)
for name, data in files.items():
    target = package / name
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(data)
if args.list:
    # The catalog offers one version of each package. Other listings stay as they are.
    if listed: catalog['entries'][catalog['entries'].index(listed)] = entry
    else: catalog['entries'].append(entry)
    catalog_file.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + '\n', encoding='utf-8', newline='\n')
print(f"Built {package.relative_to(ROOT).as_posix()} ({'listed' if args.list else 'not listed'}).")
