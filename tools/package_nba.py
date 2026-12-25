"""Build the NBA 2K27 Auto-Green add-on package (delegates to shared pack_builder)."""
import argparse
import os
from pathlib import Path

from pack_builder import MARKETPLACE_ROOT, publish_plugin_package

RUNTIME_CONTRACT = 23


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', type=Path, default=Path(os.environ.get('ACCESSRELAY_SDK_ROOT', MARKETPLACE_ROOT.parent / 'AccessRelayStudio-Source')))
    parser.add_argument('--model-cache', type=Path)
    parser.add_argument('--skip-build', action='store_true')
    parser.add_argument('--runtime', type=Path, help='Use a runtime from an isolated build when --skip-build is selected.')
    args = parser.parse_args()
    publish_plugin_package(
        'nba2k27-auto-green',
        marketplace_root=MARKETPLACE_ROOT,
        sdk=args.sdk,
        skip_build=args.skip_build,
        runtime_override=args.runtime,
        model_cache=args.model_cache,
        publish=True,
    )


if __name__ == '__main__':
    main()
