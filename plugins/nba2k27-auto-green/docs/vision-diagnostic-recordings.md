# Gameplay diagnostic recordings

Select **Add-Ons → NBA 2K27** to review the add-on’s readings. The plugin handles banner recognition, duplicate suppression, and adjustment proposals. Studio checks the active receipt and stages accepted corrections at a safe controller boundary. Shared file formats and recording limits are in the [Studio diagnostics guide](https://github.com/tuckthomas/accessrelay-studio/blob/main/docs/vision/vision-diagnostic-recordings.md).

## Recording a shot clip

Start live gameplay with a rhythm trigger or the configured Shoot button and choose **Record diagnostics**.
Press the control once per shot. Studio keeps the preceding 300 ms in memory and saves a separate
MP4 for each press, even when the meter never appears or the action is cancelled. A held control
produces one clip. The video continues for 500 ms after recognized feedback or up to four seconds
after the press when recognition fails. Stopping early saves the available part of the shot.
Recording leaves assistance in its current state.

Choose **Stop diagnostic recording** and **Open diagnostic folder**. Pair each MP4 with the JSON
file of the same name for its exact trigger time, detector observations, output receipt and feedback.
The video is compressed. Use the recorded observations to check what the detector actually saw.

## Recording the whole game

With a Studio version that has game recording, **Record diagnostics** also saves the whole game. Turn off
**Also record the whole game** to keep shot clips only. Start before tip-off and stop after the end recap.
Turning assistance off, stopping the preview or finishing a shot does not end the game video. **Stop
diagnostic recording** ends both. The clip report's `gameRecording` names the game folder. Its
`recording.json` holds the shot profile, and the game mode in `context.notes.gameMode`. `frames.csv` and
`controller.csv` use the same PC clock as the clip reports. See the Studio guide for the format.

## Identifying post fades

`leftTriggerHeld` records whether LT was pressed at least halfway on the trigger poll.
At the default 75% target, the plugin checks the time from 15% to 24% fill when
available and confirms the slower rise from 24% to 34.5%. A matching attempt
reports `postFade: true`, with `forecastGroup` and `timingGroup` set to `postFade`.
The calibration group is `postFade` or `match.postFade`. Pose settings do not
determine this classification. The initial curves come from four observed
rises. Accepted sweeps for the selected setup take over once two are available.
Cancelled attempts cannot teach a release correction or create a backup.

### Offline replay

The meter and feedback replay commands take the recording folder containing `diagnostic.json`.
They read both legacy images and version 2 clip reports. Replaying pixels from MP4 requires
`ffmpeg` on the developer machine's PATH. Studio recording, the offline viewer, and
replaying logged observations work without that tool. Repeated frames across clips are
counted once by source generation and sequence. A pixel replay uses the decoded video,
so small differences from the original detection are possible.

```powershell
dotnet run --project plugins/nba2k27/tests/Core/PluginVerification.csproj -c Release -- --meter-diagnostic $recording $report
dotnet run --project plugins/nba2k27/tests/Core/PluginVerification.csproj -c Release -- --meter-shot-replay $recording $shotReport $timingCache
dotnet run --project plugins/nba2k27/tests/Windows/PluginWindowsVerification.csproj -c Release -- --pose-meter-replay $studioRoot $captureModels $recording $timingCache $poseReport Cuda
dotnet run --project plugins/nba2k27/tests/Windows/PluginWindowsVerification.csproj -c Release -- --shot-feedback-replay $installedPacks $recording $ocrReport
```

The shot replay takes a matching sweep cache from the profile's `MeterTiming`
directory. It copies the cache beside the output report and applies recorded
shared corrections only after their recorded timestamps. To compare an older Curve cache, supply
the earlier recording folder as a final argument. Its calibration history must
include that cache and its settings must match under the current Curve key.
Compare each simulated start with the original. The recorded video can only
show the outcome of the original input.

For the pose comparison, point `$studioRoot` to the installed application
and `$captureModels` to the package's `capture-models` directory. Use `Cpu`
or `Cuda`. The replay holds each result until its measured inference time has
passed on the recording clock. It simulates controller output. Reported
starts cannot predict how the game would have graded a different stroke.

## Reading a rhythm shot

### Timing during play

With **Auto-tune shot timing** on, each accepted correction is saved immediately.
Studio restores the last normal correction and the separate absolute timings
for moving, minimal-green, quick-stop, sprint-release and pose-specific shots
when you return to this profile and configuration. `savedCorrectionBeforeMs`
and `sessionOffsetMs` add up to the shared `actionCorrectionMs` used before
the shot-specific offset. `timingSaveRequested` records a write request.
Check the feedback message for any storage failure.

If an older profile has no saved correction and the default is zero,
`startingCorrectionMs` can recover a stationary visible-green timing from
four supported finishes at one setting in the last matching history, with
no subsequent miss. This applies only to recovery. The setup, layout,
stroke duration and frame dimensions must match.

Turn off **Auto-tune shot timing** to hold the saved values. The shot log keeps
recording grades with `autoTuneEnabled` set to false. Assistance continues
reading the meter. Turning tuning back on starts fresh confirmation counts.

For a live prediction, `combinedCorrectionMs` includes the selected group's
offset and the local decoder saving, less any additional measured stream
delay. Studio freezes that delay on the press. A positive stream delay moves
the output earlier. While it changes, learning pauses for that shot. A backup
already carries its own anchor and gets no second adjustment.

`openingProgress` is the first fill reading used for color sampling.
`strokeProgress` measures the last fitted shell before stroke confirmation.
`forecastTargetFromPressMs` gives the predicted target relative to the press,
before group correction. `closestFromAnchorMs` gives the first closest
approach in the video relative to the scheduled anchor.

Studio schedules the configured travel point separately from the regular
2 ms stick updates. At 85% of a linear 54 ms stroke it is due at 45.9 ms.
`anchorLatenessMs` measures the local handoff. An adjustment of 0.125 ms
does not guarantee that the console observes a change of that size.

**Shot meter → Plugin settings → Consecutive misses required** sets the
number of eligible matching grades for each timing group. The saved field
is `consecutiveMissesRequired`. It defaults to 2 and accepts integers from 1.
With the matching Studio update, **Apply settings** saves this field during
play. Changing it starts fresh counts and preserves the session corrections.
At 1 the first eligible miss can adjust timing. At 3 the third and
subsequent matching misses can adjust timing. Applying a correction clears
the old measurements and preserves the direction and count.

A verified top clears the count. An opposite grade starts a new count.
Mixed grades can narrow adjustments to 0.125 ms. An unclear Excellent
contributes no direction. One such reading or a gap between possessions
leaves matching evidence intact. Contradictions and a second unclear
reading reset the count. Recognized rhythm grades with neither a Distance
nor a Coverage heading use separate evidence.

With tuning on, `baselineFinishes` counts consecutive qualifying stationary
Excellent finishes at one correction without a temporary stream adjustment.
This count is diagnostic only. Saving an adjustment requires no Excellent grades.

`verifiedTops` counts physical top finishes separately. Only those can supply
a backup. `settledNearRim` records geometric agreement between the outer edge
and the white fill. A visible-green Excellent can count toward the baseline
when that finish falls within measurement uncertainty and shows no clear
reversal. A jump during the rise excludes the shot from the sensitivity
calculation even if its final position is clear.

### Reading the meter

The Curve reader also follows the central strip independently of the
transverse marker. `fillTrajectory` records the smallest visible gap
(`peakGapPx`), when it occurred, the settled gap and the amount of retreat.
`visibleSamples` and `maskedSamples` describe the evidence. A covered tip,
an unconfirmed peak or an unstable stop can leave the result unresolved.
The wider meter outline can still reveal a large shortfall beyond the tip
scan. Conflicting finish measurements hold the correction.

The graphic, size and full capture resolution determine the meter dimensions.
**Curve · Large** spans 171 vertical pixels with 21 px between rails at
2560 × 1440. Both dimensions scale with the captured 16:9 picture. Changing
the search area, player window or apparent size of the shooter keeps that scale.
The detector locates the rails and bottom edge each frame, then subtracts
the fixed span from the bottom coordinate to find the rim. It ignores old
learned dimensions when it loads saved sweep timings.

The connected white fill determines progress and the final gap. A white
marker across the rails can interrupt the strip. The reader follows the
strip across the marker only when narrow fill is visible on both sides.
The marker and green area never set the rim. If the artwork lacks a
measurable ridge, the strip reader uses the fixed dimensions until a
physical fit succeeds. A confirmed rising forecast can survive missing readings for up
to 70 ms or the configured frame age limit, whichever is shorter. The
missing readings cannot refresh the forecast.

The 75% forecast landmark is about 70% of the outside shell span above the
foot. The conversion preserves the six saved sweep landmarks so existing
Curve calibrations remain usable. **Arrow 2 · Large** uses the separate
210 × 37 px vertical template from the 1280 × 720 preview fixture. Its
dimensions still need confirmation with live Arrow 2 footage.

For a shot with endpoint evidence, `strokeRimY`, `strokeFootY`, `strokeFillY`
and `strokeParkedLineY` describe the last tracked picture when Studio confirmed
the stroke. Values are vertical pixel coordinates in the captured frame.
`strokeRailWidthPx` and `strokeCurvature` describe the channel. A missing
parked line leaves its coordinate empty.

`timing` keeps the grade read from 2K. `effectiveTiming` shows the timing evidence
used for adjustment. For an Excellent grade, check `meterFinish` for a top finish,
a short stop or a reversal. If the cap is unresolved, a reliable
`fillTrajectory` can still reveal a short stop or reversal. Without a clear
finish, an Excellent grade supplies no correction.
`closestToTopPx` and `stoppedFromTopPx` are screen distances from the tip in pixels.
`meterCapWidthPx` gives their scale. Missing measurements stay empty.
For Curve, `fillRetreatPx` compares the white fill's near-top length with its
settled length, measured from the foot of the moving meter. A positive value
indicates retreat. If only the visible green edge moves as the white line
passes, a larger apparent gap alone cannot establish a reversal.
For a one-frame peak, `peakSplitRows` counts narrow white rows between
colored shoulders. `settledSolidRows` measures how much of the center returns
to the cap color over the last five valid readings. `capRetreat` requires
both signals and a sustained increase in the gap. The wide white line
cannot supply the two colored shoulders.
`inferredMeterCap` identifies a finish measured using the gray rim.
Those measurements help diagnose timing but cannot establish a perfect reference.

For Curve, `whiteLineSamples` counts readings of a bright line that spans both
rails near the tip. `firstWhiteLinePx`, `closestWhiteLinePx` and `lastWhiteLinePx`
track its center relative to the tip. Positive values are below the tip.
`whiteLineClosestMs` gives the time of the closest sighting relative to the
stroke anchor. These readings start when the host confirms the stroke has
begun. They do not set the target. A line covering the settled edge on three
of five readings makes a short stop uncertain. A Late grade with a short stop
or an Early grade with a reversal also holds the timing correction.

`forecastGroup` and `timingGroup` use the same selection for prediction and
learning. On Curve rhythm shots, even with tuning off, the plugin
samples the cap color on the first three tracked fill readings at or above
8% progress that pass the confidence check. A directly observed colored cap
centers the patch even before the shell fits. Otherwise, the fitted shell
locates the patch. `greenRatioSamples` contains
the fraction of native pixels matching the selected color in each patch.
`greenRatio` is the median of the three fractions. A missing measurement
is distinct from zero matching pixels. A faint green rim can fall below the
color threshold and produce three zeros. An incomplete opening can still use
the normal forecast. It can train a competitive moving group because that
selection is independent of color.

On online profiles the Theater scoreboard at the press or a preceding Coverage banner for
the current configuration sets `competitive`. In a match, `calibrationGroup`
distinguishes a moving pull-up, sprint release and quick stop. Movement
takes priority over low green. For a stationary shot, two readings at or
below `greenRatioThreshold - greenRatioMargin` select `match.minimalGreen`.
Two readings above the threshold plus the margin confirm visible green.
The margin corresponds to two matching pixels at the capture scale.
`greenEvidence` records `Unknown`, `Minimal`, `Ambiguous` or `Visible`.
An ambiguous opening retains its stationary or movement group. The selection
stays fixed through a contest, a zoom or a later change in the green zone. `movingAtPress` still gives a pull-up its
longer acquisition window. A measured stride can also qualify a pull-up.
The distance on the banner is diagnostic only.

Each new clip can store up to 500 ms of composed stick and trigger polls in
`trigger.movementHistory`. The feedback log stores a `movement` summary.
A quick stop requires at least 25 ms of sustained travel, reaching 75%,
ending within 300 ms of the press. A moving shot with a sprint trigger
release within 150 ms uses the sprint-release group. Older recordings
lack poll history, so replay relies on the recorded press.

Studio applies `actionCorrectionMs` once. Adding `movementOffsetMs` or
`minimalGreenOffsetMs` gives `effectiveCorrectionMs`. Competitive movement and
minimal-green groups start at the current normal correction. Outside a
match the minimal-green seed remains 2 ms earlier. Offline profiles retain
their own timing groups even when the game shows a Coverage banner.

Practice and competitive stationary timing share one saved value. A measured
competitive stationary miss moves that value and carries the change to match
groups while preserving the offsets each has learned. For a measured miss
in a specialized group, the full correction applies to that group. A change
opposing its existing offset first reduces the offset. The tuner divides the
remaining change equally between shared timing and the group's offset,
rounding the shared part to 0.125 ms. A settled stationary finish at the
active timing keeps the whole adjustment local to the specialized group.
Only confirmed speed-based misses spread to other groups. Backup timing
and confirmation counts stay specific to each shot type.

The first updates to older profiles account for delay already learned by
each independent group. As shared timing catches up, only the remaining
difference carries over. `sharedDeltaMs` reports movement of the shared
value. `nextGroupOffsetMs` is the shot-specific difference after applying it.

In online matches, online practice and offline play, `fillErrorPx` measures
the closest shortfall on an Early result or travel back down from the
observed peak on a Late result. The marker can obscure part of the path.
Only visible edges contribute positions and velocities. The tracker also
checks the connected fill from the bottom of the meter to confirm a visible
peak when the return is covered. A gray cap alone cannot establish a reversal.

### Measured timing in 2.1.49

`anchorFromHalfMs` measures the actual controller handoff relative to the
interpolated 50% crossing. It stays empty if adjacent rising readings did
not establish that crossing. `fillTurn` records the peak and reversal
relative to the scheduled anchor. A pointed peak uses three neighboring
frames. A plateau uses separate arrival and departure intervals.
`uncertaintyMs` describes the timing of that observation. A hidden peak
can leave the whole field empty. `fillSpeedPxPerMs`, `fillSpeedSource`
and `retractionSpeedPxPerMs` describe the visible animation.

`releaseResponse` describes the evidence used by the tuner.

| Field | Interpretation |
| --- | --- |
| `uncertaintyPx`, `withinUncertainty` | The rim tolerance includes pixel rounding and the spread of previous near-top finishes. A small Excellent gap can hold timing without qualifying as a verified top. |
| `turnSupported`, `reliableFinish` | The frames support a reversal and the finish supplies usable error evidence, respectively. |
| `responsePairs`, `msPerWidth` | Count of usable comparisons and the median change in handoff time per meter width of signed finish error. Each comparison uses two different settings within one stable stream. A single pair needs repeated observations at both settings. |
| `travelPairs`, `travelGain` | Comparisons with usable directional speed and the median change in handoff time per millisecond of signed fill travel. |
| `successfulLowMs`, `successfulHighMs`, `recoveryMs` | Lowest and highest supported successful corrections and the proposed recovery target. Only observed settings can be recovery targets. |

`bracketDecision` records how earlier grades affected a measured adjustment.
`contradictoryGrades` discards conflicting bounds at the same timing.
`measuredBeyondBound` retires a bound contradicted by a confirmed estimate.
`narrowed` means an Early/Late interval reduced the change.

The plugin
retains up to 48 recent observations in a separate `MeterTiming` response
file for each profile, configuration, resolution, stroke duration, layout and
shot group. An aligned backup uses its own history for the lifetime of its
verified reference. Neither history carries pending confirmation counts into
a new session.

`fillTravelMs` is the raw gap divided by the same shot's rise speed for an
Early grade, or the retreat divided by its return speed for a Late grade.
`travel` uses that time directly. `learnedTravel` multiplies it by the
measured `travelGain`. For an Excellent finish, only the error outside
the learned rim uncertainty contributes. `calculatedFillDeltaMs` records
the signed estimate before confirmation and rounding.

`timedShots` counts observations with usable speed. When there are enough
gaps but too few velocities, `proportional` uses 4 ms per meter width of
error and `learned` uses the measured width sensitivity. If measurements
are insufficient, `recovery` can return to a successful setting in the
direction supported by the grades. `uncertainty` holds timing.

`measuredShots` counts usable gaps at the current correction. At count 1,
the first eligible miss can change timing. At higher counts, the initial
change waits for the selected number of matching grades. Two measurements
support the smaller estimate. With insufficient gap support, live timing
can follow the grades. Further matching misses use the new shot's evidence.
`confirmedMagnitudeMs` records the selected measured magnitude before
rounding and reversal handling. When Early and Late results bracket the target, the tuner can
narrow the live adjustment to half that interval. It rounds measured
adjustments to 0.125 ms. Live and backup corrections have no fixed total
limit. Each attempt still requires eligible evidence and enough time to
complete the stroke before its deadline.

Without a usable gap, the minimal-green fallback at the default count
moves timing by up to 1 ms on the second full miss, 2 ms on the third,
and 4 ms on further full misses in that direction. Reversals can reduce
the fallback step to 0.5, then 0.25, then 0.125 ms. Slight misses use the
selected count.

Each entry includes `normalTiming` and `minimalGreenTiming` after the decision.
Each has a `correctionMs`, a pending direction and count, and the required
count. Confirmations have no time limit. The minimal-green record also reports
`consecutiveMisses` and `missDirection`. A new shot can clear the
transient feedback message while these values remain visible. The timing
adjustments table uses the current profile and session in Studio's latest
100 feedback entries.

`adjustedTiming` includes group changes. `nextCorrectionMs` and `deltaMs`
still refer to the normal correction. Check `nextMovingCorrectionMs`,
`nextMinimalGreenCorrectionMs` and `minimalGreenDeltaMs` for group changes.

Each group has its own backup references and sweep curves. The moving
and minimal-green groups can use a snapshot of the standing curves until
they have two of their own. Live velocity estimates remain available on the
first shot. The plugin retains existing normal and moving curves and ignores
old distance-based curves. With automatic feedback on, new rhythm sweeps
wait for the matching result before entering the saved set.

### Pre-meter pose evidence

The feedback log records `poseOptions` as they were at the press. In
**Shot meter → Plugin settings**, **Pose detection** controls sampling,
**Use pose to find the meter** controls search priority, and **Use pose for
shot timing** controls movement classification and timing groups. Leave
only detection enabled to collect `gatherPose` without changing either
decision. Controller movement and meter measurements still apply.

For an assisted rhythm shot, the existing 17-keypoint model can supply one
sample at a time until meter acquisition or 350 ms after the press,
whichever comes first. The torso can guide the search. A missing or ambiguous
pose leaves meter detection available. A wider retry handles camera changes.
The predictor never waits for the model to produce a forecast.

`gatherPose` in the feedback log contains normalized hip and foot travel,
stance, torso and optional head lean, knee flexion, wrist height and lift,
and nearby-player evidence. Velocities use player heights per second.
At least three complete poses spanning 160 ms are needed for a motion label.
Joint motion and proximity estimate a catch, pull-up, fadeaway or possible
contest. They cannot establish possession, team membership or actual coverage.
Raw skeletons and other players' identities are excluded from this log.

Use `poseLabelVerified` to select reliable gathers paired with an accepted
rhythm grade, a measured meter and validated live controller timing. It
validates the association, not the accuracy of an inferred movement class.
Join on run, session generation and shot token. `poseGroup` identifies a
separate session correction and sweep history when needed. Competitive
pull-ups retain their movement group when the green zone disappears.
The feedback log records these features without starting a video recording.

### Backup timing

`usedTimingBackup` marks a completed stroke that used a verified previous
finish. The flag stays false if a live forecast replaced that timing in time.
Backup strokes cannot change the live correction. `backupAdjustmentMs` tracks
the separate offset for aligned backups and `backupDeltaMs` records this
shot's change. A positive offset delays the next aligned backup.
Aligned backups use the same confirmation setting and fill calculation
with an independent count. Each new verified reference starts with zero
adjustment.
`backupOutputValidated` records the plugin's check of local event order and
timing tolerance for that specific backup. It does not qualify a backup to
change live timing.
`usedCaptureGapTiming` marks a stroke whose timing was protected during a video
gap, including a previously scheduled stroke. These attempts cannot train timing
or replace the last verified reference.
