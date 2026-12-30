# Shot history in Studio's database

29 December 2026 · Phase 1B, task 1.4 · Claude Code · Contract revision 3 · Studio `262b5e7` and Marketplace `6017457`, both with local changes

Auto-Green tells Studio how to read its shots and reviews. Studio stores them without knowing the game. The declaration is [NbaHistorySchema.cs](../src/NbaHistorySchema.cs), version 1, and it needs runtime contract 34. Phase 1C implements storage and import in Studio. These features require the updated host and add-on together.

## What is declared

| Table | Role | Fields | Groups |
|---|---|---|---|
| `ShotAttempts` | Attempt | 48 | `graded`, `green`, `early`, `late`, `clean` |
| `ShotReviews` | Review, marked by `manualReview` | 6 | None |

- **Graded** means a result was read for a shot that was released. **Green** is a graded Excellent release whose tempo is Excellent or was not reported. **Clean** is a graded shot that is fit to tune from. The groups match the Performance page.
- A review has the run and receipt of its attempt. Studio builds `attemptId` from those two, so the add-on names it in the summary and does not declare it as a field. A review never counts as a shot.
- `rawText`, the text read from the screen, is discarded from both tables.
- Raise the version when a table, field or group changes. Give a field whose meaning changes a new name.

## How a timing change ends

Each entry now says what was asked for and how it ended. `previousCorrectionMs` and `nextCorrectionMs` are always the values in use before and after.

| `saveOutcome` | Proposed value | Value in use | After a restart |
|---|---|---|---|
| `null` | None | Unchanged | Unchanged |
| `persisted` | Set | The proposal | The proposal |
| `saveFailed` | Set | The proposal | The earlier value, unless a later save works |
| `rejected` | Set | Unchanged | Unchanged |

`proposedCorrectionMs`, `proposedTempoCorrectionMs` and `saveOutcome` are new values in the saved entry. They are not columns of `ShotAttempts`, so the contract revision stays at 3. Two recording faults are fixed. A tempo change that was in use but could not be saved used to be recorded as not applied. A rollback used to look like no adjustment, and now has `adjustmentMethod` `rollback`. How Auto-Green chooses its timing did not change.

## Examples

`scripts/database-contract/auto-green-v1.json` in the workspace, outside this repository, holds the declaration and nine made-up entries: `held`, `saved`, `reviewed`, `review`, `rejected`, `saveFailed`, `savedLater`, `cancelled` and `rollback`. The add-on's own feedback code wrote them. `review` belongs to `reviewed`.

## The add-on on screen

`useAddonCommand` in Studio's `DesktopUi/src/game-plugins/registry.tsx` sets `pluginId` on every request whose name starts with `history`. It replaces any ID the page sent. The add-on page uses it, because the add-on on screen may not be the selected one. Other requests are unchanged. UI API 1 and the shared React instance are unchanged.

This protects against mistakes. The host must still check the ID it receives.

## Checks

| Check | Result |
|---|---|
| Declaration against the approved contract | Every table, field, empty text, unit and group is equal |
| Phase 0 fixture, 5,407 rows | 5,367 attempts, 40 reviews, 4,908 graded, 1,225 green, 2,941 clean |
| Saved history, 7,600 rows, read only | 7,570 attempts, 30 reviews. Each group picks the same rows as the approved rule |
| Package 2.2.17 in Studio's loader and in the staged phase 1A SDK | Loads. Studio accepts the declaration and refuses attempts or reviews offered by the add-on |
| Add-on regression suite | Passed |
| Add-on page tests, 115 | 112 passed in the full run. The other three ran past their 5 second limit while the PC was at 96% load. All three passed when run again with a 30 second limit |
| Studio page tests, 288 | Passed, with the type, ownership, token and whitespace checks |

Not checked: a live game, an installed Studio, and `tools/validate.py` to the end. Validation stops because 2.2.17 is not in the catalog. Publishing belongs to phase 7A.

```powershell
dotnet run --project tests/Core/PluginVerification.csproj -c Release -- --history
```

From the workspace root:

```powershell
node scripts/database-contract/verify-auto-green.mjs scripts/database-contract/auto-green-v1.json scripts/database-fixture/data/shot-feedback-history.jsonl
```

## Phase 1C decisions

1. Studio serializes the schema with `WhenWritingDefault`. The verifier normalizes null placeholders on structural rules and preserves literal comparison values.
2. A live host save result takes precedence over the add-on's description. Imported records keep their original evidence.
3. The host reads `adjustmentMethod` to distinguish rollback from review and Auto-Tune.
4. An explicit retry produces a change row even when the proposed value equals the applied value. A shot with neither a proposal nor a changed value produces no change row.
5. `IHistoryPlugin.HistoryMode` supplies the current session mode. Older attempts lacking a mode stay unclassified. Missing verified build or model identity prevents recommendations.
