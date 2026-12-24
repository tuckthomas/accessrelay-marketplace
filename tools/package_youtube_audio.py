"""Build the YouTube links add-on package. Written to artifacts/ unless --publish is given."""
import argparse
import os
from pathlib import Path

from pack_builder import MARKETPLACE_ROOT, publish_plugin_package

RUNTIME_CONTRACT = 21


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', type=Path, default=Path(os.environ.get('ACCESSRELAY_SDK_ROOT', MARKETPLACE_ROOT.parent / 'AccessRelayStudio-Source')))
    parser.add_argument('--skip-build', action='store_true')
    parser.add_argument('--publish', action='store_true', help='Write to packages/ and list the add-on in catalog.json, which offers it to every Studio user.')
    args = parser.parse_args()
    publish_plugin_package(
        'youtube-audio',
        marketplace_root=MARKETPLACE_ROOT,
        sdk=args.sdk,
        skip_build=args.skip_build,
        publish=args.publish,
    )


if __name__ == '__main__':
    main()
