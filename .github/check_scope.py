"""Cheap checks for CI selection. No builds or dependency installs."""
from ci_scope import select


def expect(paths, *wanted):
    checks, addons = select(paths)
    assert checks == set(wanted), (paths, checks, wanted)
    return addons


expect(None, "full")
expect(["docs/guide.md", "AGENTS.md"])
expect([".github/workflows/scope.yml"], "ci")
expect(["unclassified-source.cs"], "full")

expect(["pnpm-lock.yaml"], "audit")
expect(["shared/vision/pose.json"], "full")
expect(["plugins/studio/youtube-audio/manifest.json"], "youtube")
folder = "plugins/nba2k27/nba2k27-auto-green"
addons = expect([folder+"/ui/tab.tsx", folder+"/native/src/lib.rs"], "addon")
assert addons == [{"id": "nba2k27-auto-green", "folder": folder, "parts": ["native", "ui"]}]
