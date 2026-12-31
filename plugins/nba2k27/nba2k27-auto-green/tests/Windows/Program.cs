using AccessRelayStudio.Vision;

if (args is ["--native-gpu", var nativePack, var recordingDirectory, var nativeReport, ..var replayOptions])
{
    using var reader = new NativeGpuReplay(recordingDirectory, replayOptions.Contains("--baseline"));
    NativeGameChecks.Run(nativePack, recordingDirectory, nativeReport, replayOptions, reader.Read);
    reader.Check();
    return;
}

if (args is ["--pose-meter-replay", var root, var captureModels, var clips, var timing, var output, var backend])
{ PoseMeterReplay.Run(root, captureModels, clips, timing, output, backend); return; }

if (args is ["--pose-worker-check", var host, var modelDirectory, var engine])
{ PoseMeterReplay.CheckWorker(host, modelDirectory, engine); return; }

if (args is ["--player-scene-replay", var sceneHost, var sceneModels, var sceneClip, var sceneReport, var sceneEngine, var sceneRate])
{ PlayerSceneReplay.Run(sceneHost, sceneModels, sceneClip, sceneReport, sceneEngine, sceneRate); return; }

if (args is ["--autopilot-read", var textHost, var textModels, var textClip, var textOutput, var textFrom, var textLength, var textRate])
{ AutopilotReplay.ReadClip(textHost, textModels, textClip, textOutput, textFrom, textLength, textRate); return; }

if (args is ["--autopilot-replay", var savedText, var savedScans, var autopilotReport])
{ AutopilotReplay.Decide(savedText, savedScans, autopilotReport); return; }

if (args is ["--shot-feedback-replay", var library, var recording, var feedbackReport])
{ ShotFeedbackReplayChecks.Run(library, recording, feedbackReport); return; }

if (args is ["--meter-color-replay", var replay, var models, var replayRuntime, var report])
{
    MeterColorReplay.Run(replay, models, replayRuntime, report);
    return;
}

if (args is ["--prepare-recorded-scene", var sceneRuntime, var sceneAssets, var sceneDirectory])
{
    AutomaticCaptureModelChecks.PrepareScene(sceneRuntime, sceneAssets, sceneDirectory);
    return;
}

if (args is ["--trace-recorded-scene", var traceRuntime, var traceAssets, var traceDirectory, var traceOutput])
{
    AutomaticCaptureModelChecks.TraceScene(traceRuntime, traceAssets, traceDirectory, traceOutput);
    return;
}

if (args is ["--pose-suppression-only"])
{
    AutomaticCaptureModelChecks.CheckPoseSuppression();
    return;
}

if (args is ["--acquisition-worker", var acquisitionEvidence])
{
    TrainingPluginChecks.CheckAcquisitionWorker(acquisitionEvidence);
    return;
}

if (args is ["--automatic-gameplay-frame", var gameRuntime, var gameAssets, var gameImage, var gameOutput])
{
    AutomaticCaptureModelChecks.ProbeFrame(gameRuntime, gameAssets, gameImage, gameOutput);
    return;
}

if (args is ["--automatic-capture-models", var runtimeRoot, var assets, var fixtureDirectory, var provider])
{
    AutomaticCaptureModelChecks.Run(runtimeRoot, assets, fixtureDirectory, provider);
    return;
}

if (args is ["--training-plugin-only", var trainingEvidence])
{
    TrainingPluginChecks.Run(trainingEvidence);
    return;
}

if (args is ["--datasets"]) { DatasetChecks.Run(); return; }
throw new ArgumentException("Choose a plugin verification case; these checks do not operate automatically on live gameplay.");
