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
dotnet run --project plugins/nba2k27/tests/Windows/PluginWindowsVerification.csproj -c Release -- --shot-feedback-replay $installedPacks $recording $ocrReport
```

## Reading a rhythm shot in 2.1.26

`timing` keeps the grade read from 2K. `effectiveTiming` shows the timing evidence
used for adjustment. For an Excellent grade, check `meterFinish` for a top finish,
a short stop or a reversal. An unresolved finish supplies no correction.
`closestToTopPx` and `stoppedFromTopPx` are distances along the meter from its tip.
`meterCapWidthPx` gives their scale. Missing measurements stay empty.

`usedTimingBackup` marks a completed stroke that used a verified previous
finish. The flag stays false if a live forecast replaced that timing in time.
`usedCaptureGapTiming` marks a stroke whose timing was protected during a video
gap, including a previously scheduled stroke. These attempts cannot train timing
or replace the last verified reference. Distance and Coverage results require
separate runs of matching evidence.
