using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// Replay the inputs and images, restoring only the original session's past feedback.
// A changed output cannot change the pixels or the game grade in an existing video.
internal sealed class MeterShotReplay
{
    private sealed class Shot(int number, long press, VisionActionReceipt? original)
    {
        public int Number { get; } = number;
        public long Press { get; } = press;
        public double? OriginalStartMs => original is { } a ? Ms(a.StartedTimestamp) : null;
        public bool? OriginalBackup => original?.UsedTimingBackup;
        public int MeasuredFrames { get; set; }
        public int MissingAfterLock { get; set; }
        public string? LastSignal { get; set; }
        public double? FirstForecastMs { get; set; }
        public double? FirstAcquiredMs { get; set; }
        public double? OpeningProgress { get; set; }
        public double? LastProgress { get; set; }
        public double? StartMs { get; set; }
        public bool? Backup { get; set; }
        public string? ForecastGroup { get; set; }
        public NbaGather? GatherPose { get; set; }
        public string? PoseGroup { get; set; }
        public string? CalibrationGroup { get; set; }
        public NbaMovement? Movement { get; set; }
        public double? AnchorLatenessMs { get; set; }
        public double? GroupOffsetMs { get; set; }
        public double? GreenRatio { get; set; }
        public double[]? GreenRatioSamples { get; set; }
        public string? Cancellation { get; set; }
        public string? ObservedFinish { get; set; }
        public double? ObservedGapPx { get; set; }
        public double? ClosestPx { get; set; }
        public double? FillRetreatPx { get; set; }
        public NbaFillTrajectory? FillTrajectory { get; set; }
        public int PeakSplitRows { get; set; }
        public int SettledSolidRows { get; set; }
        public bool CapRetreat { get; set; }
        public int? WhiteLineSamples { get; set; }
        public double? FirstWhiteLinePx { get; set; }
        public double? LastWhiteLinePx { get; set; }
        public double? ClosestWhiteLinePx { get; set; }
        public double? WhiteLineClosestMs { get; set; }
        public double Ms(long t) => Stopwatch.GetElapsedTime(Press, t).TotalMilliseconds;
    }

    private readonly Dictionary<long, Shot> _shots = [];
    private readonly Queue<(long Time, VisionActionReceipt Receipt, double Correction, NbaMeterFinish? Finish)> _history = new();
    private readonly NbaMeterEvidence _evidence;
    private int _frames;

    // Only for offline comparison across the legacy Curve naming change. Require
    // both the old calibration record and identical settings under the current key.
    internal static bool SameCurveCalibration(string priorRecording, string key, string? priorKey, DateTimeOffset before)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(priorRecording, "diagnostic.json")));
        var context = doc.RootElement.GetProperty("context");
        var prior = context.GetProperty("selection").GetProperty("profile").Deserialize<Nba2K27ShotProfile>(NbaMeterSettings.Json)!;
        var settings = context.GetProperty("settings").Deserialize<VisionSettings>(NbaMeterSettings.Json)!;
        var config = NbaMeterSettings.Read(settings);
        return doc.RootElement.GetProperty("createdAtUtc").GetDateTimeOffset() < before &&
            settings.PluginAssistance is { } raw && raw.TryGetProperty("style", out var style) && style.GetString() == "curved" &&
            config.ShotMeterGraphic == "Curve" && config.TuningContextKey(prior, settings) == key &&
            priorKey?.Length == 64 && config.Results.Any(r => r.TuningContextKey == priorKey);
    }

    internal MeterShotReplay(string directory, JsonElement manifest, NbaMeterEvidence evidence, double target, RecordedMovement movement)
    {
        _evidence = evidence;
        if (manifest.GetProperty("stopwatchFrequency").GetInt64() != Stopwatch.Frequency)
            throw new InvalidDataException("Recorded and replay clocks must use the same frequency.");
        var settings = manifest.GetProperty("context").GetProperty("settings").Deserialize<VisionSettings>(NbaMeterSettings.Json)!;
        var meter = NbaMeterSettings.Read(settings);
        foreach (var clip in manifest.GetProperty("clips").EnumerateArray().OrderBy(c => c.GetProperty("pressTicks").GetInt64()))
        {
            int n = clip.GetProperty("number").GetInt32();
            long press = clip.GetProperty("pressTicks").GetInt64();
            using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, $"shot-{n:D5}.json")));
            var report = file.RootElement;
            movement.Load(press, report);
            var receipt = report.GetProperty("attempt").Deserialize<VisionActionReceipt>(NbaMeterSettings.Json);
            _shots.Add(press, new(n, press, receipt));
            if (receipt is null || report.GetProperty("feedback") is not { ValueKind: JsonValueKind.Object } feedback) continue;
            NbaMeterFinish? finish = null;
            if (feedback.GetProperty("meterFinish").GetString() == "top" && receipt.EligibleForFeedback &&
                feedback.GetProperty("timing").GetString() == "excellent" && feedback.GetProperty("shotType").GetString() == "rhythm" &&
                feedback.GetProperty("feedbackEligible").GetBoolean() && !feedback.GetProperty("strokeClamped").GetBoolean() &&
                feedback.TryGetProperty("lobbyLatencyBiasMs", out var bias) && bias.GetDouble() == 0 &&
                NbaShotVariation.From(new(receipt, null, 0, 0, null, settings, receipt.CorrectionMs, true, true, null, null),
                    meter, evidence).CleanReference &&
                (!feedback.TryGetProperty("inferredMeterCap", out var gray) || gray.ValueKind == JsonValueKind.False))
            {
                double marker = target * .40, last = 0;
                long prior = 0;
                foreach (var frame in report.GetProperty("frames").EnumerateArray())
                {
                    if (frame.GetProperty("physicalContext").GetProperty("shotToken").GetInt64() != receipt.ShotToken) continue;
                    var signal = frame.GetProperty("signal");
                    if (!signal.GetProperty("acquired").GetBoolean()) continue;
                    double fill = signal.GetProperty("progress").GetDouble();
                    long ticks = frame.GetProperty("captureTicks").GetInt64();
                    if (prior > 0 && last < marker && fill >= marker)
                    {
                        long crossing = prior + (long)Math.Round((ticks - prior) * (marker - last) / (fill - last));
                        // Zero-width, zero-sample placeholders fail VerifiedTop, silently
                        // removing the competing backup deadline from every subsequent shot.
                        finish = new(receipt.SessionGeneration, receipt.ShotToken, receipt.AnchorTimestamp, crossing,
                            feedback.GetProperty("ribbonFinish").GetString()!, feedback.GetProperty("closestToTopPx").GetDouble(),
                            feedback.GetProperty("stoppedFromTopPx").GetDouble(), feedback.GetProperty("meterCapWidthPx").GetDouble(),
                            feedback.GetProperty("meterSamples").GetInt32(), CapRetreat: feedback.GetProperty("capRetreat").GetBoolean(),
                            Fill: feedback.GetProperty("fillTrajectory").Deserialize<NbaFillTrajectory>(NbaMeterSettings.Json))
                        {
                            Turn = feedback.GetProperty("fillTurn").Deserialize<NbaFillTurn>(NbaMeterSettings.Json),
                            SettledCapContacts = feedback.GetProperty("settledCapContacts").Deserialize<int?>()
                        };
                        break;
                    }
                    prior = ticks;
                    last = fill;
                }
            }
            _history.Enqueue((feedback.GetProperty("captureTicks").GetInt64(), receipt,
                feedback.GetProperty("nextCorrectionMs").GetDouble(), finish));
        }
    }

    internal void Advance(long ticks, ControllerOutputArbiter arbiter)
    {
        while (_history.TryPeek(out var grade) && grade.Time < ticks)
        {
            // A banner from the previous clip may land during a new press.
            // Never change the timing of the shot already in flight.
            if (arbiter.Status.ShotToken != 0) return;
            if (arbiter.LastAttempt is not { } simulated || simulated.TriggerSample?.Timestamp != grade.Receipt.TriggerSample?.Timestamp ||
                simulated.Outcome != VisionActionOutcome.Completed || grade.Receipt.Outcome != VisionActionOutcome.Completed)
            {
                _history.Dequeue();
                continue;
            }
            var opening = _evidence.Timing.Find(simulated.SessionGeneration, simulated.ShotToken);
            if (opening?.AwaitingGreen == true)
            {
                _history.Dequeue();
                continue;
            }
            // nextCorrectionMs is the accepted shared value even when the
            // original update came from a specialized competitive shot.
            if (grade.Correction != simulated.CorrectionMs &&
                !arbiter.TryAdjustTiming(s => s with { CorrectionMs = grade.Correction })) return;
            _history.Dequeue();
            _evidence.Timing.Confirm(simulated);
            if (grade.Finish is not { } finish) continue;
            // The simulated session has its own configuration key (including
            // the initial correction), just as it has its own generation.
            var reference = grade.Receipt with
            {
                SessionGeneration = simulated.SessionGeneration, ShotToken = simulated.ShotToken,
                ConfigurationKey = simulated.ConfigurationKey
            };
            _evidence.Remember(reference, finish with { Generation = simulated.SessionGeneration, Token = simulated.ShotToken });
        }
    }

    internal void Record(long now, ControllerOutputArbiter arbiter, long press, VisionSignalObservation? signal, bool accepted)
    {
        _frames++;
        if (_shots.TryGetValue(press, out var pending))
        {
            pending.LastSignal = signal?.Message;
            if (pending.FirstAcquiredMs.HasValue && signal is { Acquired: false } && arbiter.StrokeAnchorTimestamp == 0)
                pending.MissingAfterLock++;
            if (accepted && signal?.TimeToTargetMs is not null) pending.FirstForecastMs ??= pending.Ms(now);
            if (signal is { Acquired: true })
            {
                pending.MeasuredFrames++;
                pending.FirstAcquiredMs ??= pending.Ms(signal.CaptureTimestamp);
                pending.OpeningProgress ??= signal.Progress;
                pending.LastProgress = signal.Progress;
            }
        }
        if (arbiter.LastAttempt is not { TriggerSample: { } trigger } receipt || !_shots.TryGetValue(trigger.Timestamp, out var shot)) return;
        shot.Cancellation = receipt.CancellationReason;
        var opening = _evidence.Timing.Find(receipt.SessionGeneration, receipt.ShotToken);
        shot.GatherPose ??= opening?.Gather;
        shot.PoseGroup ??= opening?.PostFade == true ? null : opening?.Variant;
        shot.CalibrationGroup ??= opening?.Lane;
        shot.Movement ??= opening?.Movement;
        shot.AnchorLatenessMs = receipt.AnchorLatenessMs;
        shot.GreenRatio ??= opening?.GreenRatio;
        shot.GreenRatioSamples ??= opening?.Ratios;
        if (receipt.Outcome != VisionActionOutcome.Completed) return;
        shot.StartMs = shot.Ms(receipt.StartedTimestamp);
        shot.Backup = receipt.UsedTimingBackup;
        shot.ForecastGroup ??= opening?.ForecastGroup ?? (NbaShotTiming.Moving(receipt.TriggerSample) ? "moving" : "stationary");
        shot.GroupOffsetMs ??= opening?.Offset ?? 0;
        if (_evidence.Match(receipt) is not { } finish) return;
        shot.ObservedFinish = finish.Position;
        shot.ObservedGapPx = finish.StoppedPx;
        shot.ClosestPx = finish.ClosestPx;
        shot.FillRetreatPx = finish.FillRetreatPx;
        shot.FillTrajectory = finish.Fill;
        shot.PeakSplitRows = finish.PeakSplitRows;
        shot.SettledSolidRows = finish.SettledSolidRows;
        shot.CapRetreat = finish.CapRetreat;
        shot.WhiteLineSamples = finish.WhiteLineSamples;
        shot.FirstWhiteLinePx = finish.FirstWhiteLinePx;
        shot.LastWhiteLinePx = finish.LastWhiteLinePx;
        shot.ClosestWhiteLinePx = finish.ClosestWhiteLinePx;
        shot.WhiteLineClosestMs = finish.WhiteLineClosestMs;
    }

    internal void Save(string output)
    {
        File.WriteAllText(output, JsonSerializer.Serialize(new {
            scope = "Simulated output with historical stationary corrections. Finishes describe the recorded pixels only.", frames = _frames, shots = _shots.Values
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        Console.WriteLine($"SUCCESS Replayed {_frames} frames across {_shots.Count} clips without controller output.");
    }
}
