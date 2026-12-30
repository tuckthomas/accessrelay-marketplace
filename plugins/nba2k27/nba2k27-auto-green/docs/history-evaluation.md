# Timing history evaluation

29 December 2026. Version 1 thresholds were fixed before testing the held-out session code. Re-evaluate with new sessions after a rule change. Capture mode, controller operation and Auto-Tune keep their current behavior.

## Selection

Use the latest 500 attempts for the active profile, configuration key and game mode. Use only complete sessions in the window. Keep shots observed in the same host build, game build, add-on version, model hash and profile revision. Missing identity or a build change disqualifies that session. A caller must supply a valid session ID. Keep contested and unreadable attempts out of clean outcomes. A timing grade is separate from scoring.

Order whole sessions by observed time. Reserve the newest third, rounded up, for confirmation. Use at least nine eligible sessions. A discovery correction needs at least 30 clean attempts per correction from two sessions each. Compare only previously observed corrections within 2 ms of the active release setting. Choose the strongest candidate using discovery outcomes alone. Confirmation requires at least 30 clean attempts per correction from two held-out sessions each. Never fit the candidate on confirmation data.

## Decision

- Require an absolute green-rate gain of at least 10 percentage points in both partitions, with non-overlapping 95% Wilson intervals. Report sample counts, exclusions, the proposed change and the held-out difference.
- Never change timing for weak, mixed, missing or incompatible evidence. Wait at least 24 hours after an accepted recommendation. Reject stale revisions.
- Only assess automatic rollback when an undoable change exists and the post-change data contain at least 30 eligible attempts over two sessions with a loss of at least 10 percentage points versus the corresponding pre-change setting. Require non-overlapping 95% Wilson intervals and the same cooldown. Never override later edits.
- Default to observation. Automatic application and automatic rollback have separate opt-ins. Do not apply a correction while gameplay or recording is active. Manual undo remains subject to current host scope and revision validation.
- Compare fill speed, ping, backup use and timing within a single eligible population. Split continuous measurements at their median. Show coverage and 95% Wilson intervals. These associations describe the recorded cohort and do not establish causation. When current build or model identity is missing, label the selected profile, mode and configuration as descriptive only. Disable all recommendations for that cohort.

## Autopilot observations

Scoring requires a confirmed rise of two or three points. A shot attempt needs a shot banner near a tracked release. Turnovers require repeated explicit notices. Zone counts come from the release location when it is available. A reward needs two identical earned-VC readings at the end of a game. Never infer VC from a balance, possession, grade, or win.

Use at most 50 completed games in the same mode and controller profile. Require at least three with a confirmed zero start, 60 seconds of elapsed play, and 90% HUD coverage. Sum contiguous observation gaps up to three seconds. Require three games with one matching verified reward each before reporting VC per observed hour. An interrupted or incomplete game cannot establish a projection.

The event stream records both teams' shot-clock transitions. Only a closed possession on the controlled team can be associated with confirmed player points or a repeated turnover notice. The UI separates unresolved possessions, including those with missing clock coverage, conflicting signals or no confirmed outcome. An observed basket and a banner are independent observations. Dividing one by the other would produce an unsupported field-goal percentage.

## Verification

Run the following from the Auto-Green plugin directory after building the interface. The fixture lives in the shared workspace and contains synthetic records only.

```powershell
node tests/HistoryFixture.mjs ../../../../scripts/database-fixture/data
node node_modules/vitest/vitest.mjs run --testTimeout 60000 --maxWorkers 2 --reporter=verbose
```

The fixture check reconciles the distribution and CSV row IDs against contract revision 3. It exercises the older profile, tied timestamps and both transitions in New York daylight saving time. The UI tests use Studio's shared components in jsdom and synthetic command replies. Their Analytics render duration measures tab activation through the presence of summary and record counts. Measure database latency separately in the Studio verification harness.

Dashboard and Analytics read saved grades and attempts from Studio. The controller histogram uses the live feedback buffer because the approved history projection omits jitter, axis drift and trigger details. The timing evidence panel always identifies its active profile and mode independently of historical filters. A missing verified game build or model hash leaves suggestions in observation mode. Automation requires the evidence panel to be open with gameplay stopped.
