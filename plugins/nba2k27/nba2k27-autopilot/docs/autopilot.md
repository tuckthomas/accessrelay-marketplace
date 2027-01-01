# Autopilot: Offline Shooting Goals

Autopilot supports three shooting modes in offline Street Kings and in MyCAREER Open Run (the Open Court Athletics gym). New progress files start with **Mid-range only**. Existing progress files without a saved selection retain **Sequential goals**. Each counter starts with a target of 600 makes.

| Shot selection | Eligible attempts | Stop condition |
| --- | --- | --- |
| Mid-range only | Balanced jumpers outside the key and inside the arc and corner lines | Mid-range target reached |
| Three-point only | Balanced shots beyond the arc or corner line | Three-point target reached |
| Sequential goals | Mid-range first, then threes | Both targets reached |

Change **Shot selection** while Autopilot is stopped. Both counters survive mode changes. An expiring clock can relax the separation requirement, but the selected zone still applies. The planner reports rejected releases through `planningErrors` and `lastPlanningError`.

## Game modes

The Autopilot page starts with **Auto-restart**. Below it, a tab selects the game mode: **Street Kings** or **Open Court Athletics**. Autopilot starts with the settings of the selected tab. It does not check which mode the game is in. Studio remembers the tab, and it cannot change during a run.

| Setting | Kept for |
| --- | --- |
| Shot selection, Don't pass, Seconds between calls for the ball | Each game mode |
| Shot creation | Each game mode and controller profile |
| Shooting goals: counts and targets | Both modes together |
| Auto-restart, Court overlay | Both modes together |

A mode that has never been edited starts from the settings saved before the modes were separate. Editing one mode leaves the other as it was.

## Court overlay

In **Autopilot → Court overlay**, enable **Paint boundary**, **Three-point line**, or **Mid-range area**. The Autopilot icon in the player opens the same switches and a separate Start or Stop action. Changes persist during manual play and automation. Capture must be running. With no live court, the settings page shows a labeled diagram.

The player outlines the lane and the arc with its two straight corners. Hatching marks the area between them. Autopilot learns where each line is painted and keeps it there, so a player crossing a line or a brief false reading cannot move it. Solid sections were seen within the last second. Dashed sections are hidden and stay at their learned position. While a body covers the free throw line, the other lines keep the court in place. The guides follow the camera between two analyzed pictures. They disappear when the basket is lost for more than 250 ms. They also stay hidden until the painted lines confirm where the court is. White lines and dark lines on a bright floor both work, and each court uses one kind. The display switches have no effect on gameplay.

Autopilot samples each boundary in floor coordinates. It favors spots halfway from the lane to the perimeter along each direction from the rim while accounting for defenders, movement, and the clock. A three-point target sits beyond the measured perimeter. Release checks use the same lines as the guides. The player's position is measured on the floor 2.7 ft behind the stamina gauge, where recorded shots place the shoes. If the depth of the court cannot be confirmed, a shot needs twice the clearance from the line.

## Prerequisites

Installing **Autopilot** from Marketplace automatically prompts to install any missing required add-ons
in dependency order first:

- `nba2k27-auto-green` — supplies `hand.onnx`, `text-det.onnx`, and `text-rec.onnx` models plus shot-meter execution (`VirtualTriggerHeld`).
- `nba2k27-lockdown-defender` — court projection, hoop/stamina tracking, and movement planning.
- `nba2k27-dribble-moves` — individual dribbles, combos and the Quick Stop scripts with the ball-hand reader.

The Experimental build uses Studio runtime contract 40 and the shared pose model. Studio installs the model once for all games. Install the matching Experimental versions of Auto-Green, Lockdown Defender and Dribble Moves before starting a session. The Rust companion handles live decisions and sends progress back to the profile that started the run.

Autopilot asks Studio for the active Lockdown Defender prerequisite at session start. It forwards live defensive frames and the calibrated distance scale to a dedicated tracker. Lockdown Defender returns movement, current marker and court coordinates. A change of possession clears motion history. A reset to 24 clears pending reaches and jumps. Confirmed appearance can carry over to the new view. Inbounds, calls for a pass and shot selection remain in Autopilot.

## How it works

| File | Job |
| --- | --- |
| Studio `Core/GoalEngine.cs` | Picks the best option for the highest unfinished goal (`AcrossGames = true`). Knows no game. |
| Studio `Core/VisionAutopilot.cs` | Contract 28 hands-free Autopilot host state machine, physical-input kill-switch, staleness expiry, offline gate, and virtual trigger handoff. |
| Studio `Vision/VisionHudOcrWorker.cs` | Low-priority ~2 Hz HUD OCR worker that yields immediately to live shots and post-shot feedback OCR. |
| Studio `Core/ControllerActionResolver.cs` | Exposes `IControllerPoseProvider` / `IControllerPoseSignal` for live pose observations. |
| `src/AutopilotPlugin.cs` | Registers `nba2k27-autopilot` and implements `IVisionAutopilotPlugin` with persisted state and reset controls. |
| `src/NbaLiveAutopilotSession.cs` | Implements `IVisionAutopilotSession` combining court/stamina-bar tracking, HUD OCR, `BallHandDetector`, `NbaAutopilotPlanner`, and online-mode safety stops. |
| `shared/nba2k27/tracking/` | Shared court projection, marker detection, name star detection and ball detection. |
| Lockdown Defender `CoordinatedDefense.cs` | Tracks the assigned opponent with `MatchupArrows.cs` and steers between that player and the hoop. The manual tracker and coordinated tracker share `DefensiveTracking.cs`. |
| `src/NbaAutopilotHud.cs` | Reads Street Kings `PTS`, shot-clock side (`OurBall` / `TheirBall` / `Stopped`), floor name labels, banner distance, and post-game rematch prompts. |
| `src/OpenRunRestart.cs`, `src/OpenRunScreens.cs` | Start the next Open Run from the recap pages, the blackboard and the matchup screen. |
| `src/NbaGoatSkill.cs` | Reads the right-stick symbol of an unlocked GOAT Skill and times the press. |
| `src/NbaOpenCourtClock.cs` | Reads the Open Run scoreboard and works out which team has the ball. |
| `src/NbaShootingGoals.cs` | Coordinates possession, inbounds, camera transitions, shooting goals and delegated movement. |
| `src/NbaAutopilotProgressStore.cs` | Atomically saves and restores goal progress and settings across games and Studio restarts. |
| `src/AutopilotGameMode.cs` | Names the game modes and the settings each one keeps for itself. |

## Detected ball

Studio can run one ball and rim detector for all NBA 2K27 add-ons. Set it under **Settings → Pose estimation → Object detection**. It starts in **Heuristics only**, where nothing changes.

| Mode | Autopilot uses |
| --- | --- |
| **Heuristics only**, or no detector | The color search for the ball and the drawn hoop |
| **Shadow compare** | The same. Studio counts how often the detector agrees |
| **Auto** | The detected ball for possession, passes in flight, steals and rebounds. The color search returns for any picture without a current result |

- The detector must see the ball beside a new player in two pictures before that player has it. A pass that crosses another player's wrists does not count as a catch.
- A picture where the detector finds no ball means that the ball is hidden, not that the color search should guess.
- The detected rim is used for rebound timing only when the drawn hoop is lost.
- Shots keep their own timing. Detection pauses while a shot is armed.
- The Autopilot mode also covers the Lockdown Defender tracking that runs inside it.

[Train the ball detector](../../nba2k27-dribble-moves/docs/ball-detector.md) describes the dataset, the training and the limits a model must pass.

## Shot creation

Install **Dribble Moves 2.1.0** to enable individual dribbles. Without that add-on, Autopilot explains the missing actions and continues to position for legal pull-ups. Quick Stop comes from Dribble Moves 2.1.0 and works for either hand when **Use dribble moves** is off. Auto-Green remains independent.

Studio saves **Shot creation** settings for each game mode with the active controller profile. Goal counters survive switching profiles. Stop Autopilot to change the settings.

| Shot limit | Default | Range |
| --- | --- | --- |
| Maximum three-point distance (ft) | 27.5 | 23 to 41.75 |
| Maximum mid-range distance (ft) | 23.75 | 10 to 23.75 |

Both limits use the estimated distance from the rim, in quarter-foot increments. The player's current position and projected stop must both fit the selected zone and limit. **Shoot when open** and the shot clock cannot override a limit. The preferred mid-range distances guide route scoring. Choosing a low three-point limit can leave only the corners available.

### Three-point positioning

**Shot creation → Corner three preference** defaults to **25%**. Lower values favor the wings and top of the arc. At **0%**, Autopilot skips corner threes entirely. At **100%**, it prioritizes an open corner when choosing a new spot. The percentage sets a preference. Actual attempts depend on openings, travel time, passing lanes and the shot clock. The slider applies with or without the ball and leaves mid-range goals unchanged. Disabling corners while setting the maximum three-point distance below the arc can leave no legal shot.

Autopilot checks the measured line on the shooting side, the current position and the projected stop. It projects each visible ankle separately and leaves room for the shoe. When either ankle is obscured, the floor marker must clear the line by more than 1.55 feet. An inside shoe still blocks the shot. The player must remain set for at least 150 ms. Autopilot nudges the player sideways to clear the line and looks for a wing if it cannot establish a safe stance. The same checks apply on a short clock.

### Screens and matchups

With **Create space** and **Call for a pick** enabled, Autopilot can hold LB when guarded with confirmed possession. It looks for another player approaching the defender's flank, then turns around the outside shoulder on that side. The call expires after 2.1 seconds if no screen develops. A lost possession, stale tracking or a short clock ends the call. The planner checks balance and coverage again before shooting.

The pose estimate uses shoulder, hip, knee and ankle landmarks corrected for camera depth. After three usable readings on each player, a defender estimated at least three inches taller gets an additional 200 ms of closeout prediction, up to one second. Obstructed or bent poses can leave the comparison unavailable. In that case the configured lookahead applies.

### Dribble actions

- Studio prepares each installed Lua action before polling begins. The active profile supplies its timing. The observed hand and requested direction apply only to that request.
- During offense, Lockdown Defender identifies the controlled player. Shared court projection places the other visible bodies on the floor. Only the defensive phase requests steering from Lockdown Defender.
- A fresh capture renews a running move. Losing possession or tracking, a camera cut, manual input, stale video, online detection or a stop cancels the move. Completion releases the sticks and triggers before another observation can authorize a shot.
- The profile records observed separation changes and qualifying open landings by goal, move and starting hand. At least 12 measured landings are required before an action can receive a score bonus of up to 0.4. Only candidates that passed the zone, lane, move and clock checks receive a bonus. A landing is separate from a confirmed make.

### Replay verification

Run the Windows validation executable with `--actions` to check both hands against the installed action definitions and the continuous LB hold. `--replay-game <runtimeRoot> <modelsDir> <mp4> <fromSec> <lengthSec> <outputJson>` produces a summary and a companion `.trace.json` at 12 pose samples and two HUD reads per second. Substitute `--replay-threes` to test the three-point planner. Controller output stays in memory.

Run `tests/Core/Compare-Planners.ps1 -Trace <trace.json> -Output <comparison.jsonl> -BaselinePlanner <previous-NbaShootingGoals.cs>` to feed the same observations to both planners. The comparison counts planner requests before the live two-frame confirmation. A reversal requires two consecutive stick magnitudes over 0.2 with a direction change greater than 120 degrees. A repeated destination means the first goals are less than one foot apart across consecutive possessions. The nearest observed body supplies the gap. Unknown hands and missing turnover or qualifying-make labels remain unscored.

## Gameplay switches

Change these settings while Autopilot is stopped. Studio saves each change for the next run. The restart switches are at the top of the page.

| Switch | Default | Behavior |
| --- | --- | --- |
| Don't pass | On | Keep requesting the ball during live offense, including when waiting at the shot spot. Stop on a catch or change of possession. When off, request a pass only while bringing the ball up or getting open. |
| Seconds between calls for the ball | 2.0 s | Choose 0.5 to 10 seconds in half-second steps. The interval applies to repeat requests. |
| Sit Paint | Off | In Lockdown Defender, choose this for Street Kings or other modes without defensive three seconds. Stay near the rim and meet drives inside the lane even when assigned to a perimeter player. |
| Rebound | On | Close on a shot in flight, box out near the basket and attempt one Y jump within eight feet on arrival. A sustained wrist raise followed by a release is a fallback. A clock reset can finish the approach after rim contact without initiating a late jump. |
| Attempt steals | Off | Tap X after two nearby low-dribble observations. Allow at least 2.5 seconds between attempts to limit reaching fouls. |
| Street Kings - King of Court | Off | After a loss, start a new single-player game with Buckets, your player, and Walls while shooting goals remain. This works independently of the rematch switch. |
| Open Court Athletics - Play again | Off | After an Open Run ends, press **A** on both recap pages, **A** at the blackboard and then **Start**, while shooting goals remain. This works independently of the rematch switch. |

### King of Court after a loss

Enable **Street Kings - King of Court** before starting Autopilot. After observing a running Street Kings clock and a loss recap, Autopilot advances each visible recap prompt once. It waits through rewards until **Open Court Menu** appears. It checks the highlighted tile, lineup slots and teammate names as the menus change.

The December 28 recording shows the following 17 controller presses. Directions use the D-pad. The times identify the recorded inputs. Autopilot waits for the screen to change between steps.

| Recording time | Action | Xbox input |
| --- | --- | --- |
| 5:09.137 | Open the court menu | A |
| 5:10.591–5:12.184 | Select **King of Hollows Park** on the Single Player tab | Up, Left, A |
| 5:15.427–5:15.911 | Move Tepes III to the middle matchup | A, Down, A |
| 5:16.526–5:18.870 | Put Buckets in the first slot | Up, A, Right, A |
| 5:19.646–5:22.039 | Put Walls in the third slot | Down, Down, A, Right, Right, A |

The recording ends with **Start Game** available. Autopilot adds one **Menu (Start)** press after confirming the filled lineup and that prompt. It waits for live play before another loss can trigger the sequence.

## GOAT Skills

An unlocked GOAT Skill adds a tab with its icon to the left end of the player bar at the top right. Autopilot activates it by pressing in the right stick for 110 ms, the length of the recorded press.

- The tab and the icon change color with the skill. Autopilot reads only the right-stick symbol below the icon, which is white on black.
- The symbol must stay visible for 0.4 seconds. Each unlock gets one press. If the tab is still there after three seconds, Autopilot tries again, at most three presses in total. The tab must be gone for two seconds before the next unlock counts.
- The press needs a running shot clock, so it waits while the clock stands at 24 after a basket. It also waits until no other button, shot, move or right-stick input has been requested for 0.3 seconds, and until three seconds after a shot request. It never replaces another input.

In the Open Run recorded on December 29 at 09:39, the tab appeared with the takeover at 171.7 seconds, the right stick was pressed at 176.4 seconds with 21 on the clock, and the game answered **GOAT SKILL ACTIVATED** as the tab disappeared. Both recorded skills are purple. Other colors are covered by recolored test pictures.

## Street Kings tracking and possession

Street Kings players wear street clothes, so uniform color splits are unreliable. Autopilot uses appearance only for individual identification. Team possession comes from the HUD.

- **Controlled player** — The stamina bar and adjacent star identify the player. Lockdown Defender learns appearance from three unambiguous marker and pose matches. During an obstruction it compares shirt and shorts colors, size and motion. Ambiguous matches are rejected. A pose alone cannot train the appearance model or authorize a shot.
- **Transition** — A confirmed inbound queues both A presses with full forward and RT. After the 70 ms inbound tap, one controller report releases A. The next report presses A to request the ball while full forward and RT remain held. The return call does not wait for another video frame. The initial run lasts up to 1.15 seconds without an offensive clock update. A live turnover ends it immediately. A lost backcourt position can support up to 650 ms of forward movement.
- **Offensive zones** — The key and its boundary are post territory. Mid-range begins outside the key and includes the three-point line. Three-point territory begins beyond the arc or corner line. Approach speed and projection uncertainty determine the required clearance. The live zone badge reports position independently of the current goal.
- **Possession** — The clock side identifies the team. A matching player label or the ball at the controlled player's wrist confirms a catch. An unreadable label preserves the last known owner during the possession.
- **Ball in your hands:** fuses `NbaAutopilotGameTracker.Mine` (name labels, ~2 Hz) with `BallHandSignal` (orange ball at wrists, ~12–15 Hz).
- **Spacing on offense** - The planner checks the player's feet and projected stop before comparing routes. Nearby players and visible takeover rings count as traffic. With Create Space and Avoid Contested Shots on, an unclear mid-range read prompts a lateral cut. The planner checks the new location and limits this extra cut to 1.6 seconds. A short clock skips the cut. Dribble Moves and Quick Stop requests wait for completion before a fresh court read.
- **Defense** - The blue floor arrows identify the assignment. The target is on the line from the assigned opponent to the hoop, typically 1.2 to 2.75 feet inside the opponent. Hold position when already covering that line. After acquisition, each new visual match keeps the assignment active without an arrow timeout. The tracker uses motion, nearby poses and a shirt and shorts color sample learned from confirmed arrows. It keeps looking through gaps in the controlled player marker. If the opponent disappears completely, prediction stops after 0.4 seconds. The configured fallback protects the paint or shades the ball handler while the tracker looks for the same uniform for up to 1.25 seconds from the last sighting. A clear arrow pair can switch the matchup. A new possession clears it.

## Open Run scoreboard

Open Run is five against five with one shot clock for both teams, so the clock alone does not show whose ball it is. The camera always faces the basket under attack, and the walls behind the baskets differ: a black curtain at one end, red graffiti at the other. Autopilot reads the wall while the clock runs and keeps the last team while it waits on 24.

Autopilot starts with your team attacking the curtain, as in every recorded game. Each basket shows whose end it was. The first one can swap the ends, later ones need two in a row. The ends start over after 20 seconds without the scoreboard. The automatic King of Court restart ignores this scoreboard.

The graffiti wall holds many orange spots of ball size. When one picture has six or more spots of one ball color, the shot tracker ignores that color for a second, so the wall cannot start a rebound. The gold floor hides the gold strip of the stamina bar. On defense the tracker then looks for the bar beside the name star, and accepts a weaker match if its blue end is visible.

Autopilot runs upcourt right away on every throw-in after an opponent's basket, also when a teammate throws the ball in. It does not wait for the catch.

A defender pressed against the shooter can merge with the shooter in pose detection, here as in Street Kings. Autopilot can then treat the shot as open.

### The next Open Run

Enable **Open Court Athletics - Play again** before starting Autopilot. After observing a running Open Run clock, Autopilot recognizes each screen by its own words, waits a quarter second and presses once.

| Screen | Recognized by | Xbox input |
| --- | --- | --- |
| Recap, page 1 | **MyCAREER RECAP** title, **A Continue** and the glow under **PAGE 1** | A |
| Recap, page 2 | The same with the glow under **PAGE 2** | A |
| Blackboard | **A Open Court Menu** at the bottom | A |
| **OPEN RUN MATCHUP** | The title and **Start Game** at the bottom | Menu (Start) |

The recap pages also move on by themselves after about six seconds, so Autopilot never repeats a press there. At the blackboard and the matchup it presses again after four seconds if the screen has not changed, at most twice. Start needs the matchup screen to follow the A press at the blackboard. If Start does nothing three times, or the next game does not begin within two minutes, Autopilot stops with a message. On any other screen it waits.

Two recorded endings from December 29 define these screens. Both were wins. No sign of a win or loss is used, but a loss has not been recorded yet.

## Tracking and shot rules in 0.2.1

- The floor bar locates the controlled player independently of pose detection. On defense, when the teal end of the bar disappears, the tracker can match the remaining gold strip to the star beside the name. It does not require readable text. A matching pose can bridge a brief gap. A change of possession clears the previous defensive position.
- When the player becomes visible before the basket during a camera turn, Autopilot tracks the marker on screen and keeps the stick centered until the basket returns. The shot feedback banner is excluded from rim detection. Defensive projections more than about five feet outside the court are discarded.
- On a camera switch the stick stays centered while the view settles. Upcourt movement depends on the projected player position. Targets remain inside the sidelines.
- After a basket, the right clock can remain at 24 while the inbounder stands behind the scoreboard. A baseline pose with the floor marker hidden starts the inbound and sprint. One inbound retry is allowed if that cue persists. A switch to the offensive clock ends the inbound sequence.
- The fallback key extends eight feet on each side of the basket through the free-throw line, 13.75 feet from the rim. Mid-range aims outside that rectangle with extra clearance and inside the three-point line. The planner checks the position twice before requesting a shot.
- A post badge vetoes midrange credit. An ambiguous two needs a matching shot position. Distance alone can exclude the entire key only beyond the distance to its farthest corner.
- Replay rows include the current floor marker in normalized screen coordinates (`markerX`, `markerY`) and the projected position in feet (`across`, `outFt`), the offensive zone and RT sprint request. Missing values are null. A visible marker can lack a court position during a camera turn. A stationary clock, an inbound and a lost marker are separate conditions.

## Implementation checklist

- [x] **Standalone `nba2k27-autopilot` add-on** with Marketplace `prerequisites` (`nba2k27-auto-green`, `nba2k27-lockdown-defender`, `nba2k27-dribble-moves`).
- [x] **Marketplace prerequisites installer** in Studio (`GamePackManifest`, `MarketplaceCatalog.ResolveInstallOrder`, `DesktopMarketplaceService`, `MarketplacePage` confirmation modal) and Marketplace tooling (`pack_builder.py`, `validate.py`).
- [x] **Sequential multi-goal planner** (`NbaMidRangeGoal` → `NbaThreePointGoal` via `GoalEngine`).
- [x] **Possession and pass calls** use the player label, wrist detection and the configured interval between requests.
- [x] **Street Kings assignment coverage** with a choice of paint or ball-handler fallback.
- [x] **Post-game rematch prompt parser** (`PLAY AGAIN` / `REMATCH` / `CONTINUE` / `NEXT`).
- [x] **Atomic progress persistence** (`NbaAutopilotProgressStore`).
- [x] **Live hands-free Studio autopilot host contract** (unattended `LeftX`/`LeftY`, discrete `A` taps, virtual Auto-Green trigger handoff, physical-input kill-switch, offline-mode gate, runtime contract 28).
- [x] **Live periodic ~2 Hz HUD OCR loop** (`VisionHudOcrWorker` + atomic multi-crop slicing, yielding immediately to live shot-meter decisions and feedback OCR).
- [x] **End-to-end `nba2k27-autopilot` `0.2.0` live wiring & persisted UI** (`IVisionAutopilotPlugin` / `IVisionAutopilotSession`, online venue safety stop, persisted settings/counts, live Start/Stop and reset controls).
- [x] **Floor-distance calibration & supervised Street Kings validation** (pitch-invariant `NbaCourtView` + live 1-shot banner distance self-calibration + graffiti-safe `NbaStaminaBar`; validated across Theater, MyCOURT, and Street Kings recordings).

## Historical 0.2.0 floor-distance calibration and replay validation (2026-12-25)

Calibrated against real recorded sessions (`2026-12-24 23.50` Theater, `2026-12-25 00.20` MyCOURT, `2026-12-24 03.03` / `03.04` Street Kings Claremont Court):

| Method | Matched | Median Error | p10..p90 | Max Abs Error |
| --- | --- | --- | --- | --- |
| Baseline (`HeightFrom`, `Horizon = -0.10`) | 13 pure bar-matched | `-2.58 ft` | `-13.84..+14.60 ft` | `18.48 ft` (`RMSE 10.62 ft`) |
| Pitch-invariant `NbaCourtView` (zero-shot, `horizon = hoop.Y - 0.12`, `Focal = 2.0`) | 13 pure bar-matched | `+0.53 ft` | `-4.00..+4.49 ft` | `4.58 ft` |
| + Live 1-shot banner self-calibration (held-out) | 11 held-out shots | `+1.00 ft` | `-1.14..+2.37 ft` | `3.56 ft` (`MyCOURT: 1.45 ft`) |

### Key fixes from real-footage inspection

- **Removed noisy `HeightFrom` camera height estimation:** Tall cosmetics (e.g., elf hat) and mid-shot jumps swung `HeightFrom` from `14.1` to `35.5 ft`, turning small bounding-box jitter into `14+ ft` floor-distance errors.
- **Pitch-invariant vanishing line + live 1-shot banner scaling:** Tracking `horizon = hoop.Y - 0.12` removes camera-tilt drift across venues; observing 2K's reported shot banner distance blends `_distanceScale` (clamped `[0.75, 1.35]`) for the active court.
- **Graffiti-safe `NbaStaminaBar`:** On Claremont Court (`2026-12-24 03.04`), thick yellow/cyan floor graffiti (`~20 px` tall) sits beside the thin (`3–4 px`) stamina bar. Requiring clear vertical borders above and below and scoring candidate bars improved cold detection on `03.04` from **`0/5` → `5/5`**.
- **`Floor` online-venue guard:** Added the `floor` crop to `ContainsOnlineMarker` so venues painted on the court floor (e.g., `THE THEATER`) halt Autopilot even without matching scorebug text.
- **Null-safe pose matching:** Replaced `.MinBy(...).Pose` (which threw `InvalidOperationException` on empty filtered tuples) with `.OrderBy(...).Select(...).FirstOrDefault()`.

### Continuous replay validation (`NbaLiveAutopilotSession`, 4 Hz pose / 2 Hz OCR)

| Recording | Venue | Duration / Ticks | Online Guard Hits | Phases | Makes & Self-Cal |
| --- | --- | --- | --- | --- | --- |
| `2026-12-24 03.03 NBA 2K27` | Street Kings (Claremont Court) | `60 s` / `240` | `0` false positives | `OurBall=86, TheirBall=92, Stopped=62` (`0` Unknown) | `MidRange=1` persisted (`pts=2`), `scale=0.822` (`1` sample) |
| `2026-12-24 23.50 Auto-Green` | The Theater (online) | `20 s` / `80` | **`80/80` (`100%`)** | Halted immediately | `OfflineEligible=false` |
| `2026-12-25 00.20 Auto-Green` | MyCOURT (practice gym) | `90 s` / `344` | `0` false positives | `Unknown=344` (no live `PTS`/clock HUD) | Safe `Wait` |

> **Follow-up tuning note:** In `2026-12-24 03.03`, `OurBall` tracking reported `Your player is not visible` on `82/86` ticks during rapid dribbles/jumps. Widening or temporally smoothing the stamina-bar-to-pose association on Claremont Court (plus non-red hoop detection if needed on other courts) is the next live polish item before long unattended runs.

## First baseline results (from Auto-Green replay prototype)

One recorded Street Kings game against the CPU, 77 seconds, on one court (2026-12-22):

- Four made threes were all counted as threes with the game's reported distance; zero false mid-range counts.
- Possession matched eye checks on **475/481** samples (6 unknown, 0 wrong).
- Your player was occluded in **47/374** offensive samples (now smoothed with a `0.4 s` grace window).
- Floor positions read up to ~4 ft too far from the basket around shots, so safe bands stay conservative until calibrated on mid-range recordings.
