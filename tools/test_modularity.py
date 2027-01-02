"""Regression tests enforcing plugin modularity and standalone external plugin packaging."""
from __future__ import annotations

import json
from pathlib import Path
import tempfile
import unittest

from check_modularity import check_core_tooling, check_modularity, check_plugin_projects
from new_plugin import scaffold_plugin
from pack_builder import cargo_environment, publish_plugin_package
from package_sources import implementation_files, shared_sources
from plugin_structure import check_plugin


def _write_minimal_plugin(folder: Path, plugin_id: str, csproj_items: str, *, shared_pose: bool = False) -> None:
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "src").mkdir(exist_ok=True)
    (folder / "training").mkdir(exist_ok=True)
    (folder / "dist" / "ui").mkdir(parents=True, exist_ok=True)
    (folder / "src" / "Factory.cs").write_text("// stub\n", encoding="utf-8")
    (folder / "training" / "Check-Plugin.py").write_text("# stub\n", encoding="utf-8")
    (folder / "dist" / "ui" / "index.js").write_text("export function createPlugin() { return {}; }\n", encoding="utf-8")
    runtime_dir = folder / "bin" / "Release" / "net10.0"
    runtime_dir.mkdir(parents=True, exist_ok=True)
    (runtime_dir / f"accessrelay.{plugin_id}.dll").write_bytes(b"fake-dll")
    (folder / "package.json").write_text(json.dumps({"name": plugin_id, "version": "0.1.0"}), encoding="utf-8")
    (folder / f"accessrelay.{plugin_id}.csproj").write_text(
        f"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>0.1.0</Version>"
        f"<AssemblyName>accessrelay.{plugin_id}</AssemblyName></PropertyGroup>"
        f"<ItemGroup>{csproj_items}</ItemGroup></Project>",
        encoding="utf-8",
    )
    assets: dict = {"uiDir": "dist/ui", "trainingGlob": "training/*.py"}
    contract = 23
    if shared_pose:
        assets["sharedPose"] = True
        contract = 32
    spec = {
        "schemaVersion": 1,
        "id": plugin_id,
        "name": "Example",
        "description": "Test plugin.",
        "kind": "plugin",
        "license": "0BSD",
        "gameId": plugin_id,
        "gameName": "Example Game",
        "build": {
            "csproj": f"accessrelay.{plugin_id}.csproj",
            "assembly": f"bin/Release/net10.0/accessrelay.{plugin_id}.dll",
        },
        "runtime": {
            "assembly": f"runtime/accessrelay.{plugin_id}.dll",
            "factory": "Example.Factory",
            "uiEntry": "ui/index.js",
            "trainingEntry": "training/Check-Plugin.py",
            "modelDirectory": "capture-models",
            "contractVersion": contract,
        },
        "assets": assets,
    }
    (folder / "pack-spec.json").write_text(json.dumps(spec), encoding="utf-8")


class ModularityTests(unittest.TestCase):
    def setUp(self) -> None:
        self.repo_root = Path(__file__).resolve().parents[1]

    def test_real_repo_is_modular(self) -> None:
        check_modularity(self.repo_root)

    def test_custom_csproj_asset_folders_are_hashed_without_tool_edits(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            plugin = Path(tmp) / "custom-game"
            _write_minimal_plugin(
                plugin,
                "custom-game",
                '<Compile Include="src/*.cs" />'
                '<EmbeddedResource Include="custom-macros/*.lua;data-tables/*.json" />',
            )
            (plugin / "custom-macros").mkdir()
            (plugin / "data-tables").mkdir()
            macro = plugin / "custom-macros" / "combo.lua"
            table = plugin / "data-tables" / "moves.json"
            macro.write_text("return {}\n", encoding="utf-8")
            table.write_text("{}\n", encoding="utf-8")

            found = {p.resolve() for p in implementation_files(plugin)}
            self.assertIn(macro.resolve(), found)
            self.assertIn(table.resolve(), found)
            self.assertEqual(shared_sources(plugin), set())

    def test_shared_vision_and_cross_plugin_paths_are_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            p1 = root / "plugins" / "bad-vision"
            _write_minimal_plugin(
                p1,
                "bad-vision",
                '<Compile Include="src/*.cs" /><EmbeddedResource Include="../../shared/vision/pose.json" />',
            )
            with self.assertRaisesRegex(ValueError, "VisionSharedModels"):
                implementation_files(p1)
            self.assertTrue(any("VisionSharedModels" in e for e in check_plugin_projects(root)))

            p2 = root / "plugins" / "bad-sibling"
            _write_minimal_plugin(
                p2,
                "bad-sibling",
                '<Compile Include="src/*.cs" /><Compile Include="../other-plugin/Helper.cs" />',
            )
            with self.assertRaisesRegex(ValueError, "outside the plugin directory"):
                implementation_files(p2)
            self.assertTrue(any("cross-plugin" in e for e in check_plugin_projects(root)))

    def test_core_tooling_check_flags_hardcoded_plugin_names(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            fake_root = Path(tmp)
            (fake_root / "tools").mkdir()
            (fake_root / "tools" / "package_sources.py").write_text('FOLDERS = ("dribble-moves",)\n', encoding="utf-8")
            errors = check_core_tooling(fake_root)
            self.assertTrue(any("dribble-moves" in e for e in errors))

    def test_standalone_external_plugin_packages_without_marketplace_edits(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            external = Path(tmp) / "my-standalone"
            out = Path(tmp) / "out"
            _write_minimal_plugin(
                external,
                "my-standalone",
                '<Compile Include="src/*.cs" /><EmbeddedResource Include="my-assets/*.json" />',
            )
            (external / "my-assets").mkdir()
            (external / "my-assets" / "cfg.json").write_text("{}\n", encoding="utf-8")
            target = publish_plugin_package(
                plugin_dir=external,
                output_root=out,
                marketplace_root=self.repo_root,
                sdk=self.repo_root.parent / "AccessRelayStudio-Source",
                skip_build=True,
                publish=False,
            )
            manifest = json.loads((target / "pack.json").read_text(encoding="utf-8"))
            self.assertEqual(manifest["id"], "my-standalone")
            source_json = json.loads((target / "data" / "source.json").read_text(encoding="utf-8"))
            self.assertEqual(source_json["plugin"], "my-standalone")
            self.assertIn("my-assets/cfg.json", source_json["sources"])
            self.assertIn("src/Factory.cs", source_json["sources"])

    def test_native_library_is_hashed_and_packaged_beside_the_managed_runtime(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            external = Path(tmp) / "my-native"
            _write_minimal_plugin(external, "my-native", '<Compile Include="src/*.cs" />')
            spec = json.loads((external / "pack-spec.json").read_text(encoding="utf-8"))
            spec["build"]["nativeLibrary"] = "native/Cargo.toml"
            (external / "pack-spec.json").write_text(json.dumps(spec), encoding="utf-8")
            (external / "native" / "src").mkdir(parents=True)
            (external / "native" / "Cargo.toml").write_text(
                '[package]\nname = "my-tool"\nversion = "0.1.0"\n[lib]\nname = "my_tool"\ncrate-type = ["cdylib"]\n', encoding="utf-8")
            (external / "native" / "Cargo.lock").write_text("version = 4\n", encoding="utf-8")
            (external / "native" / "src" / "lib.rs").write_text("pub fn run() {}\n", encoding="utf-8")

            def package() -> Path:
                return publish_plugin_package(
                    plugin_dir=external,
                    output_root=Path(tmp) / "out",
                    marketplace_root=self.repo_root,
                    sdk=self.repo_root.parent / "AccessRelayStudio-Source",
                    skip_build=True,
                    publish=False,
                )

            with self.assertRaisesRegex(SystemExit, "my_tool.dll"):
                package()
            built = external / "native" / "target" / "release" / "my_tool.dll"
            built.parent.mkdir(parents=True)
            built.write_bytes(b"MZ native")
            target = package()
            manifest = json.loads((target / "pack.json").read_text(encoding="utf-8"))
            packaged = {item["path"]: item["kind"] for item in manifest["assets"]}
            self.assertEqual(packaged["runtime/my_tool.dll"], "runtime")
            self.assertEqual((target / "runtime" / "my_tool.dll").read_bytes(), b"MZ native")
            sources = json.loads((target / "data" / "source.json").read_text(encoding="utf-8"))["sources"]
            for name in ("native/Cargo.toml", "native/Cargo.lock", "native/src/lib.rs", "src/Factory.cs", "pack-spec.json"):
                self.assertIn(name, sources)

    def test_rust_builds_leave_the_builders_home_folder_out_of_the_library(self) -> None:
        home = Path("C:/Users/some one")
        env = cargo_environment({"RUSTFLAGS": "-C debuginfo=0", "USERPROFILE": str(home)}, home=home)
        flags = env["CARGO_ENCODED_RUSTFLAGS"].split("\x1f")
        self.assertEqual(flags[:2], ["-C", "debuginfo=0"])
        self.assertIn(f"--remap-path-prefix={home}=home", flags)
        self.assertEqual(env["USERPROFILE"], str(home))

    def test_standalone_external_plugin_with_shared_pose(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            external = Path(tmp) / "pose-standalone"
            out = Path(tmp) / "out"
            _write_minimal_plugin(external, "pose-standalone", '<Compile Include="src/*.cs" />', shared_pose=True)
            target = publish_plugin_package(
                plugin_dir=external,
                output_root=out,
                marketplace_root=self.repo_root,
                sdk=self.repo_root.parent / "AccessRelayStudio-Source",
                skip_build=True,
                publish=False,
            )
            manifest = json.loads((target / "pack.json").read_text(encoding="utf-8"))
            self.assertTrue(any(a.get("shared") is True and a["path"] == "capture-models/pose.onnx" for a in manifest["assets"]))

    def test_scaffolded_template_passes_structure_without_shared_vision(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            folder = scaffold_plugin("fresh-game", game_name="Fresh Game", output_dir=root / "plugins" / "fresh-game")
            spec = json.loads((folder / "pack-spec.json").read_text(encoding="utf-8"))
            entry = {
                "id": "fresh-game",
                "kind": "plugin",
                "version": "0.1.0",
                "manifestPath": "packages/fresh-game/0.1.0/pack.json",
            }
            manifest_path = root / entry["manifestPath"]
            manifest_path.parent.mkdir(parents=True)
            manifest_path.write_text(json.dumps({**spec, "assets": [{"path": "data/xbox-title-ids.json"}]}), encoding="utf-8")
            check_plugin(root, folder, entry)
            self.assertEqual(check_plugin_projects(root), [])


if __name__ == "__main__":
    unittest.main()
