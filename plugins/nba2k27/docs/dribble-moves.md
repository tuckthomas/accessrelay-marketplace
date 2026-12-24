# Dribble moves

The **Dribble moves** page plays common NBA 2K27 dribble moves. One button plays one move, or a combo you build.

> **Account risk.** 2K permanently bans accounts for scripts that manipulate input, and names no exception for any mode
> or for accessibility. These moves are made for offline modes.

**Status: not yet tested in the game.** Automated tests confirm the inputs Studio sends. The timings are guesses, and
each move still needs ten tries per hand in Practice.

## Put moves on buttons

1. Open the NBA 2K27 add-on in Studio and choose **Dribble moves**.
2. Drag a move onto a controller button. Or click the move, then click the button, which also works with a keyboard and
   touch. Drag from one button to another to swap them, and choose the X to remove a move.
3. Choose **Save moves**. The moves join your current controller profile. Its other scripts and buttons stay as they are.
4. Choose **Start controller and run scripts**.

Saving a controller profile makes Studio turn Auto-assistance off. Turn it back on in **Shot meter**. Keep moves off your
Auto-assistance shot button, because one press would do both. If you edited a move's Lua, your copy stays in the profile
when you remove it from its button.

## Build a combo

1. Choose **New combo**, and name it.
2. Drag moves into the builder in the order you want. Drag a step, or use its arrows, to change its place.
3. Set the wait after each step, then drag the combo onto a button and save.

A profile holds up to 8 combos of up to 12 moves. Escape, Breakdown and Size up can't be part of one. Each combo is an
ordinary Lua script. If you change its Lua in Controller, the page stops editing it so your work is not lost.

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
| Combo | The moves you chose, in order | Not tested |

Directions come from [a third-party control list](https://www.magicgameworld.com/nba-2k27-controls-guide-all-playstation-xbox-controls/),
which gives no timings.

## Settings

- **Flick length** starts at 60 ms. **Gap between moves** starts at 120 ms and applies to Size up. Combos have their own waits. A downward flick that is too long may start a shot.
- **Left stick picks the side:** push toward the side you want to go. The script then assumes the hand that move needs.
- **Starting ball hand** applies when the left stick is centered, or when the setting above is off. Scripts can't see the
  game, so they can't know which hand has the ball. Size up always starts from this hand.

All moves in one controller profile share these settings.

## Change a move

Edit the Lua files or `moves.json` in [dribble-moves](../dribble-moves). Never change a move's ID: saved profiles use it.
Combos are made from `builder/combo.lua`. After a change to that file, the page treats combos saved before it as edited by
hand, so avoid changing it.
The page manages the scripts through Studio's ordinary Lua and button commands, so it needs nothing in Studio's own
interface. Check a change from the repository root:

```powershell
pnpm --dir plugins/nba2k27 build
pnpm --dir plugins/nba2k27 test
dotnet run --project plugins/nba2k27/tests/Core/PluginVerification.csproj -c Release -- --dribble-moves
```
