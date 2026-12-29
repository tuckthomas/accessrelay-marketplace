# Autopilot ML implementation checklist

**Scope** · Offline NBA 2K27 Street Kings · [Current Autopilot](autopilot.md) · [Shot creation and replay evidence](Autopilot-Shot-Creation-Checklist.md)

**Goal.** Learn how a player creates space, chooses a shot, defends and rebounds. Optimize for confirmed qualifying makes per offensive possession while preserving the selected goal and player settings. In **Mid-range only**, every route, dribble, counter and shot must serve a mid-range attempt. An open three, an expiring clock or a rebound never authorizes another shot type.

**First milestone.** Produce a recording that can reconstruct one complete possession, from inbound through outcome, with the controller action, court position, ball hand, defender and tracking confidence aligned in time. Then train a small model to predict the next human action and compare it with the rules in shadow mode.

## Assignment board

Each numbered stage is an independently assignable work package. Assign Stage 0 to the integration owner. Stages 1 and 2 can start discovery immediately. Agree on the Stage 0 examples before implementing writers and readers. Check a stage only after its acceptance tests pass and the next owner has the artifacts.

| Done | Stage | Suggested owner | Depends on | Handoff |
| --- | --- | --- | --- | --- |
| [ ] | 0. Contracts and baseline | Integration agent | Existing planner | Schemas, examples, evaluation rules |
| [ ] | 1. Perception | Vision agent | 0 | Time-stamped court observations and accuracy report |
| [ ] | 2. Recording | Capture agent | 0 | Synchronized recording bundle and validator |
| [ ] | 3. Possessions and labels | Data agent | 0 for fixtures, 1 + 2 for real data | Versioned training dataset and fixed splits |
| [ ] | 4. Imitation learning | Training agent | 3 | Human action model and ONNX export |
| [ ] | 5. Shadow inference | Runtime agent | 0 for stub, 4 for trained model | Read-only predictions, latency and disagreement report |
| [ ] | 6. Offensive policy | Offense agent | 3 for outcome training, 4 + 5 for integration | Eligible action ranking and controlled offline trial |
| [ ] | 7. Defense and rebounding | Defense agent | 3 + 5 | Separate defensive policy and trial results |
| [ ] | 8. Offline reinforcement learning | Optimization agent | 6 or 7 for the selected policy | Evaluated challenger and promotion decision |
| [ ] | 9. Personalization and retraining | Lifecycle agent | 5 for infrastructure, 6 or 7 for rollout | Profile-specific models, monitoring and rollback |

**Parallel assignments**

- [ ] **First wave** — Stage 0 owns the interfaces, Stage 1 audits perception, Stage 2 audits recording, and Stage 3 builds the fixture reader.
- [ ] **Second wave** — Stage 3 validates real data, Stage 4 builds the training pipeline, and Stage 5 tests the runtime with a deterministic stub model.
- [ ] **Third wave** — Stages 6 and 7 develop independently against the frozen runtime interface. Stage 9 prepares model storage and rollback.
- [ ] **Fourth wave** — Stage 8 evaluates one policy at a time. Stage 9 promotes only candidates that pass the agreed checks. A successful imitation or outcome model can ship without waiting for reinforcement learning.

### Ownership and handoff rules

- [ ] Keep basketball-specific logic, features, labels, training and UI in `AccessRelayMarketplace-Source`. Keep `AccessRelayStudio-Source` game-neutral. Studio retains exclusive ownership of controller output.
- [ ] Paths below are relative to `plugins/nba2k27-autopilot/` unless otherwise identified. Proposed new modules belong to their stage owner.
- [ ] The integration owner coordinates edits to shared entry points, especially `NbaLiveAutopilotSession.cs`, `AutopilotPlugin.cs`, `pack-spec.json` and the Marketplace catalog. Other agents deliver separate modules, fixtures and tests.
- [ ] Each handoff includes changed paths, schema and model versions, exact reproduction commands, test results, failure examples, remaining unknowns and the next consumer. Keep recordings, large datasets and checkpoints outside source control.
- [ ] Preserve current profiles, counters, add-on settings and active sessions. Use isolated replay and test processes. Coordinate local installation separately from model training and packaging.

## Starting evidence

The existing planner uses visual models for perception, hand-written rules for decisions and a per-profile score adjustment in `src/MovePerformance.cs`. After 12 measured landings for the same goal, move and starting hand, an eligible move can receive up to 0.4 extra score. Autopilot currently declares `trainingAdapter` as `none`. Its training entry point performs a configuration check.

| Existing evidence | Result | Consequence |
| --- | --- | --- |
| Recorded court trace, 963 observations across four possessions | Both planners requested one legal shot. Reverse-stick corrections fell from five to zero. | Keep both planners as baselines. The two requests came from different possessions. |
| Separate 720p video replay, 924 samples | 360 offensive samples, 279 player markers, 53 floor positions, three recognized hands, zero sustained defender tracks | Prioritize court projection and identification. Neither planner requested a shot on this replay. |
| Installed-action harness | 18 hand-specific variants exercised, including timing, cancellation and neutral handoff | Reuse the existing action executor. Verify in-game outcomes separately. |

These are observations from one recorded game. A fixed replay can compare decisions and detect illegal requests. It cannot reveal how a defender would have reacted to a different move.

## Architecture and permanent constraints

1. Studio captures video and physical and sent controller states on a common clock.
2. Perception converts recent frames into court observations with confidence, age and missing-value indicators.
3. The game plugin constructs eligible actions from the goal, court geometry, possession, settings, available plugins and remaining time.
4. The learned policy ranks those candidates using only information available at decision time. The deterministic planner provides a fallback for low-confidence predictions when tracking remains valid.
5. The plugin rechecks actual conditions after each animation and immediately before release. Studio executes one approved action and reports completion or cancellation.
6. The recorder joins observed outcomes to executed actions. Training produces a separate candidate model for evaluation.

### Required checks for every policy

- [ ] Preserve **Mid-range only**, **Three-point only** and **Sequential goals**. Stop at the selected target. Only Sequential goals advances automatically. Persist both counters and count confirmed qualifying makes only.
- [ ] Apply the legal-action filter before scoring and again before execution. Include the key, arc, corner line, baseline, sideline, projected landing, uncertainty, balance and current possession. Keep preferred distance separate from legal geometry.
- [ ] Exclude threes, layups, dunks, post shots and putbacks in Mid-range only. Allow backcourt travel, paint exits and rebound recovery. If no legal shot exists, reposition or wait and record the reason.
- [ ] Honor all existing switches, move limits, clock urgency and profile timings. Never infer consent to pass, steal or execute a disabled move. A rebound starts a fresh possession read.
- [ ] Preserve offline confirmation, online detection, F9, manual override, stale-frame cancellation, camera-cut handling and possession-loss cancellation. Clear pending commands and temporal state on interruption.
- [ ] Require fresh tracking for an action. If critical observations are missing, suppress the associated command. If the model is unavailable but tracking is usable, retain eligible rule-based play.
- [ ] Keep Auto-Green responsible for shot timing. Clear dribble and Quick Stop stick and trigger output before handing off to the armed shot controller. Never overlap right-stick owners.

## Stage 0 — Freeze the interfaces and baseline

**Owner** · Integration agent. **Output** · Versioned schemas, small shared fixtures and a baseline report.

- [ ] Inventory `NbaShootingGoals.cs`, `NbaShotCreation.cs`, `NbaCourtRead.cs`, `NbaLiveActions.cs`, `NbaMoveRequest.cs`, `ShotCreationSettings.cs` and Studio runtime contract 28.
- [ ] Define the observation, candidate, decision, execution, outcome and model-manifest records below. Specify types, units, nullability, coordinate frames and schema versions.
- [ ] Define stable action IDs for wait, bring-up, move to a target, change pace, individual dribbles, counter, Quick Stop, shoot, inbound, pass, defend, contest, rebound and steal. Allow direction, target, hand and timing parameters where applicable.
- [ ] Record which actions the existing executor supports. Mask unsupported actions. Reuse Dribble Moves manifest IDs and Studio completion sequences.
- [ ] Freeze baseline source revisions, settings, replay inputs and scoring code. Include one open wing, one contested possession, one camera cut, one rebound and one final-second three-only opportunity under Mid-range only.
- [ ] Agree on numerical acceptance thresholds for tracking quality, model accuracy, latency, fallback frequency and performance regressions before examining the held-out test games. Record the hardware and capture settings.

**Acceptance**

- [ ] C# and Python readers agree on every fixture, including unknown hand, missing defender and a cancelled action.
- [ ] The baseline report distinguishes predicted actions, controller requests, sent inputs, actual releases and confirmed makes. Every tested policy must produce **zero out-of-zone requests**.

### Minimum shared data contract

| Record | Required information |
| --- | --- |
| Session | Recording ID, game ID, source, capture settings, controller profile, player build and animations, plugin versions, model version, goal, switches, thresholds, timing frequency |
| Observation | Frame ID, capture and availability timestamps, possession ID, phase, game and shot clocks, court calibration, player position and velocity, ball position and hand, tracked bodies, likely defender, confidence, age and missing-value flags |
| Candidate | Action ID and parameters, target, predicted landing, predicted release gap, time cost, eligibility and reasons for rejection |
| Decision | Decision ID, observation IDs, eligible set, planner or model version, per-action scores, selected action, confidence, fallback reason and action source |
| Execution | Decision ID, request sequence, physical input, composed output, sent status, start, completion, cancellation and observed animation timestamps |
| Outcome | Observed landing, change in separation, release position, coverage, shot type, result, rebound, turnover, possession end and evidence source |
| Model manifest | Artifact hash, feature order, units, normalization, action vocabulary, sequence length, supported profiles, dataset version, runtime requirements and validation results |

## Stage 1 — Establish reliable visual perception

**Owner** · Vision agent. **Inputs** · Stage 0 fixtures, original full-resolution video and the compressed review clip. **Output** · Court observations and per-condition error report.

- [ ] Audit Marketplace `shared/nba2k27/tracking/`, Lockdown Defender's controlled-player tracking and Autopilot's `NbaCourtRead.cs`. Reuse observations without applying defensive steering during offense.
- [ ] Separate missing marker, missing hoop, rejected court transform, off-court estimate, ambiguous identity, occluded ball and stale track in diagnostics. Reproduce the missing floor position at 72.32 seconds in the review clip.
- [ ] Label court landmarks, hoop, key, arc, corner boundaries, player feet, ball, wrists, teammates and defenders. Include camera changes, non-red rims, compression, crowded elbows and sideline traps.
- [ ] Compare the current detector with learned landmark or object detection where errors justify it. Estimate court coordinates in feet and measure uncertainty near zone boundaries.
- [ ] Track the controlled player and other bodies across frames. Estimate position, velocity, closing speed, mirrored movement and defender identity. Keep uncertain tracks as obstacles. Reset motion across camera cuts.
- [ ] Estimate possession, ball hand and animation state. Represent unknown hand explicitly. Reject a hand-specific move when the estimate is missing or stale.
- [ ] Measure floor-position coverage and error, zone classification near lines, identity switches, hand accuracy and coverage, possession errors and sustained defender tracking. Report by court, camera, resolution and occlusion.

**Acceptance**

- [ ] Meet the agreed thresholds on held-out original recordings. Report false positives as well as coverage. Demonstrate at least one complete tracked, contested possession with a visible move and landing.
- [ ] Demonstrate that missing or uncertain observations inhibit unsafe release and reset pending moves. Deliver scored examples and failure clips to Stages 2 and 3.

## Stage 2 — Record synchronized training data

**Owner** · Capture agent. **Input** · Stage 0 schemas. **Output** · Recording bundle, reader and integrity checks.

- [ ] Reuse Studio's `Vision/GameRecorder.cs`, `Core/GameInputLog.cs` and `StudioRuntime.cs`. Preserve the existing video, `recording.json`, `frames.csv` and `controller.csv`.
- [ ] Add a timestamped plugin event stream for observations, eligible and rejected actions, scores, decisions, dispatch, cancellation, fallback and outcomes. Keep NBA-specific details in the plugin.
- [ ] Distinguish manual play, assisted human play, deterministic Autopilot, shadow predictions and model-controlled actions. Preserve the physical input and the accepted sent output separately.
- [ ] Join by monotonic PC ticks and the recorded stopwatch frequency. Measure capture, inference, send and display delays. Never align streams solely by frame number.
- [ ] Use bounded asynchronous writes. Record dropped samples, gaps, reconnects and incomplete files. Preserve capture, controller polling and Auto-Green timing under load.
- [ ] Provide local retention controls and a validator for missing files, out-of-order timestamps, duplicate IDs, dropped data and broken decision-to-execution links.

**Acceptance**

- [ ] Reconstruct one manual and one automated offline possession. Show the action, controller transition and observed response on a common timeline.
- [ ] Validate interruption and disk-pressure fixtures. Quantify recording overhead and synchronization error. Stage 3 can read a bundle without running Studio.

## Stage 3 — Segment possessions and produce labels

**Owner** · Data agent. **Inputs** · Stages 1 and 2. **Output** · Versioned Parquet dataset, label-review queue and train/validation/test manifests.

- [ ] Segment inbounds, possession changes, offensive rebounds, defensive rebounds, live play, stoppages, menus and camera cuts. Retain parent possession IDs across second chances.
- [ ] Map human stick and button sequences to action IDs, directions, movement targets and durations. Use Studio request IDs for scripted moves. Flag ambiguous matches for review.
- [ ] Label defender response, actual landing, balance, release gap, shot type, contest, make or miss, turnover and rebound ownership. Separate attempted, sent, completed and visually confirmed actions.
- [ ] Keep unknown outcomes unscored. Exclude online segments, corrupted spans, manual interventions during automation and ambiguous ownership from the affected training objectives.
- [ ] Create causal observation windows ending before each decision. Exclude future frames, later OCR results, shot feedback and final scores from model inputs.
- [ ] Split by complete game or recording session before generating overlapping windows. Group clips from the same game together. Reserve unseen courts or opponents for generalization tests.
- [ ] Audit coverage by hand, move, build, defender behavior, clock pressure and outcome. Keep failed attempts, turnovers, passes and deliberate waits.

### Proposed starting collection targets

| Material | Initial target |
| --- | ---: |
| Manual gameplay | 10–20 hours |
| Manually played offensive possessions | 500–1,000 |
| Shot-creation sequences | 300+ |
| Defensive possessions | 500+ |
| Individual move examples | 100+ per move, covering both hands |

These targets guide collection. Use held-out learning curves, class balance and annotation quality to decide where additional footage is useful.

**Acceptance**

- [ ] Review sampled labels against video and controller logs. Publish agreement rates, missing-label counts, class distributions and exclusion reasons.
- [ ] Verify zero game overlap across splits and zero future information in features. Rebuilding from the same source manifest produces the same dataset.

## Stage 4 — Learn the player's decisions through behavioral cloning

**Owner** · Training agent. **Input** · Stage 3 human demonstrations. **Output** · Reproducible PyTorch training job, ONNX model, manifest and held-out metrics.

- [ ] Review Auto-Green's `training/Run-NbaTraining.py` and `training/Train-VisionModel.py` for reusable infrastructure. Add an Autopilot-specific training entry point and package the required training files.
- [ ] Start with a simple classifier and movement regression baseline. Compare a small GRU and, if justified by the data, a compact Transformer using recent court observations.
- [ ] Condition on goal, profile, hand, momentum, defender history, available time and eligible actions. Predict action type, direction, target, stick intensity and timing as appropriate.
- [ ] Train on human demonstrations first. Separate assistance-generated inputs from human intent. Balance common movement and wait frames against rare decisions such as counters.
- [ ] Measure per-action precision and recall, top-k agreement, target error in feet, action timing error, calibration, repeated destinations and reverse-stick corrections. Compare against the rules and a simple frequency baseline.
- [ ] Export ONNX with fixed feature ordering, normalization, masks and temporal reset rules. Save training configuration, seed, dataset hash and evaluation metrics.

**Acceptance**

- [ ] Meet the Stage 0 criteria for human-action prediction on unseen games. Show results by move and hand, including weak categories.
- [ ] Verify PyTorch and ONNX outputs agree within the agreed numerical tolerance. Deliver golden input/output sequences to Stage 5.

## Stage 5 — Run the model in shadow mode

**Owner** · Runtime agent. **Inputs** · Stage 0 contract, then Stage 4 model. **Output** · C# ONNX Runtime inference and a comparison report.

- [ ] Build the inference adapter in the game plugin. Validate model hash, schema, action IDs and tensor shapes before loading. Use CUDA where available and measure CPU fallback.
- [ ] Run inference away from the controller polling loop. Bound queues, discard late or out-of-order results, and invalidate cached predictions after possession, camera, profile or goal changes.
- [ ] Run the model beside manual play or the current planner. In shadow mode, suppress every model-generated controller request, including button taps, dribbles and shot triggers.
- [ ] Log prediction confidence, rejected actions, selected fallback, human or baseline action, disagreement reason and actual outcome. Add a review view for recurring disagreements.
- [ ] Report median, p95 and p99 inference time, capture-to-decision age, dropped predictions, CPU/GPU load and any effect on Auto-Green. Respect Studio's existing 200 ms stale-video guard.
- [ ] Exercise missing model, invalid tensor, GPU failure, timeout, stale capture, online detection, F9 and manual override. Verify deterministic fallback or neutral output as appropriate.

**Acceptance**

- [ ] Prove identical controller output with shadow mode on and off for the same recorded inputs. No shadow prediction may actuate a control.
- [ ] Meet the latency budget on the target PC. Supply a disagreement report and nominate specific offensive and defensive situations for controlled trials.

## Stage 6 — Rank offensive actions by expected outcome

**Owner** · Offense agent. **Inputs** · Stage 3 outcomes, Stage 4 imitation model and Stage 5 runtime. **Output** · Opt-in offline offensive policy.

- [ ] Train an action-conditioned model to estimate open qualifying shot probability, turnover risk, separation gained, time to release, landing error and qualifying make probability.
- [ ] Train outcome targets only for actions actually executed. Flag candidates with insufficient examples. Avoid giving an untried action the recorded outcome of a different action.
- [ ] Filter illegal or disabled actions first. Combine imitation scores, expected outcome and calibrated risk over the remaining candidates. Compare with the current route score and `MovePerformance` bonus. Avoid double-counting move success.
- [ ] Evaluate immediate open shots, movement, change of pace, hesitation, in-and-out, crossover, behind-the-back, between-the-legs, escape, size-up, stepback and Quick Stop. Reassess after each completed action.
- [ ] Reuse installed Lua and active controller timings. Supply the observed hand and desired direction. When Dribble Moves is unavailable, expose the reason and continue eligible movement and pull-ups.
- [ ] Preserve **Create space**, **Use dribble moves**, **Allow counters**, **Allow stepbacks**, **Allow hesitations**, **Quick Stop**, **Shoot when open**, **Avoid contested shots**, **Vary shot locations** and **Don't pass**.
- [ ] Include cases where the best predicted action is illegal. For example, mask a stepback that crosses the arc even if it scores above a legal lateral escape. Take an already open qualifying jumper without adding a move.
- [ ] Compare rule-only, imitation-only and outcome-ranked policies in matched offline games. Alternate policy order and hold the build, settings, opponent and venue as constant as practical.

**Acceptance**

- [ ] Verify zero out-of-zone requests, zero overlapping right-stick commands and zero attempts after the target is reached. Exercise shot-clock pressure, tracking loss, bad landings and interrupted counters.
- [ ] Report qualifying makes per possession, time to first clean shot, separation gained, contested attempts, repeated destinations, reverse-stick corrections, turnovers and fallback rate. Include sample sizes and uncertainty. Promote only if the agreed improvement and regression criteria pass.

## Stage 7 — Learn defense and rebounding

**Owner** · Defense agent. **Inputs** · Stages 3 and 5. **Output** · Independently selectable defensive policy.

- [ ] Learn opponent direction, likely drive lane, shot initiation, pass likelihood and defensive recovery from recent tracks. Compare against Lockdown Defender's existing behavior.
- [ ] Predict where and when the ball can be recovered using shot trajectory, rim position, player movement and uncertainty. Separate boxing out, moving toward the rebound and jumping.
- [ ] Estimate steal opportunities alongside foul and missed-assignment risk. Retain **Rebound**, **Attempt steals** and the chosen defensive strategy as independent controls.
- [ ] Prevent defensive steering on offense. Clear defensive state on changes of possession, immediately reassess after the catch and suppress automatic putbacks.
- [ ] Evaluate transition delay, time to recover position, opponent separation at release, rebound opportunities won, late or premature jumps, steals, fouls and defensive breakdowns.

**Acceptance**

- [ ] Compare against the current defense on held-out clips and matched offline games. Verify no disabled steal or rebound input, no defensive input crossing into offense and no automatic putback.
- [ ] Demonstrate that the offensive and defensive models can be enabled, disabled and rolled back independently.

## Stage 8 — Evaluate offline reinforcement learning

**Owner** · Optimization agent. **Inputs** · Validated Stage 6 or Stage 7 policy and recorded trajectories. **Output** · Candidate model and evidence-based promotion or rejection.

- [ ] Build transitions containing state, eligible action set, executed action, elapsed time, confirmed outcome, next state and terminal reason. Keep interrupted or incomplete transitions distinct.
- [ ] Begin with a conservative offline approach constrained to actions represented in the dataset. Compare against imitation and supervised outcome prediction. Keep unsupported actions masked.
- [ ] Treat the following rewards as an initial experiment. Apply each event once, avoid stacking duplicate credit, cap intermediate rewards and retain hard eligibility checks outside the reward function.

| Observed event | Proposed reward |
| --- | ---: |
| Confirmed qualifying make | +100 |
| Open qualifying attempt | +20 |
| Measured increase in separation | +10 |
| Defensive rebound | +15 |
| Successful steal | +15 |
| Turnover | −50 |
| Heavily contested attempt | −25 |
| Unnecessary repeated move | −5 |
| Shot-clock violation | −40 |

- [ ] Test for repeated dribbles that collect separation rewards, passing to avoid a miss, stalling, excessive reaching and exploiting OCR errors. Compare reward changes against actual basketball outcomes.
- [ ] Evaluate recorded decisions first, then shadow predictions and controlled offline trials. Do not use a fixed replay as a simulator of alternative defender reactions.

**Acceptance**

- [ ] Retain the strongest existing policy unless the new candidate improves the agreed possession-level outcomes without increasing safety violations or exceeding regression limits.
- [ ] Publish the reward configuration, dataset coverage, failure cases and comparison against both the rules and supervised policy.

## Stage 9 — Personalize, retrain and roll back

**Owner** · Lifecycle agent. **Inputs** · Stage 5 runtime and an approved offensive or defensive policy. **Output** · Profile-aware model management and repeatable retraining.

- [ ] Scope personalization by controller profile, player build, animation set, move, direction, starting hand and goal where evidence supports it. Begin with the shared model for sparse profiles.
- [ ] Learn move effectiveness, preferred shot locations, settle times, defender-specific responses and when to stop chaining. Preserve explicit settings over learned preferences.
- [ ] Keep human demonstrations, rule-generated behavior and prior model behavior identifiable. Review low-confidence decisions and failed possessions before adding them to future training sets.
- [ ] Train candidates in the background or while idle under measured resource limits. Pause training when it affects capture or shot timing. Never replace an active model mid-possession.
- [ ] Use Studio's shared controls for rules-only, shadow and approved ML modes. Show active model version, training coverage, fallback reason and rollback status.
- [ ] Version model artifacts, configuration, schema and metrics together. Validate the candidate, preserve the last known good version and switch atomically between sessions.
- [ ] Monitor drift after game updates, court changes or animation changes. Fall back to the approved shared model or deterministic planner when confidence or compatibility deteriorates.

**Acceptance**

- [ ] Verify profile isolation, cold start, restart persistence, interrupted training, corrupted model recovery, failed promotion and one-step rollback.
- [ ] Demonstrate one complete recording-to-retraining cycle with a held-out comparison and an explicit promotion or rejection decision.

## Final integration checklist

- [ ] Run Studio ownership checks and the movement, Autopilot, vision and input-scheduling verification suites. Run the Marketplace core, installed-action, replay and UI tests for every changed plugin.
- [ ] Verify online detection, F9, manual input, stale video, controller disconnect, missing actions, inference failure and camera cuts in each enabled mode. Confirm neutral output before starting another offline session.
- [ ] Rebuild affected UI bundles before their tests. Package from the current working tree, validate catalog and source hashes, then verify the matching Studio installation and add-on versions.
- [ ] Record results separately for source implementation, packaging, local installation, shadow evaluation and controlled offline play. Leave any unverified item open.

### Agent completion template

| Field | Fill in at handoff |
| --- | --- |
| Stage and owner | |
| Implemented scope and changed files | |
| Consumed and produced schema, dataset and model versions | |
| Commands, fixtures and artifact paths | |
| Baseline and candidate metrics, sample sizes and uncertainty | |
| Failed checks, unknowns and follow-up work | |
| Next owner and prerequisites satisfied | |
| Decision | Pending / accepted / rejected / blocked |
