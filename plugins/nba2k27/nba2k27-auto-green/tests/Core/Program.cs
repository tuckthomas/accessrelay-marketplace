using AccessRelayStudio.Core;

if (args is ["--native", var package, var clipsDirectory, var destinationFile, ..var opts])
{ NativeGameChecks.Run(package, clipsDirectory, destinationFile, opts); return; }
if (args is ["--check-upgrade", var prior, var current, var fixture])
{ PackageUpgradeVerification.Run(prior, current, fixture); return; }

if (args is ["--game-meter-replay", var game, var chosen, var player, var trace, .. var seconds])
{ GameMeterReplay.Run(game, chosen, player, trace, seconds); return; }
if (args is ["--shot-feedback"]) { ShotFeedbackVerification.Run(); return; }
if (args is ["--history"]) { HistoryChecks.Run(); return; }
// Prints the history schema and the examples for the workspace's contract check.
if (args is ["--history-examples"]) { HistoryChecks.Run(print: true); return; }
if (args is ["--compare-recording", var recording, var plan, var destination])
{ RecordingComparison.Run(recording, plan, destination); return; }
if (args is ["--meter-forecast"]) { MeterForecastChecks.Run(); return; }
if (args is ["--meter-continuity"]) { MeterContinuityChecks.Run(); return; }
if (args is ["--meter-fixtures", var oldMeterSession, var armedMeterDiagnostic, var heldMeterReplay])
{ MeterDetectorFixtureChecks.Run(oldMeterSession, armedMeterDiagnostic, heldMeterReplay); return; }
if (args is ["--meter-diagnostic", var diagnosticDirectory, var diagnosticOutput])
{ MeterDiagnosticChecks.Inspect(diagnosticDirectory, diagnosticOutput); return; }
if (args is ["--meter-diagnostic", var directoryWithRefs, var outputWithRefs, var savedReferences])
{ MeterDiagnosticChecks.Inspect(directoryWithRefs, outputWithRefs, savedReferences); return; }
if (args is ["--meter-diagnostic", var clip, var offsetReport, var refs, var correction])
{ MeterDiagnosticChecks.Inspect(clip, offsetReport, refs, effectiveCorrection: double.Parse(correction, System.Globalization.CultureInfo.InvariantCulture)); return; }

if (args is ["--meter-controller-replay", var fullDiagnostic, var controllerReport])
{ MeterDiagnosticChecks.Inspect(fullDiagnostic, controllerReport, useLoggedSignals: true); return; }
if (args is ["--meter-shot-replay", var inputClips, var replayOutput])
{ MeterDiagnosticChecks.Inspect(inputClips, replayOutput, replayShots: true); return; }
if (args is ["--meter-shot-replay", var shots, var shotReport, var timingCache])
{ MeterDiagnosticChecks.Inspect(shots, shotReport, timingCache, replayShots: true); return; }
if (args is ["--meter-shot-replay", var session, var reportPath, var savedTiming, var previousSession])
{ MeterDiagnosticChecks.Inspect(session, reportPath, savedTiming, replayShots: true, referenceDiagnostic: previousSession); return; }
if (args is ["--meter-observation-replay", var archive, var landmarks, var pixelReport, var observationReport])
{ MeterDiagnosticChecks.Inspect(archive, observationReport, landmarks, pixelReport: pixelReport); return; }
if (args is ["--meter-tracking-replay", var trackClip, var trackRefs, var images, var trackReport, var offset])
{ MeterDiagnosticChecks.Inspect(trackClip, trackReport, trackRefs, pixelReport: images, preferImages: true,
    effectiveCorrection: double.Parse(offset, System.Globalization.CultureInfo.InvariantCulture)); return; }
if (args is ["--meter-prefixes", var observed, var curves, var leadReport])
{ MeterPrefixChecks.Run(observed, curves, leadReport); return; }

if (args is ["--meter-calibration"]) { MeterChecks.Calibration(); return; }

if (args is ["--meter-recorded", var meterDirectory, var meterOutput])
{ MeterChecks.Inspect(meterDirectory, meterOutput); return; }

if (args is ["--meter-recorded-scale", var scaleDirectory, var scaleOutput, var scale])
{ MeterChecks.Inspect(scaleDirectory, scaleOutput, int.Parse(scale)); return; }

if (args is ["--meter-resolution", var resolutionDirectory])
{ MeterChecks.Resolution(resolutionDirectory); return; }

if (args is ["--inspect-acquisition", var bitmap, var observation, var report])
{
    AutomaticIdentityChecks.InspectAcquisition(bitmap, observation, report);
    return;
}

if (args is ["--inspect-calibration", var takeDirectory, var outputPath])
{
    AutomaticIdentityChecks.InspectCalibration(takeDirectory, outputPath);
    return;
}

if (args is ["--capture-anchors"])
{
    NbaCaptureAnchorChecks.Run();
    return;
}

if (args is ["--player-scene"]) { PlayerSceneChecks.Run(); return; }
if (args is ["--name-tracking"]) { NameTrackingChecks.Run(); return; }


if (args is ["--mid-range"]) { MidRangeChecks.Run(); return; }

if (args is ["--court-only"])
{
    AutomaticIdentityChecks.CheckCourt();
    return;
}

if (args is ["--game-plugin"])
{
    GamertagChecks.Run();
TuningPolicyChecks.Run();
Nba2K27ShotProfileVerification.Run();
    Console.WriteLine("SUCCESS Game plugin profile contracts and saved-profile compatibility.");
    return;
}

GamertagChecks.Run();
TuningPolicyChecks.Run();
Nba2K27ShotProfileVerification.Run();
FeedbackChecks.Run();
ShotFeedbackVerification.Run();
MeterChecks.Calibration();
MeterContinuityChecks.Run();
MeterForecastChecks.Run();
PlayerSceneChecks.Run();
NameTrackingChecks.Run();
MidRangeChecks.Run();
HistoryChecks.Run();
Console.WriteLine("SUCCESS NBA profile compatibility and controller feedback checks.");
