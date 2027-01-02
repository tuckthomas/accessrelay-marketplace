# Dataset Studio Spec (Pure Rust + MCP + Native Studio UI)

`schemaVersion: 1`

## 1. Architecture

Dataset Studio replaces standalone domain-specific labeling web servers with a **domain-agnostic, Rust-first core** embedded inside the **Development Workshop** Studio plugin:

1. **Core library (`ar_dataset`), CLI & MCP Server (`ar-dataset-studio`)** — `plugins/studio/development-workshop/native/`
   - Pure Rust (`edition = "2024"`, zero .NET dependency).
   - Discovers and validates declarative `dataset-schema.json` manifests contributed by any plugin (games, add-ons, accessibility tools, or business apps).
   - Reads and writes datasets atomically with optimistic concurrency (`revision` SHA-256) and hard blind-split protection (`test` split is never readable or writable through Studio UI, CLI, or MCP).
   - Speaks MCP over stdio (`2025-03-26` JSON-RPC 2.0) and one-shot `--cli` JSON so agents and Studio share the exact same engine without interrupting a running Studio session.
2. **Declarative Plugin Schemas (`dataset-schema.json`)** — shipped by each domain plugin
   - Supplies task title, guidelines, geometry primitives, classes, semantic UI color tokens, keyboard shortcuts, session metadata fields, temporal frame window, storage adapter, and audit/training hooks.
   - Zero domain logic lives in `development-workshop` or `ar-dataset-studio`.
3. **Native Studio UI Tab (`Datasets`)** — `plugins/studio/development-workshop/ui/DatasetStudioPanel.tsx`
   - Uses Studio's shared React host singleton, components, and theme CSS variables (`var(--amber)`, `var(--accent)`, `var(--mint)`, `var(--danger)`, `var(--info)`, `var(--muted)`).
   - Calls `runtime/ar_dataset.dll` through a thin passthrough action (`datasetAction`) with zero C# dataset logic. `build.nativeLibrary` in `pack-spec.json` builds and packages it. Studio does not accept `.exe` files in add-ons, so agents run `ar-dataset-studio` from a source checkout.

---

## 2. Declarative Schema Contract (`dataset-schema.json`)

```json
{
  "schemaVersion": 1,
  "id": "my-plugin-task",
  "pluginId": "my-plugin",
  "title": "Human-readable task title",
  "description": "Short summary of what this dataset trains or evaluates.",
  "guidelines": [
    "Clear inline rule shown in the labeling toolbar."
  ],
  "storage": {
    "format": "accessrelay-frames-v1",
    "blindSplitNames": ["test"]
  },
  "temporal": {
    "neighborOffsets": [0]
  },
  "frameStates": [
    { "id": "labeled", "label": "Labeled", "shortcut": "L", "colorToken": "mint" },
    { "id": "empty", "label": "Empty", "shortcut": "E", "colorToken": "neutral" }
  ],
  "classes": [
    {
      "id": "field",
      "label": "Field",
      "primitive": "text-region",
      "colorToken": "accent",
      "shortcut": "F",
      "maxPerItem": 10,
      "helpText": "Optional inline guidance."
    }
  ],
  "sessionFields": [
    {
      "id": "documentType",
      "label": "Document type",
      "kind": "enum",
      "options": ["invoice", "receipt", "form"]
    }
  ],
  "workflows": {
    "auditScript": "training/Audit-Dataset.py",
    "trainRecipes": []
  }
}
```

### Supported Primitives
- `box`: normalized `[x, y, w, h]` in `[0, 1]`
- `circle`: normalized `[cx, cy, r]` in `[0, 1]`
- `polygon`: normalized `[[x, y], ...]` in `[0, 1]`
- `frame-tag`: item-level class tag (no geometry required)
- `text-region`: normalized `[x, y, w, h]` in `[0, 1]` plus `text` string (OCR / form extraction)

### Semantic UI Color Tokens
Plugins declare semantic tokens instead of hardcoded hex values so every overlay adapts cleanly to Studio themes:
- `accent` → `var(--accent)`
- `mint` → `var(--mint)`
- `amber` → `var(--amber)`
- `danger` → `var(--danger)`
- `info` → `var(--accent)` (theme-safe informational alias)
- `neutral` → `var(--muted)`

### Storage Formats
- `accessrelay-frames-v1`: standard generic JSON format (`session.json` + `labels.json` with `items[]` and `annotations[]`) for new games, add-ons, and business apps.
- `ball-labels-v1`: zero-migration adapter for existing `labels.json` (`frames[]` with `i`, `state`, `balls`, `rim`, `review`, preserving unknown fields such as `hand` and `imageSha256`). Reviews are stored as `person`, `assistant` or `none`, the only words `ball_data.py` accepts. A person's review sets `rimChecked`. Changed balls drop `earlierBalls`. A box is required for `visible` and `occluded` and refused for other states.

---

## 3. Safety & Concurrency Guarantees
- **Blind-split isolation:** refuses any dataset/session path with a `test` segment or any `labels.json` whose `split` matches `blindSplitNames` (always includes `"test"` case-insensitively).
- **Human-label protection:** `dataset_propose_labels` marks predictions as `review: "auto"` and refuses to overwrite items with `review: "human"` or `"approved"` unless explicitly overridden (`overwriteHuman: true`). `dataset_save_review` always saves as `auto` or `none` for agents and refuses items a person reviewed. Only the Datasets tab can approve.
- **Optimistic revision concurrency:** every item read returns a SHA-256 `revision` digest; `dataset_save_review` rejects stale writes when `expectedRevision` differs.
- **Atomic writes:** writes to a sibling `.tmp` file then renames over `labels.json` / `session.json`.
- **Path confinement:** image serving restricts paths to inside the target session directory and allows only `.jpg`, `.jpeg`, `.png`, and `.webp`.

---

## 4. MCP Tools & Resources

| Tool | Read-Only | Purpose |
|---|---|---|
| `dataset_list_schemas` | Yes | Discover and validate all plugin `dataset-schema.json` manifests. |
| `dataset_list_sessions` | Yes | List non-blind sessions with split, frame count, review breakdown, and metadata. |
| `dataset_summary` | Yes | Aggregate counts by split, review state, frame state, class, and empty share. |
| `dataset_get_queue` | Yes | Fetch filtered review queue (`unreviewed`, `auto`, `human`, `empty`, `all`) with paging. |
| `dataset_get_item` | Yes | Read normalized annotations, `review`, `revision`, and available neighbor frame offsets. |
| `dataset_get_image` | Yes | Return bounded base64 data URL for an item frame (or temporal neighbor offset). |
| `dataset_propose_labels` | No | Save AI/model pre-labels tagged `auto` without overwriting human-reviewed items. |
| `dataset_save_review` | No | Edit or mark an item empty as `auto`, with optional `expectedRevision` check. Cannot approve. |
| `dataset_update_session_meta` | No | Update schema-declared `sessionFields` atomically, preserving unknown keys. |
| `dataset_audit` | Yes | Run pure-Rust audit: missing images, coordinate bounds, cross-split hash duplicates, `held-out.json` overlap, and unreviewed counts. |

**Resources:**
- `dataset://schemas` (`application/json`) — discovered declarative dataset schemas.
