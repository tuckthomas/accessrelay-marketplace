using System.Diagnostics;
using EliteScriptStudio.Core;
using EliteScriptStudio.Packs.Nba2K27;

internal static class VerifiedTimingChecks
{
    private sealed class Detector : INbaMeterDetector
    {
        public double Fill;
        public bool Ambiguous => false;
        public void Reset() { }
        public NbaMeterDetector.Measurement? Detect(ReadOnlySpan<byte> pixels, int width, int height, int stride)
            => new NbaMeterDetector.Measurement(new(.1, .1, .2, .6), Fill, .96, 170, 40, 40) { MeasuredFill = true };
    }

    internal static void Run()
    {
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
        static long At(int ms) => Stopwatch.Frequency * 2 + (long)Math.Round(ms * Stopwatch.Frequency / 1000d);
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Timing", 83, 91, "Base", "Upper 1", "Upper 2", true, "Push");
        var settings = VisionSettings.Default with { EstimatedVideoDelayMs = 70, EstimatedInputDelayMs = 14.3,
            CorrectionMs = -8.5, TempoCorrectionMs = 6, MaximumLatenessMs = 5, MaximumFrameAgeMs = 80,
            MinimumConfidence = .65, MaximumUncertaintyMs = 12 };
        var config = new NbaMeterSettings { Activation = activation, StrokeDurationMs = 48, AnchorFraction = .85,
            TargetProgress = .75, HoldMs = 0 };
        var detector = new Detector();
        using var predictor = new NbaMeterPredictor(profile, config, settings, detector);
        var host = new ControllerOutputArbiter(Stopwatch.Frequency);
        host.Configure(settings, predictor.Action);
        host.BeginSession();
        host.Sample(default, default, true, true, false, At(-1));
        if (!host.SetArmed(true) || Math.Abs(host.MinimumStrokeLeadMs - 133.7) > .01)
            throw new Exception("Unexpected stroke budget.");
        var previous = new VisionActionReceipt(1, host.Status.SessionGeneration, 3, At(-849), At(-803), At(-745),
            54, .85, predictor.Action.ConfigurationKey)
            { TriggerSample = new(At(-1500), 0, 0, 0, 0), EligibleForFeedback = true };
        profile.MeterEvidence.Remember(previous, new(previous.SessionGeneration, 3, previous.AnchorTimestamp, 0,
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
            detector.Fill = ms == 585 || scenario == "stationary" ? .2 : ms == 625 ? .19 : .26;
            var signal = predictor.Observe(pixels, 100, 100, 400, ms, 1, At(ms),
                new(default(ControllerState), At(ms), status.SessionGeneration, status.ShotToken, status.ShotStartedTimestamp, true)
                { HoldStartedTimestamp = host.HoldStartedTimestamp, HeldPaddles = paddle, MinimumStrokeLeadMs = host.MinimumStrokeLeadMs });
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
}
