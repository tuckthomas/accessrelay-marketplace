# Gameplay diagnostic recordings

Select **Add-Ons → NBA 2K27** to review the add-on’s readings. The plugin handles banner recognition, duplicate suppression, and adjustment proposals. Studio checks the active receipt and stages accepted corrections at a safe controller boundary. Shared file formats and recording limits are in the [Studio diagnostics guide](https://github.com/tuckthomas/accessrelay-studio/blob/main/docs/vision-diagnostic-recordings.md).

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
stationary corrections only after their recorded timestamps. Moving and minimal-green
grades do not change the shared correction. To compare an older Curve cache, supply
the earlier recording folder as a final argument. Its calibration history must
include that cache and its settings must match under the current Curve key.
Compare each simulated start with the original. The recorded video can only
show the outcome of the original input.

For the pose comparison, point `$studioRoot` to the installed application
and `$captureModels` to the package's `capture-models` directory. Use `Cpu`
or `Cuda`. The replay holds each result until its measured inference time has
passed on the recording clock. It simulates controller output. Reported
starts cannot predict how the game would have graded a different stroke.

## Reading a rhythm shot in 2.1.40

### Timing during play

Studio starts a capture session with the saved correction for the selected
configuration. `savedCorrectionBeforeMs` and `sessionOffsetMs` add up to
`actionCorrectionMs`. A new capture session starts without the temporary
offset. Timing learned on a moving or minimal-green shot stays in its group.

Turn off **Auto-tune shot timing** during play to save the current corrections
for this profile and setup, including temporary offsets. The shot log keeps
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

On normal and moving shots, a clear Early or Late miss of at least one channel width can move session
timing by up to 8 ms immediately. Smaller errors need agreement. Near the
top, the gap or reversal relative to channel width can shrink the step to
0.125 ms. Opposite grades at one correction require three matching grades
before moving again. An unclear
Excellent result contributes no direction. One such reading can separate
two matching observations on the same layout, setting and stream conditions.
A gap between possessions leaves the first observation intact. Contradictions
and a second unclear reading break the pair. Both feedback layouts allow
automatic adjustments across the full −100 to +100 ms range.

With tuning on, four verified stationary Excellent top finishes at the same
correction can promote it to the profile, with no temporary stream adjustment.
`verifiedTops` counts the evidence and `baselinePromotionRequested` records
the request. Studio validates the receipt before saving. The next shot's
baseline confirms a successful save.

### Reading the meter

The Curve reader also follows the central strip independently of the
transverse marker. `fillTrajectory` records the smallest visible gap
(`peakGapPx`), when it occurred, the settled gap and the amount of retreat.
`visibleSamples` and `maskedSamples` describe the evidence. A covered tip,
an unconfirmed peak or an unstable stop can leave the result unresolved.
Only a corroborated rise and finish agreeing with the grade can reduce a
minimal-green step. Gaps and reversals are scaled by channel width. They
have no fixed conversion to milliseconds.

Curve progress uses the leading edge of the white strip connected to the
bottom of the shell. Studio fits both rails again in each picture and checks
the physical rim and foot. A white line that stays at the same relative height
can corroborate the rim. A moving line cannot set a release deadline. If the
artwork lacks a measurable ridge, the original strip reader remains available
until a physical fit succeeds. Once locked, a missing fit counts as a missing
reading. The normal one-frame continuity check still applies.

The 75% forecast landmark is about 70% of the outside shell span above the
foot. The conversion preserves the six saved sweep landmarks so existing
Curve calibrations remain usable. Arrow 2 uses its own geometry.

For a shot with endpoint evidence, `strokeRimY`, `strokeFootY`, `strokeFillY`
and `strokeParkedLineY` describe the last tracked picture when Studio confirmed
the stroke. Values are vertical pixel coordinates in the captured frame.
`strokeRailWidthPx` and `strokeCurvature` describe the channel. A missing
parked line leaves its coordinate empty.

`timing` keeps the grade read from 2K. `effectiveTiming` shows the timing evidence
used for adjustment. For an Excellent grade, check `meterFinish` for a top finish,
a short stop or a reversal. An unresolved finish supplies no correction.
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
8% progress that pass the confidence check. Each reading uses the fitted
shell to scale and orient a patch at the tip. `greenRatioSamples` contains
the fraction of native pixels matching the selected color in each patch.
`greenRatio` is the median of the three fractions. A missing measurement
is distinct from zero matching pixels. A faint green rim can fall below the
color threshold and produce three zeros. An incomplete opening can still use
the normal forecast, but its feedback cannot train a timing group.

The Theater scoreboard at the press or a preceding Coverage banner for
the current configuration sets `competitive`. In a match, `calibrationGroup`
distinguishes a moving pull-up, sprint release and quick stop. Movement
takes priority over low green. For a stationary shot, two readings at or
below `greenRatioThreshold` select `match.minimalGreen`. The selection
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
match the minimal-green seed remains 2 ms earlier. The first full Early or
Late grade waits for confirmation. The second moves timing 1 ms, the third
2 ms, and each further full miss in the same direction up to 4 ms. The
starting correction sets no limit on total travel. Minimal-green
`atLimit` indicates the absolute automatic boundary of −100 or +100 ms
in the direction of the grade. Slight misses still need a pair.
Confirmed reversals reduce the step to 0.5, then 0.25, then 0.125 ms.
Opposite grades at the same correction require three consecutive matching
results before moving. Opposing bounds further limit each step. A verified
shortfall or retreat under 18%, 35% or 60% of a channel width limits the
step to 0.25, 0.5 or 1 ms respectively. A sustained run of full misses
can resume the faster search when a previous bound stops holding.

Each entry includes `normalTiming` and `minimalGreenTiming` after the decision.
Each has a `correctionMs`, a pending direction and count, and the required
count. Confirmations have no time limit. The minimal-green record also reports
`consecutiveMisses`, `missDirection` and `atLimit`. A new shot can clear the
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

For an armed rhythm shot, the existing 17-keypoint model can supply one
sample at a time until meter acquisition or 350 ms after the press,
whichever comes first. The torso guides the search. A missing or ambiguous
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
pull-ups retain their movement group when the green zone disappears. The plugin keeps ordinary stationary calibration intact.
The feedback log records these features without starting a video recording.

`usedTimingBackup` marks a completed stroke that used a verified previous
finish. The flag stays false if a live forecast replaced that timing in time.
Backup strokes cannot change the live correction. `backupAdjustmentMs` tracks
the separate offset for aligned backups and `backupDeltaMs` records this
shot's change. A positive offset delays the next aligned backup.
`backupOutputValidated` records the plugin's check of local event order and
timing tolerance for that specific backup. It does not qualify a backup to
change live timing.
`usedCaptureGapTiming` marks a stroke whose timing was protected during a video
gap, including a previously scheduled stroke. These attempts cannot train timing
or replace the last verified reference. Distance and Coverage results require
separate runs of matching evidence.
