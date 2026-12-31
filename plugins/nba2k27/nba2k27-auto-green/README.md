# NBA 2K27 implementation

## Install and update

Update Studio, then open **Add-Ons → NBA 2K27** and install or update the plugin. Auto-Green 3.1.0 requires a Studio build that supports native runtime contract 38. Shared and shot-specific corrections are saved together.

When you first open an older profile, the plugin keeps a backup beside the original file, sets wingspan to player height and infers **Online gameplay** from the profile name. Check both values in **Edit profile**. Your original mode keeps its saved timing. Switching modes uses a separate calibration, and switching back restores access to the original one.

Shot profiles save an **Online gameplay** toggle, player height (`5' 9"`–`7' 4"`), wingspan (player height through `+6"`), shooting controls, three-point rating, base and both upper releases, meter-specific visual cue, five release speeds from 0/4 to 4/4, a linked 100% release blend and camera view (**2K**, **2K Low**, **2K Legacy**) and **Last Name**, while **Game settings** owns shared game and player options (**Shot Meter Graphic**, **Shot Meter Size**, **Shot Meter Placement**, **Gamertag**). Changing the camera invalidates the prior model and calibration match. Review the selected profile and capture source before starting assistance.

For Xbox Remote Play, enable the shot meter in the game, then choose **Shot meter** on the add-on page. If using **P2 · Lower right paddle**, confirm its PC Profile Numpad mapping in Xbox Accessories and turn on **Auto-assistance**. Keep the physical right stick centered. With hold activation, hold P2 through the stroke and release it between attempts.

[Dribble Moves](../nba2k27-dribble-moves/README.md) is a separate Marketplace add-on. Use **Model Training** for the [training workflow](docs/vision-model-workflow.md) and [model experiments](docs/vision-model-experiments.md). The [feedback and diagnostics guide](docs/vision-diagnostic-recordings.md) describes result matching, calibration evidence and the limits of recorded data. See [desktop integration checks](tests/desktop/README.md) for a disposable test setup.

## Building and checking the runtime

Studio runtime contract 38 loads the Rust library through `AccessRelayNativeV2`. Studio retains the shared capture, model, device and output services. The player workspace uses the existing TypeScript entry point. Python training tools are unchanged.

Run these commands from the Marketplace checkout on Windows with a Rust MSVC toolchain.

```powershell
$plugin = 'plugins/nba2k27/nba2k27-auto-green'
cargo test --release --locked --manifest-path "$plugin/native/Cargo.toml"
python tools/package_plugin.py nba2k27-auto-green --sdk ../AccessRelayStudio-Source
python tools/validate.py --package nba2k27-auto-green
```

The device-free comparison runner uses the archived 2.2.20 package as its reference. Only the test projects reference that assembly. To run the native predictor against a local recording, supply a validated package directory, the directory containing diagnostic.json and an output path. The runner restores the recorded profile in a temporary directory and simulates the controller. It writes shot results, action settings and per-frame measurements beside the chosen output.

```powershell
dotnet run -c Release --project "$plugin/tests/Core" -- --native $installedPackage $diagnosticDirectory $outputFile
```

The replay uses the stream assessment recorded on each frame. The optional `--recompute-stream` switch rebuilds the rolling baseline from the samples available in the clips. Omitted intervals can change that baseline, especially for the first attempt. The CSV records meter and stream uncertainty separately. Managed allocation counts cover the predictor call and Studio adapter on the calling thread. They exclude native allocations, video decoding and other threads.

### Checking the installed GPU path

Run the Windows verifier against a local diagnostic recording and a copy of its saved name images. The runner opens the encoded clips in timestamp order and feeds D3D12 NV12 surfaces into Studio's classifier. It checks presentation timestamps, borrows the tile buffers, runs GPU candidate batches and simulates controller output. It never sends a controller command. Use a matching local Studio installation with the GStreamer runtime.

```powershell
$env:GSTREAMER_1_0_ROOT_MSVC_X86_64 = Join-Path $studioInstall 'RemotePlay/GStreamer'
$names = Join-Path $HOME 'AppData/Local/AccessRelayStudio/Nba2K27/ShotProfiles/NameImages'
dotnet run -c Release --project "$plugin/tests/Windows" -- --native-gpu $installedPackage $diagnosticDirectory $outputFile --names $names
```

- Use `--baseline` to run the archived managed detector on those same GPU surfaces. Use a separate output path per run. Timing variation can change the simulated start times.
- Supply `--expect-shots` followed by a comma-separated list of independently reviewed shot numbers to check the exact scheduled set, with no fallback timing. This list is specific to the recording.
- The Core runner accepts `--names` and `--classified` for a simulated classification mask. It uses CPU pixels by default. Neither path benchmarks the graphics driver.
- Each clip opens a fresh decoder and surface. Initial buffer allocation and shader startup recur per clip in the GPU test. The recorded footage cannot reproduce the original network conditions or device contention.

The V2 interface requires Studio contract 38. A native observation borrows pinned pixel storage, the classification mask, and a 64 by 64 pixel tile map for the duration of the synchronous call. Rust tests readiness locally. Missing tiles trigger a batched readback, and failed GPU candidate batches fall back to evaluation in Rust. The caller must release the frame only after the observer returns.

## Engineering records

The [meter implementation](docs/history/direct-meter-assistance.md), [player tracking and training log](docs/history/training-plugin-and-player-tracking.md), [synthetic export checks](docs/history/vision-experiments-synthetic-smoke.md), [original capture plan](docs/remote-play-vision-implementation-plan.md) and [validation notes](docs/remote-play-vision-validation.md) describe earlier builds. Use the current setup instructions above when installing the add-on.

## Direct meter timing

At the top of **Shot meter**, check the selected profile under **Meter assistance**.
To play with fixed timings, turn **Auto-assistance** on and **Auto-tune shot timing** off.
With **Auto-tune shot timing** on, Studio saves every accepted adjustment
immediately for the selected profile, setup and game mode. All shot types
use that one correction. The forecast follows each shot's measured fill speed.
Time between shots has no effect. The saved correction returns when you
reopen the profile or switch back to the mode. Turn tuning off to keep it fixed.
Auto-tuning is off whenever **Auto-assistance** is off, and no timing changes on its own.
Your choice for the profile returns when you turn assistance back on.
Assistance and shot feedback stay available.

For **Curve**, target fill is the fraction of the vertical distance from the
meter foot to the outer rim. The default 100% forecasts arrival at the rim,
even when the green window disappears. A target of 75% forecasts three
quarters of the physical span. The timing correction and input and video
delays still affect when the controller moves. Saved sweeps on the old scale
are kept separate from new measurements.

For **Post fade**, hold LT as you press the rhythm shot control. At a
75% prediction target, the plugin checks how fast the meter rises.
A slower rise can appear as **Post fade** in the adjustment history.
The label does not change the correction, confirmation count or backup reference.

The meter still determines when to release on each shot. Switching tuning back
on starts collecting new grades from the saved timings.

In **Shot meter → Plugin settings**, set **Consecutive misses required** for
the selected profile and choose **Apply settings**. At the default of **2**,
three eligible Early grades in the same mode let the tuner adjust
after shot two and again after shot three. Choose **1** to adjust after the
first eligible miss. Contests and prior Excellent grades do not raise your
chosen count. A verified top finish clears the count. An opposite grade
starts a new count.

**Shot notifications** show a short message over the game in Studio's native
player after a graded shot, such as "Excellent, 20 px short. Timing 8 ms later
(+36 → +44 ms)." Choose which results appear: missed or Excellent, with or
without a timing change. By default, only shots that changed the timing appear.
The choices save as you switch them, apply to every shot profile, and stay
after Studio closes. **Re-examine last shot** always answers in the player.

**Pose detection** tracks the shooter at the start of a rhythm shot. Choose
**Use pose to find the meter** to search near the shooter first, or
**Identify shot type from pose** to label movement and catches in shot feedback.
Both options can run together. Switch both off and leave detection on to
record pose data for diagnostics only. Turning detection off preserves both
choices. Existing profiles start with all three switches on.

With the matching Studio update, you can change these settings during play or
diagnostic recording. The next shot uses your new pose choices. Changing the
miss count starts a fresh count and keeps your current timing corrections.
During initial setup or on older versions of Studio,
finish any recording and pause assistance before applying the change.

With **Settings → Direct Xbox Remote Play → Capture color conversion → Automatic**, compatible GPUs scan the full image for configured meter colors, bright neutral regions and the player indicator. For Curve, the GPU also checks paired gray edges, curved outline contrast and possible fill rows to narrow the search. For Arrow 2, the GPU screens each vertical candidate's left and right wall separation before transferring pixels. The CPU verifies surviving candidates using the original pixels and measures the exact fill edge before predicting a release. Arrow 2 still needs real gameplay recordings to verify and tune its preview-derived geometry.

The search can follow camera movement and look outside earlier locations. If the GPU cannot score a batch, the detector uses the ordinary pixel checks for that batch. Studio keeps full-frame CPU detection available on other systems and when **CPU** is selected. Reconnect Xbox after changing that setting. Live detection operates on individual frames. Saving a video still requires **Record diagnostics**.

**Record diagnostics** saves an MP4 and a
matching JSON report for each shooting input. It includes up to 300 ms before the
press, then continues through feedback plus 500 ms or four seconds without feedback.
Use **Open diagnostic folder** after stopping to review missed detections too.

With fresh video, a rhythm shot can use backup timing only after its rising fill
crosses the same point as a verified top finish. The point is 40% of the
prediction target, or 30% fill for a 75% target. This accounts for changes in
the time between pressing the button and the meter starting to rise. When both
shots have clear 20% and 40% crossings, the difference in travel time adjusts
the remaining fill forecast. Stream and controller delays stay separate.
The live forecast takes priority until the upstroke starts.

The graphic, size and captured video resolution set the meter dimensions.
At 2560 × 1440, **Curve · Large** has a 171 px vertical span and a 21 px
rail width. As the camera moves, Studio locates the two rails and the bottom
edge again, then counts up the fixed span to find the top. The white fill
and the final gap use that same reference. A shrinking green area, the white
marker and the player window size cannot resize the meter.

For the first 350 ms after a rhythm press, Studio can use the installed pose
model to locate the shooter's shoulders and hips. It stops requesting poses
as soon as the meter is acquired. An ambiguous or stale pose leaves the
ordinary meter search available. The meter alone sets the forecast.

Half left-stick travel or a clear stride allows at least 1,500 ms for a
pull-up meter to appear. A standing shot keeps its configured window.
The plugin tracks a rising Curve meter as a colored tip turns gray.
Brief tracking gaps can preserve the original deadline for a confirmed
rise for up to 70 ms, subject to the frame age limit. Missing readings
cannot extend that deadline or make an old frame fresh.

The Curve meter uses the first three clear color readings to label the green
window. It also records movement, shot type and defensive pressure for review.
A small or hidden green window does not change the release correction.
Eligible grades count together across standing shots, moving shots, pull-ups,
post fades and minimal-green shots.

For rhythm shots, Early delays the release and Late advances it. A short
fill uses the remaining gap divided by the measured rise speed. A reversal
uses the distance traveled back down divided by the measured return speed.
The tuner learns how much to adjust that estimate by comparing actual
handoffs relative to half fill. If the speed is missing, a corroborated gap
still sizes the adjustment in proportion to the meter width.

If the marker obscures the peak but both scans agree that the fill stopped
short, the notification shows how many pixels remained. An Early grade
can use that distance when the closest readings agree and the meter shows
no evidence of contact or reversal.

The learned sensitivity compares settings at least 4 ms apart, starts from
one millisecond of handoff per millisecond of travel and stays between
0.5 and 1.5. More evidence moves it further from 1.

One result moves live timing by at most 8 ms. A setup without a proven
setting can catch up faster. After a second change in the same direction,
each further full Early or Late grade raises that limit to 16 and then
32 ms. A measured shortfall is never exceeded. Late grades and shots without
a fill speed use steps of 8 and then 16 ms, because they cannot show how far
off the timing was. An Excellent, an opposite grade or a slight grade
returns to normal steps.

Each game mode keeps its own delay, apart from the timing of each jump shot.
A jump shot that is new to a mode starts from the delay other jump shots
showed there. If both were also tuned in another mode, their difference is
included.

The tuner remembers which settings repeatedly produced near-top Excellent
finishes. If subsequent misses point back toward a successful setting, it
can return to that timing. The profile, mode, feedback layout and capture
setup identify the evidence. When no timing is saved, a recent sustained
result for the setup can provide a starting correction before the first shot.

For a near-top finish, both meter readings must agree that the fill settled
near the rim without a clear reversal. A backup release still requires a
verified finish at the physical top. Saving an adjustment requires no
Excellent results.

At **1**, each eligible miss can use the current shot's measurements.
At **2** or higher, the first change waits for your chosen count. Two
usable measurements support the smaller estimate. With fewer
usable measurements the live tuner follows the grades. Each further
matching miss uses fresh evidence at the new timing.

The feedback log includes the measured gap, rise and return speeds,
learned sensitivity, successful timing range and calculated change before
confirmation and rounding. If measured Early and Late results
bracket the target, the tuner can narrow the change to half the interval.
Opposite grades at the same timing invalidate the interval. Confirmed
measurements can also retire an old boundary when the target lies beyond it.
It rounds measured adjustments to 0.125 ms. The tuner applies no fixed
ceiling to the total release correction for live shots or aligned backups.

During live Curve rhythm assistance, **Mode timing** shows the common
correction and pending confirmations. Expand **Timing adjustments** to
see the shot number, shot type, grade and before-and-after values.
The most recent change stays visible through the next press.

Backup shots leave live timing unchanged. Aligned backups use their own
count and adjustment with the same confirmation setting and fill calculation.
A new verified top finish
replaces the backup and clears its old adjustment. A video gap, an inferred
cap or unverified controller output cannot supply that adjustment.

During a pause in the same video stream, assistance stays enabled.
For an active assigned rhythm shot, Studio
keeps an existing release deadline. If one is still needed, the add-on can use
the last verified top finish from this session and setup. It aligns the timing
to the measured rise when available. Only a video gap permits the original
button-to-stroke delay when there is no matching fill measurement.
A fresh forecast can replace the backup before the stroke starts. The backup
requires enough time for the stroke. It cannot start a shot, survive Stop All,
or override a released hold, a controller disconnect or a setup change.
A backup measured from the picture moves with any change in stream delay that
Studio reports since its reference shot.

For an Excellent rhythm grade, the add-on checks where the fill settled.
A gap within measurement uncertainty leaves the correction unchanged.
A wide green window can grade a release Excellent well before the top.
Two Excellents in a row that settle at least 0.2 meter widths short (3.5 px
or more) move timing later by about a third of the smaller gap, up to 4 ms.
Both shots need agreeing readings and an open look. The step stays below any
timing that already graded Late. Smaller gaps and reversals on an Excellent
leave timing unchanged.

To close a smaller gap, use **Re-examine last shot**. Assign the script to a
button in **Controller → Button mapping**, or choose it in the player's
plugin controls. It updates the mode correction by the whole measured gap
in one step, up to 100 ms. A shot that went past the top moves earlier.
A second press for the same shot changes nothing. A brief touch at the top
does not count as a full finish. For the curved meter, the detector traces
the white strip up from the base and checks the tip separately. A full
colored cap requires a narrow white center with color on both sides in at
least three of the last five readings. The feedback log records contact
across the shot in `capContactSamples` and in the last five readings in
`settledCapContacts`. For an Early or Slightly Early grade with an
uncertain peak, manual review can use the smaller settled gap when both meter
readings agree and neither confirms a reversal. Conflicting measurements hold
timing. Only a verified finish at the physical top can supply a backup.

Version 2.1.18 introduced checks for the time needed for a complete stick stroke on both outline and measured-fill forecasts. Use the companion Studio build with the updated controller arbiter for protection against a missing meter frame during an upstroke. Earlier hosts can still cancel motion before the timing anchor. The new host verifies that output has started and keeps the original timing. Releasing a hold, pausing assistance, losing the controller or receiving conflicting meter evidence can still cancel the attempt.

Choose **Shot activation** in **Edit profile** to tap your assigned control once or hold it through the shot. A bound stick direction offers **Push once**. The choice is saved per shot profile and uses its existing calibration.

While assistance is on, Studio checks for a stable gold indicator beneath the player to narrow the initial search. The indicator is optional. The detector widens the search on misses. It follows the cap using capture timestamps, checks both rails and refines the leading edge of the bright fill at subpixel resolution. A weakly colored cap edge can refine a strong seed. A tinted rail must show less color than its surroundings on both sides.

The timing cache also saves measured rail height and thickness after multiple consistent readings on a rising fill. Geometry is specific to the shot profile, camera, capture source and resolution. Older sweep caches remain readable. A saved shape helps the detector recognize the meter on the next shot.

The [Windows shot meter replay](../../docs/nba2k27-meter-color-replay.md) measures full-frame
delivery and compares P2 upstroke timing with CPU and GPU color conversion.

NBA 2K shows one shot meter. Studio measures the bright fill against its gray
sides and uses the rails to rule out false matches in the background.
It can learn a sweep that first becomes visible partway up,
using the fill positions it sees. With automatic feedback enabled, the detector
waits for a matching result before saving an ordinary rhythm sweep.
Assistance can use saved sweeps on the first shot after a restart. A new profile
can temporarily use two or more sweeps from one other profile with matching
meter, target, camera and capture settings. It never copies that player's timing
correction. If those sweeps fail to produce a forecast, complete rises measured
locally can replace them for the session. A live forecast
requires matching meter movement. Backup timing is kept only for the current session.

The meter forecast fits one fill curve to the latest frames. Uncertainty includes
image resolution, fit error and forecast horizon. It may withhold an early
forecast when the evidence cannot support the configured timing budget.

After five finished rises, the add-on also knows the usual fill speed for the
selected profile, setup and meter. It combines that speed with the current
rise, which needs fewer frames for the same accuracy. This matters most in
modes with a long delay, where the release has to be decided early. The weight
follows how closely recent speeds agree. A rise that clearly runs at another
speed uses only its own measurement. Shots with the left trigger held neither
teach nor use the speed. It is kept across restarts in `MeterTiming`.

The first shot uses Studio’s saved correction. During a session the add-on keeps
separate timing evidence for rhythm shots with **Distance** and **Coverage** banners
and for recognized rhythm grades with neither heading.
A pending grade survives the time between possessions. A change of session,
configuration, layout or measured stream compensation can reset the count.
Once the selected count is reached, every further eligible miss in that
direction can adjust the next shot. Cancelled attempts, unverified controller
timing and unstable streams cannot change the correction. Each stroke still
needs enough time to complete the configured motion before its deadline.

When a gray meter blends into the court, the detector checks for a bright rim
and shadow along both curved edges. It waits for rising fill on the same meter
before using the opening frame to estimate timing. A gray tip cannot recalibrate
the next green meter. In tap mode,
two confirmed readings past the target end an unscheduled hold.

Enable the Xbox statistics overlay in the captured window. Studio reads labelled
ping/latency, jitter, decode time and FPS in the background with Windows OCR. Adjust
its normalized crop under **Advanced settings** if necessary. Missing or unstable
readings pause automatic tuning; they never become zero delay or replace calibrated
video/input compensation. A documented API for an external app to query the native
Xbox PC app's stream telemetry was not found. Automatic timing learning uses
the configured count of reliable results in the same context. Use separate saved
profiles for different contexts. Tempo changes require practice revalidation.


### Rhythm shot controls

Choose **Shooting input → Rhythm** and then **Shot trigger**. A face button, bumper, trigger, D-pad direction, stick click, Menu, View, Elite paddle or stick direction can start the automatic downstroke and upstroke. The manual right-stick hold is also available. A left-stick direction assigned as the trigger still steers the player. Existing lower right paddle and manual-stick profiles keep their bindings.

New attempt records and graded feedback include the physical and composed left-stick values from the trigger press. Graded feedback also includes the elapsed time to the submitted upstroke start when available. The training clip’s shot category is a user-supplied label.

## Historical meter assistance notes for 1.2.12 and earlier

For current auto-tuning behavior, see [Direct meter timing](#direct-meter-timing).

Version 1.2.12 records the game's feedback heading separately from its grades.
An explicitly reported **RHYTHM — EXCELLENT** result counts toward the three-shot
calibration requirement even when the game shows no separate Tempo grade. Its
tempo stays `none`; no Excellent tempo is manufactured. **TIMING — EXCELLENT**
alone never confirms a rhythm shot. When a separate tempo grade is shown, it
must be Excellent to count. Existing separate timing/tempo results remain valid.
Receipt, setup, capture-size and explicit-confirmation checks still apply.

A controlled replay of a captured manual right-stick motion through the virtual
controller produced RHYTHM — EXCELLENT with no physical input detected. A separate
830 ms down hold and 56 ms generated ramp produced TIMING — LATE. The replay
establishes that the virtual path can deliver a recognized rhythm shot; it does
not establish Live detector timing accuracy or resolve competing physical input
during an assisted shot. This release fixes feedback acceptance, not that remaining
Live timing investigation.

Version 1.2.11 restores the Model Training recording/review workspace regardless
of the selected Live assistance method. Opening training never changes timing or
enables output. Live meter assistance also handles a missing settings snapshot
without repeatedly rendering, then adopts settings when they arrive. The full
seven-file UI suite covers both assistance methods, recording, clip review,
profile/label drafts, plugin selection, calibration and feedback compatibility.

Version 1.2.10 restores feedback-driven practice calibration. **Save result** first
stores the completed action against its original settings, then applies the next
trial's settings and restarts the preview with assistance off. Late/Early moves
the timing correction by 8 ms, Slightly late/early by 4 ms. Fast/Slow changes
stroke duration by 4 ms, Slightly fast/slow by 2 ms. Excellent leaves that setting
unchanged; No tempo shown never guesses a stroke adjustment. The save notice
shows the actual changes. Start the next practice trial explicitly.

Saved evidence includes the actual correction and stroke duration. When opposite
feedback brackets a value in the same setup, resolution and other timing value,
subsequent steps shrink toward the midpoint instead of overshooting repeatedly.
If applying an adjustment fails, the result stays saved and the next trial is blocked until the
settings are retried or explicitly discarded. Prior results remain attached to
their original setup and cannot count toward a changed calibration. Three matching
Excellent timing/tempo results still require explicit confirmation.

Version 1.2.8 makes **Save result** save feedback without changing timing or
restarting capture. The previous automatic adjustment stacked -80 ms after each
Late/no-tempo result; repeated saves could move the requested stroke start before
the first usable forecast. Timing edits remain explicit in Advanced settings.
Saved results and their original configuration keys are retained. Start each
practice trial explicitly after saving. This change does not establish the cause
of missing in-game tempo feedback or measure end-to-end capture/output latency.

Version 1.2.7 fixes the practice recording flow. A calibration trial pauses after
one completed action, which previously left subsequent recordings with live
detector forecasts but automatic reversal off. The page now always shows the
actual On/Off state and explains the pause. **Record assisted trial** starts the
diagnostic recorder before enabling assistance for one shot. If a previous result is
unsaved, **Skip result and record next trial** explicitly skips that feedback;
saved calibration results are kept. A recording or assistance failure keeps the
pending feedback available and attempts cleanup. **Record diagnostics** remains
an observation recording using the current assistance state. Accepted assistance
can use **Record assisted shots** and stays on until paused. This update preserves
the detector, timing policy and calibration keys from 1.2.6.

Version 1.2.6 fixes detector/scheduler failures reproduced from the user's retained
1440p diagnostic footage. Green Excellent feedback could match a curved poster
edge and be acquired as a meter; acquisition now requires a flat neutral ribbon
interior across the fitted curve. Nearby cap fragments are grouped using cap size,
scale and overlapping ribbon geometry, while separate meters remain ambiguous.
When compression fragments the target cap, the detector also tests the previous
full ribbon shape against the current pixels instead of shrinking its height
from the smaller cap fragment alone.

Fill is normalized over the actual scanned, fillable span below the colored cap.
Previously the scan stopped near 90% of the fitted shape but the timing target was
100%, producing a false late stall. The host now applies the configured maximum
frame age at stroke start as it does during the stroke; it no longer has an
undocumented 25 ms cutoff. No target-time shortcut, repeated image or saved
forecast is used to bypass freshness or tracking failures.

Device-free replay of all 405 retained images in the full-hold diagnostic produced
three completed native action receipts. The same replay retains missing images
as gaps and sends no controller output. The assisted recording's feedback-box false
matches were rejected. These are regression results, not measured Xbox timing or
an Excellent-shot rate. The changed fill scale requires matching practice results;
saved clips and prior calibration receipts are preserved.

Version 1.2.5 anchors hold qualification and acquisition timeouts to the host's
physical input transition, including presses between video frames. One short
missing detection retains the meter identity for at most 70 ms and clears the fit
history. A lost or uncertain match, broken cadence and
loss of tracking after a forecast cancel the attempt until neutral or a verified
new physical press. Assistance requires the host's actual hold timestamp.

Saved timing forecasts are never replayed as fresh observations. Only after the
host has actually crossed the stroke's timing anchor may expected meter
disappearance or cap saturation request completion of that same stroke. This is
reported explicitly without a new target estimate; it cannot start or move a
stroke deadline. Ambiguity and identity/progression failures still cancel, even
after the anchor. The scheduler separately validates phase and frame freshness.
Runtime contract 3 requires the matching host; the policy change requires fresh
practice calibration. Existing receipts remain saved.

**Record assisted trial** saves up to 15 seconds and enables the practice shot in
one action. **Record diagnostics** saves alongside the current preview without
changing assistance; when automatic reversal is off it records observations only.
Stop after the failed attempt or let it finish automatically. **Open diagnostic
folder** reveals `diagnostic.json`, the original native-resolution BGRA frames
(individually gzip-compressed), and `review.html`. Open the viewer and choose that
folder to scrub through the images, fill graph, measured velocity, forecast,
uncertainty, frame intervals, controller states and output decisions offline.
Recordings live under the application's `Diagnostics/VisionRecordings` folder.
No training setup, model, calibration receipt or successful reversal is required.

The recorder retains detection details for each processed frame even when its
three-image queue is full. Image skips, copy/queue/write times and capture-pipeline
counters are explicit. Recording adds local overhead; compare cadence with an
unrecorded attempt. The compressed-image limit is 1 GiB plus at most one final
image. Stopping preview finalizes recording. Controller readings accompany video
frames; they do not establish Xbox input receipt or render-to-capture latency.
Rejected fill-velocity readings now retain their measured value in diagnostics.

Choose **Shot meter · direct detection** in Live Gameplay. Model Training opens
the recording, clip-review and offline training workspace.
Select a meter-on shot profile and enable the **Curved** meter in the game.
The CPU detector acquires the colored target cap and curved ribbon across the
gameplay viewport, follows a moving ROI, and measures the bottom-connected white
interior fill. The protruding Pro Stick tick is not used as an animation clock.
Resolution changes scale pixel geometry automatically; no player, gamertag,
pose, court polygon, model file or training dataset is required for this mode.
Other meter styles are not claimed to work with this detector.

Version 1.2.3 fixes fill continuity at higher capture resolutions. The previous
fixed-pixel gap tolerance could split a rising fill after a small compression
break; a real-shot fixture with a two-row dark gap reproduced 76% fill being read
as 47% at 1440p.
The tolerance now scales with capture height. The same fixture retains 76%,
while larger separated bright regions remain disconnected. Geometry score also
remains visible while the predictor is still measuring velocity. Existing
calibration receipts remain saved, but the changed detector policy requires
fresh matching calibration. This is offline regression evidence; live reversal
and game timing still require practice validation.

Physical input passes through immediately. A configurable hold qualifies
acquisition; it is a heuristic, not a guarantee that a movement is a shot.
Acquisition expires when the shot meter stays hidden. Uncertain matches, location jumps,
backward progression and broken cadence invalidate the attempt. Rolling
past/present-only fits report velocity, forecast and uncertainty. Noisy fits
withhold updates; they cannot refresh the host's valid-forecast deadline.

With direct Xbox Remote Play, the Xbox player shows the only live picture.
Use **Show detection boxes** next to the six dots in the player to see capture
regions while detection runs. The shot panel and detection results use the full
width in Studio. Window capture still provides its own preview.

Connect your controller and turn on **Auto-assistance**. Keep playing normally.
The add-on reads feedback from each shot and keeps assistance on between shots.
If it misses a result, it keeps the current timing and continues automatically.
Switching, editing or duplicating a shot profile restarts detection. **Auto-assistance**
turns itself back on afterwards if it was on, and stays off if you paused it.

Turn off **Auto-assistance** to pause. **Start detection** by itself observes the meter
without activating controller output. Opening the page does not start assistance.

Existing settings, including profiles that previously showed a trial counter,
work without confirmation or a game build number. See **Shot feedback log** for
the recorded feedback. Use **Auto-tune shot timing** under **Meter assistance**
to control automatic adjustments.

**Advanced settings** holds game build, latency estimates, timing correction,
stroke duration, timing-anchor fraction, curve, up hold and detector tuning. Apply
valid changes to pause assistance and resume the preview; controller output stays
connected. A negative correction sends earlier, a positive correction later.
For tempo, test stroke durations empirically against the game's Fast/Slow feedback;
the game-specific recognition threshold has not been independently measured.

The timing anchor refers to axis travel, **not** the end of the whole ramp. At a
linear 0.5 anchor, an 80 ms down-to-up stroke starts 40 ms before neutral crossing.
Smooth curves invert the curve when computing that lead. Absolute QPC deadlines
drive the host's existing sole output writer at 2 ms scheduled intervals; this
requests cadence and does not guarantee Windows or Xbox delivery at that cadence.
The ramp is committed at start, not repeatedly warped after motion begins.

Receipts bind a grade to its local controller action. The tuner ignores
duplicate grades and shots started before the last change to the switch.
After changing the profile, camera, meter, controls or capture source, check
the displayed correction for that setup.

The under-foot indicator can later provide an optional spatial/movement hint.
Three screen-space deltas mix camera and player motion; they do not reliably
classify a fadeaway or determine its tempo. They must not hard-limit meter search
or prevent acquisition near the viewport edges.

The older **Animation model · meter off** workflow remains available separately.
Its optional pose/OCR weights are still packaged for that workflow and are never
loaded by the direct-meter path. Runtime contract 2 prevents older Studio versions
from loading an implementation requiring the new predictor/action SDK.

This plugin is built as its own .NET assembly and interface module. Studio loads
it from the installed Marketplace package; its game code is not compiled into Studio.

- native/src/ contains Rust code for shot profiles, camera choices, gamertag/pose association,
  moving player/meter regions, floor estimates, fixed feedback and controller tuning.
- ui/: recording, setup, review and feedback controls, using Studio's React instance,
  shared components and theme. The timeline updates during dragging.
- training/: offline evidence conversion, training, evaluation, audits and experiments.
- notices/: upstream capture-model sources, hashes, licenses and limitations.
- tests/: game-specific profile, tracking, workflow and host-integration checks.

Packages include the runtime, interface, workflows and optional pose/OCR capture weights.
No separate model installer is needed. The acquisition models are not a trained
shot-release model. The controller Rhythm Script remains a separate package.

Studio owns source-window selection, folders, device lifecycle, capture, inference
execution and final output scheduling. Existing per-user NBA profiles, fingerprints,
capture settings and recordings remain compatible. Rust handles live Auto-Green processing.
Python runs only for explicit offline jobs. Installing the plugin starts no processing.

Automatic acquisition associates the exact, case-sensitive gamertag with a detected
body/pose. MyCAREER, Street Kings, Open Court Athletics and Starting 5 show the build's
Last Name there instead, so the plugin looks for the profile's **Last Name** in those modes.
That match ignores capitals and spaces, and treats I, l, 1 and | as the same letter. Adding
a Last Name keeps saved timing. The tracker rechecks identity and rejects ambiguity. Player/meter regions move; floor
geometry constrains ground position without masking hands above the sideline.
Feedback is fixed. These proposals still require gameplay review; acquisition pose
is not a shot-type classifier or timing predictor. Retained original scene/input
traces remain the source of truth. Manual calibration is an explicit alternative.

**Name image.** Text recognition finds the name under the player once. Two readings
must agree. The plugin then keeps an image of the white letters and black outline, and
matches only that image in live play and capture setup. One image is redrawn at every
size, so distance and 1080p or 720p need no second reading. A new name, a resolution
well above the one it was read at, or about ten seconds of the bar without a match
starts a new reading. In live play the name selects the player's stamina bar when
several gold shapes look like one, and stands in for the bar when it is hidden. Without
an image the lone stamina bar is used as before. A lost name is not searched for while
a shot is held. Images are stored in `NameImages` beside the shot profiles as letter and
outline marks only, with no picture and no readable name in the file name.

Training requires reviewed independent footage, appropriate meter-on supervision,
a separate meter-off configuration reference, held-out evaluation and physical timing
acceptance. No trained or hardware-accepted NBA release model is claimed by this move.
