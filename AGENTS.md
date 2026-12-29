# AccessRelay Marketplace — Agent Guide

- **Plugin layout:** Plugins are grouped under `plugins/<group>/<id>/` (`nba2k27`, `gta-vi`, `studio`), keeping each folder name equal to its `pack-spec.json` `id`. Packages remain flat under `packages/<id>/<version>/`.
- **Creating a new vision/game plugin:** Read [`skills/create-vision-plugin/SKILL.md`](skills/create-vision-plugin/SKILL.md) and [`docs/creating-a-vision-plugin.md`](docs/creating-a-vision-plugin.md). Scaffold from [`templates/vision-plugin/`](templates/vision-plugin/) using:
  ```powershell
  python tools/new_plugin.py <plugin-id> --group <game-or-studio> --name "<Display Name>" --game-tag <game-tag>
  ```
- **Studio SDK contract docs (companion checkout):**
  - `../AccessRelayStudio-Source/docs/extensions/installed-game-plugins.md`
  - `../AccessRelayStudio-Source/docs/extensions/live-predictor-sdk.md`
  - Keep `AccessRelayStudio-Source` 100% game-neutral; all game logic belongs here in `AccessRelayMarketplace-Source`.
- **Plugin packaging:** Every plugin with `plugins/<id>/pack-spec.json` is built via `python tools/package_plugin.py <id> --sdk ../AccessRelayStudio-Source` (`--artifacts-only` for local smoke tests). Source hashing is controlled by `tools/package_sources.py`.
- **Plugin UI contract:** Plugins consume Studio's shared UI API (`GameUiHost.apiVersion === 1`) via `ui/host.ts` and bundle no copy of React or Studio's controls.
- **No legacy backward-compatibility shims:** The user is the sole active user; do not add backward-compatibility shims, deprecated JSON field aliases, or version-migration fallbacks for old plugin releases. Only keep the user's current saved profiles working.
- **Directory layout:** In any plugin's `ui/`, keep all `.ts`/`.tsx` helper files at the **top level** of `ui/` (`build-ui.mjs` uses non-recursive `readdir(ui)`) and import siblings with `.js` extensions.
- **UI design & accessibility rules:**
  - Use Studio shared primitives (`Button`, `Card`, `Disclosure`, `Field`, `Select`, `SelectableCard`, `ListRow`, `MetricGrid`, `MetricTile`, `DataTable`, `KeyValueList`, `StatusText`, `DirtyFormFooter`, `Toggle`, `Modal`, `Notice`, `ProfilePicker`, `Input`, `Slider`, `Checkbox`, `Tabs`, `Badge`, `EmptyState`).
  - Never use raw `<button>`, `<input>`, `<select>`, `<textarea>`, `<details>`, `variant="unstyled"`, clickable `<div>`/`<span>`, or hardcoded hex/`rgb()`/`rgba()` colors.
  - Keep all styles in `ui/pluginStyles.ts` using Studio theme tokens and font sizes `>= 14px`. Only `VisionWorkspace.tsx` mounts `<style>{...}</style>`.
  - Guardrail test: `plugins/<id>/tests/ui/ui-guardrails.test.tsx`.
- **Required rebuild/validate sequence after any `plugins/<id>/ui/` edit:**
  1. `cd plugins/<id> && node build-ui.mjs`
  2. Run `vitest run` in `plugins/<id>` (tests import `dist/ui/index.js`; never run in parallel with `build-ui.mjs`).
  3. From repo root: `python tools/package_plugin.py <id> --sdk ../AccessRelayStudio-Source`
  4. From repo root: `python tools/validate.py` (verifies exact SHA-256 hashes against `source.json`).
