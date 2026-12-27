# Autopilot shot creation checklist

**Offline Street Kings implementation plan** · [Current Autopilot behavior](autopilot.md)

**Mid-range only governs the entire possession.** Every offensive decision must help create a mid-range jumper. An open three, a clear path to a dunk, an expiring shot clock or a completed goal must never override the selected shot type.

## 1. Make the selected goal binding

- [x] Add a persistent **Shot selection** control with **Mid-range only**, **Three-point only** and **Sequential goals**. Keep the existing sequence available to profiles that use it.
- [x] In Mid-range only, eliminate threes, layups, dunks, post shots and putbacks before scoring options. Apply the same filter to planned dribble finishes, counters, late-clock choices and learned preferences.
- [x] Allow the player to bring the ball up from outside the arc, escape the paint and recover rebounds. Outside the selected zone, find a route into it and keep the shot trigger off.
- [x] Stop at the configured mid-range target and report completion. Only Sequential goals can advance automatically to threes. Preserve both counters across restarts and mode changes.
- [x] Count only confirmed qualifying makes. Log an out-of-range release as a planning error even if the shot goes in.

## 2. Replace the fixed route with a read of the court

The planner checks for an open jumper at the current position before ranking nearby pull-ups. The previous 19.5-foot ring and routine reverse-stick correction have been removed.

- [x] Generate candidates from the current position, projected stopping point, open lanes and reachable pull-ups near both wings, the elbows and the top of the key.
- [x] Check the actual lane, baseline, sideline, corner three and arc boundaries. Distance alone cannot distinguish a wing jumper from a shot in the paint.
- [x] Separate legal shot geometry from preferred distance. Replace the uniform 4.5-foot key buffer with a margin based on momentum and projection uncertainty. Keep legal open wing shots available.
- [x] Identify the likely on-ball defender from sustained proximity, body position, closing speed and mirrored movement. Treat teammates and uncertain tracks as obstacles. Avoid assuming the nearest person is the defender.
- [x] Rank eligible options by expected separation **at release**, balance, lane congestion, boundary risk, travel distance and time to shoot. Prefer a clean shot already available.
- [x] Ease off sprint and reduce stick pressure before the stopping point. Use Quick Stop when momentum would carry the player through an opening. Reserve reverse input for a genuine overshoot.
- [x] Hold a good route through minor tracking jitter. Change course when the defender commits or an opening closes. Vary equally good options without adding random delays or unnecessary moves.

## 3. Create space with Dribble Moves

- [x] Check possession, ball hand, defender momentum, remaining time and the predicted landing zone before each move.
- [x] Execute one move, observe the defender again and measure the new gap. Take the shot when balanced and open. Use a counter only when it improves the opportunity.

| Defender read | First choice | Mid-range constraint |
| --- | --- | --- |
| Gives space or retreats | Stop and shoot | Take the open jumper immediately |
| Closes hard | Hesitation or in-and-out, then attack the open side | Pull up before entering the key |
| Commits to one side | Crossover toward the opposite side | Check the lane and landing position |
| Cuts off the drive | Behind-the-back or between-the-legs counter | Avoid traffic and the paint |
| Crowds the ball | Lateral escape | Stay inside the arc and clear of the sideline |
| Overruns a drive | Stepback | Reject if projected foot placement risks a three |
| Stays balanced | Short size-up or change of pace | Reassess before committing to another move |
| Recovers quickly | Counter toward the new opening | Stop chaining when time or space runs out |

- [x] Under clock pressure, shorten the sequence and choose the best valid mid-range attempt. If none exists, leave the trigger off and record why.
- [x] Recheck possession, tracking, feet, momentum and defender gap after each animation and immediately before Auto-Green takes control. Cancel a shot if the actual landing falls outside the permitted zone.

**Example possession.** The ball handler reaches the right wing. A hesitation draws the defender forward, opening a lateral pull-up at 16 feet. Quick Stop settles the player, then Auto-Green takes the shot. If the defender stays back, take the first open jumper and skip the hesitation.

**Installed actions.** Studio prepares the requested scripts when the offline session starts. Each move receives a sequence number, signed ball hand and direction. The controller releases the script inputs before reporting completion or cancellation through `NbaMoveFeedback`.

## 4. Connect the existing plugins

- [x] **Autopilot** — implement candidate filtering and scoring in `src/NbaShootingGoals.cs`. Track defender motion, ball hand, move completion and final shot eligibility in `src/NbaLiveAutopilotSession.cs`.
- [x] **Dribble Moves** — expose individual actions from `dribble-moves/moves.json` through Studio. Reuse the installed Lua moves and active controller profile timings. Supply the observed ball hand and desired direction explicitly.
- [x] **Lockdown Defender** — reuse court projection and tracking. Expose the observations needed to predict an opponent’s movement without applying defensive steering on offense.
- [x] **Quick Stop and Auto-Green** — finish or cancel the dribble, clear its stick and trigger inputs, settle if needed, then hand control to the armed shot controller. Prevent overlapping right-stick commands.
- [x] **Studio** — add a game-neutral request and completion path for installed actions. Contract 28 accepts installed Lua actions and reports completion or cancellation by sequence.
- [x] Keep offline confirmation, online detection, manual override, F9 and stale-frame cancellation active throughout each move. Cancel pending inputs on possession loss or camera cuts.
- [x] If Dribble Moves is unavailable, explain why and continue with eligible movement and pull-ups. Never substitute another shot type.

## 5. Expose settings with Studio’s shared controls

- [x] Use the existing `Toggle` component for **Create space**, **Use dribble moves**, **Allow counters**, **Allow stepbacks**, **Allow hesitations**, **Quick Stop**, **Shoot when open**, **Avoid contested shots** and **Vary shot locations**. All nine default to on.
- [x] Preserve **Don't pass**, **Rebound** and **Attempt steals** independently. A rebound starts a fresh possession read and never authorizes an automatic putback.
- [x] Persist the following starting values per controller profile.
- [ ] Tune the defaults once labeled move outcomes are available.

| Setting | Initial value |
| --- | ---: |
| Preferred mid-range distance | 12–21 ft |
| Desired separation at release | 4.5 ft |
| Maximum consecutive moves, including counters | 3 |
| Defender prediction horizon | 250 ms |
| Shot-clock urgency | 5 seconds |
| Offensive aggressiveness | 70% |

## 6. Verify against recorded possessions

- [x] Replay the same possessions with the current and proposed planners. Log the goal, player position, defender, ball hand, move, predicted and actual landing, release gap and rejection reason.
- [x] Test open wings, closeouts, crowded elbows, sideline traps, stepbacks near the arc, rebounds, tracking loss and a final-second possession with only a three available.
- [x] Require **zero out-of-zone shot requests** in Mid-range only. Verify that reaching the target stops play and restarting preserves the mode.
- [x] Compare time to first clean shot, reverse-stick corrections, repeated destinations, separation gained and contested attempts.
- [ ] Compare turnovers and qualifying makes per possession on labeled runs of both planners.
- [x] Track performance by move, ball hand and player profile. After sufficient samples, favor moves that reliably create open qualifying shots. Keep all goal restrictions in force.
- [x] Verify that manual input, F9, stale video and online detection interrupt a move and clear its pending output before testing in a new offline session.

### Verification evidence

The [replay procedure](autopilot.md#replay-verification) uses the same observed positions for the pre-change planner and the proposed planner. The 77-second Street Kings trace in `.verification/autopilot/report.json` contains 963 observations and four offensive possessions with a live clock. The comparison logs each observation in `.verification/autopilot/comparison.jsonl`.

| Planner metric | Previous | Proposed |
| --- | ---: | ---: |
| Mid-range request frames | 1 | 1 |
| Requests outside the zone | 0 | 0 |
| Reverse-stick corrections | 5 | 0 |
| Repeated first destinations | 0 | 0 |
| Contested requests | 0 | 0 |
| Possessions with a clean request | 1 | 1 |
| Time from live clock to first clean request | 3.28 s | 0.00 s |
| Change in nearest-body gap at that request | +14.50 ft | 0.00 ft |

Each planner found its only clean request in a different possession. The proposed planner selected the first live-clock frame at 33.04 seconds. The previous planner selected a frame at 72.32 seconds. The live two-frame confirmation still applies. These isolated decisions cannot establish a speed or separation advantage.

The trace lacks ball-hand and turnover labels. Recorded score changes describe the original game. Replaying controller decisions over fixed positions cannot establish how many shots either planner would have made. Keep the initial settings until paired runs provide those outcomes. Move preferences begin only after 12 measured landings for the same controller profile, goal, move and hand.

### Video and controller checks

The separate 720p review video of the same game contains a court diagram and text overlay. At 12 Hz, the video run produced 924 pose samples with zero online alerts. Of 360 offensive samples, 279 had a player marker, 53 had a projected floor position, and only three had a recognized hand. No sustained defender track formed. Both planners issued zero shot requests on these observations. This video supplied no measured dribble landings. At 72.32 seconds the player marker was present but the floor position was missing.

The action harness exercised 18 installed action variants across both hands, including a controller profile with a 96 ms crossover. The host poller cleared an active escape on manual override, the F9 stop path, online detection, stale video, a camera cut and possession loss. An uninterrupted escape released both sticks and the sprint trigger, followed by Quick Stop, a neutral settle interval and the armed virtual shot trigger. This was an in-memory controller test.

- [ ] Validate court projection and actual dribble landings on an original full-resolution Street Kings recording, then compare labeled possession outcomes. Keep the shot gate closed when court tracking is missing.
