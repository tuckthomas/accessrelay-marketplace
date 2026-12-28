<div align="center">
  <img src="docs/images/accessrelay.png" alt="AccessRelay Marketplace logo" width="112" height="112" />
  <h1>AccessRelay Marketplace</h1>
  <p><strong>Game tools for AccessRelay Studio that follow the screen, time your inputs, and adjust from each result.</strong></p>
</div>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/React-19-61DAFB?style=for-the-badge&logo=react&logoColor=111827" alt="React 19" />
  <img src="https://img.shields.io/badge/TypeScript-5.9-3178C6?style=for-the-badge&logo=typescript&logoColor=white" alt="TypeScript 5.9" />
  <img src="https://img.shields.io/badge/Lua-2C2D72?style=for-the-badge&logo=lua&logoColor=white" alt="Lua" />
  <img src="https://img.shields.io/badge/Python-3.13-3776AB?style=for-the-badge&logo=python&logoColor=white" alt="Python 3.13" />
  <img src="https://img.shields.io/badge/Vitest-5-729B1B?style=for-the-badge&logo=vitest&logoColor=white" alt="Vitest 5" />
  <img src="https://img.shields.io/badge/pnpm-11-F69220?style=for-the-badge&logo=pnpm&logoColor=white" alt="pnpm 11" />
</p>

AccessRelay Marketplace supplies the game add-ons for [AccessRelay Studio](https://github.com/tuckthomas/accessrelay-studio). An add-on can bring live on-screen detection, timed controller input, Lua scripts and model training for one game, and players keep their existing controller profiles.

The [NBA 2K27](#nba-2k27) add-on shows how far that goes. It tracks the shot meter as it fills, times the release, reads the game's grade and can tune the timing for later shots. It can also record each shot for review. 2K bans accounts for scripts that manipulate input and names no exception for any mode or for accessibility, so check the rules before you use it.

Each listing in [the catalog](catalog.json) points to a specific package so developers can inspect the same files Studio loads.

[Install an add-on](#install-an-add-on) · [NBA 2K27](#nba-2k27) · [Gallery](#gallery) · [Build from source](#development-setup) · [Package a release](#package-a-release)

## What is implemented

- **A versioned [catalog](catalog.json).** Each listing identifies the author, game, package type, license, version, and exact manifest. Studio uses these listings to populate the Marketplace page and check for updates.
- **Controller packs.** Script and profile packages can supply Lua actions, tuning controls, and presets for **Controller → Plugins**.
- **Game workspaces.** An implementation package can supply a .NET runtime, React interface, capture models, and offline training tools. The [NBA 2K27 implementation](plugins/nba2k27-auto-green) is the working example.
- **Audio for voices.** [YouTube links for Voice](plugins/youtube-audio) adds a link box to the Voice page. It needs a Studio version newer than 1.9.0-beta.63.
- **Themes.** A theme changes Studio's colors and holds no code. Sources are in [themes](themes), and published themes are listed in [themes.json](themes.json). Build one with `python tools/package_theme.py <id>`, and add `--publish` to list it. Themes need a Studio version newer than 1.9.0-beta.64.
- **Package verification.** The [validator](tools/validate.py) checks the catalog, manifest hashes, declared resources, and source inventory without executing the add-on.
- **Plugin template & agent skill.** Scaffold a new vision plugin with `python tools/new_plugin.py <id>` from [templates/vision-plugin](templates/vision-plugin). See the [vision plugin guide](docs/creating-a-vision-plugin.md) and [agent skill](skills/create-vision-plugin/SKILL.md).

## Check plugins before committing

From a Marketplace checkout, run `python tools/install_plugin_hook.py` once to enable the local pre-commit check. Existing custom hooks are preserved. Run `python tools/validate.py --staged` to check exactly what Git would commit, or `python tools/validate.py` to check the working tree.

Every plugin directory needs a spec, matching project and package versions, a catalog listing, and the runtime files required for its type. Game add-ons also need a display name for the game. Use `--game-name "Example Game"` with `tools/new_plugin.py` or set `gameName` in the spec. Rebuild with `python tools/package_plugin.py <id> --sdk ../AccessRelayStudio-Source` and stage the source, package directory and catalog together. Increment the version before changing a committed package.

The **Validate catalog** workflow runs on pushes, pull requests and merge queues. Require its **catalog** check in branch rules to block merging on failure.

## Install an add-on

1. In Studio, open **Marketplace**. Filter by game or category and review the publisher, source, and package details.
2. Choose **Install**. After installation, use **Open** on the game card for live tools or **Open training** for its training workspace.
3. For an existing installation, choose **Review updates** to update one or more packages. **Later** leaves the installed versions in place.

If Studio reports an unsupported runtime contract, [update Studio](https://github.com/tuckthomas/accessrelay-studio/blob/main/docs/setup/windows-updates.md) first. Then return to **Marketplace** and retry the package update.

## NBA 2K27

Install **NBA 2K27 Auto-Green** for shot assistance and training. **NBA 2K27 Dribble Moves** is an independent add-on. Either works on its own.

A shot profile keeps player height, three-point rating, jump shot, release blend, speed, and camera together. Choose the profile that matches the current camera before using assistance. Changing cameras invalidates the previous model and calibration match.

| In Studio | What you can do |
| --- | --- |
| [Shot meter](plugins/nba2k27-auto-green/README.md) | Select Curve or Arrow 2, match the in-game meter settings, and choose the shot trigger. The add-on tracks the fill and reads timing feedback during play. |
| [Lua shot trainer](plugins/nba2k27-auto-green/docs/controller-shot-trainer.md) | Record separate standing, off-dribble, and fade-away shots. Convert a baseline into a standalone Lua script and assign it to a control. |
| [Dribble moves](plugins/nba2k27-auto-green-dribble-moves/README.md) | Assign moves to your controller buttons, or build your own combos. Not yet tested in the game. |
| [Model Training](plugins/nba2k27-auto-green/docs/vision-model-workflow.md) | Record clips, review the evidence, and train a model for a specific profile and camera. |
| [Record diagnostics](plugins/nba2k27-auto-green/docs/vision-diagnostic-recordings.md) | Save an MP4 and matching JSON report for each configured shot input. Review the trigger, detector observations, and feedback together. |

Live assistance reads individual frames. **Record diagnostics** enables the short video buffer separately. A clip includes up to 300 ms before the press, even when the detector misses the meter.

## Architecture

```mermaid
flowchart TD
    build["Package builder"] --> listing["Catalog listing"]
    build --> files["Versioned package"]
    listing -->|Player selects a version in Add-Ons| loader["Studio package loader"]
    files -->|Manifest and assets| loader
    loader --> controller["Controller profiles"]
    loader --> game["Game workspace"]
    loader --> training["Model Training"]
```

| Area | Software | Responsibility |
| --- | --- | --- |
| Distribution | JSON, SHA-256 | Match a listing to one immutable package version and its resources |
| Runtime | C#, .NET 10 | Implement game profiles, detection, feedback, and calibration using Studio’s shared contracts |
| Interface | TypeScript, React 19 | Build game controls using Studio’s React instance, shared components, theme, and preview |
| Training | Python, ONNX | Prepare datasets and evaluate models for local inference |
| Host | [AccessRelay Studio](https://github.com/tuckthomas/accessrelay-studio) | Capture frames, schedule controller output, manage installations, and store local data |

## Requirements

Players need a compatible installation of [Studio for Windows](https://github.com/tuckthomas/accessrelay-studio#install-on-windows). Studio reads the catalog directly.

For development, the Windows verification workflow uses the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), Node.js 24, pnpm 11, Python 3.13, and PowerShell. The Studio source checkout supplies the .NET contracts and shared UI.

## Development setup

Place the two checkouts next to one another. The default project paths expect these directory names.

```text
workspace/
  AccessRelayStudio-Source/
  AccessRelayMarketplace-Source/
```

From the Marketplace repository root, install the locked dependencies and build the add-on.

```powershell
pnpm --dir ../AccessRelayStudio-Source/src/AccessRelayStudio/DesktopUi install --frozen-lockfile
pnpm install --frozen-lockfile
dotnet build plugins/nba2k27-auto-green/accessrelay.nba2k27.csproj -c Release
pnpm --dir plugins/nba2k27-auto-green build
```

For a different Studio location, set `ACCESSRELAY_SDK_ROOT` for the UI and tests, and pass `-p:HostSdkRoot=<path>` to .NET. Use the same checkout for both.

## Verification

```powershell
dotnet run --project plugins/nba2k27-auto-green/tests/Core/PluginVerification.csproj -c Release
pnpm --dir plugins/nba2k27-auto-green test
python -S -m unittest discover -s plugins/nba2k27-auto-green/tests/python -p "test_*.py"
python tools/validate.py --catalog-only
```

Use `--catalog-only` when editing source ahead of a release. It still checks the published manifests and assets. Full validation also compares the packaged source inventory with the current implementation. The [desktop integration guide](plugins/nba2k27-auto-green/tests/desktop/README.md) covers loading a package in an isolated Studio fixture.

## Package a release

1. Choose a new version in [package.json](plugins/nba2k27-auto-green/package.json) and the [project file](plugins/nba2k27-auto-green/accessrelay.nba2k27.csproj). The builder refuses to overwrite a version already committed to Git.
2. If you need a local copy of the capture models, run `./tools/Install-NbaCaptureModels.ps1`. It verifies the downloads and populates `artifacts/AutoCaptureModels`.
3. Build the package and run full validation. Adjust `--model-cache` if your verified models are elsewhere.

```powershell
python tools/package_nba.py --sdk ../AccessRelayStudio-Source --model-cache ./artifacts/AutoCaptureModels
python tools/validate.py
```

Review the new `packages/<id>/<version>/pack.json`, its declared files and notices, and the matching manifest hash in `catalog.json` together. Include the implementation source with the release. Keep older versions available for profiles that reference them.

## Gallery

These screenshots show Studio’s Add-Ons catalog and the packaged NBA 2K27 interface with a sample profile in the desktop preview. Select an image to open it at full size.

| Add-Ons catalog | Model Training |
| --- | --- |
| [![NBA 2K27 game card with source, open, and training actions](docs/images/add-ons.png)](docs/images/add-ons.png) | [![Training folders, capture settings, and player profile in Model Training](docs/images/model-training.png)](docs/images/model-training.png) |

| Shot meter | Lua shot trainer |
| --- | --- |
| [![Shot profile with trigger, activation, meter graphic, size, and placement](docs/images/shot-meter.png)](docs/images/shot-meter.png) | [![Trainer showing the three shot categories and the standing shot baseline controls](docs/images/lua-shot-trainer.png)](docs/images/lua-shot-trainer.png) |

## Repository layout

```text
catalog.json                   Listings read by Studio
packages/<id>/<version>/       Published manifests and checked resources
plugins/nba2k27-auto-green/
  src/                         Runtime, detection, and feedback rules
  ui/                          Game workspace and controller tuning
  training/                    Training, dataset, and experiment scripts
  tests/                       Runtime, interface, Python, and desktop checks
  docs/                        Setup, recording, and training guides
  notices/                     Capture model sources and licenses
plugins/youtube-audio/         YouTube links for the Voice page
tools/                         Package builder, model installer, and validator
docs/                          Benchmark reports and evaluation results
```

## Current limitations

- The included pose and text recognition models help locate players and read feedback. The package ships without a trained shot-release model. See the [first gameplay evaluation](docs/nba2k27-first-candidate.md).
- Arrow 2 detection uses geometry derived from the meter preview. It still needs verification against real gameplay.
- A linked controller profile needs the exact package version and manifest hash for retuning. A saved standalone Lua script can still play without the original package.

## License

Original Marketplace source uses the [BSD Zero Clause License](LICENSE) (`0BSD`). The bundled capture models have separate [Apache 2.0 license terms](plugins/nba2k27-auto-green/notices/capture-models-APACHE-2.0.txt), [notices](plugins/nba2k27-auto-green/notices/capture-models-NOTICE.txt), and [source information](plugins/nba2k27-auto-green/notices/capture-models.md).
