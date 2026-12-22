# Lockdown Defender

Lockdown Defender works out where the user's player should stand to stay between one matchup and the
basket. This first version runs on recordings only. Nothing in the plugin starts it, it cannot
reach a controller, and it shares no state with shot timing.

## How it works

| File | Job |
| --- | --- |
| `src/NbaCourtView.cs` | Finds the hoop and turns picture positions into feet from the basket. |
| `src/NbaStaminaBar.cs` | Finds the stamina bar under the user's player. |
| `src/NbaLockdownDefender.cs` | Picks the matchup when switched on and follows both players through overlaps. |
| `src/NbaDefensePlan.cs` | Decides where to stand and which way to move, from floor positions alone. |

`NbaDefensePlan` returns an `NbaMoveWish`: a stick direction, a target and a reason. A later
behavior such as spacing or inbounding can return the same type. Whatever eventually sends input
must be a separate step that decides whether a wish may be used.

The plan leads a steady run by 0.2 seconds, gives ground when the matchup changes direction, waits
near the three-point line for a player still bringing the ball up, and steps around a screen.

## Choosing the matchup

`NbaLockdownDefender.Toggle()` is the button. Switching on takes the opponent closest to the user at
that moment, within 20 ft, and keeps that one until it is switched off. To guard someone else, the
user switches it off, runs to them and switches it on again. The game's own assignment is not used.

- If nobody is in reach within 1.5 seconds, the state is `nobodyClose` until the next press.
- A hidden matchup is not replaced. For one second they are followed by position, and after 0.4
  seconds their clothes must match too. Later they count only if exactly one person on the floor has
  the same shirt and legs. In team uniforms that is rarely true, so the user presses again.
- Teammates are skipped only when two uniforms are plainly visible. In street clothes nothing tells
  the teams apart, so a teammate who is the closest person is chosen.

Without a visible hoop, player or matchup there is no wish.

The button is not assignable in the plugin yet, because nothing runs live.

## Replaying a recording

**Record diagnostics** saves only the seconds around a shot press, so it does not capture defense.
Use a full-screen Windows recording with the game filling the picture.

```powershell
$exe = 'tests/Windows/bin/Release/net10.0-windows10.0.26100.0/AccessRelay.PluginVerification.exe'
& $exe --defense-scan <studio> <capture-models> <clip.mp4> <scan-folder> <start> <seconds> 12.5 15.2,18.5
& $exe --defense-replay <scan-folder> <report.json> 15.2,18.5
python tests/Windows/draw_defense.py <clip.mp4> <report.json> <review.mp4> 13.5-18.5
```

The last value lists the seconds at which the button is pressed. The first press switches on, the next
off. Use the same list for both commands, because the scan looks closely at the chosen players.

The scan runs the pose model once. The replay takes seconds, so the plan can be changed and tried
again. It also moves a simulated defender with a 0.2 second delay, limited speed and limited
acceleration. Those limits are estimates, and the recorded matchup never reacts to the simulation.

## First results

One recorded Street Kings game against the CPU, 77 seconds, on one court (2026-12-22):

- The hoop was found in 883 of 963 scans. The rest include replays and cutscenes.
- The button was tried at nine moments across three possessions, and the followed player was checked
  by eye. Eight locks stayed on one person until they were switched off, apart from moments when the
  person was hidden and one scan under the rim that showed the user. In the ninth, three players
  stood on top of each other at the press and the lock went back and forth between them.
- Two of those eight locks were on a teammate, who was the closest person in street clothes.
- A guess 0.2 seconds ahead was off by a median of 0.8 ft, against 2.0 ft without predicting.
- The simulated defender was in front in 57% of 74 scans, about six seconds of play. The plan was
  adjusted on this same game, so treat that number as a starting point.
- In a synthetic crossover it stayed in front 60% of the time. Hard changes of direction beat it.

Skipping teammates by uniform has only been checked with drawn test pictures. The camera's lens and
tilt were measured on this court, so other camera settings may need their own values.
