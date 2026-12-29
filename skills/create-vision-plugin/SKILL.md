---
name: create-vision-plugin
description: Scaffold, implement, verify, package, and publish a new live vision game plugin for AccessRelay Studio inside AccessRelayMarketplace-Source. Use whenever asked to create a new game plugin, port a game's visual timing/detection logic to a plugin, or add a vision-powered add-on.
---

# Create a Vision Plugin for AccessRelay Studio

Use this workflow to build a new schema-2 game plugin (runtime contracts up to `32`) that compiles with zero warnings, reuses Studio's shared UI and React singleton, passes `check_modularity.py` and `validate.py`, and loads cleanly in Studio.

## Hard Rules

1. **Keep `AccessRelayStudio-Source` 100% game-neutral.** Never put game names, HUD rules, or game-specific fixtures in Studio. All game logic lives in `plugins/<id>/` (or a standalone plugin folder outside Marketplace).
2. **Keep core Marketplace tooling plugin-neutral.** Never hardcode plugin IDs or asset folder names in `tools/package_sources.py`, `pack_builder.py`, `plugin_structure.py`, `package_plugin.py`, `validate.py`, or `new_plugin.py`. Declare custom source/resource folders in the plugin's own `.csproj` or `pack-spec.json`.
3. **Never link `../../shared/vision/` or sibling plugins in `.csproj`.** Use `AccessRelayStudio.Core.VisionSharedModels` (`BodyPose`, `BodyPoseSha256`) from `AccessRelayStudio.Engine` with `assets.sharedPose: true` (`contractVersion: 32`). `shared/<group>/` is strictly opt-in for first-party sibling plugins.
4. **Never bundle React or raw controls in plugin UI.** Follow Studio's `GameUiHost` (`apiVersion === 1`) contract via `ui/host.ts`.
5. **No legacy backward-compatibility shims.** Do not add deprecated field aliases or old-version migration code.
6. **Immutable published versions.** Once `packages/<id>/<version>/pack.json` is committed to Git, bump `version` in both `package.json` and `*.csproj` before packaging again.
7. **Zero build warnings/errors.** Keep `<Nullable>enable</Nullable>` clean on both the plugin and its Core verification test project.

## Step 1 — Scaffold from the template

From `AccessRelayMarketplace-Source/`:

```powershell
python tools/new_plugin.py <plugin-id> --name "<Display Name>" --game-tag <game-tag> [--xbox-title-id <id>]
```

This copies `templates/vision-plugin/` into `plugins/<plugin-id>/` with:
- `pack-spec.json` (read by `tools/pack_builder.py` / `tools/package_plugin.py`)
- `package.json`, `build-ui.mjs`, `tsconfig.json`, `vitest.config.ts`
- `accessrelay.<plugin-id>.csproj` (`net10.0`, referencing `AccessRelayStudio.Engine`)
- `src/*Factory.cs`, `*Plugin.cs`, `*Profile.cs`, `*Settings.cs`, `*Predictor.cs`
- `training/Check-Plugin.py` (required workflow entry for schema-2 manifests)
- `ui/host.ts`, `ui/index.ts`, `ui/pluginStyles.ts`, `ui/VisionWorkspace.tsx`
- `tests/Core/PluginVerification.csproj` + `Program.cs`
- `tests/ui/TestHost.tsx`, `ui-guardrails.test.tsx`, `VisionWorkspace.test.tsx`
- `xbox-title-ids.json` (optional; enables automatic Xbox title-ID matching when unique)

## Step 2 — Implement game logic against Runtime Contracts (up to 32)

Key Studio host interfaces live in `../AccessRelayStudio-Source/src/AccessRelayStudio/Core/`:
- `VisionGamePlugin.cs`: `IGamePluginFactory`, `IVisionGamePlugin`, `IVisionCaptureProfile`, `GamePluginContext`, `IGameControllerPlugin`
- `VisionLivePredictor.cs`: `IVisionLivePredictor`, `IVisionClassifiedPredictor`, `IVisionPosePredictor`, `IVisionCaptureGapTiming`, `VisionControllerAction`, `VisionSignalObservation`, `VisionActionReceipt`
- `VisionRegionTracking.cs`: `VisionSharedModels` (`BodyPose`, `BodyPoseSha256`) for shared 17-keypoint body pose without linking `../../shared/vision/`
- `GamePluginPolicy.cs`: `IVisionFeedbackSession`, `IVisionEnvironmentMonitor`, `FeedbackContext`, `FeedbackDecision`

### Live predictor essentials (`*Predictor.cs`)
- `Observe(ReadOnlySpan<byte> bgra, int width, int height, int stride, long sequence, long generation, long captureTicks, VisionSignalContext context)` runs inside Studio's capture worker. Keep it **allocation-free** (no LINQ/heap arrays per frame) and guard `stride >= width * 4` and `bgra.Length >= stride * height`.
- **Timing formula owned by Studio:**
  `frameReceipt + TimeToTargetMs - videoEstimate - inputEstimate + correction`.
- Set `Action` (`VisionControllerAction`):
  - `Kind = VisionActionKind.ButtonRelease` (release a held button) or `VisionActionKind.RightStickStroke` (analog stick flick with `Curve`, `Variation`, `StrokeDurationMs`, `AnchorFraction`, `EndHoldMs`).
  - Set `ContinueAfterTriggerRelease = true` if a single trigger press should complete after release (requires an assigned trigger).
- Flip `CanArm => true` only once real visual detection and target forecasting are implemented and validated.
- Return `TimeToTargetMs: null` whenever confidence/velocity is insufficient. Optional flags on `VisionSignalObservation`:
  - `BackupAnchorTimestamp`: replaceable host-clock deadline fallback
  - `WithdrawPendingForecast`: cancel a pending unstarted stroke when fresh pixels contradict it
  - `ContinueCommittedAction`: let an already-started stroke finish during brief visual occlusion
  - `InvalidateAttempt`: abort the current attempt explicitly

### Optional host extensions
- **`IVisionClassifiedPredictor`:** Let Studio classify frames by `VisionColorRules` before calling `ObserveClassified`.
- **`IVisionPosePredictor`:** Request asynchronous pose/hand ONNX model inference via Studio (`PoseModels`, `PoseRequest`, `SceneFocus`).
- **`IVisionFeedbackSession`:** Post-action OCR feedback loop (`SearchRegion`, `Observe`, `Evaluate`, `ReviewLast`, `Notify`). Use `FeedbackDecision.SessionOnly = true` for transient lobby/server latency offsets so they never corrupt persistent profile baselines, and `AcceptTimingSettings` for atomic durable saves.
- **`IVisionEnvironmentMonitor`:** Periodic idle screen check that updates a player menu control (e.g., mode or venue).
- **`DescribePlayerMenu`:** Expose quick toggles/choices in Studio's player menu.
- **`context.Notifications` / `host.notifications`:** Post non-blocking notifications (`NotificationTone.Info | Success | Warning | Error`).
- **Upgrading to `kind: "training-plugin"`:** Only switch from `"plugin"` to `"training-plugin"` when adding offline model training (`trainingAdapter` + `visionAdapter: "temporal-release-v1"` + `auditEntry`/`experimentsEntry` + optional `captureModels` SHA-256 map in `pack-spec.json`).

## Step 3 — Build the UI safely (`ui/`)

- Keep **all** `.ts` / `.tsx` files at the **top level** of `ui/` (`build-ui.mjs` uses non-recursive `readdir(ui)`).
- Import sibling files with `.js` extensions (e.g. `import { pluginStyles } from './pluginStyles.js';`).
- **Always import `React` from `./host.js`** in every `.tsx` file (`build-ui.mjs` emits `React.createElement(...)`).
- Use only Studio shared primitives exposed on `host.ui` (`Card`, `Button`, `Field`, `Input`, `Select`, `Toggle`, `Tabs`, `Notice`, `StatusText`, `DirtyFormFooter`, `Disclosure`, `Modal`, `DataTable`, `MetricGrid`, `MetricTile`, `ProfilePicker`, `GameplayPreview`, etc.).
- **Forbidden (enforced by `tests/ui/ui-guardrails.test.tsx`):**
  - Raw `<button>`, `<input>`, `<select>`, `<textarea>`, `<details>`
  - `variant="unstyled"`
  - Clickable `<div>` or `<span>` with `onClick`
  - Hardcoded hex, `rgb()`, or `rgba()` colors (use CSS variables from Studio's theme)
  - Font sizes below `14px`
  - `<style>` tags outside `VisionWorkspace.tsx`

## Step 4 — Packaging & validation gotchas

- **Source hash discovery (`tools/package_sources.py`):** Automatically hashes `package.json`, `build-ui.mjs`, `*.csproj`, `ui/*.{ts,tsx}`, every `<Compile>` / `<EmbeddedResource>` path declared in `*.csproj`, `assets.trainingGlob` and `assets.sourceGlobs` from `pack-spec.json`, and an optional `controllerTrainerFile`. Do **not** edit `tools/package_sources.py` when adding custom folders.
- **Asset limits:** Max 128 declared assets per package; `data/source.json` and `pack.json` are generated by `tools/package_plugin.py`.
- **Modularity & standalone builds:** Verify with `python tools/check_modularity.py --sdk ../AccessRelayStudio-Source`. External plugins outside `AccessRelayMarketplace-Source` can scaffold with `new_plugin.py --output-dir <dir>` and package with `python tools/package_plugin.py --plugin-dir <dir> --sdk ../AccessRelayStudio-Source --artifacts-only [--out <dir>]`.
- **`pack-spec.json` folder rule:** `spec.id` must exactly match the directory name `plugins/<id>`.
- **Keep version synced:** `package.json` `version` and `*.csproj` `<Version>` must match.
- **Never run `vitest` and `package_plugin.py` in parallel** (`build-ui.mjs` wipes and rewrites `dist/ui/*.js` while Vitest imports it).

## Step 5 — Verify, package, and install locally

Run sequentially from `AccessRelayMarketplace-Source/`:

```powershell
pnpm install
python tools/package_plugin.py <plugin-id> --sdk ../AccessRelayStudio-Source --artifacts-only
dotnet run --project plugins/<plugin-id>/tests/Core/PluginVerification.csproj -c Release "-p:HostSdkRoot=$PWD/../AccessRelayStudio-Source"
pnpm --dir plugins/<plugin-id> exec vitest run --testTimeout=15000
```

Verify Studio's real hash-checking loader accepts the package:

```powershell
$tmp = Join-Path $env:TEMP "ar-loader-check"
dotnet run --project ../AccessRelayStudio-Source/src/AccessRelayStudio/Verification/Verification.csproj -c Release -- --installed-plugin "artifacts/packages/<plugin-id>/<version>/pack.json" $tmp
Remove-Item $tmp -Recurse -Force
```

When ready to publish to `catalog.json`:

```powershell
python tools/package_plugin.py <plugin-id> --sdk ../AccessRelayStudio-Source
python tools/validate.py
```

To install into the local Studio build (from workspace root):

```powershell
python scripts/update-local-plugins.py --plugin <plugin-id>
```

## Reference implementations

- Full vision + OCR feedback + training: `plugins/nba2k27-auto-green/`
- Controller/Lua workspace (no live vision): `plugins/nba2k27-dribble-moves/`
- Non-game audio source (`contractVersion: 21+`, no `gameId`): `plugins/youtube-audio/`
- Studio contract docs: `../AccessRelayStudio-Source/docs/extensions/installed-game-plugins.md` and `live-predictor-sdk.md`
