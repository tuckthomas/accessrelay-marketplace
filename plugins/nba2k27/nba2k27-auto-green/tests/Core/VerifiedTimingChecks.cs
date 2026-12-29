using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class VerifiedTimingChecks
{
    private sealed class Detector : INbaMeterDetector
    {
        public double Fill;
        public double Gap;
        public double? Extent { get; set; }
        public double? WhiteLineGapPx { get; set; }
        public NbaFillEdge FillEdge { get; set; }
        public (int Split, int Solid) CapRows { get; set; }
        public double? ReadEndpoint(MeterPixels pixels, int width, int height, int stride,
            ref double x, ref double y, double side, double bar, double meterHeight, bool inferredCap, out double? extent)
        { extent = Extent; return Gap; }
        public bool Ambiguous => false;
        public void Reset() { }
        public NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int width, int height, int stride)
            => new NbaMeterDetector.Measurement(new(.1, .1, .2, .6), Fill, .96, 170, 40, 40, Thickness: 18) { MeasuredFill = true };
    }

    internal static void Run()
    {
        DelayedGather();
        BackupLearning(minimalGreen: false);
        BackupLearning(minimalGreen: true);
        VerifyEndpointMotion();
        VerifyDirectionalEndpoint();
        WhiteLineMotion();
        FillTrajectoryChecks.Run();
        FillOcclusionChecks.Run();
        PoseGatherChecks.Run();
        SharedShotHistory();
        AdaptiveSessionChecks.Run();
        MeterShellChecks.Run();
        DeferredSweep();
        VerifyBackupOutput();
        foreach (string reason in new[] { "Stroke missed", "Stroke missed.", "Stroke missed. " })
            if (NbaFeedbackSession.CancellationMessage(reason) != "Attempt cancelled: Stroke missed. Feedback is diagnostic only.")
                throw new Exception("Cancellation punctuation changed.");
        foreach (string activation in new[] { "hold", "tap" })
        foreach (string scenario in new[] { "late", "live", "unverified", "reversed", "release", "stationary" })
        {
            if (activation == "tap" && scenario == "release") continue;
            Check(activation, scenario);
        }
        Console.WriteLine("SUCCESS Late forecast backup, timely replacement, reversal, release and cancellation messages.");
    }

    private static void Check(string activation, string scenario)
    {
        // Simulated polling only. All times are relative to the current press.
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Timing", 83, 91, "Base", "Upper 1", "Upper 2", true, "Push");
        var settings = VisionSettings.Default with { EstimatedVideoDelayMs = 70, EstimatedInputDelayMs = 14.3,
            CorrectionMs = -8.5, TempoCorrectionMs = 6, MaximumLatenessMs = 5, MaximumFrameAgeMs = 80,
            MinimumConfidence = .65, MaximumUncertaintyMs = 12 };
        var config = new NbaMeterSettings { Activation = activation, StrokeDurationMs = 48, AnchorFraction = .85,
            TargetProgress = .75, HoldMs = 0 };
        var detector = new Detector();
        using var predictor = new NbaMeterPredictor(profile, config, settings, detector);
        var host = new ControllerOutputArbiter(Stopwatch.Frequency);
        host.Configure(settings, predictor.Action with { TriggerControlsMask = (uint)ControlId.LargeRight });
        host.BeginSession();
        host.Sample(default, default, true, true, false, At(-1));
        if (!host.SetArmed(true) || Math.Abs(host.MinimumStrokeLeadMs - 133.7) > .01)
            throw new Exception("Unexpected stroke budget.");
        var previous = new VisionActionReceipt(1, host.Status.SessionGeneration, 3, At(-849), At(-803), At(-745),
            54, .85, predictor.Action.ConfigurationKey)
            { TriggerSample = new(At(-1500), 0, 0, 0, 0), EligibleForFeedback = true };
        profile.MeterEvidence.Remember(previous, new(previous.SessionGeneration, 3, previous.AnchorTimestamp, At(-905),
            scenario == "unverified" ? "short" : "top", 0, 0, 18, 13));

        bool up = false, reserved = false;
        byte[] pixels = new byte[100 * 100 * 4];
        for (int ms = 0; ms <= 810; ms++)
        {
            var paddle = activation == "tap" && ms >= 10 || scenario == "release" && ms >= 613
                ? PaddleButtons.None : PaddleButtons.LargeRight;
            var output = host.Sample(default, default, true, true, false, At(ms), At(ms), paddle);
            host.RecordOutputSubmitted(output, At(ms));
            up |= output.RightY == short.MaxValue;
            var status = host.Status;
            if (status.ShotToken == 0) continue;
            if (ms == 625 && scenario is "late" or "live" || ms == 635 && scenario == "live")
            {
                // The observed 97.9 ms forecast cannot fit a 133.7 ms budget.
                bool timely = scenario == "live" && ms == 625;
                bool accepted = host.Submit(new(status.SessionGeneration, status.ShotToken, ms,
                    At(ms), At(ms), timely ? 160 : 97.9, .96, 5, true), At(ms));
                if (accepted != timely) throw new Exception("Wrong live forecast priority.");
            }
            if (ms is not (585 or 605) && !(ms == 625 && scenario == "reversed")) continue;
            detector.Fill = ms == 585 || scenario == "stationary" ? .27 : ms == 625 ? .30 : .33;
            var signal = predictor.Observe(pixels, 100, 100, 400, ms, 1, At(ms),
                new(default(ControllerState), At(ms), status.SessionGeneration, status.ShotToken, status.ShotStartedTimestamp, true)
                { HoldStartedTimestamp = host.HoldStartedTimestamp, HeldPaddles = paddle, MinimumStrokeLeadMs = host.MinimumStrokeLeadMs, AssignedTriggerMask = (uint)ControlId.LargeRight });
            if (!signal.HasDecision) continue;
            if (!host.Submit(new(status.SessionGeneration, status.ShotToken, ms, At(ms), At(ms),
                signal.TimeToTargetMs ?? 0, signal.Confidence, signal.UncertaintyMs, signal.Acquired && !signal.InvalidateAttempt)
                { BackupAnchorTimestamp = signal.BackupAnchorTimestamp, WithdrawPendingForecast = signal.WithdrawPendingForecast }, At(ms)))
                throw new Exception($"Rejected {scenario} observation at {ms} ms.");
            reserved |= signal.BackupAnchorTimestamp == At(697);
        }
        if (reserved != (scenario is not ("unverified" or "stationary")) || up != (scenario is "late" or "live"))
            throw new Exception($"Wrong {activation} {scenario} outcome (reserved {reserved}, up {up}).");
        if (up && (host.LastAction is not { ActualAnchorTimestamp: > 0, UsedCaptureGapTiming: false } receipt ||
            receipt.UsedTimingBackup != (scenario == "late") || receipt.EligibleForFeedback != (scenario == "live") ||
            scenario == "late" && receipt.AnchorTimestamp != At(697)))
            throw new Exception($"Incorrect receipt for {scenario}.");
    }

    private static long At(double ms) => Stopwatch.Frequency * 2 + (long)Math.Round(ms * Stopwatch.Frequency / 1000d);

    private static void VerifyEndpointMotion()
    {
        void Check(double? peak, double? settled, double gap, string expected, bool oneFrame = false, double bow = -32,
            bool movingEdge = false, int split = 0, int solid = 0, bool sustainedContact = false)
        {
            var evidence = new NbaMeterEvidence();
            var tracker = new NbaMeterEndpoint(evidence);
            var detector = new Detector();
            var context = new VisionSignalContext(default(ControllerState), At(0), 1, 1, At(0), true)
                { StrokeAnchorTimestamp = At(0) };
            tracker.Begin(context, new(default, .6, 1, 175, 50, 50, Bow: bow, Thickness: 18) { MeasuredFill = true }, 0, 0);
            for (int i = 0; i < 38; i++)
            {
                detector.Gap = i < 10 ? 25 : i < 15 ? 0 : gap;
                detector.Extent = i < 10 ? null : i < (oneFrame ? 11 : 15) ? peak : settled;
                detector.CapRows = (i == 10 ? split : 0, i >= 15 ? solid : 0);
                if (sustainedContact && i >= 15)
                {
                    detector.CapRows = (6, 0);
                    detector.FillEdge = new(gap);
                }
                if (movingEdge && i is 15 or 16) detector.Extent = 136;
                tracker.Observe(detector, default, 100, 100, 400, At(i * 16), context);
            }
            var finish = evidence.Match(new(1, 1, 1, At(-46), At(0), At(52), 54, .85, "key"));
            if (finish?.Position != expected) throw new Exception($"Expected {expected} with retreat {finish?.FillRetreatPx}, got {finish?.Position}.");
        }
        Check(130, 132, 4, "unresolved"); // The tick uncovered the green edge.
        Check(130, 132, 4, "unresolved", movingEdge: true);
        Check(138, 130, 5, "unresolved", oneFrame: true);
        Check(null, null, 11, "reversed", oneFrame: true, split: 6, solid: 10);
        Check(null, null, 11, "unresolved", oneFrame: true, split: 1, solid: 10);
        Check(null, null, 11, "unresolved", oneFrame: true, split: 6, solid: 1);
        Check(null, null, 0, "unresolved", oneFrame: true, split: 6, solid: 0);
        Check(null, null, 0, "top", sustainedContact: true);
        Check(135, null, 5, "unresolved");
        Check(135, 130, 5, "reversed");
        Check(135, 130, 5, "reversed", bow: 32);
        Check(130, 132, 1, "top", sustainedContact: true);
        Check(null, null, 6, "reversed", bow: 0); // Arrow 2 has no curved reference.
    }

    private static void VerifyDirectionalEndpoint()
    {
        foreach (bool inferred in new[] { true, false })
        foreach (string motion in new[] { "short", "reversed", "masked", "delayed" })
        {
            if (motion == "delayed" && !inferred) continue;
            bool shortShot = motion is "short" or "delayed";
            var evidence = new NbaMeterEvidence();
            var tracker = new NbaMeterEndpoint(evidence);
            var detector = new Detector();
            var context = new VisionSignalContext(default(ControllerState), At(0), 1, 1, At(0), true)
                { StrokeAnchorTimestamp = At(0) };
            tracker.Begin(context, new(default, .6, 1, 175, 50, 50, Bow: 32, Thickness: 17.5)
                { MeasuredFill = true, InferredCap = inferred }, 0, 0);
            for (int i = 0; i < 30; i++)
            {
                // A physical rise of .5 px/ms, followed by a short stop
                // or a distinct .35 px/ms return (>= 0.6 * rise). Never use the plateau as speed.
                bool hidden = i >= 9 && i <= (motion == "delayed" ? 24 : 15) && motion != "reversed";
                detector.Gap = i < 8 ? 64 - 8 * i : shortShot ? 5 : Math.Min(11.2, (i - 8) * 5.6);
                detector.FillEdge = hidden ? new(null, true) { ClearRows = shortShot ? 4 : 0 } :
                    detector.Gap > 21 ? default : new(detector.Gap);
                detector.WhiteLineGapPx = hidden && motion != "delayed" ? detector.Gap : null;
                detector.CapRows = (i == 8 && !shortShot ? 7 : 0, i > 15 ? 10 : 0);
                tracker.Observe(detector, default, 100, 100, 400, At(i * 16), context);
            }
            var finish = evidence.Match(new(1, 1, 1, At(-46), At(0), At(52), 54, .85, "key"));
            var delta = NbaLiveTiming.Measure(shortShot ? "early" : "late", finish, out bool resolved);
            if (!resolved || finish?.Fill is not { Reliable: true } || delta is null ||
                shortShot && delta.Value.CalculatedDeltaMs != 10 ||
                motion == "reversed" && Math.Abs(delta.Value.CalculatedDeltaMs + 32) > .01 ||
                motion == "masked" && (Math.Abs(delta.Value.CalculatedDeltaMs + 22.4) > .01 || delta.Value.SpeedSource != "endpoint"))
                throw new Exception($"Directional measurement failed for {motion} (gray={inferred}): {finish}, {delta}.");
        }
    }

    private static void VerifyBackupOutput()
    {
        var shot = new VisionActionReceipt(1, 1, 1, At(0), At(46), At(60), 54, .85, "key")
            { UsedTimingBackup = true, ActualStartedTimestamp = At(1), ActualAnchorTimestamp = At(48), AnchorLatenessMs = 2 };
        bool Valid(VisionActionReceipt receipt, int at = 60) => ShotFeedbackLearningGate.ValidBackupOutput(receipt, At(at), 5);
        if (!Valid(shot) || Valid(shot, 59) || Valid(shot with { ActualStartedTimestamp = 0 }) ||
            Valid(shot with { ActualStartedTimestamp = At(49) }) || Valid(shot with { CompletedTimestamp = At(47) }) ||
            Valid(shot with { AnchorLatenessMs = double.NaN }) || Valid(shot with { AnchorLatenessMs = -6 }) ||
            Valid(shot with { UsedCaptureGapTiming = true }) || Valid(shot with { Outcome = VisionActionOutcome.Cancelled }))
            throw new Exception("Backup output validation disagreed with the controller timeline.");
    }

    private static void WhiteLineMotion()
    {
        var evidence = new NbaMeterEvidence();
        var tracker = new NbaMeterEndpoint(evidence);
        var detector = new Detector();
        var context = new VisionSignalContext(default(ControllerState), At(0), 1, 2, At(0), true)
            { StrokeAnchorTimestamp = At(0) };
        tracker.Begin(context, new(default, .6, 1, 175, 50, 50, Bow: 32, Thickness: 18) { MeasuredFill = true }, 0, 0);
        for (int i = 0; i < 38; i++)
        {
            detector.Gap = i < 10 ? 25 : 9;
            detector.WhiteLineGapPx = i < 10 ? 20 - i * 2 : 9;
            tracker.Observe(detector, default, 100, 100, 400, At(i * 16), context);
        }
        var finish = evidence.Match(new(1, 1, 2, At(-46), At(0), At(52), 54, .85, "key"));
        if (finish is not { Position: "unresolved", StoppedPx: 9, WhiteLineSamples: 38, FirstWhiteLinePx: 20,
            ClosestWhiteLinePx: 2, LastWhiteLinePx: 9, WhiteLineClosestMs: 144 })
            throw new Exception($"The line became the measured finish or its trajectory was lost: {finish}.");
    }

    private static void SharedShotHistory()
    {
        var settings = VisionSettings.Default with { PluginAssistance = new NbaMeterSettings().Export() };
        var evidence = new NbaMeterEvidence();
        var session = new NbaFeedbackSession(settings, evidence);
        const double initial = -7.5;
        double shared = initial;
        int id = 0;
        string Grade(string timing, string distance = "24'7", bool moving = false, string? finish = null, bool minimal = false, int readings = 3)
        {
            int start = ++id * 2000;
            var shot = new VisionActionReceipt(id, 1, id, At(start + 600), At(start + 646), At(start + 702), 54, .85, "key", "run")
            {
                TriggerSample = new(At(start), 0, 0, moving ? short.MinValue : (short)4000, 0),
                CorrectionMs = shared, EligibleForFeedback = true, StreamTelemetry = new("stable", "", true, 1, null, 3)
            };
            var press = new VisionSignalContext(default(ControllerState), At(start), 1, id, At(start), true)
                { TriggerSample = shot.TriggerSample };
            var opening = evidence.Timing.Begin(press, "key", moving);
            foreach (double ratio in new[] { .2, .01, minimal ? 0 : .3 }.Take(readings))
                opening = evidence.Timing.ObserveGreen(opening, ratio);
            if (finish is not null)
                evidence.Publish(new(1, id, shot.AnchorTimestamp, At(start + 526), finish, 0, 0, 18, 12));
            var banner = new ShotFeedbackAnalysis.ParsedBanner("rhythm", timing, "none", "RHYTHM", null, distance);
            var decision = session.Evaluate(new(shot, banner, At(start + 1600), 1, null, settings, shared, true, true, null, null));
            shared = decision.ProposedCorrectionMs ?? shared;
            if (decision.ProposedCorrectionMs.HasValue)
            {
                settings = settings.WithFeedbackCorrection("key", shared);
                if (decision.AcceptTimingSettings?.Invoke() is { } combined)
                    settings = settings with { PluginAssistance = combined };
            }
            var entry = System.Text.Json.JsonSerializer.SerializeToElement(decision.Describe(shared, decision.Message));
            if (entry.GetProperty("effectiveCorrectionMs").GetDouble() != shot.CorrectionMs ||
                entry.GetProperty("nextCorrectionMs").GetDouble() != shared ||
                entry.TryGetProperty("minimalGreenTiming", out _) || entry.TryGetProperty("nextMovingCorrectionMs", out _))
                throw new Exception("Live timing diverged from the mode correction.");
            if (readings < 3)
            {
                if (entry.GetProperty("greenRatio").ValueKind != System.Text.Json.JsonValueKind.Null ||
                    !entry.GetProperty("feedbackEligible").GetBoolean() || !evidence.Timing.Confirmed(1, id))
                    throw new Exception("Incomplete color classification blocked an eligible timing grade.");
                return "unknown";
            }
            if (entry.GetProperty("greenRatio").GetDouble() != (minimal ? .01 : .2) ||
                entry.GetProperty("greenRatioSamples").GetArrayLength() != 3 ||
                entry.GetProperty("movingAtPress").GetBoolean() != moving ||
                entry.GetProperty("forecastGroup").GetString() != entry.GetProperty("timingGroup").GetString())
                throw new Exception("Feedback lost the opening color or shot label.");
            return entry.GetProperty("timingGroup").GetString()!;
        }
        if (Grade("excellent", finish: "top") != "stationary" || Grade("excellent", finish: "top") != "stationary")
            throw new Exception("Low stick drift was classified as movement.");
        var press = new VisionSignalContext(default(ControllerState), At(6000), 1, 3, At(6000), true)
            { TriggerSample = new(At(6000), 0, 0, 0, 24000) };
        if (evidence.Backup(press, "key", At(6526), 0, out _) != At(6646) ||
            evidence.Backup(press with { TriggerSample = null }, "key", At(6526), 0, out _) != At(6646))
            throw new Exception("Identical measured rises gave different backups for moving and standing shots.");
        if (Grade("early", moving: true) != "moving" ||
            Grade("late", "32'0", moving: true, minimal: true) != "minimalGreen" || shared != initial ||
            Grade("late", "41 ft", minimal: true) != "minimalGreen" || shared >= initial)
            throw new Exception("Moving and minimal-green results failed to share one confirmation count.");
        double afterLate = shared;
        if (evidence.Backup(press, "key", At(6526), 0, out _) != At(6646 + shared - initial))
            throw new Exception("A previously verified backup missed the accepted mode correction.");
        Grade("early", minimal: true);
        Grade("late", moving: true);
        Grade("early", minimal: true);
        if (shared != afterLate) throw new Exception("Alternating results moved the shared correction.");
        Grade("early");
        if (shared <= afterLate || Grade("excellent", "38 ft", finish: "top") != "stationary")
            throw new Exception("A standing result failed to confirm a minimal-green grade.");
        double beforeBadPair = shared;
        Grade("late", moving: true, finish: "short");
        Grade("late", moving: true);
        if (shared != beforeBadPair) throw new Exception("A contradictory grade counted toward a pair.");
        for (int i = 0; i < 12; i++) Grade("early");
        if (shared <= beforeBadPair)
            throw new Exception("Standing results failed to update shared timing.");
        for (int count = 0; count < 3; count++) Grade("early", readings: count);
        double beforeLate = shared;
        for (int i = 1; i <= 20; i++)
            Grade("late", minimal: true, moving: i % 2 == 0);
        if (shared >= beforeLate - 6) throw new Exception("Minimal-green timing retained a separate adjustment limit.");

        var anchor = new VisionActionReceipt(1, 1, 1, At(600), At(646), At(702), 54, .85, "key", "run")
            { TriggerSample = new(At(0), 0, 0, 0, 0), EligibleForFeedback = true };
        evidence.Remember(anchor, new(1, 1, anchor.AnchorTimestamp, At(526), "top", 0, 0, 18, 12, At(426)));
        var slow = evidence.Backup(press, "key", At(6526), At(6406), out var aligned);
        var fast = evidence.Backup(press, "key", At(6526), At(6446), out _);
        if (!aligned || slow is null || fast is null || slow <= At(6646) || fast >= At(6646) ||
            slow + fast != 2 * At(6646) || evidence.Backup(press, "other", At(6526), At(6446), out _) is not null)
            throw new Exception("The verified fallback failed to follow fill speed or leaked to another mode.");
        evidence.CorrectionAccepted(anchor, 8);
        evidence.CorrectionAccepted(anchor, 8);
        if (evidence.Backup(press, "key", At(6526), At(6406), out _) != slow + At(8) - At(0) ||
            evidence.Backup(press, "key", 0, 0, out _) != At(6654))
            throw new Exception("A mode change was scaled with the rise, duplicated or lost on a capture gap.");
    }

    private static void DeferredSweep()
    {
        var timing = new NbaShotTiming();
        var sweeps = new NbaMeterSweepTiming(.75);
        for (int shot = 1; shot <= 3; shot++)
        {
            sweeps.StartShot(timing, new(default(ControllerState), 1, 1, shot, 1, true), true);
            for (int i = 0; i <= 15; i++)
                sweeps.Observe(new NbaMeterDetector.Measurement(default, .03 + .05 * i, .95, 175, 50, 50)
                    { MeasuredFill = true }, false, i * 20, true);
            if (sweeps.CompletedSweeps != 0) throw new Exception("An unconfirmed sweep entered the saved curve.");
            if (shot == 1) continue;
            timing.Confirm(new(shot, shot == 2 ? 2 : 1, shot, 1, 2, 3, 54, .85, "key"));
            sweeps.Resolve(timing);
        }
        if (sweeps.Snapshot().Length != 1) throw new Exception("The classified ordinary sweep was lost.");

        // A grade can arrive after the next press, or together with the next grade.
        sweeps = new(.75);
        timing = new();
        void Rise(int shot, long generation = 1)
        {
            sweeps.StartShot(timing, new(default(ControllerState), 1, generation, shot, 1, true), true);
            for (int i = 0; i <= 15; i++)
                sweeps.Observe(new NbaMeterDetector.Measurement(default, .03 + .05 * i, .95, 175, 50, 50)
                    { MeasuredFill = true }, false, i * 20, true);
        }
        void Grade(int shot, long generation = 1) => timing.Confirm(new(shot, generation, shot, 1, 2, 3, 54, .85, "key"));
        Rise(1); Rise(2);
        Grade(1);
        sweeps.Resolve(timing);
        if (sweeps.CompletedSweeps != 1) throw new Exception("The next press discarded a sweep before its grade arrived.");
        Rise(3);
        Grade(2); Grade(3);
        sweeps.Resolve(timing);
        sweeps.Resolve(timing);
        if (sweeps.CompletedSweeps != 3) throw new Exception("Two grades read together did not keep both sweeps.");
        Rise(4, generation: 2);
        for (int shot = 5; shot <= 12; shot++) Rise(shot, generation: 2);
        Grade(4, generation: 2);
        sweeps.Resolve(timing);
        if (sweeps.CompletedSweeps != 3) throw new Exception("An abandoned sweep stayed in the queue.");
    }

    private static void DelayedGather()
    {
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Delayed", 83, 91, "Base", "A", "B", true, "Push");
        var config = new NbaMeterSettings { Activation = "tap", TargetProgress = .75, StrokeDurationMs = 48, AnchorFraction = .85 };
        var detector = new Detector { Gap = 54 };
        using var predictor = new NbaMeterPredictor(profile, config, VisionSettings.Default with { TempoCorrectionMs = 6 }, detector);
        var prior = new VisionActionReceipt(1, 1, 1, At(-902), At(-856), At(-799), 54, .85, predictor.Action.ConfigurationKey)
            { EligibleForFeedback = true, TriggerSample = new(At(-1500), 0, 0, 0, 0) };
        // Keep the 15%-to-30% travel identical so this case isolates gather delay.
        long first = At(580) + (long)Math.Round((At(596) - At(580)) * (.15 - .133) / (.16 - .133));
        long priorFirst = At(-976) - (At(672) - first);
        profile.MeterEvidence.Remember(prior, new(1, 1, prior.AnchorTimestamp, At(-976), "top", 0, 0, 18, 12, priorFirst),
            config.TargetProgress);
        var context = new VisionSignalContext(default(ControllerState), At(0), 1, 2, At(0), true);
        byte[] pixels = new byte[40000];
        VisionSignalObservation Frame(int ms, double fill, long anchor = 0, long token = 2)
        {
            detector.Fill = fill;
            return predictor.Observe(pixels, 100, 100, 400, ms, 1, At(ms), context with {
                InputTimestamp = At(ms), StrokeAnchorTimestamp = anchor, ShotToken = token });
        }
        Frame(563, .114);
        if (Frame(580, .133).BackupAnchorTimestamp is not null || Frame(596, .16).BackupAnchorTimestamp is not null)
            throw new Exception("The old button deadline fired ahead of the current rise.");
        Frame(630, .22);
        Frame(663, .28);
        var aligned = Frame(681, .32);
        if (aligned.BackupAnchorTimestamp != At(792))
            throw new Exception($"The backup did not move with the current landmark: {aligned.Message}.");
        // No live estimate is needed for passive endpoint tracking after the host starts a backup.
        Frame(735, .37);
        Frame(750, .39, At(792));
        for (int ms = 766; ms < 1300; ms += 16) Frame(ms, .4, 0, 0);
        var receipt = prior with { ShotToken = 2, AnchorTimestamp = At(792), UsedTimingBackup = true, EligibleForFeedback = false };
        if (profile.MeterEvidence.Match(receipt) is not { Position: "short", StoppedPx: 54 })
            throw new Exception("An early backup did not leave a passive finish measurement.");
        if (predictor.OnCaptureGap(context with { ShotToken = 3, ShotStartedTimestamp = At(1500) }) != At(2144))
            throw new Exception("A real gap lost the previous verified press time or carried another shot's rise.");
        Frame(563, .11);
        Frame(583, .19);
        if (predictor.OnCaptureGap(context) != At(573) + prior.AnchorTimestamp - priorFirst)
            throw new Exception("A gap ignored the early part of a delayed rise.");
        if (predictor.OnCaptureGap(context with { SessionGeneration = 2 }) is not null)
            throw new Exception("A timing backup crossed a session boundary.");
    }

    private static void BackupLearning(bool minimalGreen)
    {
        var settings = VisionSettings.Default with { PluginAssistance = new NbaMeterSettings().Export(), MaximumLatenessMs = 5 };
        var evidence = new NbaMeterEvidence();
        var session = new NbaFeedbackSession(settings, evidence);
        double Adjustment() => evidence.BackupAdjustmentMs;
        // Stream delay of the graded backups; their reference was measured 30 ms above the usual level when it is set.
        double delay = 0;
        VisionSignalContext Open(int id, int start)
        {
            var press = new VisionSignalContext(default(ControllerState), At(start), 1, id, At(start), true);
            var opening = evidence.Timing.Begin(press, "key", moving: false);
            for (int frame = 0; frame < 3; frame++)
                opening = evidence.Timing.ObserveGreen(opening, minimalGreen ? 0 : .3);
            if (opening.MinimalGreen != minimalGreen) throw new Exception("Wrong backup timing group.");
            return press;
        }
        var prior = new VisionActionReceipt(1, 1, 1, At(600), At(646), At(702), 54, .85, "key", "run")
            { EligibleForFeedback = true, TriggerSample = new(At(0), 0, 0, 0, 0), StreamTelemetry = new("stable", "", true, 1, null, 3) };
        Open(1, 0);
        evidence.Remember(prior, new(1, 1, prior.AnchorTimestamp, At(526), "top", 0, 0, 18, 12));
        void Grade(int id, string position, string timing, int late = 0, bool gap = false, bool inferred = false,
            double distance = 10, double? speed = .5, double width = 18)
        {
            int start = id * 2000;
            var press = Open(id, start);
            double adjust = Adjustment() + (delay > 0 ? 30 - delay : 0);
            var shot = prior with { Id = id, ShotToken = id, UsedTimingBackup = true, UsedCaptureGapTiming = gap, StreamDelayAdjustmentMs = delay,
                EligibleForFeedback = false, TriggerSample = new(At(start), 0, 0, 0, 0),
                StartedTimestamp = At(start + 600 + adjust), AnchorTimestamp = At(start + 646 + adjust),
                CompletedTimestamp = At(start + 702 + adjust), ActualStartedTimestamp = At(start + 600 + adjust),
                ActualAnchorTimestamp = At(start + 646 + adjust + late), AnchorLatenessMs = late };
            evidence.Publish(new(1, id, shot.AnchorTimestamp, At(start + 526), position,
                position == "short" ? distance : 0, distance, width, 12, InferredCap: inferred,
                FillRetreatPx: position == "reversed" ? distance : null,
                FillSpeedPxPerMs: position == "short" ? speed : .7, RetractionSpeedPxPerMs: position == "reversed" ? speed : null));
            var banner = new ShotFeedbackAnalysis.ParsedBanner("rhythm", timing, "none", "RHYTHM", null);
            const string reason = "Live uncertainty 15.6 ms exceeded the 12 ms limit.";
            evidence.NoteBackup(press, shot.AnchorTimestamp, new(reason, 15.6, 12));
            if (evidence.BackupReason(shot with { SessionGeneration = 2 }) is not null ||
                evidence.BackupReason(shot with { AnchorTimestamp = At(start) }) is not null ||
                evidence.BackupReason(shot with { UsedTimingBackup = false }) is not null)
                throw new Exception("Backup evidence leaked across receipts.");
            var context = new FeedbackContext(shot, banner, At(start + 1600), 1, null, settings, 0, true, true, null, null);
            var decision = session.Evaluate(context);
            if (gap && (!decision.Message.Contains("Video paused") || decision.Message.Contains("uncertainty")))
                throw new Exception("Capture gap incorrectly reported a live uncertainty failure.");
            if (id == 7)
            {
                var notice = decision.Notify?.Invoke(0, decision.Message);
                var entry = System.Text.Json.JsonSerializer.SerializeToElement(decision.Describe(0, decision.Message));
                evidence.NoteBackup(press with { ShotToken = id + 8 }, shot.AnchorTimestamp, new("Next shot."));
                var review = session.ReviewLast(context);
                if (notice is null || !notice.Contains(reason) || !notice.Contains("+15.75 ms") ||
                    !notice.Contains("Live timing unchanged") || entry.GetProperty("backupUncertaintyMs").GetDouble() != 15.6 ||
                    entry.GetProperty("backupUncertaintyLimitMs").GetDouble() != 12 ||
                    review is null || !review.Message.Contains(reason) || review.ProposedCorrectionMs.HasValue)
                    throw new Exception($"Missing backup explanation in notification or review: {notice} / {review?.Message}.");
            }
            if (decision.ProposedCorrectionMs.HasValue) throw new Exception("Backup feedback changed live timing.");
            var diagnostic = System.Text.Json.JsonSerializer.SerializeToElement(decision.Describe(0, decision.Message));
            if (diagnostic.GetProperty("backupAdjustmentMs").GetDouble() != Adjustment())
                throw new Exception("Diagnostic and active backup adjustments differ.");
        }
        Grade(2, "short", "early");
        Grade(2, "short", "early");
        Grade(3, "short", "early", late: 9);
        Grade(4, "short", "early", gap: true);
        Grade(5, "short", "early", inferred: true);
        Grade(6, "short", "excellent");
        if (Adjustment() != 0) throw new Exception("Unverified or duplicate evidence adjusted a backup.");
        Grade(7, "short", "early", distance: 15, speed: .25);
        // Both colors use the smaller travel time. The Excellent on #6
        // contributes (10 - 2.12) / .5 ms and #7 contributes 15 / .25 ms.
        if (Adjustment() != 15.75)
            throw new Exception($"Wrong smaller backup estimate for minimalGreen={minimalGreen}: {Adjustment()} ms.");
        Grade(8, "reversed", "late", speed: .5);
        Grade(9, "reversed", "excellent");
        if (Adjustment() != 0) throw new Exception($"A reversed finish was treated as perfect: {Adjustment()}.");
        // With just one velocity, compare normalized gaps. The 10 px gap on
        // the wider bar is smaller in widths, giving 24 * 10 / 24 = 10 ms.
        Grade(10, "short", "early", distance: 9, speed: null);
        Grade(11, "short", "early", width: 24);
        if (Adjustment() != 10) throw new Exception($"One speed determined the magnitude of a mixed backup pair: {Adjustment()}.");
        Grade(12, "short", "early", distance: 2.055);
        var context = Open(24, 50000);
        // #12 uses only its own measured travel, rounded to 4.125 ms.
        const double expected = 10 + 4.125;
        if (Adjustment() != expected || evidence.Backup(context, "key", At(50526), 0, out bool aligned) != At(50646 + expected) ||
            !aligned || evidence.Backup(context, "key", 0, 0, out _) != At(50646))
            throw new Exception("The third miss lost its fractional adjustment or changed the capture-gap deadline.");

        var replacement = prior with { Id = 13, ShotToken = 13, TriggerSample = new(At(26000), 0, 0, 0, 0),
            StartedTimestamp = At(26600), AnchorTimestamp = At(26646), CompletedTimestamp = At(26702) };
        Open(13, 26000);
        evidence.Remember(replacement, new(1, 13, replacement.AnchorTimestamp, At(26526), "top", 0, 0, 18, 12));
        if (Adjustment() != 0 || evidence.Backup(context, "key", At(50526), 0, out _) != At(50646))
            throw new Exception("A new verified release inherited the previous backup's adjustment.");
        // A lasting ping change moves a deadline measured from the picture. The
        // press and the release reach the console equally late, so their interval stays.
        var slower = context with { StreamDelayAdjustmentMs = 30 };
        if (evidence.Backup(slower, "key", At(50526), 0, out _) != At(50616) || evidence.Backup(slower, "key", 0, 0, out _) != At(50646))
            throw new Exception("A backup release ignored the changed stream delay.");
        evidence.Remember(replacement with { StreamDelayAdjustmentMs = 30 },
            new(1, 13, replacement.AnchorTimestamp, At(26526), "top", 0, 0, 18, 12, At(26450)));
        if (evidence.Backup(slower, "key", At(50526), 0, out _) != At(50646) || evidence.Backup(context, "key", At(50526), 0, out _) != At(50676) ||
            evidence.Backup(context, "key", 0, At(50450), out _) != At(50676))
            throw new Exception("A backup reference forgot the stream delay it was measured at.");
        evidence.Remember(replacement, new(1, 13, replacement.AnchorTimestamp, At(26526), "top", 0, 0, 18, 12));
        settings = settings with { PluginAssistance = new NbaMeterSettings { ConsecutiveMissesRequired = 1 }.Export() };
        Grade(14, "reversed", "late", speed: .5);
        if (Adjustment() != -20) throw new Exception("A single measured reversal did not adjust the backup immediately.");
        for (int n = 15; n <= 19; n++) Grade(n, "reversed", "late", speed: .5);
        if (Adjustment() != -120) throw new Exception("The backup clipped a measured reversal.");
        evidence.Remember(replacement, new(1, 13, replacement.AnchorTimestamp, At(26526), "top", 0, 0, 18, 12));
        for (int n = 20; n <= 25; n++) Grade(n, "short", "early");
        if (Adjustment() != 120 || evidence.Backup(context, "key", At(50526), 0, out _) != At(50766))
            throw new Exception("The backup lost a measured shortfall past 100 ms.");
        // Neither reversal has a measured return speed, so both fall back to
        // the measured 0.7 px/ms rise speed (smaller gap 9 px / 0.7 = 12.875 ms).
        settings = settings with { PluginAssistance = new NbaMeterSettings { ConsecutiveMissesRequired = 2 }.Export() };
        Grade(26, "reversed", "late", distance: 9, speed: null);
        if (Adjustment() != 120) throw new Exception("A single reversal bypassed the configured confirmation count.");
        Grade(27, "reversed", "late", distance: 12, speed: null);
        if (Adjustment() != 107.125) throw new Exception($"Unmeasured return speeds failed to use rise speed: {Adjustment()} ms.");
        evidence.Remember(replacement with { StreamDelayAdjustmentMs = 30 },
            new(1, 13, replacement.AnchorTimestamp, At(26526), "top", 0, 0, 18, 12));
        delay = 10;
        Grade(28, "short", "early", distance: 15, speed: .25);
        Grade(29, "short", "early", distance: 15, speed: .25);
        if (Adjustment() <= 0) throw new Exception("A backup at another stream delay could not be refined.");
        // A noisy slow retraction speed (< 0.6 * riseSpeed) falls back to rise speed.
        var slowBounce = NbaLiveTiming.Measure("late",
            new(1, 1, 1, 1, "reversed", 0, 10, 18, 12, FillRetreatPx: 10, FillSpeedPxPerMs: .7, RetractionSpeedPxPerMs: .25),
            out bool bounceResolved);
        if (!bounceResolved || slowBounce is not { SpeedSource: "endpoint", TravelMs: { } bounceMs } || Math.Abs(bounceMs - 10 / .7) > .01)
            throw new Exception($"Noisy slow retraction speed was not guarded: {slowBounce}.");
    }
}
