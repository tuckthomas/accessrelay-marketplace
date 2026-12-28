# Creating a Vision Plugin

This guide explains how to add a new live-vision game add-on to AccessRelay Marketplace. If you are working with an AI coding agent, point it at [`skills/create-vision-plugin/SKILL.md`](../skills/create-vision-plugin/SKILL.md).

## Quickstart

From the `AccessRelayMarketplace-Source` root (with `AccessRelayStudio-Source` checked out beside it):

```powershell
python tools/new_plugin.py my-game-assist --name "Assist" --game-name "My Game" --game-tag my-game
pnpm install
python tools/package_plugin.py my-game-assist --sdk ../AccessRelayStudio-Source --artifacts-only
dotnet run --project plugins/my-game-assist/tests/Core/PluginVerification.csproj -c Release
pnpm --dir plugins/my-game-assist test
```

When ready to publish into `catalog.json`:

```powershell
python tools/package_plugin.py my-game-assist --sdk ../AccessRelayStudio-Source
python tools/validate.py
```

Pass `--xbox-title-id <uint>` (repeatable) to `new_plugin.py` for automatic selection when that Xbox game launches. The first ID also supplies the Library cover. For a companion add-on, pass only `--library-title-id <uint>` to share that cover without claiming automatic selection.

## Generated layout

```text
plugins/<id>/
  pack-spec.json                  Declarative manifest metadata for tools/pack_builder.py
  package.json                    Workspace metadata & version (must match *.csproj)
  accessrelay.<id>.csproj         .NET 10 library referencing AccessRelayStudio.Engine
  build-ui.mjs                    Checks TS types & emits dist/ui/*.js with zero React
  tsconfig.json / vitest.config.ts
  xbox-title-ids.json             Optional Xbox title IDs for auto-selection
  src/
    <Prefix>Factory.cs            IGamePluginFactory entry point
    <Prefix>Plugin.cs             IVisionGamePlugin + atomic profile persistence
    <Prefix>Profile.cs            IVisionCaptureProfile + live settings wiring
    <Prefix>Settings.cs           Validated JSON assistance settings
    <Prefix>Predictor.cs          IVisionLivePredictor stub (replace Observe() logic)
  training/
    Check-Plugin.py               Minimal workflow entry required by schema-2 packages
  ui/
    host.ts                       Binds Studio's shared GameUiHost (apiVersion === 1)
    index.ts                      Exports createPlugin(host)
    pluginStyles.ts               Theme-token-only CSS (>= 14px)
    VisionWorkspace.tsx           Workspace built from Studio shared primitives
  tests/
    Core/                         .NET verification harness
    ui/                           Guardrail test + live workspace test against dist/ui/
```

## `pack-spec.json` reference

| Field | Purpose |
| --- | --- |
| `id` | Unique lowercase ID (`[a-z0-9][a-z0-9._-]{0,59}`); **must match** `plugins/<id>` folder name. |
| `kind` | `"plugin"` for live vision/controller add-ons, or `"training-plugin"` when supplying `trainingAdapter` + offline training workflows. |
| `gameId` | Usually matches `id` for game plugins (omit only for non-game audio-source plugins). |
| `gameName` | Display name of the game. Studio uses it in Marketplace and Add-ons titles, including for local installs. |
| `xboxTitleId` | Optional positive numeric Xbox title ID shared by every add-on for the same game. Studio looks up the signed-in player's Library cover using this ID. Keep each plugin's `gameId` unique. |
| `tags` | Shared game tag (e.g., `"nba2k27"`) groups sibling add-ons in Studio's Marketplace UI. |
| `runtime.contractVersion` | Current SDK contract is `23`. |
| `runtime.factory` | Fully qualified `IGamePluginFactory` class (`Namespace.TypeName`). |
| `assets.uiDir` | Built JS directory (`dist/ui`). Every emitted `.js` file is hashed into `pack.json`. |
| `assets.trainingGlob` | Python workflow files packaged under `training/`. |
| `assets.dataFiles` | Extra static files packaged under `data/` (e.g., `xbox-title-ids.json`). |
| `assets.captureModels` | Optional SHA-256-verified ONNX model map packaged under `capture-models/`. |

The packager copies `xboxTitleId` into the listing and package manifest. Leave cover images out of game packages. Only the add-on that should open automatically when the game starts should declare its ID in `xbox-title-ids.json`. Several activation matches disable automatic selection.

## Runtime contract 23 cheat sheet

Studio owns capture, scheduling, device permissions, controller output, and storage. Your plugin provides:

- **Required:** `IGamePluginFactory`, `IVisionGamePlugin`, `IVisionCaptureProfile`, and `IVisionLivePredictor` (for live frame detection).
- **Optional:**
  - `IVisionClassifiedPredictor` — GPU/CPU color classification before `ObserveClassified`.
  - `IVisionPosePredictor` — async pose/hand ONNX inference (`PoseModels`, `PoseRequest`, `SceneFocus`).
  - `IVisionFeedbackSession` — OCR post-action grading and adaptive timing (`SessionOnly` for transient lobby latency vs durable `AcceptTimingSettings`, `ReviewLast`, `Notify`).
  - `IVisionEnvironmentMonitor` — idle screen checks to update player menu controls.
  - `IGameControllerPlugin` — custom controller profile actions.
  - `IReplayPractice` — tune recorded Lua scripts from feedback.
  - `context.Notifications` / `host.notifications` — Studio bell/toast notifications.

See Studio's authoritative SDK docs in the companion checkout:
- `AccessRelayStudio-Source/docs/extensions/installed-game-plugins.md`
- `AccessRelayStudio-Source/docs/extensions/live-predictor-sdk.md`

## UI rules

- Keep all `.ts`/`.tsx` files at the **top level** of `ui/` (`build-ui.mjs` is non-recursive).
- Import siblings with `.js` extensions.
- Never bundle React or use raw `<button>`, `<input>`, `<select>`, `<textarea>`, `<details>`, `variant="unstyled"`, clickable `<div>`/`<span>`, hardcoded hex/rgb colors, or fonts smaller than `14px`.
- Always rebuild `dist/ui/` (`node build-ui.mjs`) before running `vitest run`, and never run them in parallel.

## Troubleshooting `validate.py`

- **`Package source inventory changed`:** You edited source files after packaging. Bump `version` in `package.json` and `*.csproj`, re-run `tools/package_plugin.py <id>`, then re-run `tools/validate.py`.
- **`is already committed`:** `pack_builder.py` refuses to overwrite a committed immutable version. Bump the version first.
- **Missing files in `data/source.json`:** `tools/package_sources.py` hashes only `package.json`, `build-ui.mjs`, `*.csproj`, `controller-trainer.json`, `src/*.cs`, `ui/*.{ts,tsx}`, `icons/*.png`, `dribble-moves/*.{lua,json}`, and `training/*.py`.
- **Duplicate plugin or broken Xbox auto-select:** Remove older renamed `<old-id>@*` folders from Studio's `InstalledPacks` folder when renaming a plugin ID.
