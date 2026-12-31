using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal interface IMeterReplayPose
{
    VisionPoseSample? Take(VisionSignalContext shot, long ticks);
    void Offer(byte[] pixels, int width, int height, long ticks, VisionSignalContext shot, VisionPoseRequest? request);
}

// Clip windows can overlap, so a frame's active press need not belong to the
// video currently being decoded. Match by poll timestamp across the recording.
internal sealed class RecordedMovement(string directory, JsonElement manifest)
{
    private readonly Dictionary<long, int> _clips = manifest.TryGetProperty("clips", out var clips)
        ? clips.EnumerateArray().ToDictionary(c => c.GetProperty("pressTicks").GetInt64(), c => c.GetProperty("number").GetInt32())
        : [];
    private readonly Dictionary<long, VisionMovementSample[]?> _history = [];

    internal void Load(long press, JsonElement report)
    {
        _history[press] = report.TryGetProperty("trigger", out var trigger) && trigger.ValueKind == JsonValueKind.Object &&
            trigger.TryGetProperty("timestamp", out var timestamp) && timestamp.GetInt64() == press &&
            trigger.TryGetProperty("movementHistory", out var polls) && polls.ValueKind == JsonValueKind.Array &&
            polls.GetArrayLength() is > 0 and <= 1024 && polls[polls.GetArrayLength() - 1].GetProperty("timestamp").GetInt64() == press
                ? polls.Deserialize<VisionMovementSample[]>(NbaMeterSettings.Json) : null;
    }

    internal VisionTriggerSample? Restore(VisionTriggerSample? sample)
    {
        if (sample is not { } trigger) return null;
        if (!_history.ContainsKey(trigger.Timestamp) && _clips.TryGetValue(trigger.Timestamp, out int n))
        {
            using var report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, $"shot-{n:D5}.json")));
            Load(trigger.Timestamp, report.RootElement);
        }
        // Older clips have no poll history. Never substitute the interpolated replay polls.
        return trigger with { MovementHistory = _history.GetValueOrDefault(trigger.Timestamp) };
    }
}

internal static class MeterDiagnosticChecks
{
    internal static void Inspect(string directory, string output, string? referenceFile = null, bool useLoggedSignals = false,
        string? pixelReport = null, double? effectiveCorrection = null, bool preferImages = false, bool replayShots = false,
        string? referenceDiagnostic = null, IMeterReplayPose? poses = null, double? minimumConfidence = null, IVisionLivePredictor? implementation = null,
        bool recordedStream = false,
        Func<string, long, int, int, VisionColorRules, IVisionClassifiedFrame>? gpu = null, bool classifiedCpu = false)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "diagnostic.json")));
        var root = document.RootElement; var context = root.GetProperty("context");
        var profile = context.GetProperty("selection").GetProperty("profile").Deserialize<Nba2K27ShotProfile>(NbaMeterSettings.Json)!;
        var settings = context.GetProperty("settings").Deserialize<VisionSettings>(NbaMeterSettings.Json)!;
        if (minimumConfidence.HasValue)
        {
            settings = settings with { MinimumConfidence = minimumConfidence.Value };
            settings.Validate();
        }
        var config = NbaMeterSettings.Read(settings);
        if (referenceFile is not null)
        {
            using var cache = JsonDocument.Parse(File.ReadAllBytes(referenceFile));
            string key = config.TuningContextKey(profile, settings);
            var rootRef = cache.RootElement;
            string? referenceKey = rootRef.GetProperty("contextKey").GetString();
            if (referenceKey != key && !(replayShots && referenceDiagnostic is not null &&
                MeterShotReplay.SameCurveCalibration(referenceDiagnostic, key, referenceKey, root.GetProperty("createdAtUtc").GetDateTimeOffset())))
                throw new InvalidDataException("Sweep references belong to another capture or calibration.");
            string dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, Path.GetFileName(output) + ".references");
            profile = profile with { MeterTimingDirectory = dir };
            var sweeps = rootRef.GetProperty("references").Deserialize<NbaMeterSweep[]>(NbaMeterSettings.Json)!;
            if (!sweeps.All(NbaMeterSweep.IsValid) || sweeps.Length is < 2 or > 5) throw new InvalidDataException("Invalid sweep references.");
            var rails = rootRef.TryGetProperty("rails", out var savedRails) ? savedRails.Deserialize<NbaMeterRails?>(NbaMeterSettings.Json) : null;
            new NbaMeterTimingStore(dir, profile.Id, key).Save(rootRef.GetProperty("width").GetInt32(),
                rootRef.GetProperty("height").GetInt32(), sweeps, rails);
        }
        var detector = NbaMeterDetectorFactory.Create(config);
        using var pixelData = pixelReport is null or "-" ? null : JsonDocument.Parse(File.ReadAllBytes(pixelReport));
        var observations = pixelReport is null ? null : new RecordedMeterGeometry(pixelData?.RootElement.GetProperty("rows") ?? default, preferImages);
        using var predictor = implementation ?? new NbaMeterPredictor(profile, config, settings, observations);
        // A clip starts a few hundred milliseconds before its trigger. It cannot
        // reconstruct Studio's continuous 20-sample baseline from two RTT readings.
        // Reuse the assessment at each frame, never the outcome of the shot.
        StreamTelemetryAssessment? captured = null;
        long capturedAt = 0;
        var arbiter = recordedStream
            ? new ControllerOutputArbiter(Stopwatch.Frequency, null, at => at >= capturedAt ? captured : null)
            : new ControllerOutputArbiter(Stopwatch.Frequency);
        if (replayShots) effectiveCorrection ??= settings.FeedbackCorrection(predictor.Action.ConfigurationKey, true);
        uint triggerMask = Enum.TryParse<ControlId>(config.Trigger, true, out var ctrl) ? (uint)ctrl : (uint)ControlId.LargeRight;
        arbiter.Configure(effectiveCorrection.HasValue ? settings with { CorrectionMs = effectiveCorrection.Value } : settings,
            predictor.Action with { TriggerControlsMask = triggerMask });
        arbiter.BeginSession();
        var movement = new RecordedMovement(directory, root);
        var shots = replayShots ? new MeterShotReplay(directory, root, profile.MeterEvidence, config.TargetProgress, movement) : null;
        using var trace = implementation is null ? null : new StreamWriter(output + ".frames.csv");
        trace?.WriteLine("sequence,ticks,token,acquired,progress,samples,uncertaintyMs,targetMs,allocatedBytes,processingMs,streamUncertaintyMs,message");
        long allocated = 0;
        var rows = new List<object>(); byte[] pixels = []; long timeline = 0, measuredToken = 0, detectedToken = 0; ControllerState previous = default;
        PaddleButtons previousPaddles = PaddleButtons.None;
        bool previousVirtual = false;
        foreach (var (frame, video, decoded) in DiagnosticFrames.Read(directory, root, gpu == null && !useLoggedSignals && observations is null))
        {
            long seq = frame.GetProperty("sequence").GetInt64(), ticks = frame.GetProperty("captureTicks").GetInt64();
            var original = frame.GetProperty("physicalContext").Deserialize<VisionSignalContext>(NbaMeterSettings.Json);
            var physical = original.Physical ?? default;
            long now = Math.Max(frame.GetProperty("completedTicks").GetInt64(), Math.Max(ticks, original.InputTimestamp));
            shots?.Advance(ticks, arbiter);
            if (frame.TryGetProperty("streamTelemetry", out var health) && health.ValueKind == JsonValueKind.Object &&
                health.TryGetProperty("direct", out var direct) && direct.ValueKind == JsonValueKind.Object)
                arbiter.ObserveStreamTelemetry(direct.Deserialize<DirectStreamMetrics>(NbaMeterSettings.Json)!);
            if (recordedStream)
            {
                capturedAt = now;
                captured = health.ValueKind == JsonValueKind.Object
                    ? health.Deserialize<StreamTelemetryAssessment>(NbaMeterSettings.Json) : null;
            }
            if (timeline == 0)
            {
                timeline = now; arbiter.Sample(default, default, true, true, false, timeline);
                if (!arbiter.SetArmed(true)) throw new InvalidOperationException(arbiter.Status.Message);
            }
            long step = Math.Max(1, Stopwatch.Frequency / 500);
            while (timeline + step < now)
            {
                if (replayShots && arbiter.DeadlineTimestamp is { } due && due > timeline && due < timeline + step &&
                    arbiter.TryAdvanceDeadline(due)) arbiter.RecordOutputSubmitted(arbiter.Output, due);
                timeline += step;
                bool newHold = original.HoldStartedTimestamp > 0 && timeline >= original.HoldStartedTimestamp;
                var polled = newHold ? physical : previous;
                arbiter.Sample(polled, polled, true, true, false, timeline, newHold ? original.HoldStartedTimestamp : timeline,
                    newHold ? original.HeldPaddles : previousPaddles,
                    virtualTriggerHeld: newHold ? original.VirtualTriggerHeld : previousVirtual);
                arbiter.RecordOutputSubmitted(arbiter.Output, timeline);
            }
            if (replayShots && arbiter.DeadlineTimestamp is { } final && final > timeline && final < now &&
                arbiter.TryAdvanceDeadline(final)) arbiter.RecordOutputSubmitted(arbiter.Output, final);
            timeline = now; arbiter.Sample(physical, physical, true, true, false, now,
                original.HoldStartedTimestamp > 0 ? original.HoldStartedTimestamp : original.InputTimestamp, original.HeldPaddles,
                virtualTriggerHeld: original.VirtualTriggerHeld);
            previousVirtual = original.VirtualTriggerHeld;
            arbiter.RecordOutputSubmitted(arbiter.Output, now);
            previous = physical; previousPaddles = original.HeldPaddles;
            var before = arbiter.Status;
            VisionSignalObservation? signal;
            NbaMeterDetector.Measurement? found = null;
            double detectorMs = 0;
            double? green = null;
            string? filename = null;
            bool submit;
            if (useLoggedSignals)
            {
                signal = frame.GetProperty("signal").Deserialize<VisionSignalObservation>(NbaMeterSettings.Json);
                submit = frame.GetProperty("predictionSubmitted").GetBoolean();
            }
            else
            {
                // All input polls are replayed. A missing image contributes no new pixel inference.
                int w = frame.GetProperty("width").GetInt32(), h = frame.GetProperty("height").GetInt32(), stride = frame.GetProperty("stride").GetInt32();
                int size = checked(stride * h);
                if (decoded is not null) pixels = decoded;
                else if (gpu == null && pixels.Length != size) pixels = new byte[size];
                if (observations is not null)
                {
                    observations.Read(frame, seq, w, h);
                    found = observations.Current;
                    if (preferImages && pixelReport != "-" && !observations.HasObservation &&
                        measuredToken != 0 && before.ShotToken == measuredToken) continue;
                    if (found is { MeasuredFill: true }) measuredToken = before.ShotToken;
                }
                else
                {
                    if (gpu != null && video == null) continue;
                    if (decoded is not null || gpu != null) filename = video;
                    else
                    {
                        if (!frame.TryGetProperty("file", out var image) || image.ValueKind != JsonValueKind.String) continue;
                        filename = image.GetString()!;
                        using var gzip = new GZipStream(File.OpenRead(Path.Combine(directory, filename)), CompressionMode.Decompress);
                        gzip.ReadExactly(pixels);
                    }
                    if (!replayShots)
                    {
                        // Keep the independent frame audit aligned with the live
                        // detector even when consecutive clips overlap.
                        if (original.ShotToken > 0 && original.ShotToken != detectedToken)
                        {
                            detector.Reset();
                            detectedToken = original.ShotToken;
                        }
                        long began = Stopwatch.GetTimestamp();
                        found = detector.Detect(pixels, w, h, stride, ticks); detectorMs = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                        if (found is { MeasuredFill: true } measured && detector is NbaMeterDetector curve)
                            green = curve.OpeningGreen(pixels, w, h, stride, measured);
                    }
                }
                var simulated = original with { Armed = true, SessionGeneration = before.SessionGeneration, ShotToken = before.ShotToken,
                    TriggerSample = movement.Restore(original.TriggerSample ?? arbiter.TriggerSample),
                    ShotStartedTimestamp = before.ShotStartedTimestamp, StrokeAnchorTimestamp = arbiter.StrokeAnchorTimestamp,
                    AssignedTriggerMask = triggerMask,
                    StreamUncertaintyMs = before.ShotToken > 0 && implementation != null
                        ? arbiter.StreamTelemetry(now).AdditionalUncertaintyMs : 0,
                    MinimumStrokeLeadMs = arbiter.MinimumStrokeLeadMs + Math.Max(0,
                        Stopwatch.GetElapsedTime(ticks, now).TotalMilliseconds - frame.GetProperty("processingMs").GetDouble()) };
                if (poses is not null) simulated = simulated with { Pose = poses.Take(simulated, ticks) };
                long generation = frame.GetProperty("sourceGeneration").GetInt64();
                IVisionClassifiedFrame? surface = gpu != null
                    ? gpu(video!, ticks, w, h, ((IVisionClassifiedPredictor)predictor).ColorRules)
                    : classifiedCpu ? new ClassifiedMeterFrame(pixels, w, h, config) : null;
                var mark = GC.GetAllocatedBytesForCurrentThread();
                signal = surface == null
                    ? predictor.Observe(pixels, w, h, stride, seq, generation, ticks, simulated)
                    : ((IVisionClassifiedPredictor)predictor).ObserveClassified(surface, w, h, seq, generation, ticks, simulated);
                if (implementation != null && surface is ClassifiedMeterFrame { Reads: > 0 })
                    throw new InvalidOperationException("Native predictor used a managed pixel callback.");
                long bytes = GC.GetAllocatedBytesForCurrentThread() - mark;
                allocated += bytes;
                if (trace != null)
                {
                    var message = signal.Message.Replace(',', ' ').ReplaceLineEndings(" ");
                    trace.WriteLine(FormattableString.Invariant($"{seq},{ticks},{before.ShotToken},{signal.Acquired},{signal.Progress},{signal.Samples},{signal.UncertaintyMs},{signal.TimeToTargetMs},{bytes},{signal.ProcessingMs},{simulated.StreamUncertaintyMs},{message}"));
                }
                poses?.Offer(pixels, w, h, ticks, simulated, signal.HasDecision ? null : (predictor as IVisionPosePredictor)?.PoseRequest);
                submit = signal.HasDecision;
            }
            bool accepted = false;
            if (signal?.ForecastLimit is { } limit) arbiter.NoteForecastLimit(before.SessionGeneration, before.ShotToken, limit);
            if (before.ShotToken != 0 && signal is not null && submit)
                accepted = arbiter.Submit(new(before.SessionGeneration, before.ShotToken, seq, ticks, now, signal.TimeToTargetMs ?? 0,
                    signal.Confidence, signal.UncertaintyMs, signal.Acquired && !signal.InvalidateAttempt)
                    { BackupAnchorTimestamp = signal.BackupAnchorTimestamp, WithdrawPendingForecast = signal.WithdrawPendingForecast, ContinueCommittedAction = signal.ContinueCommittedAction && !signal.InvalidateAttempt,
                        StrokeDurationMs = signal.StrokeDurationMs,
                        TrackingFailure = signal.InvalidateAttempt ? signal.Message : null }, now);
            if (accepted && arbiter.StrokeStartDue(now) && arbiter.TryAdvanceDeadline(now)) arbiter.RecordOutputSubmitted(arbiter.Output, now);
            if (shots is not null)
            {
                shots.Record(now, arbiter, before.ShotStartedTimestamp, signal, accepted);
                continue;
            }
            rows.Add(new { seq, ticks, found, measuredFill = found?.MeasuredFill, leadingEdge = found?.FillTopFromCap,
                rim = found?.Geometry?.Rim, foot = found?.Geometry?.Foot, span = found?.Geometry?.Span,
                railWidth = found?.Geometry?.Width, fillY = found?.Geometry?.LeadingEdge,
                green,
                rail = detector.HasRailIdentity, ambiguous = detector.Ambiguous, detectorMs, signal, accepted,
                state = arbiter.Status, rightY = arbiter.Output.RightY, receipt = arbiter.LastAction, attempt = arbiter.LastAttempt, file = filename });
        }
        if (trace != null) Console.WriteLine($"Managed predictor call allocations including host adapter: {allocated} bytes.");
        if (shots is not null) { shots.Save(output); return; }
        File.WriteAllText(output, JsonSerializer.Serialize(new { scope = preferImages ? "Retained image measurements, supplemented only by observed geometry on frames without pixels. No controller is connected." : observations is not null ? "Predictor and controller replay of logged fill and position. Retained rail geometry supplements the log. For a missing image, the rail is estimated from its bounds and the last measured cap thickness." : useLoggedSignals ? "Controller-only replay of all recorded predictor submissions. Output is simulated." : "Device-free replay of retained diagnostic images with recorded physical input. Missing images stay missing. Output is simulated, never sent to Xbox.", rows },
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        Console.WriteLine($"SUCCESS Replayed {rows.Count} {(useLoggedSignals || observations is not null ? "logged observations" : "retained images")} without controller output: {output}");
    }
}
