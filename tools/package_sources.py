"""Current source inventory for a Marketplace implementation, independent of Studio."""
from pathlib import Path


def implementation_files(plugin: Path) -> list[Path]:
    # Keep the list identical for publication and verification. Detect additions as well as edits and deletions.
    files = {*plugin.glob("package.json"), *plugin.glob("build-ui.mjs"), *plugin.glob("*.csproj")}
    for directory, patterns in (("src", ("*.cs",)), ("ui", ("*.tsx", "*.ts")), ("icons", ("*.png",)), ("dribble-moves", ("*.lua", "*.json")), ("training", ("*.py",))):
        for pattern in patterns:
            files.update((plugin / directory).rglob(pattern))
    if (plugin / "controller-trainer.json").is_file():
        files.add(plugin / "controller-trainer.json")
    return sorted(files)
