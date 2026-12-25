# Autopilot: Mid-Range Shots

Autopilot is the working name for a mode that plays toward the user's goals in offline games. This
first step has one goal, Mid-Range Shots, and runs on recordings only. Nothing in the plugin starts
it and nothing in it can reach a controller.

## How it works

| File | Job |
| --- | --- |
| Studio `Core/GoalEngine.cs` | Picks the option that best serves the highest unfinished goal. Knows no game. |
| `src/NbaGameHud.cs` | Reads who has the ball, the shot clock and the user's points from the game's own text. |
| `src/NbaMidRangeGoal.cs` | Lists what the player could do and how much each option serves the goal. |

Player positions come from the same tracking as [Lockdown Defender](../../nba2k27-lockdown-defender/docs/lockdown-defender.md).

The plugin gives Studio's engine a list of options. The engine drops any option that breaks an
unfinished goal, takes the best one for the first goal that any option helps, and keeps the current
option unless another is clearly better. When no option helps a goal, the most useful other one wins,
such as defending.

The published NBA 2K27 plugins never touch `GoalEngine`. Before Autopilot code runs live, the
runtime contract must be raised, because older Studio versions do not have the engine.

## What counts

- A mid-range basket is a rise of two in the user's own points with a shot distance of at least 10 ft
  in the game's banner. A two with a foot on the line counts. Threes, close shots and a basket
  without a readable distance do not.
- After a rebound or steal the picture still shows the basket the user was defending. Nothing is shot
  until the player has been more than 30 ft from the visible basket, or for six seconds.
- The banner also shows other players' shots, so it never counts a basket by itself.
- Two reads must agree on new points. The basket that ends a game may be read only once, and then a
  recent banner must confirm it.
- Trials that change what a shot is worth are not supported.

It chooses to shoot only from 12 to 20 ft with nobody within 4 ft, because floor positions are not
exact. In the last four seconds of the shot clock it accepts any spot from 10 ft to the line. It
never chooses a three or a close shot. In street clothes a teammate also counts as somebody close.

These distances are starting guesses, not measured values.

## Replaying a recording

Use a full-screen Windows recording of a Street Kings game. **Record diagnostics** saves only shots.

```powershell
$exe = 'tests/Windows/bin/Release/net10.0-windows10.0.26100.0/AccessRelay.PluginVerification.exe'
$scanner = Join-Path '../nba2k27-lockdown-defender' $exe
& $scanner --defense-scan <studio> <capture-models> <clip.mp4> <scan-folder> <start> <seconds> 12.5 ''
& $exe --autopilot-read <studio> <capture-models> <clip.mp4> <text.json> <start> <seconds> 2
& $exe --autopilot-replay <text.json> <scan-folder> <report.json>
python tests/Windows/draw_autopilot.py <clip.mp4> <report.json> <review.mp4>
```

The video expects a scan that starts at zero seconds.

## First results

One recorded Street Kings game against the CPU, 77 seconds, on one court (2026-12-22). The rules were
adjusted on this same game, so these numbers are a starting point:

- The user made four threes and no mid-range shots. All four were counted as threes, with the
  distance the game showed, and nothing was counted as mid-range.
- Every change of possession was found. Of 481 samples of live play, compared with possession judged
  by eye once a second, 475 were right, 6 were unknown and none were wrong.
- The user's player was not visible in 47 of 374 samples of the user's team having the ball.
- Around the four shots, floor positions read up to 4 ft too far from the basket.
- It chose a mid-range shot once, for 0.3 seconds, with the player just inside the line.

Counting a real mid-range basket has only been checked with made-up text, because the recording has
none. No other court, camera or game mode has been tried. Floor positions need other people in the
picture, so a solo gym gives none.
