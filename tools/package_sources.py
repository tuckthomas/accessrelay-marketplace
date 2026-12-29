"""Current source inventory for a Marketplace or standalone plugin, derived from .csproj and pack-spec.json."""
from __future__ import annotations

import json
from pathlib import Path
import xml.etree.ElementTree as ET


def _marketplace_shared_root(plugin: Path) -> Path | None:
    if len(plugin.parents) >= 2 and plugin.parent.name == "plugins":
        shared = (plugin.parents[1] / "shared").resolve()
        if shared.is_dir():
            return shared
    return None


def _split_include(item: ET.Element) -> list[str]:
    return [part.strip().replace("\\", "/") for part in item.get("Include", "").split(";") if part.strip()]


def _validate_shared_pattern(pattern: str) -> str:
    relative = pattern.removeprefix("../../shared/")
    parts = Path(relative).parts
    if not relative or ".." in parts or Path(relative).is_absolute():
        raise ValueError(f"Invalid shared source path: {pattern}")
    if relative == "vision" or relative.startswith("vision/"):
        raise ValueError(
            "Use AccessRelayStudio.Core.VisionSharedModels instead of linking ../../shared/vision/ in a plugin project."
        )
    return relative


def _validate_local_pattern(pattern: str) -> str:
    parts = Path(pattern).parts
    if ".." in parts or Path(pattern).is_absolute():
        raise ValueError(f"Plugin project references a path outside the plugin directory: {pattern}")
    return pattern


def _project_items(plugin: Path) -> list[tuple[Path, str]]:
    items: list[tuple[Path, str]] = []
    for project in sorted(plugin.glob("*.csproj")):
        for item in ET.parse(project).iter():
            if item.tag not in {"Compile", "EmbeddedResource"}:
                continue
            for pattern in _split_include(item):
                items.append((project, pattern))
    return items


def implementation_files(plugin: Path) -> list[Path]:
    # Derive the hashed inventory strictly from standard plugin files, .csproj items,
    # and pack-spec.json declarations so adding a new plugin never requires editing tools/.
    plugin = plugin.resolve()
    files: set[Path] = {*plugin.glob("package.json"), *plugin.glob("build-ui.mjs"), *plugin.glob("*.csproj")}
    ui_dir = plugin / "ui"
    if ui_dir.is_dir():
        for pattern in ("*.tsx", "*.ts"):
            files.update(f for f in ui_dir.rglob(pattern) if f.is_file() and f.resolve().is_relative_to(plugin))

    for _, pattern in _project_items(plugin):
        if pattern.startswith("../../shared/"):
            continue
        _validate_local_pattern(pattern)
        for file in plugin.glob(pattern):
            if file.is_file() and file.resolve().is_relative_to(plugin):
                files.add(file)

    spec_path = plugin / "pack-spec.json"
    if spec_path.is_file():
        spec = json.loads(spec_path.read_bytes())
        workflow = str(spec.get("assets", {}).get("trainingGlob", ""))
        if workflow and not workflow.startswith("../../shared/"):
            _validate_local_pattern(workflow)
            for file in plugin.glob(workflow):
                if file.is_file() and file.resolve().is_relative_to(plugin) and file.suffix == ".py":
                    files.add(file)
        for raw_glob in spec.get("assets", {}).get("sourceGlobs", []):
            pattern = str(raw_glob).replace("\\", "/")
            _validate_local_pattern(pattern)
            for file in plugin.glob(pattern):
                if file.is_file() and file.resolve().is_relative_to(plugin):
                    files.add(file)
        trainer_file = spec.get("controllerTrainerFile")
        if trainer_file:
            _validate_local_pattern(str(trainer_file).replace("\\", "/"))
            candidate = (plugin / str(trainer_file)).resolve()
            if candidate.is_file() and candidate.is_relative_to(plugin):
                files.add(candidate)

    files.update(shared_sources(plugin))
    return sorted(files)


def shared_sources(plugin: Path) -> set[Path]:
    # Hash opt-in shared code and embedded metadata referenced by .csproj or pack-spec.json.
    # Plugins cannot reference ../../shared/vision/ or escape outside Marketplace's shared/ tree.
    plugin = plugin.resolve()
    shared = _marketplace_shared_root(plugin)
    files: set[Path] = set()

    for _, pattern in _project_items(plugin):
        if not pattern.startswith("../../shared/"):
            continue
        relative = _validate_shared_pattern(pattern)
        if shared is None:
            raise ValueError(f"Standalone plugins cannot reference ../../shared/: {pattern}")
        for file in shared.glob(relative):
            if file.is_file() and file.resolve().is_relative_to(shared):
                files.add(file)

    spec_path = plugin / "pack-spec.json"
    if spec_path.is_file():
        spec = json.loads(spec_path.read_bytes())
        workflow = str(spec.get("assets", {}).get("trainingGlob", ""))
        if workflow.startswith("../../shared/"):
            relative = _validate_shared_pattern(workflow)
            if shared is None:
                raise ValueError(f"Standalone plugins cannot reference ../../shared/: {workflow}")
            path = (shared / relative).resolve()
            if not path.is_relative_to(shared) or not path.is_file() or path.suffix != ".py":
                raise ValueError(f"Invalid shared workflow path: {workflow}")
            files.add(path)

    return files
