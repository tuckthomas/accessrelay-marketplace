"""Current source inventory for a Marketplace or standalone plugin, derived from .csproj and pack-spec.json."""
from __future__ import annotations

import json
from pathlib import Path
import re
import tomllib
import xml.etree.ElementTree as ET


def _marketplace_shared_info(plugin: Path) -> tuple[Path, str] | None:
    if len(plugin.parents) >= 2 and plugin.parent.name == "plugins":
        shared = (plugin.parents[1] / "shared").resolve()
        if shared.is_dir():
            return shared, "../../shared/"
    if len(plugin.parents) >= 3 and plugin.parents[1].name == "plugins":
        shared = (plugin.parents[2] / "shared").resolve()
        if shared.is_dir():
            return shared, "../../../shared/"
    return None


def _shared_prefix(pattern: str) -> str | None:
    if pattern.startswith("../../../shared/"):
        return "../../../shared/"
    if pattern.startswith("../../shared/"):
        return "../../shared/"
    return None


def _split_include(item: ET.Element) -> list[str]:
    return [part.strip().replace("\\", "/") for part in item.get("Include", "").split(";") if part.strip()]


def _validate_shared_pattern(pattern: str, prefix: str) -> str:
    relative = pattern.removeprefix(prefix)
    parts = Path(relative).parts
    if not relative or ".." in parts or Path(relative).is_absolute():
        raise ValueError(f"Invalid shared source path: {pattern}")
    if relative == "vision" or relative.startswith("vision/"):
        raise ValueError(
            f"Use AccessRelayStudio.Core.VisionSharedModels instead of linking {prefix}vision/ in a plugin project."
        )
    return relative


def _validate_local_pattern(pattern: str) -> str:
    parts = Path(pattern).parts
    if ".." in parts or Path(pattern).is_absolute():
        raise ValueError(f"Plugin project references a path outside the plugin directory: {pattern}")
    return pattern


def _project_items(plugin: Path) -> list[tuple[Path, str]]:
    items: list[tuple[Path, str]] = []
    spec = plugin / "pack-spec.json"
    if spec.is_file() and "cargo" in json.loads(spec.read_bytes()).get("build", {}):
        return items
    for project in sorted(plugin.glob("*.csproj")):
        for item in ET.parse(project).iter():
            if item.tag not in {"Compile", "EmbeddedResource"}:
                continue
            for pattern in _split_include(item):
                items.append((project, pattern))
    return items


def native_library(plugin: Path, build: dict) -> str | None:
    """File name of the Rust library that a managed plugin calls, from build.nativeLibrary."""
    if "nativeLibrary" not in build:
        return None
    if build["nativeLibrary"] != "native/Cargo.toml" or "csproj" not in build:
        raise ValueError("build.nativeLibrary must be native/Cargo.toml in a managed plugin")
    for name in ("native/Cargo.toml", "native/Cargo.lock", "native/src/lib.rs"):
        if not (plugin / name).is_file():
            raise ValueError(f"missing {name}")
    library = tomllib.loads((plugin / "native/Cargo.toml").read_text(encoding="utf-8")).get("lib", {})
    if "cdylib" not in library.get("crate-type", []) or not re.fullmatch(r"[a-z0-9][a-z0-9_]*", library.get("name", "")):
        raise ValueError("native/Cargo.toml must name a cdylib library")
    return library["name"] + ".dll"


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
        if _shared_prefix(pattern) is not None:
            continue
        _validate_local_pattern(pattern)
        for file in plugin.glob(pattern):
            if file.is_file() and file.resolve().is_relative_to(plugin):
                files.add(file)

    spec_path = plugin / "pack-spec.json"
    if spec_path.is_file():
        spec = json.loads(spec_path.read_bytes())
        native = native_library(plugin, spec.get("build", {})) is not None
        if "cargo" in spec.get("build", {}):
            files.difference_update(plugin.glob("*.csproj"))
            native = True
        if native or "motion" in spec.get("build", {}):
            for pattern in ("native/Cargo.toml", "native/Cargo.lock", "native/build.rs", "native/src/**/*"):
                files.update(f for f in plugin.glob(pattern) if f.is_file() and f.resolve().is_relative_to(plugin))
            files.add(spec_path)
        workflow = str(spec.get("assets", {}).get("trainingGlob", ""))
        if workflow and _shared_prefix(workflow) is None:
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
    # Plugins cannot reference shared/vision/ or escape outside Marketplace's shared/ tree.
    plugin = plugin.resolve()
    info = _marketplace_shared_info(plugin)
    files: set[Path] = set()

    for _, pattern in _project_items(plugin):
        prefix = _shared_prefix(pattern)
        if prefix is None:
            continue
        relative = _validate_shared_pattern(pattern, prefix)
        if info is None or prefix != info[1]:
            raise ValueError(f"Invalid shared include prefix for plugin layout: {pattern}")
        shared = info[0]
        for file in shared.glob(relative):
            if file.is_file() and file.resolve().is_relative_to(shared):
                files.add(file)

    spec_path = plugin / "pack-spec.json"
    if spec_path.is_file():
        spec = json.loads(spec_path.read_bytes())
        workflow = str(spec.get("assets", {}).get("trainingGlob", ""))
        if "motion" in spec.get("build", {}):
            if info is None:
                raise ValueError("Native policies require the Marketplace shared SDK.")
            for folder in ("engine-policy", f"{plugin.parent.name}/engine"):
                root = (info[0] / folder).resolve()
                if not root.is_relative_to(info[0]):
                    raise ValueError("Invalid policy SDK reference.")
                for pattern in ("Cargo.toml", "src/**/*.rs"):
                    files.update(f for f in root.glob(pattern) if f.is_file() and f.resolve().is_relative_to(root))
        prefix = _shared_prefix(workflow)
        if prefix is not None:
            relative = _validate_shared_pattern(workflow, prefix)
            if info is None or prefix != info[1]:
                raise ValueError(f"Invalid shared workflow prefix for plugin layout: {workflow}")
            shared = info[0]
            path = (shared / relative).resolve()
            if not path.is_relative_to(shared) or not path.is_file() or path.suffix != ".py":
                raise ValueError(f"Invalid shared workflow path: {workflow}")
            files.add(path)

    return files
