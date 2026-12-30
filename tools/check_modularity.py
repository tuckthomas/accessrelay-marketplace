"""Enforce plugin modularity: neutral core tooling, no shared/vision linking, and SDK pose pin parity."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET

CORE_TOOLS = (
    "tools/changelogs.py",
    "tools/package_sources.py",
    "tools/pack_builder.py",
    "tools/plugin_structure.py",
    "tools/package_plugin.py",
    "tools/validate.py",
    "tools/new_plugin.py",
)

FORBIDDEN_TOOL_TOKENS = (
    "nba2k27",
    "dribble-moves",
    "quick-stop",
    "gta-vi",
    "auto-green",
    "deadeye",
    "legwork",
    "lockdown-defender",
    "autopilot",
    "youtube-audio",
    "development-workshop",
)


def _split_include(item: ET.Element) -> list[str]:
    return [part.strip().replace("\\", "/") for part in item.get("Include", "").split(";") if part.strip()]


def check_core_tooling(root: Path) -> list[str]:
    errors: list[str] = []
    for rel in CORE_TOOLS:
        path = root / rel
        if not path.is_file():
            continue
        text = path.read_text(encoding="utf-8").lower()
        for token in FORBIDDEN_TOOL_TOKENS:
            if token in text:
                errors.append(f"{rel}: hardcoded plugin/game token {token!r} violates core tooling modularity")
    return errors


def check_plugin_projects(root: Path) -> list[str]:
    errors: list[str] = []
    plugins_dir = root / "plugins"
    if not plugins_dir.is_dir():
        return errors
    from plugin_structure import discover_plugin_dirs
    for plugin in sorted(discover_plugin_dirs(root).values()):
        shared_prefix = "../../../shared/" if plugin.parents[1].name == "plugins" else "../../shared/"
        for proj in sorted(plugin.glob("*.csproj")):
            rel_proj = proj.relative_to(root).as_posix()
            for item in ET.parse(proj).iter():
                if item.tag not in {"Compile", "EmbeddedResource"}:
                    continue
                for pattern in _split_include(item):
                    if pattern == shared_prefix + "vision" or pattern.startswith(shared_prefix + "vision/"):
                        errors.append(
                            f"{rel_proj}: links {pattern!r}; use AccessRelayStudio.Core.VisionSharedModels and assets.sharedPose instead"
                        )
                    elif pattern.startswith(shared_prefix):
                        tail = pattern.removeprefix(shared_prefix)
                        if not tail or ".." in Path(tail).parts or Path(tail).is_absolute():
                            errors.append(f"{rel_proj}: invalid shared include path {pattern!r}")
                    elif ".." in Path(pattern).parts or Path(pattern).is_absolute():
                        errors.append(f"{rel_proj}: forbidden cross-plugin or external include path {pattern!r}")
    return errors


def check_templates(root: Path) -> list[str]:
    errors: list[str] = []
    tmpl_dir = root / "templates" / "vision-plugin"
    if not tmpl_dir.is_dir():
        return errors
    for path in sorted(tmpl_dir.rglob("*")):
        if not path.is_file():
            continue
        try:
            text = path.read_text(encoding="utf-8")
        except UnicodeDecodeError:
            continue
        if "../../shared/" in text.replace("\\", "/"):
            errors.append(f"{path.relative_to(root).as_posix()}: template must remain self-contained (found ../../shared/)")
    return errors


def check_sdk_pose_parity(root: Path, sdk: Path) -> list[str]:
    errors: list[str] = []
    pose_json = root / "shared" / "vision" / "pose.json"
    sdk_cs = sdk / "src" / "AccessRelayStudio" / "Core" / "VisionRegionTracking.cs"
    if not pose_json.is_file():
        return [f"Missing {pose_json}"]
    if not sdk_cs.is_file():
        return [f"Missing Studio SDK file {sdk_cs}"]

    spec = json.loads(pose_json.read_text(encoding="utf-8"))
    text = sdk_cs.read_text(encoding="utf-8")

    def extract(pattern: str, label: str) -> str | None:
        m = re.search(pattern, text)
        if not m:
            errors.append(f"{sdk_cs.name}: missing {label}")
            return None
        return m.group(1)

    sha = extract(r'BodyPoseSha256\s*=\s*"([0-9a-f]{64})"', "BodyPoseSha256")
    raw_bytes = extract(r"BodyPoseBytes\s*=\s*([0-9_]+)", "BodyPoseBytes")
    input_size = extract(r"BodyPoseInputSize\s*=\s*([0-9]+)", "BodyPoseInputSize")
    keypoints = extract(r"BodyPoseKeypoints\s*=\s*([0-9]+)", "BodyPoseKeypoints")

    if sha is not None and sha != spec["sha256"]:
        errors.append(f"BodyPoseSha256 mismatch: Studio={sha} vs pose.json={spec['sha256']}")
    if raw_bytes is not None and int(raw_bytes.replace("_", "")) != spec["bytes"]:
        errors.append(f"BodyPoseBytes mismatch: Studio={raw_bytes} vs pose.json={spec['bytes']}")
    if input_size is not None and int(input_size) != spec["inputSize"]:
        errors.append(f"BodyPoseInputSize mismatch: Studio={input_size} vs pose.json={spec['inputSize']}")
    if keypoints is not None and int(keypoints) != spec["keypoints"]:
        errors.append(f"BodyPoseKeypoints mismatch: Studio={keypoints} vs pose.json={spec['keypoints']}")
    return errors


def check_modularity(root: Path, *, sdk: Path | None = None) -> None:
    errors = [*check_core_tooling(root), *check_plugin_projects(root), *check_templates(root)]
    if sdk is not None:
        errors.extend(check_sdk_pose_parity(root, sdk))
    if errors:
        raise SystemExit("Modularity check failed:\n- " + "\n- ".join(errors))


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--sdk", type=Path, help="Optional AccessRelayStudio-Source path to verify VisionSharedModels parity.")
    args = parser.parse_args()
    check_modularity(args.root.resolve(), sdk=args.sdk.resolve() if args.sdk else None)
    suffix = " (including Studio SDK VisionSharedModels parity)" if args.sdk else ""
    print(f"SUCCESS: plugin modularity checks passed{suffix}.")


if __name__ == "__main__":
    main()
