"""Exercise the catalogued native candidate via Studio's real Rust Provider on Windows.

From Marketplace, run python -B tools/generated_candidate.py --studio-tests <path to
the paired cargo test --lib --release --no-run executable> --scratch <private directory>.
Only run against trusted local checkouts. This executes the versioned native DLL.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
PLUGIN = 'nba2k27-auto-green'
TEST = 'vision::provider::checks::paired::generated::generated_candidate'


def fixture(module: str) -> dict:
    def event(at: int, sample: int = 0, *, invalid=False, stale=False) -> dict:
        context = {'armed': True, 'inputTimestamp': at - (100 if stale else 0), 'physical': {}}
        if sample or invalid:
            context.update(shotToken=7, shotStartedTimestamp=1020, holdStartedTimestamp=1020,
                           physical={'buttons': 16384}, assignedTriggerMask=16384,
                           triggerSample={'timestamp': 1020, 'movementHistory': [
                               {'timestamp': 1016, 'composedLeftX': 512}, {'timestamp': 1020}]})
        row = {'capture': at, 'context': context, 'rects': [], 'samples': sample, 'invalid': invalid}
        if sample:
            # A fresh 1280x720 canvas, filled by Studio from half-open rectangles in BGR.
            # Eight evenly spaced edges advance 11 px per 20 ms along the 172 px span.
            # Derive the deadline directly from geometry, independent of either ABI.
            edge = 350 - 11 * (sample - 1)
            row['rects'] = [
                [[621, 200, 660, 410], [175] * 3],
                [[623, 200, 658, 410], [85] * 3],
                [[623, 200, 658, 260], [50, 215, 60]],
                [[626, edge, 655, 410], [215] * 3],
            ]
            row['progress'] = (389 - edge) / 172
            if sample >= 4:
                row['time_ms'] = (edge - 217) * 20 / 11
        return row

    return {
        'synthetic': True, 'label': 'generated-linear-input', 'module': module,
        'profile': {
            'heightInches': 78, 'wingspanInches': 82, 'shotSpeed': 3, 'release1Percent': 60,
            'usesShotMeter': True, 'threePointRating': 85, 'nickname': 'Fixture', 'position': 'PG',
            'gamertag': 'Synthetic', 'meterReleaseType': 'Push', 'base': 'A',
            'upperRelease1': 'B', 'upperRelease2': 'C',
        },
        'settings': {
            'trainingCapture': {}, 'shootButton': 16384, 'minimumConfidence': 0.65,
            'maximumUncertaintyMs': 12, 'maximumShotDurationMs': 5000,
            'pluginAssistance': {'shotMeterGraphic': 'Arrow 2', 'inputMode': 'button',
                                 'trigger': 'x', 'holdMs': 0, 'poseDetection': False},
        },
        'events': [
            event(1000), *(event(1000 + n * 20, n) for n in range(1, 9)),
            event(1180, invalid=True, stale=True), event(1200, invalid=True),
            'reset', event(1220, 1), event(1240),
        ],
    }


def candidate() -> tuple[Path, str, str, str]:
    def git(*args: str) -> bytes:
        return subprocess.check_output(['git', *args], cwd=ROOT)

    revision = git('rev-parse', 'HEAD').decode().strip()
    catalog = json.loads(git('show', f'{revision}:catalog.json'))
    entry, = (row for row in catalog['entries'] if row['id'] == PLUGIN)
    version = json.loads(git('show', f'{revision}:plugins/nba2k27/{PLUGIN}/package.json'))['version']
    relative = f'packages/{PLUGIN}/{version}/pack.json'
    manifest = ROOT / relative
    if (entry['version'] != version or entry['manifestPath'] != relative
            or manifest.resolve() != manifest or not 0 < manifest.stat().st_size <= 16 << 20):
        raise ValueError('Expected a versioned checkout package matching the committed catalog.')
    raw = manifest.read_bytes()
    digest = hashlib.sha256(raw).hexdigest()
    pack = json.loads(raw)
    if (digest != entry['manifestSha256'].lower() or pack['id'] != PLUGIN or pack['version'] != version
            or pack['schemaVersion'] != 2 or pack['apiVersion'] != 2 or pack['gameId'] != PLUGIN
            or pack['runtime']['assembly'] != 'runtime/accessrelay_auto_green.dll'):
        raise ValueError('Manifest identity or digest differs from the catalog candidate.')
    asset, = (a for a in pack['assets'] if a['path'].replace('\\', '/').casefold()
              == pack['runtime']['assembly'].casefold())
    # Studio independently verifies the manifest and DLL under read locks before loading.
    print(f'Marketplace={revision} {PLUGIN}={version} pack={digest} dll={asset["sha256"]}', flush=True)
    return manifest, digest, asset['sha256'], Path(asset['path']).name


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--studio-tests', type=Path, required=True)
    parser.add_argument('--scratch', type=Path, required=True)
    args = parser.parse_args()
    binary = args.studio_tests.resolve(strict=True)
    manifest, pack_pin, dll_pin, module = candidate()
    args.scratch.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='generated-', dir=args.scratch.resolve()) as folder:
        data = Path(folder) / 'input.json'
        raw = json.dumps(fixture(module), sort_keys=True, separators=(',', ':')).encode()
        data.write_bytes(raw)
        pin = hashlib.sha256(raw).hexdigest()
        env = {k: v for k, v in os.environ.items() if not k.startswith('STUDIO_REPLAY_')}
        env.update(TEMP=folder, TMP=folder, TMPDIR=folder, STUDIO_REPLAY_SCRATCH=folder,
                   STUDIO_REPLAY_PACK=str(manifest), STUDIO_REPLAY_PACK_SHA256=pack_pin,
                   STUDIO_REPLAY_SHA256=dll_pin, STUDIO_REPLAY_PROFILE=str(data),
                   STUDIO_REPLAY_PROFILE_SHA256=pin, STUDIO_REPLAY_SETTINGS=str(data),
                   STUDIO_REPLAY_SETTINGS_SHA256=pin)
        print(f'Synthetic fixture={pin}', flush=True)
        output = subprocess.run(
            [str(binary), TEST, '--exact', '--ignored', '--nocapture', '--test-threads=1'],
            cwd=folder, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            timeout=60, text=True, errors='replace')
        print(output.stdout, end='')
        output.check_returncode()
        # libtest exits successfully for stale binaries matching zero tests.
        if ('generated candidate sequence verified' not in output.stdout
                or 'test result: ok. 1 passed;' not in output.stdout):
            raise RuntimeError('Expected exactly one completed paired candidate check.')


if __name__ == '__main__':
    main()
