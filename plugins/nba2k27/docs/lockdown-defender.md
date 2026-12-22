# Lockdown Defender

Lockdown Defender works out where the user's player should stand to stay between one matchup and the
basket. This first version runs on recordings only. Nothing in the plugin starts it, it cannot
reach a controller, and it shares no state with shot timing.

## How it works

| File | Job |
| --- | --- |
| `src/NbaCourtView.cs` | Finds the hoop and turns picture positions into feet from the basket. |
| `src/NbaDefenseMarks.cs` | Finds the stamina bar under the user and the navy arrow the game draws at the assigned matchup's feet. |
| `src/NbaLockdownDefender.cs` | Follows those two players through overlaps and gives up when either is lost. |
| `src/NbaDefensePlan.cs` | Decides where to stand and which way to move, from floor positions alone. |

`NbaDefensePlan` returns an `NbaMoveWish`: a stick direction, a target and a reason. A later
behavior such as spacing or inbounding can return the same type. Whatever eventually sends input
must be a separate step that decides whether a wish may be used.

The plan leads a steady run by 0.2 seconds, gives ground when the matchup changes direction, waits
near the three-point line for a player still bringing the ball up, and steps around a screen.

Without a visible hoop, player or matchup there is no wish. If a mode never shows the arrow, the
state is `guardingNearest` and the nearest player is used, which can be a teammate.

## Replaying a recording

**Record diagnostics** saves only the seconds around a shot press, so it does not capture defense.
Use a full-screen Windows recording with the game filling the picture.

```powershell
$exe = 'tests/Windows/bin/Release/net10.0-windows10.0.26100.0/AccessRelay.PluginVerification.exe'
& $exe --defense-scan <studio> <capture-models> <clip.mp4> <scan-folder> <start> <seconds> 12.5
& $exe --defense-replay <scan-folder> <report.json>
python tests/Windows/draw_defense.py <clip.mp4> <report.json> <review.mp4> 13.5-18.5
```

The scan runs the pose model once. The replay takes seconds, so the plan can be changed and tried
again. It also moves a simulated defender with a 0.2 second delay, limited speed and limited
acceleration. Those limits are estimates, and the recorded matchup never reacts to the simulation.

## First results

One recorded Street Kings game against the CPU, 77 seconds, on one court (2026-12-22):

- The hoop was found in 883 of 963 scans. The rest include replays and cutscenes.
- Every third matchup detection was checked by eye: 67 of 73 showed the right player. The misses
  were the user's own player near the rim, a player who crossed in front, and a teammate's blue cape.
- A guess 0.2 seconds ahead was off by a median of 1.1 ft, against 2.3 ft without predicting.
- The simulated defender was in front in 60% of 67 scans, about five seconds of play. The plan was
  adjusted on this same game, so treat that number as a starting point.
- In a synthetic crossover it stayed in front 60% of the time. Hard changes of direction beat it.

The camera's lens and tilt were measured on this court. Other camera settings may need their own
values, and the arrow has not been checked in other modes.
