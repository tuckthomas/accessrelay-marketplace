"""Build and package any Marketplace or standalone plugin declared by pack-spec.json."""
from __future__ import annotations

import argparse
import os
from pathlib import Path

from pack_builder import MARKETPLACE_ROOT, discover_plugin_specs, publish_plugin_package, read_plugin_version


def main() -> None:
    default_sdk = Path(os.environ.get('ACCESSRELAY_SDK_ROOT', MARKETPLACE_ROOT.parent / 'AccessRelayStudio-Source'))
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('pack_id', nargs='?', help='Plugin id under plugins/<id>/pack-spec.json.')
    parser.add_argument('--plugin-dir', type=Path, help='Package a standalone plugin folder outside plugins/ (requires --artifacts-only).')
    parser.add_argument('--out', type=Path, help='Optional output packages root directory (used with --artifacts-only).')
    parser.add_argument('--list', action='store_true', help='List available plugins and their versions.')
    parser.add_argument('--sdk', type=Path, default=default_sdk, help='Path to AccessRelayStudio-Source.')
    parser.add_argument('--model-cache', type=Path, help='Optional capture model cache directory.')
    parser.add_argument('--skip-build', action='store_true', help='Reuse already-built runtime and UI outputs.')
    parser.add_argument('--runtime', type=Path, help='Use a runtime assembly from an isolated build (requires --skip-build).')
    parser.add_argument('--artifacts-only', action='store_true', help='Write to artifacts/packages/ (or --out) without updating packages/ or catalog.json.')
    args = parser.parse_args()

    if args.list:
        for pack_id, (plugin_dir, spec) in discover_plugin_specs(MARKETPLACE_ROOT).items():
            version = read_plugin_version(plugin_dir, spec)
            print(f'{pack_id}\t{version}\t{spec["name"]}')
        return

    if args.plugin_dir and args.pack_id:
        parser.error('Pass either pack_id or --plugin-dir, not both.')
    if not args.plugin_dir and not args.pack_id:
        parser.error('pack_id or --plugin-dir is required unless --list is specified.')
    if args.plugin_dir and not args.artifacts_only:
        parser.error('--plugin-dir requires --artifacts-only.')
    if args.out and not args.artifacts_only:
        parser.error('--out requires --artifacts-only.')

    publish_plugin_package(
        args.pack_id,
        plugin_dir=args.plugin_dir,
        output_root=args.out,
        marketplace_root=MARKETPLACE_ROOT,
        sdk=args.sdk,
        skip_build=args.skip_build,
        runtime_override=args.runtime,
        model_cache=args.model_cache,
        publish=not args.artifacts_only,
    )


if __name__ == '__main__':
    main()
