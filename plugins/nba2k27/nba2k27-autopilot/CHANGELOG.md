# Changelog

## 0.3.31-experimental.3 - 2027-01-01
- Add an option to ignore the physical controller while Autopilot plays. Stop it from the in-game menu, in Studio or with F9. It needs the matching Studio update and is off by default.

## 0.3.31-experimental.2 - 2027-01-01
- Record earned VC only when the screen shows those exact words with a whole amount.
- Ignore unrelated numbers when reading the shot distance and shot clock, so they no longer affect calibration or goals.
- Keep makes, moves and recaps in your history when saving progress fails, and try the save again.
- Show how the ball detector compares with the color search again when Compare mode is on.

## 0.3.31-experimental.1 - 2026-12-31
- Add an Experimental Rust companion for offline court tracking and play decisions. It keeps progress and status tied to the active profile. Requires Studio contract 40 and the matching Auto-Green, Dribble Moves and Lockdown Defender packages.

## 0.3.30 - 2026-12-30
- Cut the work for each update by about half by removing wasted memory from the stamina bar search. Decisions are unchanged.

## 0.3.29 - 2026-12-30
- Add optional shared object-detector ball tracking with automatic color-search fallback when no detector result is available.

## 0.3.28 - 2026-12-30
- Use media player logos for Autopilot game mode tabs.
