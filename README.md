<div align="center">
  <img src="docs/images/accessrelay.png" alt="AccessRelay Marketplace logo" width="112" height="112" />
  <h1>AccessRelay Marketplace</h1>
  <p><strong>Game add-ons, workspace extensions, audio sources and themes for AccessRelay Studio.</strong></p>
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

AccessRelay Marketplace supplies the add-ons and themes for [AccessRelay Studio](https://github.com/tuckthomas/accessrelay-studio). Game add-ons bring live on-screen detection, aim and timing assistance, defensive tracking, offline automation, Lua scripts and model training into Studio without modifying players' existing controller profiles. Workspace extensions, audio sources and color themes extend Studio itself.

Each listing in [catalog.json](catalog.json) and [themes.json](themes.json) points to a specific, SHA-256-verified package so developers can inspect the exact files Studio loads.

[Install an add-on](#install-an-add-on) · [Catalog overview](#catalog-overview) · [NBA 2K27](#nba-2k27) · [Grand Theft Auto VI](#grand-theft-auto-vi) · [Gallery](#gallery) · [Build from source](#development-setup) · [Package a release](#package-a-release)

> **Online play notice:** Some publishers ban accounts for scripted or automated input and name no exception for accessibility or any game mode. Review a game's rules before using input scripts or assistance add-ons, especially online.

## What is implemented

- **Versioned [catalog](catalog.json) with prerequisites.** Each listing identifies the author, game name, package kind, license, version, manifest hash, optional Xbox title ID and prerequisite add-ons. When an add-on depends on others, Studio prompts to install missing prerequisites in dependency order.
- **Game workspaces and live vision.** Implementation packages ship a .NET runtime, React UI built on Studio's shared host and components, optional capture models and offline training tools.
- **Controller and script packs.** Packages supply Lua actions, combo builders, quick stops and tuning controls for **Controls** and **Script Builder**.
- **Studio workspace and audio extensions.** [Development Workshop](plugins/development-workshop) adds a **Development** sidebar page for vision training, plugin authoring, code editing and local verification. [YouTube links for Voice](plugins/youtube-audio/README.md) lets you paste YouTube links for Voice and Soundboard audio.
- **Themes.** Color-only UI themes hold no code. Sources live in [themes](themes) and published listings live in [themes.json](themes.json). Build one with `python tools/package_theme.py <id>`, and add `--publish` to list it.
- **Package, structure, and modularity verification.** [validate.py](tools/validate.py), [plugin_structure.py](tools/plugin_structure.py), and [check_modularity.py](tools/check_modularity.py) check catalog hashes, manifests, assets, prerequisite graph, plugin layout, source inventory, neutral core tooling, and standalone boundaries without executing add-on code.
- **Plugin template, standalone packaging, and agent skill.** Scaffold a new vision plugin anywhere with `python tools/new_plugin.py <id> [--output-dir <dir>]` from [templates/vision-plugin](templates/vision-plugin), and package external plugins without touching Marketplace via `python tools/package_plugin.py --plugin-dir <dir> --sdk ../AccessRelayStudio-Source --artifacts-only`. See the [vision plugin guide](docs/creating-a-vision-plugin.md) and [agent skill](skills/create-vision-plugin/SKILL.md).

## Catalog overview

| Package | Game / Area | Latest | Purpose |
| --- | --- | --- | --- |
| [Auto-Green](plugins/nba2k27-auto-green/README.md) (`nba2k27-auto-green`) | NBA 2K27 | `2.2.13` | Shot meter assistance, profile history, guided calibration, session analytics, shot review and offline training |
| [Autopilot](plugins/nba2k27-autopilot/docs/autopilot.md) (`nba2k27-autopilot`) | NBA 2K27 | `0.3.16` | Offline Street Kings mid-range and three-point shot creation (requires Auto-Green, Lockdown Defender, Quick Stop and Dribble Moves) |
| [Lockdown Defender](plugins/nba2k27-lockdown-defender/docs/lockdown-defender.md) (`nba2k27-lockdown-defender`) | NBA 2K27 | `0.3.7` | Guard a nearby matchup while holding a control, review a recording, or provide defensive tracking to Autopilot |
| [Dribble Moves](plugins/nba2k27-dribble-moves/README.md) (`nba2k27-dribble-moves`) | NBA 2K27 | `2.0.3` | Assign dribble moves to buttons, build combos and adjust timing independently of Auto-Green |
| Quick Stop (`nba2k27-quick-stop`) | NBA 2K27 | `1.0.2` | Automatic ball-hand tracking, fixed right or left hand, or L2 / LT braking in Script Builder or Controls |
| Legwork (`gta-vi-legwork`) | Grand Theft Auto VI | `0.1.1` | Hold LT to aim at visible legs, fire the selected number of rounds and move to the next person |
| Deadeye (`gta-vi-deadeye`) | Grand Theft Auto VI | `0.1.1` | Hold LT to track a visible head and flick the right stick left or right to change targets |
| Development Workshop (`development-workshop`) | Studio | `1.0.2` | Sidebar AI workshop for vision training, plugin building, code editing and local verification |
| [YouTube links for Voice](plugins/youtube-audio/README.md) (`youtube-audio`) | Studio | `1.0.0` | Paste a YouTube link to use its audio for Voice or Soundboard (downloads yt-dlp and Deno, 68 MB, on first use) |
| Sauron (`sauron`) | Theme | `1.0.0` | Near-black and charcoal palette with molten orange buttons and dull gold accents (colors only) |

## Install an add-on

1. In Studio, open **Marketplace**. Filter by game or category — cards show the game name alongside each add-on — and review the publisher, source and package details.
2. Choose **Install**. If the add-on lists prerequisites, Studio asks to install them automatically in dependency order. After installation, use **Open** on the add-on card for live tools or **Open training** for its training workspace.
3. For an existing installation, choose **Review updates** to update one or more packages. **Later** leaves the installed versions in place.

If Studio reports an unsupported runtime contract, [update Studio](https://github.com/tuckthomas/accessrelay-studio/blob/main/docs/setup/windows-updates.md) first, then return to **Marketplace** and retry the package update.

## NBA 2K27

Each NBA 2K27 add-on can be installed on its own, except **Autopilot**, which automatically installs the four add-ons it coordinates.

A shot profile keeps player height, three-point rating, jump shot, release blend, speed and camera together. Choose the profile that matches the current camera before using assistance; changing cameras invalidates the previous model and calibration match.

| Add-on / feature | What you can do |
| --- | --- |
| [Auto-Green](plugins/nba2k27-auto-green/README.md) | Track Curve or Arrow 2 shot meters, match in-game meter settings, read timing feedback, keep profile history and view session analytics. |
| [Lockdown Defender](plugins/nba2k27-lockdown-defender/docs/lockdown-defender.md) | Guard a nearby matchup while holding a control, review defensive movement from recordings, or supply defense to Autopilot. |
| [Dribble Moves](plugins/nba2k27-dribble-moves/README.md) | Assign dribble moves to controller buttons, build combos and adjust timing independently of Auto-Green. |
| Quick Stop | Choose automatic ball-hand tracking, a fixed right or left hand, or L2 / LT braking in **Script Builder** or **Controls**. |
| [Autopilot](plugins/nba2k27-autopilot/docs/autopilot.md) | Create mid-range or three-point shots in offline Street Kings and Open Run using no jersey colors and no defensive matchup arrow. Stops immediately on any physical input or if an online venue is detected. |
| [Model Training](plugins/nba2k27-auto-green/docs/vision-model-workflow.md) | Record clips, review evidence and train a model for a specific profile and camera. |
| [Record diagnostics](plugins/nba2k27-auto-green/docs/vision-diagnostic-recordings.md) | Save an MP4 and matching JSON report for each shot input, capturing up to 300 ms before the press even when the detector misses the meter. |

## Grand Theft Auto VI

- **Legwork** (`gta-vi-legwork`) — Hold LT to aim at visible legs, fire the selected number of rounds and move to the next person.
- **Deadeye** (`gta-vi-deadeye`) — Hold LT to track a visible head and flick the right stick left or right to change targets.

## Studio extensions and themes

- **Development Workshop** (`development-workshop`) — Adds a **Development** page to Studio's sidebar with an AI workshop for vision training, plugin building, code editing and local verification using installed GGUF LLMs or external AI providers.
- **[YouTube links for Voice](plugins/youtube-audio/README.md)** (`youtube-audio`) — Adds link import to Voice (use your own videos or ones you have permission to use; not affiliated with YouTube).
- **Sauron** (`sauron`, in [themes.json](themes.json)) — Color-only dark theme with molten orange buttons and dull gold accents.

## Check plugins before committing

From a Marketplace checkout, run `python tools/install_plugin_hook.py` once to enable the local pre-commit check. Existing custom hooks are preserved. Run `python tools/validate.py --staged` to check exactly what Git would commit, or `python tools/validate.py` to check the working tree.

Every plugin directory needs a spec, matching project and package versions, a catalog listing, and the runtime files required for its type. Adding a plugin never requires editing Marketplace core tools: `tools/package_sources.py` discovers custom source/resource folders straight from `*.csproj` and `pack-spec.json`, and plugins consume the shared pose contract directly from Studio's `AccessRelayStudio.Core.VisionSharedModels` (no `../../shared/vision/` links or cross-plugin `../` references). Game add-ons also need a display name for the game (`--game-name "Example Game"` with `tools/new_plugin.py` or `gameName` in `pack-spec.json`). Rebuild with `python tools/package_plugin.py <id> --sdk ../AccessRelayStudio-Source` and stage the source, package directory and catalog together. Increment the version before changing a committed package.

Run `python tools/check_modularity.py --sdk ../AccessRelayStudio-Source` to verify modularity and Studio SDK pose-pin parity. The **Validate catalog** and **Game implementation contract** workflows enforce these checks on pushes, pull requests and merge queues, including a standalone external-plugin scaffold, build, package and Studio loader smoke test. Require the **catalog** check in branch rules to block merging on failure.

## Architecture

```mermaid
flowchart TD
    build["Package builder"] --> listing["Catalog listing"]
    build --> files["Versioned package"]
    listing -->|Player selects a version in Marketplace| loader["Studio package loader"]
    files -->|Manifest and assets| loader
    loader --> controller["Controller profiles and Script Builder"]
    loader --> game["Game workspace and overlays"]
    loader --> training["Model Training"]
```

| Area | Software | Responsibility |
| --- | --- | --- |
| Distribution | JSON, SHA-256 | Match a listing to one immutable package version, its resources and prerequisites |
| Runtime | C#, .NET 10 | Implement game profiles, detection, feedback, movement and calibration using Studio's shared contracts |
| Interface | TypeScript, React 19 | Build game controls using Studio's React instance, shared components, theme and preview |
| Training | Python, ONNX | Prepare datasets and evaluate models for local inference |
| Host | [AccessRelay Studio](https://github.com/tuckthomas/accessrelay-studio) | Capture frames, render overlays, schedule controller output, manage installations and store local data |

## Requirements

Players need a compatible installation of [Studio for Windows](https://github.com/tuckthomas/accessrelay-studio#install-on-windows). Studio reads the catalog directly.

For development, the Windows verification workflow uses the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), Node.js 24, pnpm 11, Python 3.13 and PowerShell. The Studio source checkout supplies the .NET contracts and shared UI.

## Development setup

Place the two checkouts next to one another. The default project paths expect these directory names.

```text
workspace/
  AccessRelayStudio-Source/
  AccessRelayMarketplace-Source/
```

From the Marketplace repository root, install the locked dependencies and build a plugin (for example, `nba2k27-auto-green`).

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
dotnet run --project plugins/nba2k27-autopilot/tests/Core/AutopilotChecks.csproj -c Release
pnpm --dir plugins/nba2k27-auto-green test
python -S -m unittest discover -s plugins/nba2k27-auto-green/tests/python -p "test_*.py"
python tools/validate.py --catalog-only
```

Use `--catalog-only` when editing source ahead of a release. It still checks published manifests and assets. Full `python tools/validate.py` also checks plugin structure and compares packaged source inventories with the current implementation. The [desktop integration guide](plugins/nba2k27-auto-green/tests/desktop/README.md) covers loading a package in an isolated Studio fixture.

## Package a release

1. Bump the version in the plugin's `package.json` and `*.csproj`. The builder refuses to overwrite a version already committed to Git.
2. If the plugin bundles capture models (for example, `nba2k27-auto-green`), run `./tools/Install-NbaCaptureModels.ps1` to verify downloads and populate `artifacts/AutoCaptureModels`.
3. Build the package and run full validation.

```powershell
python tools/package_plugin.py <plugin-id> --sdk ../AccessRelayStudio-Source
# Or for nba2k27-auto-green with capture models:
python tools/package_nba.py --sdk ../AccessRelayStudio-Source --model-cache ./artifacts/AutoCaptureModels
# Or for a theme:
python tools/package_theme.py <theme-id> --publish

python tools/validate.py
```

Review the new `packages/<id>/<version>/pack.json`, its declared files and notices, and the matching manifest hash in `catalog.json` (or `themes.json`) together. Include the implementation source with the release and keep older versions available for profiles that reference them.

## Gallery

These screenshots show Studio's Add-ons catalog and the packaged NBA 2K27 interface with a sample profile in the desktop preview. Select an image to open it at full size.

| Add-ons catalog | Model Training | Shot meter |
| --- | --- | --- |
| [![NBA 2K27 game card with source, open, and training actions](docs/images/add-ons.png)](docs/images/add-ons.png) | [![Training folders, capture settings, and player profile in Model Training](docs/images/model-training.png)](docs/images/model-training.png) | [![Shot profile with trigger, activation, meter graphic, size, and placement](docs/images/shot-meter.png)](docs/images/shot-meter.png) |

## Repository layout

```text
catalog.json                           Plugin listings read by Studio
themes.json                            Theme listings read by Studio
packages/<id>/<version>/               Published manifests and checked resources
plugins/
  nba2k27-auto-green/                  Shot meter assistance, calibration, and training
  nba2k27-autopilot/                   Offline Street Kings goal-based shot creation
  nba2k27-lockdown-defender/           Defensive tracking, movement, and replay review
  nba2k27-dribble-moves/               Dribble moves and combo builder
  nba2k27-quick-stop/                  Quick-stop braking and ball-hand tracking
  gta-vi-legwork/                      Leg targeting and burst firing
  gta-vi-deadeye/                      Head tracking and target switching
  development-workshop/                Sidebar AI workshop for plugins and training
  youtube-audio/                       YouTube link audio import for Voice
shared/nba2k27/                        Shared NBA 2K27 court, stamina, and model helpers
themes/                                Color-only UI theme sources
templates/vision-plugin/               Scaffold template for new vision plugins
skills/create-vision-plugin/           Agent skill for scaffolding and packaging plugins
tools/                                 Builders, structure checks, hook installer, and validator
docs/                                  Plugin authoring guide and evaluation reports
```

## Current limitations

- The included pose and text recognition models help locate players and read feedback. `nba2k27-auto-green` ships without a trained shot-release model. See the [first gameplay evaluation](docs/nba2k27-first-candidate.md).
- Arrow 2 detection uses geometry derived from the meter preview and still needs broader verification against real gameplay.
- A linked controller pack profile needs the exact package version and manifest hash for retuning. A saved standalone Lua script can still play without the original package.

## License

Original Marketplace source uses the [BSD Zero Clause License](LICENSE) (`0BSD`). The bundled capture models have separate [Apache 2.0 license terms](plugins/nba2k27-auto-green/notices/capture-models-APACHE-2.0.txt), [notices](plugins/nba2k27-auto-green/notices/capture-models-NOTICE.txt), and [source information](plugins/nba2k27-auto-green/notices/capture-models.md).
