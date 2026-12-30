"""Scaffold a new AccessRelay Marketplace vision plugin from templates/vision-plugin/."""
from __future__ import annotations

import argparse
from datetime import date
import json
import re
import shutil
from pathlib import Path

MARKETPLACE_ROOT = Path(__file__).resolve().parents[1]
TEMPLATE_ROOT = MARKETPLACE_ROOT / "templates" / "vision-plugin"
ID_PATTERN = re.compile(r"^[a-z0-9][a-z0-9._-]{0,59}$")
VERSION_PATTERN = re.compile(r"^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$")
LEFTOVER_TOKEN_PATTERN = re.compile(r"__[A-Z][A-Z0-9_]+__")


def to_pascal_case(plugin_id: str) -> str:
    parts = [part for part in re.split(r"[._-]+", plugin_id) if part]
    pascal = "".join(part[0].upper() + part[1:] for part in parts)
    if not pascal:
        raise ValueError(f"Could not derive a C# class prefix from id {plugin_id!r}.")
    if pascal[0].isdigit():
        pascal = "Game" + pascal
    return pascal


def to_display_name(plugin_id: str) -> str:
    return " ".join(part.capitalize() for part in re.split(r"[._-]+", plugin_id) if part)


def validate_plugin_id(plugin_id: str) -> str:
    if not ID_PATTERN.fullmatch(plugin_id):
        raise ValueError(
            f"Invalid plugin id {plugin_id!r}. Must match {ID_PATTERN.pattern} (lowercase ASCII, digits, '.', '_', '-')."
        )
    if ".." in plugin_id:
        raise ValueError(f"Invalid plugin id {plugin_id!r}: '..' is not allowed.")
    return plugin_id


def scaffold_plugin(
    plugin_id: str,
    *,
    name: str | None = None,
    description: str | None = None,
    game_tag: str | None = None,
    game_name: str | None = None,
    version: str = "0.1.0",
    group: str | None = None,
    xbox_title_ids: list[int] | None = None,
    library_title_id: int | None = None,
    output_dir: Path | None = None,
    template_root: Path = TEMPLATE_ROOT,
    force: bool = False,
) -> Path:
    validate_plugin_id(plugin_id)
    if not VERSION_PATTERN.fullmatch(version):
        raise ValueError(f"Invalid version {version!r}. Expected semantic version such as '0.1.0'.")
    if not template_root.is_dir():
        raise FileNotFoundError(f"Template directory not found: {template_root}")

    resolved_name = (name or to_display_name(plugin_id)).strip()
    if not resolved_name:
        raise ValueError("Plugin name cannot be empty.")
    resolved_description = (
        description or f"Live vision assistance plugin for {resolved_name}."
    ).strip()
    resolved_tag = (game_tag or plugin_id).strip()
    class_prefix = to_pascal_case(plugin_id)
    namespace = f"AccessRelay.{class_prefix}"
    assembly_name = f"accessrelay.{plugin_id}"
    activation_ids = list(dict.fromkeys(xbox_title_ids or []))
    if library_title_id is None and activation_ids:
        library_title_id = activation_ids[0]
    for title_id in [*activation_ids, library_title_id]:
        if title_id is not None and (type(title_id) is not int or not 0 < title_id <= 0xffffffff):
            raise ValueError("Xbox title IDs must be positive 32-bit integers.")

    replacements = {
        "__PLUGIN_ID__": plugin_id,
        "__PLUGIN_NAME__": resolved_name,
        "__PLUGIN_DESCRIPTION__": resolved_description,
        "__GAME_TAG__": resolved_tag,
        "__NAMESPACE__": namespace,
        "__CLASS_PREFIX__": class_prefix,
        "__ASSEMBLY_NAME__": assembly_name,
        "__VERSION__": version,
        "__DATE__": date.today().isoformat(),
        "__XBOX_TITLE_IDS_JSON__": json.dumps(activation_ids, indent=2),
    }

    if group is not None:
        validate_plugin_id(group)
    target = (
        output_dir.resolve()
        if output_dir is not None
        else (MARKETPLACE_ROOT / "plugins" / group / plugin_id if group else MARKETPLACE_ROOT / "plugins" / plugin_id)
    )
    nested_in_group = output_dir is None and group is not None
    if target.exists():
        if not force:
            raise FileExistsError(f"Target directory already exists: {target}. Pass --force to overwrite.")
        shutil.rmtree(target)
    target.mkdir(parents=True, exist_ok=True)

    for source in sorted(template_root.rglob("*")):
        if not source.is_file():
            continue
        rel = source.relative_to(template_root).as_posix()
        if rel.endswith(".tmpl"):
            rel = rel[:-5]
        for token, value in replacements.items():
            rel = rel.replace(token, value)
        content = source.read_text(encoding="utf-8")
        for token, value in replacements.items():
            content = content.replace(token, value)
        if nested_in_group and rel.endswith((".csproj", ".mjs", ".json", ".ts")):
            content = content.replace("../../../../../AccessRelayStudio-Source", "../../../../../../AccessRelayStudio-Source")
            content = content.replace("../../../AccessRelayStudio-Source", "../../../../AccessRelayStudio-Source")
            content = content.replace("../../shared/", "../../../shared/")
        if rel == "pack-spec.json":
            spec = json.loads(content)
            if game_name:
                spec["gameName"] = game_name.strip()
            if library_title_id is not None:
                spec["xboxTitleId"] = library_title_id
            content = json.dumps(spec, indent=2) + "\n"
        leftover = LEFTOVER_TOKEN_PATTERN.findall(rel + "\n" + content)
        if leftover:
            raise ValueError(f"Unreplaced template token(s) {sorted(set(leftover))} in {rel}.")
        destination = target / rel
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_text(content, encoding="utf-8", newline="\n")

    return target


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plugin_id", help="Lowercase plugin ID (e.g. madden27-kicking)")
    parser.add_argument("--name", help="Display name (defaults to Title Case of plugin_id)")
    parser.add_argument("--description", help="Short Marketplace description")
    parser.add_argument("--game-tag", help="Shared game tag for catalog filtering (defaults to plugin_id)")
    parser.add_argument("--game-name", help="Game title displayed on Marketplace and Add-ons cards")
    parser.add_argument("--version", default="0.1.0", help="Initial semantic version (default: 0.1.0)")
    parser.add_argument("--xbox-title-id", type=int, action="append", default=[], help="Xbox auto-selection ID (repeatable, first also supplies Library art)")
    parser.add_argument("--library-title-id", type=int, help="Xbox title ID for Library art without enabling auto-selection")
    parser.add_argument("--group", help="Optional folder group under plugins/ (e.g. my-game, studio)")
    parser.add_argument("--output-dir", type=Path, help="Optional target directory override")
    parser.add_argument("--force", action="store_true", help="Overwrite an existing target directory")
    args = parser.parse_args(argv)

    target = scaffold_plugin(
        args.plugin_id,
        name=args.name,
        description=args.description,
        game_tag=args.game_tag,
        game_name=args.game_name,
        version=args.version,
        group=args.group,
        xbox_title_ids=args.xbox_title_id,
        library_title_id=args.library_title_id,
        output_dir=args.output_dir,
        force=args.force,
    )
    rel = target.relative_to(MARKETPLACE_ROOT).as_posix() if target.is_relative_to(MARKETPLACE_ROOT) else str(target)
    print(f"SUCCESS Scaffolded vision plugin '{args.plugin_id}' at {rel}")
    if not args.game_name:
        print(f"Set gameName in {rel}/pack-spec.json before packaging.")
    print("\nNext steps:")
    print("  1. pnpm install")
    print(f"  2. python tools/package_plugin.py {args.plugin_id} --sdk ../AccessRelayStudio-Source --artifacts-only")
    print(f"  3. dotnet run --project {rel}/tests/Core/PluginVerification.csproj -c Release")
    print(f"  4. pnpm --dir {rel} test")
    print(f"  5. python tools/validate.py  (after publishing without --artifacts-only)")
    print(f"  6. python ../scripts/update-local-plugins.py --plugin {args.plugin_id}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
