# Dribble moves

The **Dribble moves** page plays common NBA 2K27 dribble moves. One button plays one move.

> **Account risk.** 2K permanently bans accounts for scripts that manipulate input, and names no exception for any mode
> or for accessibility. These moves are made for offline modes.

**Status: not yet tested in the game.** Automated tests confirm the inputs Studio sends. The timings are guesses, and
each move still needs ten tries per hand in Practice.

## Use the moves

1. Open the NBA 2K27 plugin in Studio and choose **Dribble moves**.
2. Pick a button for each move you want, then choose **Save moves**. The moves join your current controller profile. Its
   other scripts and buttons stay as they are.
3. Start the controller and turn on **Run scripts**.

Choose **Not used** to remove a move. If you edited its Lua, your copy stays in the profile without a button.

| Move | What it sends, with the ball in the right hand | In Practice, right / left |
| --- | --- | --- |
| Crossover | Right stick up-left | Not tested |
| Between the legs | Right stick left | Not tested |
| Behind the back | Right stick down-left | Not tested |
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
  game, so they can't know which hand has the ball. Size up always starts from this hand.

All moves in one controller profile share these settings.

## Change a move

Edit the Lua files or `moves.json` in [dribble-moves](../dribble-moves). Never change a move's ID: saved profiles use it.
The page manages the scripts through Studio's ordinary Lua and button commands, so it needs nothing in Studio's own
interface. Check a change from the repository root:

```powershell
pnpm --dir plugins/nba2k27 build
pnpm --dir plugins/nba2k27 test
dotnet run --project plugins/nba2k27/tests/Core/PluginVerification.csproj -c Release -- --dribble-moves
```
