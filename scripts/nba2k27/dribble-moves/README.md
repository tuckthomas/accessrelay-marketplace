# Dribble Moves

Common NBA 2K27 dribble moves as Lua scripts for AccessRelay Studio. One button plays one move.

> **Account risk.** 2K permanently bans accounts for scripts that manipulate input, and names no exception for any mode
> or for accessibility. This pack is made for offline modes.

**Status: not yet tested in the game.** Automated tests confirm the inputs Studio sends. The timings are guesses, and
each move still needs ten tries per hand in Practice. The pack is not in the catalog until that is done.

| Move | What it sends, with the ball in the right hand | In Practice, right / left |
| --- | --- | --- |
| Crossover | Right stick up-left | Not tested |
| Between legs | Right stick left | Not tested |
| Behind back | Right stick down-left | Not tested |
| Hesitation | Right stick right | Not tested |
| In and out | Right stick up, quick release | Not tested |
| Stepback | Right stick down, while you drive | Not tested |
| Spin | Right stick right, down, left | Not tested |
| Half spin | Right stick right, down, release | Not tested |
| Escape | Right trigger, then crossover, hesitation or behind the back | Not tested |
| Breakdown | Right trigger, then right stick up | Not tested |
| Size up | Right stick left and right while you hold the button | Not tested |
| Combo | Up to four moves in a row | Not tested |

Directions come from [a third-party control list](https://www.magicgameworld.com/nba-2k27-controls-guide-all-playstation-xbox-controls/),
which gives no timings.

## Settings

- **Flick length** and **Gap between moves** start at 60 and 120 ms. A downward flick that is too long may start a shot.
- **Left stick picks the side:** push toward the side you want to go. The script then assumes the hand that move needs.
- **Starting ball hand** applies when the left stick is centered, or when the setting above is off. Scripts can't see the
  game, so they can't know which hand has the ball.

Size up always starts from the starting ball hand.

## Try it before it is listed

You need a Studio build that shows **Moves** under **Controller → Plugins** for a script pack.

1. Get this repository, then open **Controller → Plugins → Import package** in Studio.
2. Choose `packages/nba2k27-dribble-moves/1.0.0/pack.json`.
3. Tick the moves you want, pick a button for each, and choose **Add moves**.

## Change a move

Edit `scripts/*.lua` or `pack.source.json`, then run these from the repository root:

```powershell
python tools/package_scripts.py scripts/nba2k27/dribble-moves
python tools/validate.py --catalog-only
dotnet run --project scripts/nba2k27/tests/ScriptVerification.csproj -c Release
```

Add `--list` to the first command to publish the pack in the catalog. A listed version can't change, so choose a new one.
