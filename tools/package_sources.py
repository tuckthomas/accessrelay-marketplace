"""Current source inventory for a Marketplace implementation, independent of Studio."""
from pathlib import Path


def implementation_files(plugin: Path) -> list[Path]:
    # Keep the list identical for publication and verification. Detect additions as well as edits and deletions.
    files = {*plugin.glob("package.json"), *plugin.glob("build-ui.mjs"), *plugin.glob("*.csproj")}
    for directory, patterns in (("src", ("*.cs",)), ("ui", ("*.tsx", "*.ts")), ("icons", ("*.png",)), ("dribble-moves", ("*.lua", "*.json")), ("quick-stop", ("*.lua", "*.json")), ("training", ("*.py",))):
        for pattern in patterns:
            files.update((plugin / directory).rglob(pattern))
    if (plugin / "controller-trainer.json").is_file():
        files.add(plugin / "controller-trainer.json")
    files.update(shared_sources(plugin))
    return sorted(files)


def shared_sources(plugin: Path) -> set[Path]:
    if plugin.name not in {"nba2k27-auto-green", "nba2k27-lockdown-defender", "nba2k27-autopilot"}:
        return set()
    folder = plugin.parents[1] / "shared" / "nba2k27"
    sources = {p for p in folder.glob("*.cs") if p.resolve().parent == folder}
    if plugin.name in {"nba2k27-lockdown-defender", "nba2k27-autopilot"}:
        tracking = folder / "tracking"
        sources.update(p for p in tracking.glob("*.cs") if p.resolve().parent == tracking)
    if plugin.name == "nba2k27-auto-green":
        sources.add(folder / "tracking" / "NbaCourtView.cs")
    return sources
