"""Body pose is a checked dependency of a package, stored once at the library level."""
import hashlib
import json
import os
import re
import shutil
import stat
from pathlib import Path
from tempfile import NamedTemporaryFile

ASSET = 'capture-models/pose.onnx'


def pose_asset(root: Path) -> dict:
    spec = json.loads((root / 'shared/vision/pose.json').read_bytes())
    if (not re.fullmatch('[0-9a-f]{64}', spec['sha256']) or type(spec['bytes']) is not int
            or not 0 < spec['bytes'] <= 128 * 1024**2 or spec['inputSize'] != 416 or spec['keypoints'] != 17):
        raise ValueError('Invalid shared pose model pin or incompatible input/keypoint contract.')
    return dict(path=ASSET, kind='captureModel', bytes=spec['bytes'], sha256=spec['sha256'], shared=True)


def model_path(library: Path, asset: dict) -> Path:
    if not re.fullmatch('[0-9a-f]{64}', asset['sha256']):
        raise ValueError('Invalid shared pose model hash.')
    path = library / '.shared/vision' / asset['sha256'] / 'pose.onnx'
    for item in (path, path.parent, path.parents[1], path.parents[2], library):
        try:
            info = item.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError(f'Unexpected link in the shared model store: {item}')
    return path


def stage_pose(root: Path, library: Path) -> dict:
    asset = pose_asset(root)
    source = model_path(root / 'packages', asset)
    destination = model_path(library, asset)

    def verified(path: Path) -> bool:
        if not path.is_file() or path.stat().st_size != asset['bytes']:
            return False
        with path.open('rb') as stream:
            return hashlib.file_digest(stream, 'sha256').hexdigest() == asset['sha256']

    if not verified(source):
        raise ValueError(f'Missing or changed shared pose model: {source}')
    if destination == source or verified(destination):
        return asset
    destination.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=destination.parent, delete=False) as stream:
        temporary = Path(stream.name)
    try:
        with source.open('rb') as original, temporary.open('wb') as copy:
            shutil.copyfileobj(original, copy)
        if not verified(temporary):
            raise ValueError('The shared model changed during installation.')
        os.replace(temporary, destination)
    finally:
        temporary.unlink(missing_ok=True)
    return asset
