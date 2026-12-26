# Autopilot: Offline Shooting Goals

Autopilot is a standalone NBA 2K27 add-on (`nba2k27-autopilot`) for farming sequential shooting goals
in offline modes (default: **600 mid-range makes → 600 three-point makes** in Street Kings).

## Prerequisites

Installing **Autopilot** from Marketplace automatically prompts to install any missing required add-ons
in dependency order first:

- `nba2k27-auto-green` — supplies the shared `pose.onnx`, `hand.onnx`, `text-det.onnx`, and `text-rec.onnx` models plus shot-meter execution (`VirtualTriggerHeld`).
- `nba2k27-lockdown-defender` — court projection, hoop/stamina tracking, and movement planning.
- `nba2k27-quick-stop` — `BallHandSignal` (~12–15 Hz orange-ball wrist detection) and quick-stop flick scripts.

Already-installed prerequisites are kept as-is.

## How it works

| File | Job |
| --- | --- |
| Studio `Core/GoalEngine.cs` | Picks the best option for the highest unfinished goal (`AcrossGames = true`). Knows no game. |
| Studio `Core/ControllerActionResolver.cs` | Exposes `IControllerPoseProvider` / `IControllerPoseSignal` for live pose observations. |
| `src/AutopilotPlugin.cs` | Registers the standalone `nba2k27-autopilot` add-on inside Studio. |
| `src/NbaAutopilotHud.cs` | Reads Street Kings `PTS`, shot-clock side (`OurBall` / `TheirBall` / `Stopped`), floor name labels, banner distance, and post-game rematch prompts. |
| `src/NbaShootingGoals.cs` | Implements `NbaMidRangeGoal`, `NbaThreePointGoal`, `NbaAttack` camera-flip check, Street Kings defense modes, and `NbaAutopilotPlanner` (with `BallHandSignal` + HUD fusion and `0.4 s` occlusion grace). |
| `src/NbaAutopilotProgressStore.cs` | Atomically saves and restores goal progress and settings across games and Studio restarts. |

## Street Kings design: no jerseys, no defensive arrow

Street Kings players wear street clothes, so uniform color splits are unreliable. Autopilot never
uses jersey color detection or 2K's defensive matchup arrow:

- **Your player:** tracked by the stamina bar (`NbaStaminaBar`).
- **Possession:** tracked by which side the shot clock sits on (`NbaAutopilotHudRead`).
- **Ball in your hands:** fuses `NbaAutopilotGameTracker.Mine` (name labels, ~2 Hz) with `BallHandSignal` (orange ball at wrists, ~12–15 Hz).
- **Spacing on offense:** treats all other players as obstacles (4 ft clearance) so spacing stays clean even without team labels.
- **Defense (`TheirBall`):** supports two modes — **Sag / paint zone** (default: drift to `(0, 10)` for fast possessions and zero teammate confusion) and **Guard ball-handler** (shade the opponent holding the ball).

## Implementation checklist

- [x] **Standalone `nba2k27-autopilot` add-on** with Marketplace `prerequisites` (`nba2k27-auto-green`, `nba2k27-lockdown-defender`, `nba2k27-quick-stop`).
- [x] **Marketplace prerequisites installer** in Studio (`GamePackManifest`, `MarketplaceCatalog.ResolveInstallOrder`, `DesktopMarketplaceService`, `MarketplacePage` confirmation modal) and Marketplace tooling (`pack_builder.py`, `validate.py`).
- [x] **Sequential multi-goal planner** (`NbaMidRangeGoal` → `NbaThreePointGoal` via `GoalEngine`).
- [x] **Possession fusion & pass-call pacing** (`Mine || BallHandSignal != 0`, `A` paced every ≥ 1.0 s, `0.4 s` occlusion grace).
- [x] **Street Kings defense without jerseys or arrow** (`SagZone` default + `BallHandler` option).
- [x] **Post-game rematch prompt parser** (`PLAY AGAIN` / `REMATCH` / `CONTINUE` / `NEXT`).
- [x] **Atomic progress persistence** (`NbaAutopilotProgressStore`).
- [ ] **Live hands-free Studio autopilot host contract** (unattended `LeftX`/`LeftY`, discrete `A` taps, virtual Auto-Green trigger handoff, physical-input kill-switch, offline-mode gate, runtime contract bump).
- [ ] **Live periodic ~2 Hz HUD OCR loop** running alongside `VisionPoseWorker` without interfering with the 60 Hz shot-meter loop.
- [ ] **Floor-distance calibration & supervised Street Kings validation** on recordings with real mid-range and three-point makes (checking the `12–20 ft` and `24.5–27.5 ft` bands against observed ~4 ft drift).

## First baseline results (from Auto-Green replay prototype)

One recorded Street Kings game against the CPU, 77 seconds, on one court (2026-12-22):

- Four made threes were all counted as threes with the game's reported distance; zero false mid-range counts.
- Possession matched eye checks on **475/481** samples (6 unknown, 0 wrong).
- Your player was occluded in **47/374** offensive samples (now smoothed with a `0.4 s` grace window).
- Floor positions read up to ~4 ft too far from the basket around shots, so safe bands stay conservative until calibrated on mid-range recordings.
