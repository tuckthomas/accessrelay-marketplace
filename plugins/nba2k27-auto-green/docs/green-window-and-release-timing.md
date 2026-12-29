# Where Auto-Green aims when a defender closes out

**Historical measurements.** These clips predate the physical fill update.
Curve now measures the full distance from the meter foot to the rim. The
93% crossing described below applies to the earlier predictor.

Research note · December 25, 2026 · NBA 2K27 · Large Curve meter · Rhythm Shooting

**A wide green area can hide a short finish.** Two consecutive shots in the same Theater game make the strongest case. With the same correction and zero injected jitter, the white fill came within 10.6 pixels of the rim on a Wide Open Excellent and 11.1 pixels on a Heavy Contest Early. On the second shot the green disappeared while the fill kept rising at almost the same speed.

**The predictor does not aim at the center of the opening green area.** It forecasts a fixed point on a calibrated scale. On the recorded 2560 × 1440 picture, the scale first reads 100% when the rising white edge is **11.97 vertical pixels below the fitted outer rim**. That distinction matters. An Excellent grade can leave the current correction untouched even if the fill stops short. Other shots reach the rim and retreat, so delaying every release would put some Late shots at greater risk.

## Two shots 6.7 seconds apart

Theater, 3:11 p.m. recording. The times below are positions in the full gameplay video near the controller anchor. I checked the meter and the game feedback in the matching shot clips.

| Observation | Shot 21 at 07:13.13 | Shot 22 at 07:19.80 |
|---|---:|---:|
| Game feedback | Wide Open · Excellent | Heavy Contest · Early |
| Distance | 20′4″ | 14′10″ |
| Timing group | Moving | Moving |
| Timing correction | −61.5625 ms | −61.5625 ms |
| Tempo correction | +4 ms | +4 ms |
| Applied timing and tempo jitter | Both 0 ms | Both 0 ms |
| Green pixels near tip, opening → late | 230 → 243 | 184 → 0 |
| White edge speed, 30–47% fill | 0.350 px/ms | 0.347 px/ms |
| White edge speed, 55–75% fill | 0.395 px/ms | 0.401 px/ms |
| Closest observed gap → settled gap | 10.6 → 11.1 px | 11.1 → 11.3 px |
| Correction applied after shot | 0 ms | +8 ms |

In shot 21 the white tip just entered the lower part of the green band. In shot 22 the cap had almost vanished by 48% progress and fell below the color threshold by 52%. Both fills accelerated by similar amounts. The clips show no obvious extra speed change when the green disappears. The different distances and animations limit how much we can attribute to pressure alone.

**The preceding shot matters.** Shot 20 at 06:28.82 was Wide Open, Fast and Late. The fill came within 0.9 px of the top and settled 27.1 px below it. The automatic adjustment advanced the correction by 48 ms, from −13.5625 to −61.5625 ms, and added 4 ms to tempo. Shot 21 then earned Excellent and preserved that setting for shot 22. This sequence gives a concrete reason to investigate how large corrections carry into the next shot. It cannot tell us which correction would have succeeded on shot 22.

## How often did the green disappear?

I matched the video frames to the diagnostics for **44 completed rhythm shots** across two Theater recordings. The first had 10 Excellent, 7 Early and 3 Late. The second had 20 Excellent and 4 Late. I excluded canceled attempts, unrecognized feedback and plain Timing grades. These are timing grades, not a box score.

| Change in visible green from 8–25% to 75–85% fill | Excellent | Early | Late | Total |
|---|---:|---:|---:|---:|
| Fell to zero detected pixels | 0 | 3 | 2 | 5 |
| Fell by at least half, some still visible | 1 | 0 | 0 | 1 |
| Smaller drop, stable or increased | 29 | 2 | 3 | 34 |
| Opening too faint or late sample missing | 0 | 2 | 2 | 4 |
| **Total** | **30** | **7** | **7** | **44** |

**All five clear disappearances received a non-Excellent grade.** They account for five of the ten Early or Late shots with comparable color samples. The footage supports the pattern, but this sample does not establish that it explains most misses. A strong reduction can still leave a usable window. In the later recording, shot 7 fell from 430 to 134 green pixels, reached the top and earned Excellent under a Light Contest.

### When the green disappeared

Times are measured on the PC relative to the start of the right-stick upstroke. A negative value means Studio captured the first frame below the color threshold before the upstroke began. Frame processing takes additional time.

| Theater recording | Shot | Coverage | Grade | Fill at first blank frame | Time relative to upstroke |
|---|---:|---|---|---:|---:|
| 3:11 p.m. | 15 | Heavy Contest | Early | 65.1% | +2.8 ms |
| 3:11 p.m. | 22 | Heavy Contest | Early | 52.3% | −0.6 ms |
| 3:11 p.m. | 29 | Solid Contest | Early | 72.5% | +50.1 ms |
| 7:09 p.m. | 2 | Solid Contest | Late | 73.6% | +28.5 ms |
| 7:09 p.m. | 18 | Solid Contest | Late | 63.5% | −10.7 ms |

In three cases the upstroke was already underway. In a fourth, the first blank frame preceded it by less than a millisecond. A system that waits for the green to vanish would often have little or no time left to use that signal. At roughly 60 frames per second, these timestamps locate sampled frames. They cannot resolve the instant the game changed its internal timing window.

### A short-looking finish can also be Late

In the 7:09 p.m. recording, **shot 18 at 26:56.15** lost its green while the fill was still rising. The outer-edge measurement came within 0.04 px of the rim, then settled 6.27 px short. A separate scan of the central white strip measured a 1 px peak gap and a 7 px settled gap. The game showed Fast and Late. The final image hides the earlier peak.

Shot 21 at 29:32.65 received Late despite a 5.7 px closest gap. Studio held the correction because the grade and measured finish disagreed. Across the 30 Theater Excellents, the primary finish labels were 13 top, 4 short, 4 reversed and 9 unresolved. The last visible frame alone cannot establish the direction of a timing error.

## Timing behavior in the recorded build

1. **Green is sampled early.** [NbaMeterPredictor.cs](../src/NbaMeterPredictor.cs), [NbaMeterShell.cs](../src/NbaMeterShell.cs) and [NbaShotTiming.cs](../src/NbaShotTiming.cs) collect eligible tip-color readings starting at 8% progress. The median of three readings classifies the opening. The recorded build could select a shot-specific offset. Current releases use one correction across shot types in the selected mode. The stored `greenRatio` measures color coverage in a patch. It gives neither the window duration nor its center. Once classified, the opening does not follow a shrinking green boundary.
2. **The fill uses a calibrated scale.** [NbaMeterGeometry.cs](../src/NbaMeterGeometry.cs) gives the Large Curve a 171 px vertical span at this resolution. In [NbaMeterShell.cs](../src/NbaMeterShell.cs), `progress = clamp(((foot − leadingEdge) / span − 0.01) / 0.92, 0, 1)`. Solving for the first point at 1.00 gives 93% travel from the foot, leaving `0.07 × 171 = 11.97 px` to the outer rim. I reproduced the logged stroke progress from the stored geometry in all 43 Theater rhythm shots with those fields. The remaining shot lacked the fitted geometry. [NbaMeterEndpointPixels.cs](../src/NbaMeterEndpointPixels.cs) measures the post-release gap directly from the rim.
3. **The prediction is a time estimate.** The saved target was 1.00. [NbaMeterForecast.cs](../src/NbaMeterForecast.cs) fits a line to `progress^0.65` over time, which allows the white edge to accelerate. The predictor can refine the forecast as new frames arrive. [ControllerOutputArbiter.cs](../../../../AccessRelayStudio-Source/src/AccessRelayStudio/Core/ControllerOutputArbiter.cs) accounts for video delay, frame age, input delay, timing correction and variation. The 0.85 anchor refers to the stick stroke. Once the stroke starts, updated forecasts cannot move its deadlines.
4. **An Excellent can preserve a short finish.** [NbaFeedbackSession.cs](../src/NbaFeedbackSession.cs) honors the game grade while [NbaMeterEndpoint.cs](../src/NbaMeterEndpoint.cs) distinguishes a verified top from a short, reversed or uncertain finish. [AdaptiveSessionChecks.cs](../tests/Core/AdaptiveSessionChecks.cs) explicitly tests that repeated short Excellents leave automatic timing unchanged. A successful grade therefore gives no guarantee that the current release has much room to spare.

The 11.97 px difference is a property of the coordinate system. It is **not evidence of a fixed 11.97 px release error**. Existing offsets, the continuing animation and the time at which the game evaluates the stick can all affect the observed endpoint. Adding 12 px worth of delay would assume those effects are zero.

## How this fits the offline observation

I could verify a MyCourt practice recording, but could not identify the specific easy-difficulty MyCareer game. In MyCourt, 19 of 25 completed rhythm shots earned Excellent. Two of those registered short. Shot 25 at 01:54.72 peaked 3.9 px below the rim, settled 4.5 px below it and earned Excellent with zero timing and tempo jitter. The separate white-strip scan also recorded a 4 px short finish. This confirms the behavior can occur without injected variation. It does not establish the MyCareer difficulty setting or the size of its window.

A smaller window can expose a previously tolerated error even if the white fill follows the same path. For example, a release 6 ms early can succeed within a window extending 10 ms either side of ideal and fail if only 2 ms remain on either side. Shrinking that interval alone cannot turn an early release into a late one. The screen also does not reveal whether the game's ideal timing stays fixed at the outer rim, follows the middle of the colored area, or moves with the animation.

[2K's gameplay announcement](https://newsroom.2k.com/news/nbar-2k27-gameplay-unleashes-complete-on-court-control-in-a-balanced-two-way-era) confirms the revised contest feedback and separate rhythm timing and tempo cues. In [NBA2KLab's archive of Mike Wang's answers](https://www.nba2klab.com/mike-wang-faqs), Wang identifies pressure among several factors that can affect shot speed and explains that tempo accuracy can change the timing allowance. His specific discussion of late window shrinkage covers layups and dunks. I could not verify an official rule specifying an instant change at the apex of every jump shot. [NBA2KLab's shooting comparison](https://beta.nba2klab.com/shooting-comparison) also distinguishes its open-shot tests from unmeasured contest effects.

## What would settle the question

- **Test the assumed target first.** Hold the player build, jumper, distance, catch, movement, stamina, camera, difficulty, tempo and correction steady. Compare repeated open shots with late closeouts. Measure the rising edge relative to both the outer rim and the lower green boundary. Keep the peak, settled position, reversal and game grade separate.
- **Check what happens after a large adjustment.** Compare the next several shots after large advances like the 48 ms change with otherwise similar shots at stable timing. Look for repeated short Excellents followed by Early grades when pressure increases. Exclude obscured peaks and separate Fast or Slow tempo.
- **Use both sides of the timing window.** In controlled practice, compare the range of release times that earns Excellent against both the calibrated 100% crossing and the physical rim. The useful target is the one with the most tolerance to both Early and Late errors. The recordings do not justify a universal delay or a new target percentage.

## Evidence and measurement notes

The recordings report Auto-Green 2.1.71.0 and Studio 1.9.0-beta.74. Source reviewed at Marketplace `15260a8` and Studio `3626930`. Local times are Eastern on December 25. Diagnostic folder names use UTC. Full-video positions use the nearest `pc_ticks` entry in each recording's `frames.csv`.

| Session | Full recording under `D:\AccessRelay_Recordings` | Diagnostic folder under Studio's `AccessRelayStudio-Beta\Diagnostics\VisionRecordings` |
|---|---|---|
| Theater 3:11 p.m. | `game-20261225-151150-90b032` | `diagnostic-20261225-201151-0b993dbd` |
| MyCourt 5:56 p.m. | `game-20261225-175645-f49596` | `diagnostic-20261225-225645-b0d4478d` |
| Theater 7:09 p.m. | `game-20261225-190928-f506fb` | `diagnostic-20261226-000928-a36ba96c` |

I paired each shot JSON with its MP4 using the nearest presentation timestamp to `(captureTicks − videoStartTicks) / stopwatchFrequency`. For the color check, I counted pixels with G > 110, G − R > 55 and G − B > 45 in a 32 × 34 px patch following the tip. The patch used the stronger of the two possible meter sides at the opening. Each comparison uses median counts over the indicated progress bands. I visually checked the five disappearances. Three openings had zero detectable green by this test and one shot lacked a late sample. A faint sliver, compression or overlap can defeat the threshold. Zero detected pixels cannot prove that making a shot was impossible.

Speeds use the interpolated capture times at each progress boundary and vertical travel of `171 × 0.92 × change in progress`. All measurements describe the streamed picture and local controller events. The game’s internal timing decisions are unavailable. No code, settings, recordings or calibration values were changed.
