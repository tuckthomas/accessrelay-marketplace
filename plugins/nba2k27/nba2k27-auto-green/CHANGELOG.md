# Changelog

## 3.1.2-experimental.3 - 2027-01-01
- Show missed shots with unchanged timing by default. Choose which adjustments, unchanged grades, cancellations and ungraded shots to see in Game Settings. Saved choices apply during play.
- Keep the shot grade and explain why timing stayed unchanged when jitter or tremor can account for the miss. Auto-Tune and manual review use the same rule. Tempo can still adjust independently.
- Move the shot meter, shooting input and humanization settings to the Shot Stick tab.
- Explain in the in-game menu why Auto-assistance or Auto-tune is unavailable and what to do. This needs the matching Studio update.

## 3.1.2-experimental.2 - 2027-01-01
- Grade shots that used a recorded flick without assuming random variation they never had.
- Save why a shot was cancelled, the flick it used and both stick positions at the press.
- Replay long diagnostic recordings that keep their earlier frames in separate files.

## 3.1.2-experimental.1 - 2026-12-31
- Add the Experimental Rust interface for live shot tracking, prediction and feedback. It checks the session and shot identity before applying a timing correction.

## 3.1.1 - 2026-12-30
- Use the game's Early or Late grade for direction. Excellent keeps timing unchanged.
- Size adjustments from the final resting gap and fill speed. Ignore earlier peaks and reversals. Make larger corrections for clearly underfilled meters and smaller corrections for uncertain finishes.
- Adjust Fast or Slow tempo independently using the configured confirmation count. Show tempo changes in shot notices.
- Apply the same grade direction during manual review and aligned backup correction.

## 3.1.0 - 2026-12-30
- Share classified pixel tiles with Studio and process meter candidates in batches on supported GPUs.
- Accelerate full-frame color searches and keep the search near the player through brief tracking gaps.
- Check the meter tip and both rail ends when bright court pixels obscure the bottom edge.
- Match only the name selected for the active mode. Limit replay setup to the recorded profile's gamertag and last name.
- Require Studio native runtime contract 38.

Open Run Athletics replay on D3D12 NV12 at 1440p, covering 4,592 frames in 30 clips. The same recording and saved profile were used for both versions. Scheduling was evaluated without controller output.

| Metric | Original C# 2.2.20 | Rust 3.1.0 |
| --- | ---: | ---: |
| Shots successfully scheduled | 21/23 | 23/23 |
| False activations | 0 | 0 |
| Median meter acquisition | 8.59 ms | 6.01 ms |
| 95th-percentile acquisition | 28.95 ms | 15.13 ms |
| Median active tracking | 3.17 ms | 1.86 ms |
| Frames exceeding 16.67 ms | 171 | 12 |
| Managed allocations | 3.97 GB | 469 MB |

Acquisition and tracking times compare frames where both versions were in the same phase. Managed allocations include Studio's adapter and fresh buffers for each clip. The results measure replay decisions and processing time. Live shot grades were not measured.

## 3.0.0 - 2026-12-30
- Move Auto-Green’s runtime to Rust using Studio’s native game interface.
- Scan for the player indicator without allocating a managed object at each sampled pixel.
- Check the Curve meter’s lower edge against both rails to keep bright court pixels out of the fill measurement.
- Check meter and stream uncertainty together before submitting a prediction. Show both values when the combined limit prevents a stroke.
- Keep the existing workspace, profile locations and controller bindings.

## 2.2.20 - 2026-12-30
- Preserve a rising Curve meter through one false empty reading and recheck its speed after a sudden jump.
- Allow for missed fill readings near the stroke deadline while keeping the configured uncertainty limit.
- Separate missed stroke deadlines, missing meters, and Auto-Tune exclusions. Show when a video gap ended before the trigger.

## 2.2.19 - 2026-12-30
- Number the Elite paddles to match Studio (P1/P2 on the right, P3/P4 on the left). Assigned inputs do not move.

## 2.2.18 - 2026-12-30
- Use Title Case for tab labels across Vision Workspace and enforce tab capitalization guardrails.
