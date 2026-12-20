using System.Diagnostics;
using System.Text.Json;
using EliteScriptStudio.Core;
using EliteScriptStudio.Packs.Nba2K27;

internal static class AdaptiveSessionChecks
{
    private sealed class Fixture
    {
        private readonly NbaMeterEvidence _evidence = new();
        private readonly NbaFeedbackSession _policy;
        private VisionSettings _settings = VisionSettings.Default with { PluginAssistance = new NbaMeterSettings().Export() };
        private int _id;
        private long _clock;
        internal double Current;
        internal double Baseline => _settings.FeedbackCorrection("key", true);
        internal Fixture() => _policy = new(_settings, _evidence);

        internal FeedbackDecision Shot(string grade, string position, double gap = 0, int seconds = 2,
            bool changing = false, double stream = 0, long generation = 1, bool accepted = true, double bar = 18)
        {
            _clock += seconds * Stopwatch.Frequency;
            long tick = Stopwatch.Frequency / 1000;
            int id = ++_id;
            var receipt = new VisionActionReceipt(id, generation, id, _clock, _clock + 46 * tick,
                _clock + 65 * tick, 54, .85, "key", "stream")
            {
                EligibleForFeedback = true, TriggerSample = new(_clock - 500 * tick, 0, 0, 0, 0),
                ActualStartedTimestamp = _clock, ActualAnchorTimestamp = _clock + 46 * tick,
                CorrectionMs = Current, StreamDelayChanging = changing, StreamDelayAdjustmentMs = stream,
                StreamTelemetry = new("stable", "", true, 0, null, 3)
            };
            _evidence.Publish(new(generation, id, receipt.AnchorTimestamp, _clock - 90 * tick, position,
                position == "short" ? gap : 0, gap, bar, 25));
            var result = new ShotFeedbackAnalysis.ParsedBanner("rhythm", grade, "none", "RHYTHM", null, "25'0");
            var context = new FeedbackContext(receipt, result, _clock + Stopwatch.Frequency, 0, null,
                _settings, Current, true, true, null, null);
            var plan = _policy.Evaluate(context);
            if (plan.ProposedCorrectionMs is { } proposed && accepted)
            {
                if (!context.CanAdjust(proposed)) throw new Exception("Proposed a blocked correction.");
                Current = proposed;
                if (!plan.SessionOnly) _settings = _settings.WithFeedbackCorrection("key", proposed);
            }
            var entry = JsonSerializer.SerializeToElement(plan.Describe(Current, plan.Message));
            if (entry.GetProperty("nextCorrectionMs").GetDouble() != Current ||
                entry.GetProperty("sessionOffsetMs").GetDouble() != receipt.CorrectionMs - entry.GetProperty("savedCorrectionBeforeMs").GetDouble())
                throw new Exception("Diagnostic timing did not match the session and saved settings.");
            return plan;
        }
    }

    internal static void Run()
    {
        var s = new Fixture();
        s.Shot("excellent", "reversed", 11);
        s.Shot("excellent", "unresolved", 10);
        var adjustment = s.Shot("excellent", "reversed", 10);
        if (s.Current != -2 || !adjustment.SessionOnly || s.Baseline != 0)
            throw new Exception("One unclear finish erased a qualified reversal or persisted a temporary adjustment.");
        for (int i = 0; i < 3; i++) s.Shot("excellent", "top");
        if (s.Baseline != 0 || s.Shot("excellent", "top").SessionOnly || s.Baseline != -2)
            throw new Exception("Saving requires four matching verified finishes.");
        if (s.Shot("excellent", "top").ProposedCorrectionMs != null)
            throw new Exception("Repeated a baseline save.");
        foreach (string interruption in new[] { "opposed", "stale", "twice", "generation", "delay", "contradiction" })
        {
            s = new();
            s.Shot("excellent", "reversed", 11);
            if (interruption == "opposed") s.Shot("early", "short", 5);
            if (interruption == "twice") { s.Shot("excellent", "unresolved"); s.Shot("excellent", "unresolved"); }
            if (interruption == "contradiction") s.Shot("early", "reversed", 11);
            s.Shot("excellent", "reversed", 11, seconds: interruption == "stale" ? 12 : 2,
                generation: interruption == "generation" ? 2 : 1, stream: interruption == "delay" ? 2 : 0);
            if (s.Current != 0) throw new Exception($"Paired incompatible evidence across {interruption}.");
        }
        s = new();
        s.Shot("early", "short", 32, changing: true);
        if (s.Current != 0) throw new Exception("A settling stream trained timing.");
        s.Shot("early", "short", 32);
        if (s.Current != 8 || s.Baseline != 0) throw new Exception("A large confirmed shortfall needed a bounded session change.");
        s.Shot("late", "reversed", 32); s.Shot("late", "reversed", 32);
        if (s.Current != 4) throw new Exception("Opposite misses escaped the timing bracket.");
        for (int i = 0; i < 6; i++) s.Shot("excellent", "top", stream: 3);
        if (s.Baseline != 0) throw new Exception("A stream-specific offset contaminated the saved baseline.");
        s = new();
        s.Shot("early", "short", 6); s.Shot("early", "short", 6);
        if (s.Current != 1) throw new Exception("A small miss escalated.");
        s = new();
        s.Shot("early", "short", 32, bar: 36);
        if (s.Current != 0) throw new Exception("A zoomed meter used unscaled pixels.");
        s.Shot("early", "short", 32, bar: 36, accepted: false);
        s.Shot("early", "short", 32, bar: 36);
        if (s.Current != 0) throw new Exception("A rejected adjustment carried over.");
        Console.WriteLine("SUCCESS bounded meter corrections, ambiguous finishes, session separation and baseline promotion.");
    }
}
