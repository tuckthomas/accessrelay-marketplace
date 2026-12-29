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

To build a standalone plugin **outside** `AccessRelayMarketplace-Source` without modifying any Marketplace file:

```powershell
python tools/new_plugin.py my-game-assist --name "Assist" --game-name "My Game" --output-dir C:\work\my-game-assist
python tools/package_plugin.py --plugin-dir C:\work\my-game-assist --sdk ..\AccessRelayStudio-Source --artifacts-only --out C:\work\packages
```

Pass `--xbox-title-id <uint>` (repeatable) to `new_plugin.py` for automatic selection when that Xbox game launches. The first ID also supplies the Library cover. For a companion add-on, pass only `--library-title-id <uint>` to share that cover without claiming automatic selection.

## Modularity contract

Adding or building a plugin must **never** require editing Marketplace tooling:

- **Zero hardcoded plugin names in core tools.** `tools/package_sources.py` derives hashed source and resource files automatically from `*.csproj` (`<Compile>` / `<EmbeddedResource>`) and `pack-spec.json` (`assets.trainingGlob`, optional `controllerTrainerFile`), plus standard plugin files (`package.json`, `build-ui.mjs`, `*.csproj`, `ui/*.{ts,tsx}`).
- **Studio owns the shared pose contract.** Plugins reference `AccessRelayStudio.Core.VisionSharedModels` (`BodyPose`, `BodyPoseSha256`) directly from `AccessRelayStudio.Engine` and declare `assets.sharedPose: true` (`contractVersion: 32`) — never link `../../shared/vision/` in a `.csproj`.
- **No cross-plugin imports.** A `.csproj` may include files inside its own plugin folder, or opt in to first-party sibling code under `../../shared/<group>/`. Cross-plugin `../<other-plugin>/` paths are forbidden.
- **Standalone packaging.** External plugins live anywhere outside `AccessRelayMarketplace-Source`, scaffold with `new_plugin.py --output-dir`, and build with `package_plugin.py --plugin-dir ... --sdk <studio-sdk> --artifacts-only [--out <dir>]`. `build-ui.mjs` falls back to the TypeScript compiler in the Studio SDK when Marketplace `node_modules` is absent.
- **CI/CD & pre-commit enforcement.** `tools/check_modularity.py` runs inside `tools/validate.py`, the local pre-commit hook, `.github/workflows/catalog.yml`, and `.github/workflows/implementation.yml` (which also verifies `VisionSharedModels` parity with `shared/vision/pose.json` and runs a full standalone external-plugin scaffold → package → Studio loader smoke test).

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
| `runtime.contractVersion` | Choose the lowest contract required by the plugin. Shared pose requires 32. |
| `runtime.factory` | Fully qualified `IGamePluginFactory` class (`Namespace.TypeName`). |
| `assets.uiDir` | Built JS directory (`dist/ui`). Every emitted `.js` file is hashed into `pack.json`. |
| `assets.trainingGlob` | Python workflow files packaged under `training/`. |
| `assets.sourceGlobs` | Optional extra source globs inside the plugin folder hashed into `data/source.json` (e.g., build-time Lua/JSON inputs not listed in `.csproj`). |
| `assets.dataFiles` | Extra static files packaged under `data/` (e.g., `xbox-title-ids.json`). |
| `assets.sharedPose` | Set to `true` for the common body model. Use contract 32 and reference `AccessRelayStudio.Core.VisionSharedModels` (no `../../shared/vision/` `.csproj` entries). |
| `assets.captureModels` | Optional SHA-256-verified ONNX model map packaged under `capture-models/`. |

The packager copies `xboxTitleId` into the listing and package manifest. Leave cover images out of game packages. Only the add-on that should open automatically when the game starts should declare its ID in `xbox-title-ids.json`. Several activation matches disable automatic selection.

## Runtime contract cheat sheet (up to 32)

Studio owns capture, scheduling, device permissions, controller output, shared pose decoding, and storage. Your plugin provides:

- **Required:** `IGamePluginFactory`, `IVisionGamePlugin`, `IVisionCaptureProfile`, and `IVisionLivePredictor` (for live frame detection).
- **Optional:**
  - `IVisionClassifiedPredictor` — GPU/CPU color classification before `ObserveClassified`.
  - `IVisionPosePredictor` — async pose/hand ONNX inference (`PoseModels`, `PoseRequest`, `SceneFocus`).
  - `IVisionMovementPlugin` / `IVisionAutopilotPlugin` — coordinated stick movement, trigger pulses, and offline hands-free automation (with physical-input kill-switch).
  - `IVisionGuideProvider` / `IVisionGuideSession` — live visual guides drawn over video.
  - `IVisionFeedbackSession` — OCR post-action grading and adaptive timing (`SessionOnly` for transient lobby latency vs durable `AcceptTimingSettings`, `ReviewLast`, `Notify`).
  - `IVisionEnvironmentMonitor` — idle screen checks to update player menu controls.
  - `IGameControllerPlugin` — custom controller profile actions.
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
- **Missing files in `data/source.json`:** `tools/package_sources.py` automatically hashes `package.json`, `build-ui.mjs`, `*.csproj`, `ui/*.{ts,tsx}`, every `<Compile>` / `<EmbeddedResource>` path declared in `*.csproj`, `assets.trainingGlob` and `assets.sourceGlobs` from `pack-spec.json`, and an optional `controllerTrainerFile`. Declare custom asset folders in your `.csproj` or `assets.sourceGlobs` — never edit `tools/package_sources.py`.
- **`Modularity check failed`:** Run `python tools/check_modularity.py --sdk ../AccessRelayStudio-Source` to verify core tooling stays plugin-neutral, no `.csproj` links `../../shared/vision/` or cross-plugin `../` paths, templates stay self-contained, and `shared/vision/pose.json` matches Studio's `VisionSharedModels`.
- **Duplicate plugin or broken Xbox auto-select:** Remove older renamed `<old-id>@*` folders from Studio's `InstalledPacks` folder when renaming a plugin ID.

## Using the shared pose model

Set `assets.sharedPose` to `true` and `runtime.contractVersion` to `32` in `pack-spec.json`. No `../../shared/vision/` entries belong in the `.csproj`.

Use `AccessRelayStudio.Core.VisionSharedModels.BodyPose` for body-only tracking and
`VisionSharedModels.BodyPoseSha256` when building a `VisionCaptureModelSet` with
additional plugin-owned capture models (`hand.onnx`, `text-det.onnx`, `text-rec.onnx`).
The builder reads `shared/vision/pose.json`, verifies the canonical file in
`packages/.shared/vision/<sha256>/pose.onnx`, and emits a shared reference. CI checks
that `shared/vision/pose.json` stays in exact sync with `VisionSharedModels`. A game
can install its body model without another game.

For offline transfers, preserve the `packages/<id>/<version>/` and `packages/.shared/`
layout together. When updating the pin, add the new model under its digest and
rebuild every consumer with a new version. Keep older published digests intact.
