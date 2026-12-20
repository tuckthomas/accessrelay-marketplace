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
        internal JsonElement Entry { get; private set; }
        internal JsonElement Minimal => Entry.GetProperty("minimalGreenTiming");
        internal double MinimalMs => Minimal.GetProperty("correctionMs").GetDouble();
        internal double Baseline => _settings.FeedbackCorrection("key", true);
        internal Fixture() => _policy = new(_settings, _evidence);

        internal FeedbackDecision Shot(string grade, string position, double gap = 0, int seconds = 2,
            bool changing = false, double stream = 0, long generation = 1, bool accepted = true, double bar = 18,
            bool minimal = false, bool coverage = false, NbaFillTrajectory? fill = null, bool inferred = false,
            NbaGather? gather = null)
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
            var opening = _evidence.Timing.Begin(new(default(ControllerState), _clock, generation, id, _clock, true), "key", false);
            if (gather is not null) opening = _evidence.Timing.LockGather(opening, "key", gather);
            for (int i = 0; i < 3; i++) opening = _evidence.Timing.ObserveGreen(opening, "key", minimal ? 0 : .3);
            _evidence.Publish(new(generation, id, receipt.AnchorTimestamp, _clock - 90 * tick, position,
                position == "short" ? gap : 0, gap, bar, 25, InferredCap: inferred, Fill: fill));
            var result = new ShotFeedbackAnalysis.ParsedBanner("rhythm", grade, "none", "RHYTHM", null,
                coverage ? null : "25'0", coverage ? "Open" : null);
            var context = new FeedbackContext(receipt, result, _clock + Stopwatch.Frequency, 0, null,
                _settings, Current, true, true, null, null);
            var plan = _policy.Evaluate(context);
            if (plan.ProposedCorrectionMs is { } proposed && accepted)
            {
                if (!context.CanAdjust(proposed)) throw new Exception("Proposed a blocked correction.");
                Current = proposed;
                if (!plan.SessionOnly) _settings = _settings.WithFeedbackCorrection("key", proposed);
            }
            var entry = Entry = JsonSerializer.SerializeToElement(plan.Describe(Current, plan.Message), NbaMeterSettings.Json);
            if (entry.GetProperty("nextCorrectionMs").GetDouble() != Current ||
                entry.GetProperty("normalTiming").GetProperty("correctionMs").GetDouble() != Current ||
                MinimalMs != Current + (minimal ? _evidence.Timing.Offset(opening, "key") :
                    _evidence.Timing.MinimalGreenOffset(generation, "key")) ||
                entry.GetProperty("sessionGeneration").GetInt64() != generation ||
                entry.GetProperty("configurationKey").GetString() != "key" ||
                entry.GetProperty("sessionOffsetMs").GetDouble() != receipt.CorrectionMs - entry.GetProperty("savedCorrectionBeforeMs").GetDouble())
                throw new Exception("Diagnostic timing did not match the session and saved settings.");
            return plan;
        }
    }

    private static void StripEvidence()
    {
        foreach (string grade in new[] { "early", "late" })
        foreach (var (gap, cap) in new[] { (3, .25), (5, .5), (8, 1d), (16, 4d) })
        {
            var f = new Fixture();
            bool shortShot = grade == "early";
            int sign = shortShot ? 1 : -1;
            var strip = new NbaFillTrajectory(shortShot ? gap : 0, 113, gap, shortShot ? 0 : gap, 17, 1,
                shortShot ? "short" : "reversed", true);
            for (int i = 0; i < 4; i++)
                f.Shot(grade, "unresolved", minimal: true, fill: strip, inferred: true);
            if (f.Current != 0 || f.MinimalMs != -2 + sign * (Math.Min(cap, 1) + Math.Min(cap, 2) + cap) ||
                !f.Entry.GetProperty("fillTrajectory").GetProperty("reliable").GetBoolean())
                throw new Exception("The independent fill did not bound a minimal-green step.");
            var normal = new Fixture();
            var baseline = new Fixture();
            for (int i = 0; i < 2; i++)
            {
                normal.Shot(grade, "unresolved", fill: strip);
                baseline.Shot(grade, "unresolved");
            }
            if (normal.Current != baseline.Current) throw new Exception("The strip changed normal-shot calibration.");
        }
        var mixed = new Fixture();
        mixed.Shot("late", "short", 9, minimal: true, inferred: true);
        mixed.Shot("late", "short", 9, minimal: true, inferred: true);
        if (mixed.MinimalMs != -3) throw new Exception("An ambiguous gray marker overrode the timing grade.");
        mixed.Shot("late", "unresolved", minimal: true, inferred: true,
            fill: new(5, 113, 5, 0, 15, 0, "short", true));
        if (mixed.MinimalMs != -3) throw new Exception("A verified conflicting finish adjusted timing.");
    }

    private static void PoseHistory()
    {
        var f = new Fixture();
        var contest = PoseGatherChecks.Analyze("contest");
        var fade = PoseGatherChecks.Analyze("fade");
        f.Shot("late", "unresolved", minimal: true, gather: contest);
        f.Shot("late", "unresolved", minimal: true);
        f.Shot("late", "unresolved", minimal: true, gather: fade);
        if (f.MinimalMs != -2) throw new Exception("Pose groups shared pending grades.");
        f.Shot("late", "unresolved", minimal: true, gather: contest);
        if (f.MinimalMs != -3 || f.Entry.GetProperty("poseGroup").GetString() != "minimalGreen.stationary.contest" ||
            !f.Entry.GetProperty("poseLabelVerified").GetBoolean() ||
            f.Entry.GetProperty("gatherPose").GetProperty("samples").GetArrayLength() != 6)
            throw new Exception("A verified gather lost its shot label, samples or calibration.");
        f.Shot("early", "unresolved", gather: fade);
        f.Shot("early", "unresolved", gather: fade);
        if (f.Current != 0 || f.MinimalMs != -2 || f.Entry.GetProperty("timingGroup").GetString() != "pose" ||
            f.Entry.GetProperty("nextMovingCorrectionMs").GetDouble() <= 0)
            throw new Exception("A fadeaway moved the ordinary standing or minimal-green correction.");
        f.Shot("late", "unresolved", minimal: true, changing: true, gather: contest);
        if (f.Entry.GetProperty("poseLabelVerified").GetBoolean()) throw new Exception("Labeled an unvalidated release.");
    }

    internal static void Run()
    {
        StripEvidence();
        PoseHistory();
        MinimalGreenRuns();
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
        s = new();
        s.Shot("excellent", "top"); s.Shot("excellent", "top");
        s.Shot("early", "short", 32);
        var held = s.Shot("early", "unresolved");
        var limited = s.Entry.GetProperty("normalTiming");
        if (s.Current != 8 || !held.Message.Contains("limit") || !limited.GetProperty("atLimit").GetBoolean() ||
            limited.GetProperty("pendingCount").GetInt32() != 0)
            throw new Exception("A blocked normal correction prompted for a second grade at the limit.");
        Console.WriteLine("SUCCESS bounded meter corrections, ambiguous finishes, session separation and baseline promotion.");
    }

    private static void MinimalGreenRuns()
    {
        foreach (string grade in new[] { "late", "early" })
        {
            var s = new Fixture { Current = 3.5 };
            int sign = grade == "late" ? -1 : 1;
            for (int n = 1; n <= 11; n++)
            {
                var plan = s.Shot(grade, "unresolved", minimal: true);
                double distance = n switch { 1 => 0, 2 => 1, _ => 3 + (n - 3) * 4 };
                if (s.MinimalMs != 1.5 + sign * distance || s.Current != 3.5 || plan.ProposedCorrectionMs.HasValue ||
                    s.Minimal.GetProperty("pendingCount").GetInt32() != (n == 1 ? 1 : 0) ||
                    s.Minimal.GetProperty("consecutiveMisses").GetInt32() != n ||
                    s.Minimal.GetProperty("missDirection").GetString() != grade ||
                    s.Minimal.GetProperty("atLimit").GetBoolean() || plan.Message.Contains("limit") ||
                    s.Entry.GetProperty("adjustedTiming").GetBoolean() != (n >= 2))
                    throw new Exception($"Unexpected minimal-green correction or status after {n} {grade} results.");
            }
            for (int i = 0; i < 6; i++) s.Shot(grade, "unresolved", minimal: true, coverage: i < 3);
            if (s.MinimalMs != 1.5 + sign * (35 + 3 + 3))
                throw new Exception("A new banner must start a fresh run at the learned correction.");
            for (int i = 0; i < 16; i++) s.Shot(grade, "unresolved", minimal: true);
            var held = s.Shot(grade, "unresolved", minimal: true);
            if (s.MinimalMs != sign * 100 || !s.Minimal.GetProperty("atLimit").GetBoolean() ||
                !held.Message.Contains("limit") || s.Entry.GetProperty("adjustedTiming").GetBoolean())
                throw new Exception("Minimal-green timing did not respect the absolute automatic limit.");
            string opposite = sign < 0 ? "early" : "late";
            s.Shot(opposite, "unresolved", minimal: true);
            if (s.MinimalMs != sign * 100 || s.Minimal.GetProperty("pendingCount").GetInt32() != 1)
                throw new Exception("A reversal at the absolute limit skipped confirmation.");
            s.Shot(opposite, "unresolved", minimal: true);
            if (Math.Abs(s.MinimalMs) >= 100 || s.Minimal.GetProperty("atLimit").GetBoolean() || s.Current != 3.5)
                throw new Exception("A confirmed reversal could not move away from the absolute limit.");
        }

        // Recreate the former -11.5 ms limit with a fresh pair after a pause.
        var f = new Fixture { Current = -1.5 };
        void Shot(string grade) => f.Shot(grade, "unresolved", minimal: true);
        for (int i = 0; i < 4; i++) Shot("late");
        f.Shot("late", "unresolved", minimal: true, seconds: 11);
        foreach (double expected in new[] { -11.5, -13.5, -17.5, -21.5 })
        {
            Shot("late");
            if (f.MinimalMs != expected || f.Minimal.GetProperty("atLimit").GetBoolean() ||
                !f.Entry.GetProperty("adjustedTiming").GetBoolean() || f.Current != -1.5)
                throw new Exception("Repeated Late grades stalled at the old minimal-green limit.");
        }

        f = new();
        Shot("late"); Shot("late"); Shot("early");
        if (f.MinimalMs != -3 || f.Minimal.GetProperty("pendingDirection").GetString() != "early")
            throw new Exception("A reversal must first confirm the new direction.");
        Shot("early");
        if (f.MinimalMs != -2.5) throw new Exception("Opposing grades did not bisect the 1 ms interval.");
        Shot("early"); Shot("late"); Shot("early"); Shot("late");
        if (f.MinimalMs != -2.5) throw new Exception("Alternating single grades moved the correction.");
        Shot("late");
        if (f.MinimalMs != -2.5 || f.Minimal.GetProperty("pendingCount").GetInt32() != 2 ||
            f.Minimal.GetProperty("requiredCount").GetInt32() != 3 ||
            !f.Entry.GetProperty("message").GetString()!.Contains("2 of 3"))
            throw new Exception("A disputed correction requires three consecutive confirmations.");
        Shot("late");
        if (f.MinimalMs != -2.75 || f.Minimal.GetProperty("pendingCount").GetInt32() != 0)
            throw new Exception("A half-millisecond bracket failed to narrow.");
        Shot("early"); Shot("early");
        if (f.MinimalMs != -2.625 || !f.Entry.GetProperty("message").GetString()!.Contains("-2.625"))
            throw new Exception("A repeated reversal failed to resolve or report eighth-millisecond precision.");
        Shot("early"); Shot("late"); Shot("early"); Shot("late"); Shot("late");
        if (f.MinimalMs != -2.625) throw new Exception("Mixed evidence moved an eighth-millisecond setting.");
        for (int n = 0; n < 8; n++) Shot("late");
        if (f.MinimalMs > -6 || f.Current != 0) throw new Exception("Persistent misses failed to escape a stale bracket.");
        f = new();
        Shot("late"); Shot("late"); Shot("slightlyLate");
        if (f.MinimalMs != -3) throw new Exception("A slight miss used full-miss acceleration.");
        Shot("slightlyLate"); Shot("slightlyLate"); Shot("slightlyLate");
        if (f.MinimalMs != -5) throw new Exception("Slight misses should retain 1 ms steps per pair.");

        foreach (string interrupted in new[] { "stale", "layout", "stream", "generation", "unclear", "contradiction", "top" })
        {
            f = new();
            Shot("late"); Shot("late");
            if (interrupted == "unclear") f.Shot("excellent", "unresolved", minimal: true);
            if (interrupted == "top") f.Shot("excellent", "top", minimal: true);
            if (interrupted == "contradiction") f.Shot("late", "short", 10, minimal: true);
            f.Shot("late", "unresolved", minimal: true, seconds: interrupted == "stale" ? 11 : 2,
                stream: interrupted == "stream" ? 1 : 0, generation: interrupted == "generation" ? 2 : 1,
                coverage: interrupted == "layout");
            if (f.MinimalMs != (interrupted == "generation" ? -2 : -3) || f.Minimal.GetProperty("pendingCount").GetInt32() != 1)
                throw new Exception($"Minimal-green acceleration crossed {interrupted}.");
        }
        f = new();
        Shot("early");
        f.Shot("late", "unresolved");
        if (f.Minimal.GetProperty("pendingDirection").GetString() != "early" ||
            f.Entry.GetProperty("normalTiming").GetProperty("pendingDirection").GetString() != "late")
            throw new Exception("A different group's pending grade was lost.");
        Shot("early");
        f.Shot("late", "unresolved");
        if (f.MinimalMs != -1 || f.Current != -2) throw new Exception("Groups did not retain their independent corrections.");
        Console.WriteLine("SUCCESS minimal-green acceleration, reversals, limits and independent feedback statuses.");
    }
}
