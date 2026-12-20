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

        internal FeedbackDecision Shot(string grade, string? position, double gap = 0, int seconds = 2,
            bool changing = false, double stream = 0, long generation = 1, bool accepted = true, double bar = 18,
            bool minimal = false, bool coverage = false, NbaFillTrajectory? fill = null, bool inferred = false,
            NbaGather? gather = null, string? motion = null, double? closest = null)
        {
            _clock += seconds * Stopwatch.Frequency;
            long tick = Stopwatch.Frequency / 1000;
            int id = ++_id;
            long press = _clock - 500 * tick;
            short atPress = motion == "sprint" ? short.MaxValue : (short)0;
            var trigger = new VisionTriggerSample(press, 0, 0, 0, atPress);
            if (motion is not null)
            {
                var polls = new List<VisionMovementSample>();
                for (int age = 500; age >= 0; age -= 5)
                {
                    bool running = motion switch
                    {
                        "sprint" => true, "stop" => age > 240, "old" => age > 350,
                        "noise" => age == 120, _ => false
                    };
                    polls.Add(new(press - age * tick, 0, running ? short.MaxValue : (short)0,
                        0, (byte)(motion == "sprint" && age >= 70 ? 255 : 0)));
                }
                trigger = trigger with { MovementHistory = polls };
            }
            var receipt = new VisionActionReceipt(id, generation, id, _clock, _clock + 46 * tick,
                _clock + 65 * tick, 54, .85, "key", "stream")
            {
                EligibleForFeedback = true, TriggerSample = trigger,
                ActualStartedTimestamp = _clock, ActualAnchorTimestamp = _clock + 46 * tick,
                CorrectionMs = Current, StreamDelayChanging = changing, StreamDelayAdjustmentMs = stream,
                StreamTelemetry = new("stable", "", true, 0, null, 3)
            };
            var opening = _evidence.Timing.Begin(new(default(ControllerState), _clock, generation, id, _clock, true)
                { TriggerSample = trigger }, "key", NbaShotTiming.Moving(trigger), scoreboard: coverage);
            if (gather is not null) opening = _evidence.Timing.LockGather(opening, "key", gather);
            for (int i = 0; i < 3; i++) opening = _evidence.Timing.ObserveGreen(opening, "key", minimal ? 0 : .3);
            if (position is not null)
                _evidence.Publish(new(generation, id, receipt.AnchorTimestamp, _clock - 90 * tick, position,
                    closest ?? (position == "short" ? gap : 0), gap, bar, 25, InferredCap: inferred, Fill: fill));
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
                MinimalMs != Current + (opening.MinimalGreen ? _evidence.Timing.Offset(opening, "key") :
                    opening.Competitive ? _evidence.Timing.LaneOffset(generation, "key", NbaShotTiming.MatchMinimal) :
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
            if (normal.Current != sign * (gap switch { 3 => .25, 5 => .5, _ => 2 }) ||
                normal.Current * sign > baseline.Current * sign)
                throw new Exception("A reliable strip failed to narrow a normal-shot step.");
            var conflict = new Fixture();
            for (int i = 0; i < 2; i++)
                conflict.Shot(shortShot ? "late" : "early", "unresolved", fill: strip);
            if (conflict.Current != 0 || conflict.Entry.GetProperty("normalTiming").GetProperty("pendingCount").GetInt32() != 0)
                throw new Exception("A normal grade contradicted by a reliable fill trace counted toward tuning.");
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
        Competitive();
        NormalTiming();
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
        foreach (string interruption in new[] { "opposed", "twice", "generation", "delay", "contradiction" })
        {
            s = new();
            s.Shot("excellent", "reversed", 11);
            if (interruption == "opposed") s.Shot("early", "short", 5);
            if (interruption == "twice") { s.Shot("excellent", "unresolved"); s.Shot("excellent", "unresolved"); }
            if (interruption == "contradiction") s.Shot("early", "reversed", 11);
            s.Shot("excellent", "reversed", 11, seconds: 52,
                generation: interruption == "generation" ? 2 : 1, stream: interruption == "delay" ? 2 : 0);
            if (s.Current != 0) throw new Exception($"Paired incompatible evidence across {interruption}.");
        }
        s = new();
        s.Shot("early", "short", 32, changing: true);
        if (s.Current != 0) throw new Exception("A settling stream trained timing.");
        s.Shot("early", "short", 32);
        if (s.Current != 8 || s.Baseline != 0) throw new Exception("A large confirmed shortfall needed a bounded session change.");
        s.Shot("late", "reversed", 32); s.Shot("late", "reversed", 32);
        if (s.Current != 7.5) throw new Exception("A reversal did not switch to fine timing.");
        for (int i = 0; i < 6; i++) s.Shot("excellent", "top", stream: 3);
        if (s.Baseline != 0) throw new Exception("A stream-specific offset contaminated the saved baseline.");
        s = new();
        s.Shot("early", "short", 6); s.Shot("early", "short", 6);
        if (s.Current != .5) throw new Exception("A small miss escalated.");
        s = new();
        s.Shot("early", "short", 32, bar: 36);
        if (s.Current != 0) throw new Exception("A zoomed meter used unscaled pixels.");
        s.Shot("early", "short", 32, bar: 36, accepted: false);
        s.Shot("early", "short", 32, bar: 36);
        if (s.Current != 0) throw new Exception("A rejected adjustment carried over.");
        Console.WriteLine("SUCCESS meter corrections, ambiguous finishes, session separation and baseline promotion.");
    }

    private static void NormalTiming()
    {
        // Recording 215534. Reproduce the stationary decisions from the two
        // verified +4.5 ms finishes to the first changed correction at #55.
        var s = new Fixture { Current = 4.5 };
        s.Shot("excellent", "top", 1);
        s.Shot("excellent", "top", 1);
        s.Shot("late", "reversed", 10);
        s.Shot("excellent", "top", 1);
        s.Shot("excellent", "reversed", 10);
        s.Shot("late", "reversed", 11);
        s.Shot("excellent", "top", 1);
        if (s.Current != 2.5) throw new Exception("The earlier reversal adjustment changed.");
        s.Shot("early", "short", 23, bar: 17.6, closest: 18);
        if (s.Current != 8.5) throw new Exception("The first clear shortfall changed.");
        s.Shot("early", "short", 23, bar: 17.4, closest: 18);
        if (s.Current != 14.5 || s.Entry.GetProperty("normalTiming").GetProperty("atLimit").GetBoolean())
            throw new Exception("An old top finish limited a subsequent measured adjustment.");
        foreach (bool coverage in new[] { false, true })
        {
            // #56–60 actually used +12.5. Replay windows at that setting
            // independently so a recorded grade never trains a new correction.
            FeedbackDecision Miss(int clip)
            {
                var (closest, peak, at, visible, masked) = clip switch
                {
                    57 => (12, 12, 195, 32, 8),
                    58 => (10, 11, 181, 31, 8),
                    59 => (11, 11, 175, 31, 10),
                    60 => (10, 11, 208, 30, 11),
                    _ => throw new ArgumentOutOfRangeException(nameof(clip))
                };
                return s.Shot("early", "unresolved", 15, bar: 17.5, closest: closest, coverage: coverage,
                    fill: new(peak, at, 15, 15 - peak, visible, masked, "unresolved", false));
            }
            s = new Fixture { Current = 12.5 };
            s.Shot("late", "unresolved", 9, coverage: coverage, fill: new(0, 208, 9, 9, 23, 18, "unresolved", false));
            Miss(57); Miss(58);
            var pending = s.Entry.GetProperty("normalTiming");
            if (s.Current != 12.5 || pending.GetProperty("pendingDirection").GetString() != "early" ||
                pending.GetProperty("pendingCount").GetInt32() != 2 || pending.GetProperty("requiredCount").GetInt32() != 3)
                throw new Exception("At one disputed correction, two Early grades should be pending.");
            if (!Miss(59).SessionOnly || s.Current != 13 || s.Baseline != 0)
                throw new Exception("A disputed normal shot did not adjust after three matching grades.");
            s = new Fixture { Current = 12.5 };
            Miss(59); Miss(60);
            if (s.Current != 14.5) throw new Exception("Repeated corroborated shortfalls stayed pinned.");

            foreach (int sign in new[] { -1, 1 })
            {
                string grade = sign > 0 ? "early" : "late", position = sign > 0 ? "short" : "reversed";
                foreach (var (gap, delta) in new[] { (2.65, .125), (3, .25), (5, .5), (7, 1d), (11, 2d) })
                {
                    s = new();
                    s.Shot(grade, position, gap, coverage: coverage);
                    s.Shot(grade, position, gap * 2, bar: 36, coverage: coverage);
                    if (s.Current != sign * delta) throw new Exception("Fine timing did not scale with the meter.");
                }
                s = new();
                s.Shot("excellent", position, 3);
                s.Shot("excellent", position, 11);
                if (s.Current != sign * .25) throw new Exception("The smaller measured error of the Excellent pair was ignored.");
                s = new();
                void MissBy(bool reverse)
                {
                    string result = reverse ? (sign > 0 ? "late" : "early") : grade;
                    for (int i = 0; i < 2; i++)
                        s.Shot(result, result == "early" ? "short" : "reversed", 16, coverage: coverage);
                }
                MissBy(false); MissBy(true); MissBy(false); MissBy(true);
                if (s.Current != sign * 3.625 || !s.Entry.GetProperty("message").GetString()!.Contains("3.625"))
                    throw new Exception("Normal reversals failed to narrow to half, quarter and eighth milliseconds.");
                for (int i = 0; i < 8; i++) MissBy(true);
                if (s.Current * sign > 0) throw new Exception("A stale bracket prevented normal timing from recovering.");

                s = new();
                for (int i = 0; i < 3; i++) s.Shot(grade, position, 32, coverage: coverage);
                if (s.Current != sign * 24 || s.Entry.GetProperty("normalTiming").GetProperty("atLimit").GetBoolean())
                    throw new Exception("A normal correction was restricted to its initial range.");
                for (int i = 0; i < 20; i++) s.Shot(grade, position, 32, coverage: coverage);
                if (s.Current != sign * 100 || !s.Entry.GetProperty("normalTiming").GetProperty("atLimit").GetBoolean())
                    throw new Exception("The automatic hard bound must remain in force.");
            }
        }
        Console.WriteLine("SUCCESS normal distance and coverage timing, fill precision, disputed results and absolute bounds.");
    }

    private static void Competitive()
    {
        // Match identification must be available before the first result banner.
        const int w = 1280, h = 720, stride = w * 4 + 16;
        byte[] pixels = new byte[h * stride];
        void Panel(int left, int right, int channel)
        {
            for (int y = 645; y < 690; y++)
                for (int x = left; x < right; x++) pixels[y * stride + x * 4 + channel] = 180;
        }
        Panel(430, 570, 2);
        if (NbaMatch.Scoreboard(pixels, w, h, stride)) throw new Exception("One color identified a scoreboard.");
        Panel(690, 815, 0);
        if (!NbaMatch.Scoreboard(pixels, w, h, stride)) throw new Exception("Missed the two score panels.");
        Panel(570, 690, 1);
        if (NbaMatch.Scoreboard(pixels, w, h, stride)) throw new Exception("Ignored the central shot clock.");
        var timing = new NbaShotTiming();
        timing.ObserveLayout(new(1, 7, 1, 10, 11, 12, 54, .85, "key", "run"), true);
        var context = new VisionSignalContext(default, 12, 7, 2, 12, true);
        if (!timing.Begin(context, "key", false).Competitive || timing.Begin(context, "other", false).Competitive ||
            timing.Begin(context with { SessionGeneration = 8 }, "key", false).Competitive)
            throw new Exception("Coverage carried across the wrong session or configuration.");
        long ms = Stopwatch.Frequency / 1000;
        var spike = new VisionTriggerSample(100 * ms, 0, 0, 0, 0)
        {
            MovementHistory = [new(65 * ms, 32767, 0, 0, 0), new(100 * ms, 0, 0, 0, 0)]
        };
        if (NbaMovement.Read(spike)?.QuickStop == true) throw new Exception("A single spike counted as sustained travel.");
        var s = new Fixture { Current = -1.5 };
        s.Shot("early", "unresolved", 15, coverage: true);
        s.Shot("early", null, seconds: 27, coverage: true);
        if (s.Current != 2.5) throw new Exception("Theater shots 2 and 3 did not confirm an Early pair.");
        s = new();
        s.Shot("early", "short", 11, coverage: true);
        s.Shot("early", "short", 11, seconds: 52, coverage: true);
        if (s.Current != 2) throw new Exception("Two competitive possessions did not form a pair.");
        s = new();
        s.Shot("early", "short", 11, coverage: true);
        s.Shot("early", "unresolved", coverage: true, motion: "stop", stream: 2);
        if (s.Entry.GetProperty("normalTiming").GetProperty("pendingCount").GetInt32() != 0)
            throw new Exception("A change in stream delay left an obsolete pending grade in another group.");
        s.Shot("early", "short", 11, coverage: true);
        if (s.Current != 0) throw new Exception("Timing paired results across a different stream delay.");
        foreach (int sign in new[] { 1, -1 })
        {
            s = new();
            string grade = sign > 0 ? "early" : "late", position = sign > 0 ? "short" : "reversed";
            void Miss() => s.Shot(grade, position, 32, coverage: true, seconds: 27);
            s.Shot("excellent", "top", coverage: true);
            s.Shot("excellent", "top", coverage: true);
            Miss(); Miss(); Miss();
            if (s.Current != sign * 24) throw new Exception("Measured misses stayed pinned at the old center.");
            for (int i = 0; i < 32; i++) Miss();
            if (s.Current != sign * 100) throw new Exception("The automatic hard bound must remain in force.");
        }

        s = new Fixture { Current = 6.5 };
        for (int i = 0; i < 6; i++) s.Shot("late", "unresolved", minimal: true);
        if (s.MinimalMs >= 0) throw new Exception("Missing negative seed for group separation test.");
        foreach (string kind in new[] { "sprint", "stop", "noise", "old" })
        {
            s.Shot("early", "unresolved", seconds: 32, minimal: true, coverage: true, motion: kind);
            string expected = kind switch { "sprint" => "match.sprintRelease", "stop" => "match.quickStop", _ => "match.minimalGreen" };
            if (s.Entry.GetProperty("calibrationGroup").GetString() != expected ||
                s.Entry.GetProperty("effectiveCorrectionMs").GetDouble() != 6.5 || s.Current != 6.5)
                throw new Exception($"Misrouted {kind} with a hidden cap.");
        }
        if (s.MinimalMs != 7.5) throw new Exception("Stationary competitive results did not learn independently.");
        s.Shot("early", "unresolved", seconds: 52, coverage: true, motion: "stop");
        if (s.Entry.GetProperty("nextMovingCorrectionMs").GetDouble() <= 6.5 || s.MinimalMs != 7.5)
            throw new Exception("The cap changed timing groups during a quick stop.");
        Console.WriteLine("SUCCESS competitive possessions, moving and contested shots, drift and absolute bounds.");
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
            for (int i = 0; i < 3; i++) s.Shot(grade, "unresolved", minimal: true, coverage: true);
            if (s.MinimalMs != 3.5 + sign * 3)
                throw new Exception("The first match copied the earlier minimal-green correction.");
            for (int i = 0; i < 28; i++) s.Shot(grade, "unresolved", minimal: true, coverage: true);
            var held = s.Shot(grade, "unresolved", minimal: true, coverage: true);
            if (s.MinimalMs != sign * 100 || !s.Minimal.GetProperty("atLimit").GetBoolean() ||
                !held.Message.Contains("limit") || s.Entry.GetProperty("adjustedTiming").GetBoolean())
                throw new Exception("Minimal-green timing did not respect the absolute automatic limit.");
            string opposite = sign < 0 ? "early" : "late";
            s.Shot(opposite, "unresolved", minimal: true, coverage: true);
            if (s.MinimalMs != sign * 100 || s.Minimal.GetProperty("pendingCount").GetInt32() != 1)
                throw new Exception("A reversal at the absolute limit skipped confirmation.");
            s.Shot(opposite, "unresolved", minimal: true, coverage: true);
            if (Math.Abs(s.MinimalMs) >= 100 || s.Minimal.GetProperty("atLimit").GetBoolean() || s.Current != 3.5)
                throw new Exception("A confirmed reversal could not move away from the absolute limit.");
        }

        // Preserve acceleration across a defensive possession.
        var f = new Fixture { Current = -1.5 };
        void Shot(string grade) => f.Shot(grade, "unresolved", minimal: true);
        for (int i = 0; i < 4; i++) Shot("late");
        f.Shot("late", "unresolved", minimal: true, seconds: 52);
        if (f.MinimalMs != -14.5) throw new Exception("A possession erased a confirmed run.");
        foreach (double expected in new[] { -18.5, -22.5, -26.5, -30.5 })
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

        foreach (string interrupted in new[] { "layout", "stream", "generation", "unclear", "contradiction", "top" })
        {
            f = new();
            Shot("late"); Shot("late");
            if (interrupted == "unclear") f.Shot("excellent", "unresolved", minimal: true);
            if (interrupted == "top") f.Shot("excellent", "top", minimal: true);
            if (interrupted == "contradiction") f.Shot("late", "short", 10, minimal: true);
            f.Shot("late", "unresolved", minimal: true, seconds: 52,
                stream: interrupted == "stream" ? 1 : 0, generation: interrupted == "generation" ? 2 : 1,
                coverage: interrupted == "layout");
            if (f.MinimalMs != (interrupted == "layout" ? 0 : interrupted == "generation" ? -2 : -3) || f.Minimal.GetProperty("pendingCount").GetInt32() != 1)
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
