"""Unit tests for tools/new_plugin.py."""
from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

from new_plugin import LEFTOVER_TOKEN_PATTERN, scaffold_plugin, to_pascal_case


class NewPluginTests(unittest.TestCase):
    def test_rejects_invalid_ids(self) -> None:
        for bad in ("", "Uppercase", "../escape", "bad/slash", "-leading", "a" * 61, "has..dots"):
            with self.assertRaises(ValueError, msg=f"Should reject {bad!r}"):
                scaffold_plugin(bad)

    def test_to_pascal_case_prefixes_leading_digits(self) -> None:
        self.assertEqual(to_pascal_case("madden27-kicking"), "Madden27Kicking")
        self.assertEqual(to_pascal_case("2k-test"), "Game2kTest")

    def test_refuses_overwrite_without_force(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "sample-assist"
            out.mkdir()
            with self.assertRaises(FileExistsError):
                scaffold_plugin("sample-assist", output_dir=out)

    def test_library_cover_does_not_claim_automatic_selection(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            out = scaffold_plugin("sample-companion", library_title_id=123456, output_dir=Path(tmp) / "companion")
            self.assertEqual(json.loads((out / "pack-spec.json").read_bytes())["xboxTitleId"], 123456)
            self.assertEqual(json.loads((out / "xbox-title-ids.json").read_bytes()), [])
            for invalid in (0, -1, 2**32):
                with self.assertRaises(ValueError):
                    scaffold_plugin("bad-title", library_title_id=invalid, output_dir=Path(tmp) / "invalid")

    def test_scaffolds_valid_vision_plugin_without_leftover_tokens(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "madden27-kicking"
            scaffold_plugin(
                "madden27-kicking",
                name="Madden 27 Kicking",
                game_tag="madden27",
                game_name="Madden 27",
                version="0.2.0",
                xbox_title_ids=[123456, 789012, 123456],
                output_dir=out,
            )
            self.assertTrue((out / "accessrelay.madden27-kicking.csproj").is_file())
            self.assertTrue((out / "src" / "Madden27KickingFactory.cs").is_file())
            self.assertTrue((out / "src" / "Madden27KickingPredictor.cs").is_file())
            self.assertTrue((out / "ui" / "VisionWorkspace.tsx").is_file())
            self.assertTrue((out / "tests" / "Core" / "PluginVerification.csproj").is_file())
            self.assertTrue((out / "tests" / "ui" / "ui-guardrails.test.tsx").is_file())
            changelog_text = (out / "CHANGELOG.md").read_text(encoding="utf-8")
            self.assertRegex(changelog_text, r"## 0\.2\.0 - \d{4}-\d{2}-\d{2}")

            spec = json.loads((out / "pack-spec.json").read_text(encoding="utf-8"))
            self.assertEqual(spec["id"], "madden27-kicking")
            self.assertEqual(spec["runtime"]["factory"], "AccessRelay.Madden27Kicking.Madden27KickingFactory")
            self.assertEqual(spec["tags"], ["madden27", "vision"])
            self.assertEqual(spec["gameName"], "Madden 27")
            self.assertEqual(spec["xboxTitleId"], 123456)

            pkg = json.loads((out / "package.json").read_text(encoding="utf-8"))
            self.assertEqual(pkg["name"], "@accessrelay/madden27-kicking")
            self.assertEqual(pkg["version"], "0.2.0")

            title_ids = json.loads((out / "xbox-title-ids.json").read_text(encoding="utf-8"))
            self.assertEqual(title_ids, [123456, 789012])

            json.loads((out / "tsconfig.json").read_text(encoding="utf-8"))

            for file in out.rglob("*"):
                if file.is_file():
                    text = file.read_text(encoding="utf-8")
                    self.assertEqual(
                        LEFTOVER_TOKEN_PATTERN.findall(text),
                        [],
                        f"Leftover token in {file.relative_to(out)}",
                    )


if __name__ == "__main__":
    unittest.main()
