# Dribble moves

**Dribble Moves** plays common NBA 2K27 dribble moves and quick stops. One button plays one move, or a combo you build.

> **Account risk.** 2K permanently bans accounts for scripts that manipulate input, and names no exception for any mode
> or for accessibility. These moves are made for offline modes.

**Status: not yet tested in the game.** Automated tests confirm the inputs Studio sends. The timings are guesses, and
each move still needs ten tries per hand in Practice.

## Put moves on buttons

1. Install **NBA 2K27 Dribble Moves** from Marketplace and open it in Add-ons.
2. In **Button assignments**, open the dropdown next to any paddle, button, bumper, or stick control and choose a single
   move or one of your combos. Choose **Clear** to return a control to normal input. Every control works with a mouse,
   keyboard, switch scanner, voice commands, or touch—no drag-and-drop required.
3. Choose **Save moves**. The moves join your current controller profile. Its other scripts and buttons stay as they are.
4. Choose **Start controller and run scripts**.

Saving a controller profile makes Studio turn Auto-assistance off. Turn it back on in **Shot meter**. Keep moves off your
Auto-assistance shot button, because one press would do both. If you edited a move's Lua, your copy stays in the profile
when you remove it from its button.

## Build a combo

1. In **Combo builder**, choose **New combo**, and name it.
2. Click or press Enter on any **Add a move** button to append it to your combo.
3. For each step, use its dropdown to swap the move, edit the wait time (in ms) after the step, or use **Up**, **Down**,
   **Duplicate**, and **Remove** to reorder and edit.
4. Use **Duplicate** at the top of a combo to clone it, then assign the combo from **Button assignments** and choose
   **Save moves**.

A profile holds up to 8 combos of up to 12 moves. Escape, Breakdown and Size up are standalone moves and can be assigned
directly in **Button assignments**. Each combo is an ordinary Lua script. If you change its Lua in Controller, the page
stops editing it so your work is not lost.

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

## Quick stops

The **Quick Stops** tab holds what used to be a separate add-on. A quick stop ends the player's momentum before a shot.

| Quick stop | What it sends |
| --- | --- |
| Auto Quick Stop | Releases sprint and the left stick, then flicks the right stick away from the ball |
| Auto Quick Stop (Ball Right Hand / Ball Left Hand) | The same, for a fixed ball hand |
| L2 / LT Quick Stop | Releases sprint and the left stick, then taps the left trigger |

Assign them in **Controller**, or add them to a macro in **Script Builder**. They have their own timing settings.

**If you had the separate Quick Stop add-on:** update Dribble Moves, then remove Quick Stop in Add-ons. Saved macros and
buttons keep working, because Studio 1.9.0 with runtime contract 36 sends them to the same scripts in Dribble Moves.
Nothing in the controller profile changes.

### How Auto Quick Stop finds the ball hand

It needs the same hand in two separate pictures, and uses a hand for at most 320 ms. Otherwise it uses the hand set in
its timing settings.

| Shared object detector in Studio | What decides |
| --- | --- |
| Heuristics only, or no detector installed | The orange search around each wrist. This is the default. |
| Shadow compare | The orange search. The detector runs too, and Settings shows how often both agree. |
| Auto | The detected ball box. If a result is late, missing or failed, the orange search takes over for that picture. If the detector looked and found no ball, the hand stays unknown. |

The orange search fails with ball skins in other colors and with orange clothes. No ball detector is published yet.
[Train and test a ball detector](docs/ball-detector.md) explains how to make one from your own recordings.

## Change a move

Edit the Lua files or `moves.json` in [dribble-moves](dribble-moves) or [quick-stop](quick-stop). Never change a move's ID: saved profiles use it.
Combos are made from `builder/combo.lua`. After a change to that file, the page treats combos saved before it as edited by
hand, so avoid changing it.
The page manages the scripts through Studio's ordinary Lua and button commands, so it needs nothing in Studio's own
interface. Check a change from the repository root:

```powershell
pnpm --dir plugins/nba2k27/nba2k27-dribble-moves build
pnpm --dir plugins/nba2k27/nba2k27-dribble-moves test
dotnet run --project plugins/nba2k27/nba2k27-dribble-moves/tests/Core -c Release
python tools/package_plugin.py nba2k27-dribble-moves --sdk ../AccessRelayStudio-Source
python tools/validate.py
dotnet run --project plugins/nba2k27/nba2k27-dribble-moves/tests/Core -c Release -- --packages
```
