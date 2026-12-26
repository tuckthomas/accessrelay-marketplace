# Auto-Green tools

## Before playing

Game settings opens first. Lock game mode keeps the selected venue until a manual change, including changes from the player overlay. With the lock turned off, supported scoreboard detections can switch venues. Dashboard checks the capture source, frames, profile, assignment, controller connections and output state. Start assistance from Shot meter.

Auto-Tune safeguards are optional. Profile lock turns off tuning. Unlocking leaves tuning off until explicitly enabled. Step, session and absolute limits apply to proposed corrections in milliseconds. A correction already outside the selected bounds stays unchanged. Backup correction learning pauses while limits are enabled.

Automatic rollback compares successive windows of ten eligible standing shots from the same run and timing configuration. If the earlier window has eight or more greens and the later window has four or fewer, the target is an actual successful timing and tempo pair from the earlier window, sorted by timing and selected at the middle index. Limits can spread recovery across several eligible attempts. Contested shots, stream interruptions, unreliable feedback and shortened strokes are excluded.

## Calibration

Select a profile and venue, enable assistance, and turn off Auto-Tune. Start a set of 5 to 50 shots on Calibration. Stay on the page while collecting. Matching uses the profile, venue, configuration and start time. The first eligible attempts fill the set. Cancelling abandons the set without changing settings.

The preview converts directional grades to bounded steps. Excellent is zero, slight misses count half and full misses count one. A consistently early set suggests up to 4 ms later release. A consistently fast set suggests up to 2 ms more stroke time. The consistency score multiplies the fraction of ten samples collected (capped at one) by one minus the standard deviation of the signed scores. Each axis needs at least 50%. The score is a heuristic. Missing tempo grades never vote on tempo. Apply calibration stores a starting point scoped to this profile and venue. Previously learned corrections for an identical configuration take precedence.

## Profiles

Use Manage profiles and versions in Shot profile. Exports contain the player setup, bindings, shot parameters and mode calibration. Imports create a new profile. The destination keeps its gamertag, active venue, game display settings, stream region and learned feedback history. Stop capture before copying, importing or restoring. A restored version uses the current profile ID. The player editor uses the host's fingerprint check.

Versions use local Studio web storage and cover observed configurations, with up to 30 versions per profile within a shared size budget. The player control log retains the latest 60 changes including automatic venue switches. Analytics lists recorded timing changes separately. No previous settings are reconstructed from old footage.

## Analytics and review

Analytics uses the most recent 5,000 saved feedback records plus live results. Duplicate receipts and manual reviews do not add attempts. Green rate uses readable, graded shots. An excellent release with a non-excellent reported tempo does not count as green. Historical entries without venue data appear as Unclassified. CSV follows the selected filters.

Enable diagnostic recording before taking shots to retain frame evidence. In Shot review, select matching shot JSON and MP4 files together from one recording. Press timestamps link clips to feedback. The controller anchor is a local output timestamp. It does not measure when the console processed the input.

## Offline regression checks

Diagnostics replays saved per-frame measurements without sending controller input. Select reports and optional matching videos. Label clips as expected shots or negatives, adjust the candidate threshold and correction, then export the comparison. Compare saved run checks clip names and press timestamps. Unlabeled examples count toward neither accuracy nor errors.

For fresh pixel inference, the verification project runs the detector and simulated controller twice against the same recording. From the add-on source directory with .NET 10 and FFmpeg on PATH, supply the recording directory containing diagnostic.json, the exported plan and a separate results directory.

```powershell
dotnet run --project tests/Core -c Release -- --compare-recording $recordingDirectory $exportedPlan $resultsDirectory
```

The command writes current.json and candidate.json with per-frame results, and comparison.json with accepted forecasts by clip. Each pass uses its configured correction and confidence threshold. To compare algorithm revisions, rerun the same plan against the same clips on each revision. The in-app forecast preview screens logged observations. The full detector replay additionally evaluates the compressed pixels and simulated controller deadlines, so the counts may differ.
