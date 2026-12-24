"""Build the independent NBA 2K27 Dribble Moves workspace (delegates to shared pack_builder)."""
import argparse
import os
from pathlib import Path

from pack_builder import MARKETPLACE_ROOT, publish_plugin_package


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', type=Path, default=Path(os.environ.get('ACCESSRELAY_SDK_ROOT', MARKETPLACE_ROOT.parent / 'AccessRelayStudio-Source')))
    parser.add_argument('--skip-build', action='store_true')
    args = parser.parse_args()
    publish_plugin_package(
        'nba2k27-dribble-moves',
        marketplace_root=MARKETPLACE_ROOT,
        sdk=args.sdk,
        skip_build=args.skip_build,
        publish=True,
    )


if __name__ == '__main__':
    main()
