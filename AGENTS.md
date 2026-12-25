# AccessRelay Marketplace — Agent Guide

- **Plugin UI contract:** Plugins consume Studio's shared UI API (`GameUiHost.apiVersion === 1`) via `ui/host.ts` and bundle no copy of React or Studio's controls.
- **No legacy backward-compatibility shims:** The user is the sole active user; do not add backward-compatibility shims, deprecated JSON field aliases, or version-migration fallbacks for old plugin releases. Only keep the user's current saved profiles working.
- **Directory layout:** In `plugins/nba2k27-auto-green/ui/`, keep all `.ts`/`.tsx` helper files at the **top level** of `ui/` (`build-ui.mjs` uses non-recursive `readdir(ui)`) and import siblings with `.js` extensions.
- **UI design & accessibility rules:**
  - Use Studio shared primitives (`Button`, `Card`, `Disclosure`, `Field`, `Select`, `SelectableCard`, `ListRow`, `MetricGrid`, `MetricTile`, `DataTable`, `KeyValueList`, `StatusText`, `DirtyFormFooter`, `Toggle`, `Modal`, `Notice`).
  - Never use raw `<button>`, `<input>`, `<select>`, `<textarea>`, `<details>`, `variant="unstyled"`, clickable `<div>`/`<span>`, or hardcoded hex/`rgb()`/`rgba()` colors.
  - Keep all styles in `ui/pluginStyles.ts` using Studio theme tokens and font sizes `>= 14px`. Only `VisionWorkspace.tsx` mounts `<style>{nbaPluginStyles}</style>`.
  - Guardrail test: `plugins/nba2k27-auto-green/tests/ui/ui-guardrails.test.tsx`.
- **Required rebuild/validate sequence after any `plugins/nba2k27-auto-green/ui/` edit:**
  1. `cd plugins/nba2k27-auto-green && node build-ui.mjs`
  2. Run `vitest run` in `plugins/nba2k27-auto-green` (tests import `dist/ui/index.js`).
  3. From repo root: `python tools/package_nba.py --sdk <path-to-AccessRelayStudio-Source>`
  4. From repo root: `python tools/validate.py` (verifies exact SHA-256 hashes against `source.json`).
