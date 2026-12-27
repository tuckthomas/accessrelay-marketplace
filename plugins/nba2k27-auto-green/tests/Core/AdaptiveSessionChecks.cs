using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class AdaptiveSessionChecks
{
    private sealed class Fixture
    {
        private readonly NbaMeterEvidence _evidence = new();
        private readonly NbaFeedbackSession _policy;
        private VisionSettings _settings;
        private readonly bool _online;
        private int _id;
        private long _clock;
        internal double Current;
        internal JsonElement Entry { get; private set; }
        internal JsonElement Minimal => Entry.GetProperty("minimalGreenTiming");
        internal double MinimalMs => Minimal.GetProperty("correctionMs").GetDouble();
        // The size that was measured, before the limit on a single step.
        internal double Confirmed => Entry.GetProperty("confirmedMagnitudeMs").GetDouble();
        internal double Baseline => _settings.FeedbackCorrection("key", true);
        internal Fixture(bool? online = null, int required = 2, string mode = "", Nba2K27ShotProfile? profile = null)
        {
            _settings = VisionSettings.Default with
                { PluginAssistance = new NbaMeterSettings { ConsecutiveMissesRequired = required, GameMode = mode }.Export() };
            _online = online != false;
            _policy = new(_settings, _evidence, online, profile);
        }

        // Live assistance starts here. It lets learned timing survive a pause.
        internal void Start() => _evidence.Timing.StartPredictor("key", _settings, NbaMeterSettings.Read(_settings));
        internal FeedbackContext? LastShot;
        internal string? Notice;

        // Studio passes the last shot again, with the correction now in use.
        internal FeedbackDecision Review()
        {
            var context = LastShot! with
            {
                Receipt = LastShot.Receipt with { CorrectionMs = Current }, Settings = _settings, CurrentCorrectionMs = Current
            };
            var plan = _policy.ReviewLast(context) ?? throw new Exception("The plugin did not review the last shot.");
            if (plan.ProposedCorrectionMs is { } next)
            {
                if (!context.CanAdjust(next) || plan.SessionOnly) throw new Exception("The review cannot be saved.");
                Current = next;
                _settings = _settings.WithFeedbackCorrection("key", next);
                if (plan.AcceptTimingSettings?.Invoke() is { } combined)
                    _settings = _settings with { PluginAssistance = combined };
            }
            Entry = JsonSerializer.SerializeToElement(plan.Describe(Current, plan.Message), NbaMeterSettings.Json);
            if (!Entry.GetProperty("manualReview").GetBoolean()) throw new Exception("The review was recorded as another shot.");
            return plan;
        }

        internal FeedbackDecision Shot(string grade, string? position, double gap = 0, int seconds = 2,
            bool changing = false, double stream = 0, long generation = 1, bool accepted = true, double bar = 18,
            bool minimal = false, bool coverage = false, NbaFillTrajectory? fill = null, bool inferred = false,
            NbaGather? gather = null, string? motion = null, double? closest = null, double? lastLine = null, int samples = 25,
            double? speed = null, double? approachSpeed = null, int colorSamples = 3, bool labeled = true,
            double? retraction = null, bool discontinuous = false, bool corroborated = true,
            double? anchorFromHalfMs = null, VisionActionOutcome outcome = VisionActionOutcome.Completed,
            string? cancellationReason = null, StreamTelemetryAssessment? telemetry = null, double jitter = 0)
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
                ActualStartedTimestamp = _clock, ActualAnchorTimestamp = _clock + 46 * tick, AnchorLatenessMs = 0,
                Outcome = outcome, CancellationReason = cancellationReason, AppliedTimingJitterMs = jitter,
                CorrectionMs = Current, StreamDelayChanging = changing, StreamDelayAdjustmentMs = stream,
                StreamTelemetry = telemetry ?? new("stable", "", true, 0, null, 3)
            };
            var opening = _evidence.Timing.Begin(new(default(ControllerState), _clock, generation, id, _clock, true)
                { TriggerSample = trigger }, "key", NbaShotTiming.Moving(trigger), scoreboard: coverage, online: _online);
            if (gather is not null) opening = _evidence.Timing.LockGather(opening, "key", gather);
            for (int i = 0; i < colorSamples; i++) opening = _evidence.Timing.ObserveGreen(opening, "key", minimal ? 0 : .3);
            if (position is not null)
                _evidence.Publish(new(generation, id, receipt.AnchorTimestamp, _clock - 90 * tick, position,
                    closest ?? (position == "short" ? gap : 0), gap, bar, samples, InferredCap: inferred,
                    FillRetreatPx: corroborated && position == "reversed" ? gap - (closest ?? 0) : null,
                    LastWhiteLinePx: lastLine, Fill: fill, FillSpeedPxPerMs: speed, ApproachSpeedPxPerMs: approachSpeed,
                    RetractionSpeedPxPerMs: retraction, DiscontinuousRise: discontinuous)
                    { AnchorFromHalfMs = anchorFromHalfMs });
            var result = new ShotFeedbackAnalysis.ParsedBanner("rhythm", grade, "none", "RHYTHM", null,
                coverage || !labeled ? null : "25'0", coverage ? "Open" : null);
            var context = new FeedbackContext(receipt, result, _clock + Stopwatch.Frequency, 0, null,
                _settings, Current, true, true, null, null);
            LastShot = context;
            var plan = _policy.Evaluate(context);
            if (plan.ProposedCorrectionMs is { } proposed && accepted)
            {
                if (!context.CanAdjust(proposed)) throw new Exception("Proposed a blocked correction.");
                Current = proposed;
                if (!plan.SessionOnly)
                {
                    _settings = _settings.WithFeedbackCorrection("key", proposed);
                    if (plan.AcceptTimingSettings?.Invoke() is { } combined)
                        _settings = _settings with { PluginAssistance = combined };
                }
            }
            var entry = Entry = JsonSerializer.SerializeToElement(plan.Describe(Current, plan.Message), NbaMeterSettings.Json);
            Notice = plan.Notify?.Invoke(Current, accepted ? plan.Message : "Timing update was not applied.");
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

    // A single short Excellent holds timing. Two consecutive clean, uncontested
    // short Excellents gently nudge timing toward the rim (capped at +4 ms) and
    // reset the counter. Uncertain, contested, reversed, or near-rim finishes hold.
    private static void ClearlyShortExcellents()
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        foreach (int required in new[] { 1, 2, 5 })
        {
            var f = new Fixture(required: required) { Current = 36 };
            f.Shot("excellent", "short", 20.43, closest: 19.77, bar: 17.5, speed: .38);
            Check(f.Current == 36, $"A single short Excellent changed timing with required={required}: {f.Current}.");
            f.Shot("excellent", "short", 13.46, closest: 12.77, bar: 17.5, speed: .36);
            Check(f.Current > 36 && f.Current <= 40, $"Two consecutive short Excellents did not gently nudge toward the rim (required={required}): {f.Current}.");
            Check(f.Entry.GetProperty("adjustmentMethod").GetString() == "apexTrim",
                $"Expected apexTrim method (required={required}), got {f.Entry.GetProperty("adjustmentMethod").GetString()}.");
            double afterTrim = f.Current;
            // Counter resets after a trim, so a 3rd single short Excellent holds.
            f.Shot("excellent", "short", 13.46, closest: 12.77, bar: 17.5, speed: .36);
            Check(f.Current == afterTrim, $"A single short Excellent after apexTrim changed timing: {f.Current} (expected {afterTrim}).");
            // Uncertain short Excellents leave timing untouched.
            f.Shot("excellent", "short", 20, closest: 19.5, bar: 17.5, speed: .38, inferred: true);
            f.Shot("excellent", "short", 20, closest: 19.5, bar: 17.5, speed: .38, discontinuous: true);
            Check(f.Current == afterTrim, "An uncertain short Excellent changed timing.");
        }
        // Rim-near Excellents (< 3.5 px) and reversed Excellents hold unchanged.
        var nearRim = new Fixture(required: 1) { Current = 36 };
        nearRim.Shot("excellent", "short", 3.0, closest: 2.5, bar: 17.5, speed: .38);
        nearRim.Shot("excellent", "short", 3.0, closest: 2.5, bar: 17.5, speed: .38);
        Check(nearRim.Current == 36, $"Rim-near Excellents changed timing: {nearRim.Current}.");
        var reversed = new Fixture(required: 1) { Current = 36 };
        reversed.Shot("excellent", "reversed", 6, closest: 0, bar: 17.5, retraction: .5);
        reversed.Shot("excellent", "reversed", 6, closest: 0, bar: 17.5, retraction: .5);
        Check(reversed.Current == 36, $"Reversed Excellents changed timing: {reversed.Current}.");
        // Contested short Excellents hold unchanged.
        var contested = new Fixture(required: 1) { Current = 36 };
        contested.Shot("excellent", "short", 15, closest: 14, bar: 17.5, speed: .38, gather: PoseGatherChecks.Analyze("contest"));
        contested.Shot("excellent", "short", 15, closest: 14, bar: 17.5, speed: .38, gather: PoseGatherChecks.Analyze("contest"));
        Check(contested.Current == 36, $"Contested short Excellents changed timing: {contested.Current}.");
        // Known _late bracket bound prevents apexTrim from crossing or approaching a tight Late ceiling.
        var live = new NbaLiveTiming(coverage: true);
        var lateFinish = new NbaMeterFinish(1, 1, 100, 0, "reversed", 0, 10, 17.5, 25) { RetractionSpeedPxPerMs = .4 };
        var shortFinish = new NbaMeterFinish(1, 2, 100, 0, "short", 14, 14.5, 17.5, 25) { FillSpeedPxPerMs = .4 };
        live.Refine(new(38, 35.5, -2.5, ""), "late", false, 1, 1, lateFinish); // sets _late = 38
        live.Refine(new(36, 36, 0, ""), "excellent", false, 0, 1, shortFinish, allowApexTrim: true);
        var guarded = live.Refine(new(36, 36, 0, ""), "excellent", false, 0, 1, shortFinish, allowApexTrim: true);
        Check(guarded.DeltaMs == 0 && guarded.NextCorrectionMs == 36,
            $"apexTrim violated tight Late ceiling (room=2.0 ms): {guarded}");
        // Verify moving shots still nudge only after 2 clean short Excellents.
        var moving = new Fixture(required: 1) { Current = 36 };
        moving.Shot("excellent", "short", 20, closest: 19.5, bar: 17.5, speed: .38, motion: "sprint");
        Check(moving.Current == 36, "A single short moving Excellent changed shared timing.");
        // Known opposite bounds survive an intervening Excellent and narrow on reversal.
        var bracket = new Fixture(required: 1) { Current = 36 };
        bracket.Shot("early", "short", 10, closest: 9.5, bar: 17.5, speed: .4);
        Check(bracket.Current == 53.75, $"Expected first Early step 36 -> 53.75, got {bracket.Current}.");
        bracket.Shot("excellent", "top", .5, closest: 0, bar: 17.5, speed: .4);
        Check(bracket.Current == 53.75, $"Excellent moved bracketed timing: {bracket.Current}.");
        bracket.Shot("late", "reversed", 10, bar: 17.5, retraction: .4);
        Check(bracket.Current == 44.875, $"Opposing Late after Excellent did not narrow bracket to 44.875: {bracket.Current}.");
    }

    // What Studio shows over the game after a shot, and which results stay quiet.
    private static void ShotNotices()
    {
        static void Expect(string? expected, string? actual)
        { if (actual != expected) throw new Exception($"Shot notification was \"{actual}\" instead of \"{expected}\"."); }
        var folder = Directory.CreateTempSubdirectory("AccessRelay.ShotNotices.");
        try
        {
            var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Notices", 78, 85, "Base", "A", "B", true, "Push")
                { MeterTimingDirectory = folder.FullName };
            void Choose(object choices) => profile.ConfigureFeedbackPreferences(VisionSettings.Default,
                JsonSerializer.SerializeToElement(new { shotNotices = choices }));
            Fixture Start() => new(required: 2, profile: profile) { Current = 36 };
            void Short(Fixture x, string? motion = null, bool accepted = true) =>
                x.Shot("excellent", "short", 20.4, closest: 20, bar: 17.5, speed: .38, motion: motion, accepted: accepted);

            // By default only a changed timing appears. A short Excellent does not change timing.
            var f = Start();
            Short(f);
            Expect(null, f.Notice);
            f.Shot("early", "short", 20.4, closest: 20, bar: 17.5, speed: .38);
            Expect(null, f.Notice);
            f.Shot("early", "short", 20.4, closest: 20, bar: 17.5, speed: .38);
            Expect($"Early, 20 px short. Timing {f.Current - 36:0.###} ms later (+36 → +{f.Current:0.###} ms).", f.Notice);
            f.Shot("excellent", "top", bar: 17.5);
            Expect(null, f.Notice);
            if (f.Review() is not { Notify: null }) throw new Exception("A review was announced twice.");
            f = Start();
            f.Shot("early", "short", 20.4, closest: 20, bar: 17.5, speed: .38, motion: "sprint");
            f.Shot("early", "short", 20.4, closest: 20, bar: 17.5, speed: .38, motion: "sprint");
            Expect($"Early, 20 px short. Timing {f.Current - 36:0.###} ms later (+36 → +{f.Current:0.###} ms).", f.Notice);
            f = Start();
            f.Shot("early", "short", 20.4, closest: 20, bar: 17.5, speed: .38);
            f.Shot("early", "short", 20.4, closest: 20, bar: 17.5, speed: .38, accepted: false);
            Expect("Early, 20 px short. Timing update was not applied.", f.Notice);

            Choose(new { excellentHeld = true, missHeld = true });
            var recovered = new StreamTelemetryAssessment("degraded", "Timing adjustment skipped. Video recovered before this attempt.", false, 1, null, 3);
            f = Start();
            f.Shot("early", "short", 12, closest: 12, bar: 17.5, speed: .4, telemetry: recovered);
            Expect("Early, 12 px short. Timing adjustment skipped. Video recovered before this attempt.", f.Notice);
            f.Shot("early", "short", 12, closest: 12, bar: 17.5, speed: .4);
            Expect("Early, 12 px short. Holding timing at +36 ms. 1 of 2 matching Early grades.", f.Notice);
            f.Shot("late", "unresolved", 19.51, closest: 12.69, bar: 17.5, jitter: .5);
            Expect("Late. The meter did not show a clear reversal at the top. Release variation could explain the grade. Timing held.", f.Notice);
            Expect("Re-examined the last shot. The meter did not show a clear reversal at the top. Timing held.", f.Review().Message);
            f.Shot("late", "short", 8, speed: .4);
            Expect("Late, 8 px short. The measured finish and timing grade disagree. Timing held.", f.Notice);
            f.Shot("late", "unresolved", changing: true);
            Expect("Late. Stream delay is settling. Waiting for a stable shot before tuning.", f.Notice);
            Expect("Re-examined the last shot. Stream delay was changing during the shot. Timing held.", f.Review().Message);
            f = new Fixture(required: 1, profile: profile) { Current = 36 };
            f.Shot("late", "unresolved", 19.51, closest: 12.69, bar: 17.5, jitter: .089);
            Expect("Late. The meter did not show a clear reversal at the top. Holding timing at +36 ms. 1 of 2 matching Late grades.", f.Notice);
            var pending = f.Entry.GetProperty("normalTiming");
            if (pending.GetProperty("pendingCount").GetInt32() != 1 || pending.GetProperty("requiredCount").GetInt32() != 2)
                throw new Exception("The effective repeat-grade requirement was missing from diagnostics.");
            f.Shot("early", null, outcome: VisionActionOutcome.Cancelled,
                cancellationReason: "Video paused for at least 100 ms during this attempt.");
            Expect("Shot cancelled: Video paused for at least 100 ms during this attempt.", f.Notice);
            f = Start();
            f.Shot("excellent", "top", bar: 17.5);
            Expect("Excellent, at the top. Timing held at +36 ms.", f.Notice);
            f.Shot("early", "short", 12, closest: 12, bar: 17.5, speed: .4);
            Expect("Early, 12 px short. Holding timing at +36 ms. 1 of 2 matching Early grades.", f.Notice);
            f.Shot("early", "short", 12, closest: 12, bar: 17.5, speed: .4);
            Expect($"Early, 12 px short. Timing {f.Current - 36:0.###} ms later (+36 → +{f.Current:0.###} ms).", f.Notice);

            // Each choice keeps the others, survives a restart, and reaches another profile.
            Choose(new { missAdjusted = false });
            var other = profile with { Id = Guid.NewGuid(), Name = "Other" };
            if (other.ShotNotices != new NbaShotNotices(MissAdjusted: false, MissHeld: true, ExcellentHeld: true))
                throw new Exception($"Shot notification choices were not kept: {other.ShotNotices}.");
            Choose(new { enabled = false });
            f = Start();
            Short(f);
            Expect(null, f.Notice);
            // Cancelled shots surface a notice when enabled, and stay silent when disabled.
            f.Shot("late", null, outcome: VisionActionOutcome.Cancelled,
                cancellationReason: "The first qualified forecast left 162.9 ms.");
            Expect(null, f.Notice);
            Choose(new { enabled = true });
            f = Start();
            f.Shot("late", null, outcome: VisionActionOutcome.Cancelled,
                cancellationReason: "The first qualified forecast left 162.9 ms.");
            Expect("Shot cancelled: The first qualified forecast left 162.9 ms.", f.Notice);
            foreach (var invalid in new object[] { new { }, new { enabled = 1 }, new { other = true } })
            {
                try { Choose(invalid); }
                catch (InvalidDataException) { continue; }
                throw new Exception("An invalid shot notification choice was saved.");
            }
            File.WriteAllText(Path.Combine(folder.FullName, "shot-notices.config"), "{");
            if (profile.ShotNotices != new NbaShotNotices()) throw new Exception("A damaged file did not fall back to the defaults.");
        }
        finally { folder.Delete(recursive: true); }
    }

    // The player asks for one correction from the last measured gap.
    private static void ManualReview()
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        var f = new Fixture(required: 2) { Current = 50 };
        f.Shot("excellent", "short", 5.4, closest: 5, bar: 17.5, speed: .4);
        Check(f.Current == 50, "A small gap moved without a review.");
        f.Review();
        Check(f.Current == 62.5, $"The review did not close the measured gap: {f.Current}.");
        var again = f.Review();
        Check(again.ProposedCorrectionMs is null && f.Current == 62.5, "A second press repeated the same correction.");
        f.Shot("excellent", "short", 5.4, closest: 5, bar: 17.5, speed: .4);
        f.Review();
        Check(f.Current == 75, "The next shot could not be reviewed.");

        // A short Excellent holds automatically; manual review still closes the measured gap.
        f = new Fixture { Current = 36 };
        f.Shot("excellent", "short", 20.4, closest: 20, bar: 17.5, speed: .4);
        Check(f.Current == 36, "The short Excellent moved automatically.");
        f.Review();
        Check(f.Current == 86, $"The review did not close the measured gap: {f.Current}.");
        f.Shot("excellent", "top", bar: 17.5);
        Check(f.Current == 86 && f.Review().ProposedCorrectionMs is null, "A finish at the top moved.");

        // Past the top goes earlier. Unclear or contradictory readings hold.
        f = new Fixture { Current = 20 };
        f.Shot("excellent", "reversed", 6, closest: 0, bar: 17.5, retraction: .5);
        f.Review();
        Check(f.Current == 8, $"A shot past the top did not move earlier: {f.Current}.");
        var strip = new NbaFillTrajectory(0, 144.4, 20, 20, 18, 2, "reversed", true);
        f = new Fixture(required: 2) { Current = 20 };
        f.Shot("late", "unresolved", 19.7, closest: 0, bar: 17.5, fill: strip, speed: .4, jitter: .089);
        Check(f.Entry.GetProperty("meterFinish").GetString() == "reversed" && f.Current == 20,
            "The measured strip reversal was lost or bypassed the repeat-grade guard.");
        f.Review();
        Check(f.Current == -29.125 && f.Review().ProposedCorrectionMs is null,
            $"A corroborated strip reversal did not apply exactly once: {f.Current}.");
        f = new Fixture(required: 2) { Current = 20 };
        f.Shot("late", "unresolved", 12, closest: 0, bar: 17.5, fill: strip, speed: .4);
        Check(f.Review().ProposedCorrectionMs is null, "Mismatched return distances changed timing.");
        f.Shot("late", null);
        Check(f.Review().Message.Contains("No stable meter finish"), "A missing finish had no specific review reason.");
        var gray = new NbaMeterFinish(1, 1, 100, 0, "unresolved", 0, 6.16, 17.5, 18, InferredCap: true,
            StrokeShell: new(836, 553, 724, 21, .7, 616, null), ClosestFromAnchorMs: 108.5,
            Fill: new(1, 108.5, 7, 6, 14, 7, "reversed", true), FillSpeedPxPerMs: .4);
        Check(NbaLiveTiming.MeasureReview("late", gray, out _) is { DeltaMs: -15 } &&
            NbaLiveTiming.MeasureReview("late", gray with { ClosestFromAnchorMs = 125 }, out _) is null &&
            NbaLiveTiming.MeasureReview("late", gray with { StrokeShell = null }, out _) is null &&
            NbaLiveTiming.MeasureReview("late", gray with { DiscontinuousRise = true }, out _) is null,
            "A gray reversal needs a fitted shell and a simultaneous peak on both readings.");
        foreach (var shot in new Action<Fixture>[] {
            x => x.Shot("excellent", null),
            x => x.Shot("excellent", "short", 5, bar: 17.5, speed: .4, inferred: true),
            x => x.Shot("excellent", "unresolved", 9, closest: 5, bar: 17.5, speed: .4),
            x => x.Shot("late", "short", 5, bar: 17.5, speed: .4),
            x => x.Shot("excellent", "unresolved", 2.4, closest: .7, bar: 17.5, speed: .4) })
        {
            f = new Fixture(required: 3) { Current = 20 };
            shot(f);
            Check(f.Review().ProposedCorrectionMs is null && f.Current == 20, "An unclear finish moved the timing.");
        }

        // A moving shot corrects the shared mode timing directly.
        f = new Fixture { Current = 20 };
        f.Start();
        f.Shot("excellent", "short", 5.4, closest: 5, bar: 17.5, speed: .4, motion: "sprint");
        f.Review();
        Check(f.Current == 32.5, $"The review did not update shared timing: {f.Current}.");
        Check(f.Review().ProposedCorrectionMs is null, "A second press moved the timing again.");
        // Player controls start a new session generation. The reviewed shared timing persists.
        f.Shot("excellent", "top", bar: 17.5, motion: "sprint", generation: 2);
        Check(f.Entry.GetProperty("effectiveCorrectionMs").GetDouble() == 32.5, "The reviewed timing was lost.");
        // A reviewed timing is the player's choice. The next grade starts from it.
        f = new Fixture(required: 1) { Current = 50 };
        f.Shot("excellent", "short", 5.4, closest: 5, bar: 17.5, speed: .4);
        f.Review();
        f.Shot("late", "reversed", 6, closest: 0, bar: 17.5, retraction: .5);
        Check(f.Current < 62.5 && f.Current > 50, $"A Late after a review did not adjust normally: {f.Current}.");
    }

    private static void StripEvidence()
    {
        // Without a speed or learned response, both groups use FallbackMsPerWidth (24 ms per 18 px),
        // with minimal-green trims strictly bounded within ±MaxGroupTrimMs around shared timing.
        foreach (string grade in new[] { "early", "late" })
        foreach (var (gap, expectedNormal) in new[] { (3, 4.0), (5, 6.625), (8, 8.0), (16, 8.0) })
        {
            var f = new Fixture();
            bool shortShot = grade == "early";
            int sign = shortShot ? 1 : -1;
            var strip = new NbaFillTrajectory(shortShot ? gap : 0, 113, gap, shortShot ? 0 : gap, 17, 1,
                shortShot ? "short" : "reversed", true);
            for (int i = 0; i < 4; i++)
                f.Shot(grade, "unresolved", minimal: true, fill: strip, inferred: true);
            double expectedMin = Math.Clamp(-2 + sign * 3 * Math.Min(8, NbaLiveTiming.RoundedMagnitude(NbaLiveTiming.FallbackMsPerWidth * gap / 18d)),
                -NbaShotTiming.MaxGroupTrimMs, NbaShotTiming.MaxGroupTrimMs);
            if (f.Current != 0 || f.MinimalMs != expectedMin ||
                f.Entry.GetProperty("adjustmentMethod").GetString() != "proportional" ||
                !f.Entry.GetProperty("fillTrajectory").GetProperty("reliable").GetBoolean())
                throw new Exception($"The independent fill did not bound a minimal-green step (gap={gap}, cur={f.Current}, got={f.MinimalMs}, exp={expectedMin}, meth={f.Entry.GetProperty("adjustmentMethod").GetString()}).");
            var normal = new Fixture();
            for (int i = 0; i < 2; i++)
                normal.Shot(grade, "unresolved", fill: strip);
            if (normal.Current != sign * expectedNormal || normal.Entry.GetProperty("adjustmentMethod").GetString() != "proportional")
                throw new Exception($"Normal timing did not use the measured strip (got {normal.Current}, expected {sign * expectedNormal}).");
            var conflict = new Fixture();
            for (int i = 0; i < 2; i++)
                conflict.Shot(shortShot ? "late" : "early", "unresolved", fill: strip);
            if (conflict.Current != 0 || conflict.Entry.GetProperty("normalTiming").GetProperty("pendingCount").GetInt32() != 0)
                throw new Exception("A normal grade contradicted by a reliable fill trace counted toward tuning.");
        }
        var unconfirmed = new Fixture(required: 1);
        unconfirmed.Shot("excellent", "reversed", 10, corroborated: false);
        if (unconfirmed.Current != 0 || unconfirmed.Entry.GetProperty("effectiveTiming").GetString() != "unresolved")
            throw new Exception("A reversal label without evidence changed visible-green timing.");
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
        if (f.MinimalMs != -3) throw new Exception($"Minimal-green shots did not share their bounded trim history: {f.MinimalMs}.");
        f.Shot("late", "unresolved", minimal: true, gather: contest);
        if (f.MinimalMs != -5 || f.Entry.GetProperty("poseGroup").GetString() != "minimalGreen.stationary.contest" ||
            !f.Entry.GetProperty("poseLabelVerified").GetBoolean() ||
            f.Entry.GetProperty("gatherPose").GetProperty("samples").GetArrayLength() != 6)
            throw new Exception("A verified gather lost its shot label, samples or calibration.");
        f.Shot("early", "unresolved", gather: fade);
        f.Shot("early", "unresolved", gather: fade);
        if (f.Current <= 0 || f.MinimalMs != -5 + f.Current || f.Entry.GetProperty("timingGroup").GetString() != "pose")
            throw new Exception($"A fadeaway did not tune the unified shared timing or carry minimal-green trim (cur={f.Current}, min={f.MinimalMs}).");
        f.Shot("late", "unresolved", minimal: true, changing: true, gather: contest);
        if (f.Entry.GetProperty("poseLabelVerified").GetBoolean()) throw new Exception("Labeled an unvalidated release.");
    }

    internal static void Run()
    {
        StripEvidence();
        LearnedResponse();
        ClearlyShortExcellents();
        ManualReview();
        ShotNotices();
        SameRulesInEveryMode();
        NewTimingCatchesUp();
        TempoJitterAndCrossGroupOnlineCatchUp();
        CalibrationRegressionChecks.Run();
        SharedTimingCarriesGroups();
        ResponseNeedsEvidence();
        SharedCompetitiveTiming();
        ConfirmationCounts();
        DirectionalTiming();
        CompetitiveTravelTime();
        CompetitiveShortfalls();
        PoseHistory();
        MinimalGreenRuns();
        Competitive();
        NormalTiming();
        var s = new Fixture();
        s.Shot("late", "reversed", 11);
        var adjustment = s.Shot("late", "reversed", 10);
        if (s.Current != -8 || adjustment.SessionOnly || s.Baseline != s.Current)
            throw new Exception("A qualified reversal did not save its correction immediately.");
        for (int i = 0; i < 5; i++)
            if (s.Shot("excellent", "top").ProposedCorrectionMs != null || s.Baseline != -8)
                throw new Exception("An unchanged top finish repeated or replaced a saved correction.");
        foreach (string interruption in new[] { "opposed", "twice", "generation", "delay", "contradiction" })
        {
            s = new();
            s.Shot("late", "reversed", 11);
            if (interruption == "opposed") s.Shot("early", "short", 5);
            if (interruption == "twice") { s.Shot("excellent", "unresolved"); s.Shot("excellent", "unresolved"); }
            if (interruption == "contradiction") s.Shot("early", "reversed", 11);
            s.Shot("late", "reversed", 11, seconds: 52,
                generation: interruption == "generation" ? 2 : 1, stream: interruption == "delay" ? 2 : 0);
            if (s.Current != 0) throw new Exception($"Paired incompatible evidence across {interruption}.");
        }
        s = new();
        s.Shot("early", "short", 32, changing: true);
        if (s.Current != 0) throw new Exception("A settling stream trained timing.");
        s.Shot("early", "short", 32);
        if (s.Current != 0) throw new Exception("A large miss bypassed the configured confirmation count.");
        s.Shot("early", "short", 32);
        if (s.Current != 8 || s.Baseline != s.Current) throw new Exception("A confirmed shortfall did not save its capped correction.");
        s.Shot("late", "reversed", 32); s.Shot("late", "reversed", 32);
        if (s.Current != 4 || s.Entry.GetProperty("bracketDecision").GetString() != "narrowed")
            throw new Exception("A reversal did not bisect the 8 ms interval.");
        for (int i = 0; i < 6; i++) s.Shot("excellent", "top", stream: 3);
        if (s.Baseline != 4) throw new Exception("A stream-specific offset contaminated the saved correction.");
        s = new();
        s.Shot("early", "short", 6); s.Shot("early", "short", 6);
        if (s.Current != 8) throw new Exception("A six-pixel miss lost its proportional correction.");
        s = new();
        s.Shot("early", "short", 32, bar: 36);
        if (s.Current != 0) throw new Exception("A zoomed meter used unscaled pixels.");
        s.Shot("early", "short", 32, bar: 36, accepted: false);
        s.Shot("early", "short", 32, bar: 36);
        if (s.Current != 0) throw new Exception("A rejected adjustment carried over.");
        Console.WriteLine("SUCCESS meter corrections, ambiguous finishes, session separation and immediate timing saves.");
    }

    private static void LearnedResponse()
    {
        // The error falls by 0.125 width when the handoff moves 6 ms later.
        // A single comparison is insufficient. The third setting confirms
        // 48 ms per width, so the remaining 0.0625 width needs 3 ms.
        // Two earlier successes keep these steps at their measured size.
        var f = new Fixture(required: 1);
        f.Shot("excellent", "top"); f.Shot("excellent", "top");
        f.Shot("early", "short", 18, bar: 72, anchorFromHalfMs: 30);
        f.Shot("early", "short", 9, bar: 72, anchorFromHalfMs: 36);
        if (f.Current != 9 || f.Entry.GetProperty("adjustmentMethod").GetString() != "proportional")
            throw new Exception($"One unreplicated comparison displaced the initial response: {f.Current}.");
        f.Shot("early", "short", 4.5, bar: 72, anchorFromHalfMs: 39);
        if (f.Current != 12 || f.Baseline != 12 || f.Entry.GetProperty("adjustmentMethod").GetString() != "learned" ||
            f.Entry.GetProperty("releaseResponse").GetProperty("msPerWidth").GetDouble() != 48)
            throw new Exception($"Confirmed handoff measurements did not replace the initial response: {f.Current}.");

        // Observed travel falls by 2 ms for each 1 ms of handoff. Three settings
        // move the response toward one half without trusting them completely.
        f = new Fixture(required: 1);
        foreach (double setting in new[] { 0d, 40, 88 })
        {
            if (f.Current != setting) throw new Exception($"Learning started from {f.Current} instead of {setting}.");
            f.Shot("early", "short", 100 - setting, speed: .5, anchorFromHalfMs: 30 + setting);
        }
        double gain = f.Entry.GetProperty("releaseResponse").GetProperty("travelGain").GetDouble();
        if (gain is <= .5 or >= .9 || f.Confirmed != 24 * gain || f.Entry.GetProperty("adjustmentMethod").GetString() != "learnedTravel" ||
            f.Entry.GetProperty("fillTravelMs").GetDouble() != 24)
            throw new Exception($"The response fit lost the observed speed or the raw travel time: {gain}.");
    }

    private static void SameRulesInEveryMode()
    {
        foreach (string mode in Nba2K27GameModes.All.Select(mode => mode.Id).Append(""))
        foreach (bool online in new[] { true, false })
        {
            // The game's Excellent grade ends a miss streak, even if the streamed fill missed the peak.
            foreach (string position in new[] { "short", "reversed" })
            {
                var graded = new Fixture(online, mode: mode);
                string miss = position == "short" ? "early" : "late";
                void Excellent() => graded.Shot("excellent", position, 6, closest: position == "short" ? 6 : 0,
                    coverage: online, speed: .5, retraction: .5);
                graded.Shot(miss, position, 10, coverage: online, speed: .5, retraction: .5);
                Excellent();
                if (graded.Entry.GetProperty("effectiveTiming").GetString() != "excellent")
                    throw new Exception($"An Excellent grade was relabeled in mode '{mode}'.");
                if (Nba2K27GameModes.Find(mode) is { TeamSize: int size } format &&
                    (graded.Entry.GetProperty("teamSize").GetInt32() != size ||
                     graded.Entry.GetProperty("venue").GetString() != format.Venue ||
                     graded.Entry.GetProperty("gameMode").GetString() != format.Id))
                    throw new Exception($"Shot history lost team size or venue for '{mode}'.");
                graded.Shot(miss, position, 10, coverage: online, speed: .5, retraction: .5);
                Excellent();
                if (graded.Current != 0) throw new Exception($"A single Excellent moved timing in mode '{mode}': {graded.Current}.");
                Excellent();
                if (position == "reversed")
                {
                    if (graded.Current != 0) throw new Exception($"Reversed Excellent grades moved timing in mode '{mode}': {graded.Current}.");
                }
                else
                {
                    if (graded.Current is <= 0 or > NbaLiveTiming.ShortExcellentMaxStepMs ||
                        graded.Entry.GetProperty("adjustmentMethod").GetString() != "apexTrim")
                        throw new Exception($"Repeated clean short Excellents did not apex-trim gently in mode '{mode}': {graded.Current} ({graded.Entry.GetProperty("adjustmentMethod").GetString()}).");
                }
            }
            // One bad reading is damped and capped even on an unproven setup.
            var capped = new Fixture(online, required: 1, mode: mode);
            capped.Shot("early", "short", 30, coverage: online, speed: .5);
            if (capped.Current != 40 || capped.Entry.GetProperty("bracketDecision").GetString() != "stepLimited")
                throw new Exception($"A large miss was not limited in mode '{mode}': {capped.Current}.");
            // Normal moving/quick-stop shots tune the shared mode latency directly.
            var groups = new Fixture(online: true, required: 1, mode: mode);
            groups.Shot("early", "short", 20, coverage: true, motion: "stop", speed: .5);
            if (groups.Current != 30)
                throw new Exception($"A quick-stop miss did not tune shared mode timing in mode '{mode}': {groups.Current}.");
        }
        Console.WriteLine("SUCCESS every game mode shares the same grading, step limit and shot-group rules.");
    }

    private static void NewTimingCatchesUp()
    {
        const double window = 15, speed = .5;
        foreach (string mode in new[] { "theater", "street-kings", "" })
        foreach (var (start, target, required, allowed) in new[]
            { (0d, 90d, 1, 6), (0d, 90d, 2, 7), (0d, -60d, 1, 6), (0d, -60d, 2, 7) })
        {
            var f = new Fixture(mode: mode, required: required) { Current = start };
            int misses = 0;
            double furthest = 0;
            void Miss()
            {
                double need = target - f.Current;
                // A shortfall shows most of the distance. A reversal shows only
                // a few milliseconds of it, however late the release was.
                if (need > 0) f.Shot("early", "short", need * .85 * speed, speed: speed);
                else f.Shot("late", "reversed", 3, speed: speed, retraction: speed);
                furthest = Math.Max(furthest, Math.Sign(target) * (f.Current - target));
            }
            while (Math.Abs(target - f.Current) > window && misses++ < 20) Miss();
            if (misses > allowed || furthest > window)
                throw new Exception($"New timing took {misses} misses toward {target} ms and passed it by {furthest} ms.");
            // Once the setting is proven, one bad reading is limited again.
            f.Shot("excellent", "top"); f.Shot("excellent", "top");
            double proven = f.Current;
            for (int i = 0; i < required; i++) f.Shot("early", "short", 30, speed: speed);
            if (f.Current != proven + 8 || f.Entry.GetProperty("bracketDecision").GetString() != "stepLimited")
                throw new Exception($"A proven setting moved from {proven} to {f.Current} ms after a miss.");
            for (int i = 0; i < 2; i++) f.Shot("early", "short", 30, speed: speed);
            if (f.Current != proven + 24) throw new Exception("Later misses on a proven setting exceeded the step limit.");
        }
        // Without a fill speed, FallbackMsPerWidth (24 ms/width) still accelerates safely on repeated misses.
        var untimed = new Fixture();
        for (int i = 0; i < 5; i++) untimed.Shot("early", "short", 9);
        if (untimed.Current != 8 + 12 + 16 + 16) throw new Exception($"Shots without a speed moved to {untimed.Current} ms.");
        // Measured shortfalls scale proportionally on miss #1, accelerate on miss #2, and respect opposing bounds.
        var mixed = new Fixture(required: 1);
        mixed.Shot("early", "short", 30, speed: speed);
        if (mixed.Current != 40) throw new Exception($"The first reading in a new setup moved to {mixed.Current} instead of 40.");
        mixed.Shot("early", "short", 30, speed: speed);
        if (mixed.Current != 88) throw new Exception($"A second matching miss moved to {mixed.Current} instead of 88.");
        mixed.Shot("late", "reversed", 10, speed: speed, retraction: speed);
        if (mixed.Current != 68) throw new Exception($"An opposite grade moved to {mixed.Current} instead of 68.");
        Console.WriteLine("SUCCESS new setups reach their base timing in a few misses, then return to limited steps.");
    }

    private static void SharedTimingCarriesGroups()
    {
        foreach (string mode in Nba2K27GameModes.All.Select(mode => mode.Id))
        {
            var f = new Fixture(online: true, required: 1, mode: mode);
            f.Shot("early", "short", 5, speed: .5, coverage: true, motion: "stop");
            f.Shot("excellent", "top", coverage: true, motion: "stop");
            f.Shot("early", "short", 2, speed: .5, coverage: true);
            double shared = f.Current;
            f.Shot("excellent", "top", coverage: true, motion: "stop");
            if (shared <= 0 || f.Entry.GetProperty("effectiveCorrectionMs").GetDouble() != shared)
                throw new Exception($"A standing correction drifted from quick-stop timing in mode '{mode}'.");
        }
        Console.WriteLine("SUCCESS standing corrections carry every learned shot type in every mode.");
    }

    private static void ResponseNeedsEvidence()
    {
        var response = new NbaReleaseResponse();
        const double speed = .4;
        NbaReleaseEstimate Early(double correction, double travelMs, double scatter = 0) =>
            response.Observe(correction, 0, "early", "short", new(1, 1, 1, 2, "short", travelMs * speed, travelMs * speed, 18, 25)
                { FillSpeedPxPerMs = speed, AnchorFromHalfMs = 60 + correction + scatter });
        // Readings vary by about 9 ms between identical shots. Small moves cannot explain that.
        NbaReleaseEstimate estimate = null!;
        foreach (var (correction, travel) in new[] { (0d, 60d), (0, 58), (2, 30), (2, 32), (3.5, 14), (3.5, 16) })
            estimate = Early(correction, travel);
        if (estimate.TravelGain is not null || estimate.TravelPairs != 0)
            throw new Exception($"Settings less than 4 ms apart produced a response of {estimate.TravelGain}.");
        // A little evidence moves the response a little. More evidence moves it further.
        response = new();
        foreach (double correction in new[] { 0d, 8, 16 }) estimate = Early(correction, 80 - 1.4 * correction);
        double few = estimate.TravelGain ?? 1;
        foreach (double correction in new[] { 24d, 32, 40, 48 }) estimate = Early(correction, 80 - 1.4 * correction);
        double many = estimate.TravelGain ?? 1;
        if (few is >= 1 or <= .8 || many >= few || many < 1 / 1.4)
            throw new Exception($"The response did not settle gradually: {few} then {many}.");
        // An extreme positive fall stays clamped within [0.5, 1.5].
        response = new();
        for (int i = 0; i < 8; i++) estimate = Early(10 * i, 440 - 60d * i);
        if (estimate.TravelGain is not (>= .5 and <= 1.5))
            throw new Exception($"An extreme response escaped its limits: {estimate.TravelGain}.");
        // Contradictory evidence (later releases increasing shortfall) must disable learned multipliers.
        response = new();
        for (int i = 0; i < 8; i++) estimate = Early(10 * i, 40 + 10 * i);
        if (estimate.TravelGain is not null || estimate.MsPerWidth is not null)
            throw new Exception($"Contradictory response produced multipliers (travel={estimate.TravelGain}, width={estimate.MsPerWidth}).");
        Console.WriteLine("SUCCESS learned response ignores close settings, settles gradually and stays within limits.");
    }

    private static void SharedCompetitiveTiming()
    {
        // The rim and strip agree even though the cap disappeared. Opening
        // color must not determine the conversion from pixels to milliseconds.
        foreach (bool minimal in new[] { false, true })
        {
            var shot = new Fixture(online: true, required: 1);
            shot.Shot("early", "short", 18, closest: 17.75, speed: .4, inferred: true, bar: 17.5,
                coverage: true, minimal: minimal, fill: new(18, 180, 19, 1, 10, 14, "unresolved", false));
            if ((minimal ? shot.MinimalMs : shot.Current) != (minimal ? NbaShotTiming.MaxGroupTrimMs : 33.25) || shot.Confirmed != 44.375 ||
                shot.Entry.GetProperty("adjustmentMethod").GetString() != "travel")
                throw new Exception("An inferred rim discarded a corroborated shortfall.");
        }
        var f = new Fixture(online: true, required: 1);
        f.Shot("early", "short", 20, speed: .5, coverage: true, accepted: false);
        if (f.Current != 0 || f.Entry.GetProperty("adjustedTiming").GetBoolean())
            throw new Exception("A rejected update changed a timing group.");
        f.Shot("early", "short", 20, speed: .5, motion: "stop", coverage: true);
        if (f.Current != 30 || f.MinimalMs != 30 || f.Baseline != 30 || f.Confirmed != 40 ||
            f.Entry.GetProperty("effectiveCorrectionMs").GetDouble() != 0)
            throw new Exception("The quick stop did not tune the unified shared timing.");
        f.Shot("early", "short", 5, speed: .5, coverage: true);
        if (f.Current != 40 || f.MinimalMs != 40)
            throw new Exception("Standing timing lost its own measured adjustment.");
        f.Shot("excellent", "top", coverage: true, motion: "stop");
        if (f.Entry.GetProperty("effectiveCorrectionMs").GetDouble() != 40)
            throw new Exception("Quick-stop shot did not use the unified shared timing.");
        f.Shot("excellent", "top", coverage: true);
        f.Shot("early", "short", 10, speed: .5, coverage: true, motion: "sprint");
        if (f.Current != 48)
            throw new Exception("A sprint miss did not tune the unified shared timing.");
        f.Shot("excellent", "top", generation: 2);
        if (f.Entry.GetProperty("competitive").GetBoolean() ||
            f.Entry.GetProperty("effectiveCorrectionMs").GetDouble() != 48)
            throw new Exception("Practice and competitive stationary timing became separate.");
    }

    private static void ConfirmationCounts()
    {
        foreach (int required in new[] { 1, 2, 3, 5 })
        foreach (bool online in new[] { true, false })
        foreach (bool minimal in new[] { false, true })
        foreach (bool late in new[] { false, true })
        {
            var f = new Fixture(online, required);
            double initial = minimal && !online ? -2 : 0;
            for (int n = 1; n <= required + 1; n++)
            {
                f.Shot(late ? "late" : "early", late ? "reversed" : "short", 10,
                    minimal: minimal, coverage: true, speed: n > required ? .4 : .5,
                    retraction: late ? n > required ? .4 : .5 : null,
                    fill: new(late ? 0 : 10, 110, 10, late ? 10 : 0, 15, 0, late ? "reversed" : "short", true));
                var state = minimal ? f.Minimal : f.Entry.GetProperty("normalTiming");
                // A second matching miss speeds up standing timing that has never worked;
                // minimal-green trims remain strictly bounded within ±MaxGroupTrimMs.
                double firstStep = minimal ? 8 : late ? 12 : 15;
                double secondStep = minimal ? 8 : 25;
                double rawChange = n < required ? 0 : n == required ? firstStep : firstStep + secondStep;
                double expected = minimal ? Math.Clamp(initial + (late ? -rawChange : rawChange), -NbaShotTiming.MaxGroupTrimMs, NbaShotTiming.MaxGroupTrimMs)
                    : initial + (late ? -rawChange : rawChange);
                if ((minimal ? f.MinimalMs : f.Current) != expected ||
                    state.GetProperty("requiredCount").GetInt32() != required ||
                    state.GetProperty("pendingCount").GetInt32() != (n < required ? n : 0) ||
                    state.GetProperty("consecutiveMisses").GetInt32() != n ||
                    f.Entry.GetProperty("competitive").GetBoolean() != online)
                    throw new Exception($"Incorrect correction or status at {n} with threshold {required}.");
            }
            f.Shot(late ? "early" : "late", "unresolved", minimal: minimal, coverage: true);
            if (f.Entry.GetProperty("adjustedTiming").GetBoolean() != (required == 1))
                throw new Exception("Changing direction did not start a new count.");
            f.Shot("excellent", "top", minimal: minimal, coverage: true);
            f.Shot("early", "short", 10, minimal: minimal, coverage: true, speed: .5);
            if (f.Entry.GetProperty("adjustedTiming").GetBoolean() != (required == 1))
                throw new Exception("A verified top did not reset the streak.");
        }
        foreach (bool labeled in new[] { true, false })
        {
            var practice = new Fixture(online: true, required: 1);
            practice.Shot("early", "short", 10, speed: .5, labeled: labeled);
            if (practice.Current != 15 || practice.Confirmed != 20 || practice.Entry.GetProperty("adjustmentMethod").GetString() != "travel")
                throw new Exception("Practice or missing banner headings lost a measured adjustment.");
        }
        foreach (bool measuredFirst in new[] { true, false })
        foreach (bool missing in new[] { true, false })
        {
            var partial = new Fixture();
            for (int i = 0; i < 2; i++)
            {
                bool measured = (i == 0) == measuredFirst;
                partial.Shot("early", measured || !missing ? "short" : null, 10, minimal: true,
                    speed: measured ? .5 : null);
            }
            if (partial.MinimalMs != (missing ? -1 : NbaShotTiming.MaxGroupTrimMs) ||
                partial.Entry.GetProperty("adjustmentMethod").GetString() != (missing ? "grade" : "proportional"))
                throw new Exception($"A lone velocity estimate determined the size of a paired correction: {partial.MinimalMs}.");
        }
        var moving = new Fixture(online: true, required: 1);
        moving.Shot("early", "short", 12, coverage: true, speed: .5, motion: "stop", colorSamples: 0);
        if (moving.Baseline != moving.Current || moving.Current != 18 || moving.Confirmed != 24 ||
            moving.Entry.GetProperty("calibrationGroup").ValueKind != JsonValueKind.Null ||
            moving.Entry.GetProperty("adjustmentMethod").GetString() != "travel")
            throw new Exception("Missing color blocked a moving shot or isolated it from shared timing.");
        var disputed = new Fixture(required: 1);
        disputed.Shot("early", "short", 6);
        disputed.Shot("late", "reversed", 6);
        if (!disputed.Entry.GetProperty("adjustedTiming").GetBoolean())
            throw new Exception("Count one was ignored on a reversal.");
    }

    private static void DirectionalTiming()
    {
        foreach (bool online in new[] { true, false })
        foreach (bool minimal in new[] { true, false })
        {
            var f = new Fixture(online, required: 1);
            double Active() => minimal ? f.MinimalMs : f.Current;
            double start = minimal && !online ? -2 : 0;
            // Use the measured descent for reversals (>= 0.6 * riseSpeed).
            void Late(double? fall, bool jump = false) =>
                f.Shot("late", "reversed", 8, minimal: minimal, coverage: true, inferred: minimal,
                    fill: new(0, 150, 8, 8, 13, 4, "reversed", true),
                    speed: .8, approachSpeed: .6, retraction: fall, discontinuous: jump);
            Late(.5);
            if (Active() != (minimal ? -NbaShotTiming.MaxGroupTrimMs : start - 9.625) || f.Confirmed != 16 || f.Entry.GetProperty("timedShots").GetInt32() != 1 ||
                f.Entry.GetProperty("retractionSpeedPxPerMs").GetDouble() != .5 ||
                f.Entry.GetProperty("adjustmentSpeedSource").GetString() != "retraction")
                throw new Exception("Count one waited for another miss or used rising speed on a valid reversal.");
            Late(.64);
            if (Active() != (minimal ? -NbaShotTiming.MaxGroupTrimMs : start - 22.125) || f.Confirmed != 12.5)
                throw new Exception("The prior correction carried forward an old retraction speed.");
            // Without a retraction speed, fall back to the continuous rise speed.
            // On !minimal, sameDirection == 3 still enforces the searching floor (limit / 2 = 16).
            var beforeFallback = Active();
            Late(null, false);
            if (Active() != Math.Clamp(beforeFallback - (minimal ? 8 : 16), minimal ? -NbaShotTiming.MaxGroupTrimMs : double.NegativeInfinity, double.PositiveInfinity) ||
                f.Entry.GetProperty("fillTravelMs").GetDouble() != 10 ||
                f.Entry.GetProperty("adjustmentSpeedSource").GetString() != "endpoint" ||
                f.Entry.GetProperty("adjustmentMethod").GetString() != "travel")
                throw new Exception("A continuous reversal without retraction speed did not use rise velocity.");
            // A discontinuous rise still blocks any travel-time estimate.
            Late(.5, true);
            if (f.Entry.GetProperty("fillTravelMs").ValueKind != JsonValueKind.Null ||
                f.Entry.GetProperty("adjustmentMethod").GetString() != "proportional")
                throw new Exception("A discontinuous reversal borrowed a velocity estimate.");
            foreach (bool missingFirst in new[] { true, false })
            {
                f = new Fixture(online);
                void Missing() => f.Shot("late", null, minimal: minimal, coverage: true);
                if (missingFirst) { Missing(); Late(.5); } else { Late(.5); Missing(); }
                if (Active() >= start || Active() == start - 8 ||
                    f.Entry.GetProperty("adjustmentMethod").GetString() != "grade" ||
                    f.Entry.GetProperty("timedShots").GetInt32() != 1)
                    throw new Exception("A single measured reversal dictated a paired timing change.");
                double prior = Active();
                Late(.64);
                if (Active() != Math.Clamp(prior - (minimal ? 8 : 12.5), minimal ? -NbaShotTiming.MaxGroupTrimMs : double.NegativeInfinity, double.PositiveInfinity) || f.Confirmed != 12.5 || f.Entry.GetProperty("timedShots").GetInt32() != 1)
                    throw new Exception("A confirmed streak required a second pair or reused an old estimate.");
            }
            f = new Fixture(online, required: 3);
            Late(.5); Late(null);
            if (Active() != start) throw new Exception("Two measurements bypassed the selected count.");
            Late(.64);
            if (Active() != (minimal ? -NbaShotTiming.MaxGroupTrimMs : start - 8) || f.Confirmed != 10 || f.Entry.GetProperty("measuredShots").GetInt32() != 3 ||
                f.Entry.GetProperty("timedShots").GetInt32() != 3)
                throw new Exception("A longer streak lost the smallest of its timed estimates.");
        }
        Console.WriteLine("SUCCESS independent rise and retreat timing, corroboration and immediate tuning.");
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
        if (s.Current != 4.5) throw new Exception("An Excellent grade did not end the reversal streak.");
        s.Shot("early", "short", 23, bar: 17.6, closest: 18);
        if (s.Current != 4.5) throw new Exception("The first shortfall skipped confirmation.");
        s.Shot("early", "short", 23, bar: 17.6, closest: 18);
        if (s.Current != 12.5) throw new Exception("The confirmed shortfall lost its capped gap.");
        s.Shot("early", "short", 23, bar: 17.4, closest: 18);
        if (s.Current != 20.5)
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
            s = new Fixture(required: 3) { Current = 12.5 };
            s.Shot("late", "unresolved", 9, coverage: coverage, fill: new(0, 208, 9, 9, 23, 18, "unresolved", false));
            Miss(57); Miss(58);
            var pending = s.Entry.GetProperty("normalTiming");
            if (s.Current != 12.5 || pending.GetProperty("pendingDirection").GetString() != "early" ||
                pending.GetProperty("pendingCount").GetInt32() != 2 || pending.GetProperty("requiredCount").GetInt32() != 3)
                throw new Exception("At one disputed correction, two Early grades should be pending.");
            if (Miss(59).SessionOnly || s.Current != 20.5 || s.Baseline != s.Current)
                throw new Exception("A disputed normal shot did not adjust after three matching grades.");
            s = new Fixture { Current = 12.5 };
            Miss(59); Miss(60);
            if (s.Current != 20.5) throw new Exception("Repeated corroborated shortfalls stayed pinned.");

            foreach (int sign in new[] { -1, 1 })
            {
                string grade = sign > 0 ? "early" : "late", position = sign > 0 ? "short" : "reversed";
                foreach (var (gap, expected) in new[] { (2.65, 3.5), (3, 4.0), (5, 6.625), (7, 8.0), (11, 8.0) })
                {
                    s = new();
                    s.Shot(grade, position, gap, coverage: coverage);
                    s.Shot(grade, position, gap * 2, bar: 36, coverage: coverage);
                    if (s.Current != sign * expected) throw new Exception($"Fine timing did not scale with the meter (got {s.Current}, expected {sign * expected}).");
                }
                s = new();
                s.Shot("excellent", position, 3);
                s.Shot("excellent", position, 11);
                if (s.Current != 0) throw new Exception("A pair of Excellent grades moved timing.");
                s = new();
                void MissBy(bool reverse)
                {
                    string result = reverse ? (sign > 0 ? "late" : "early") : grade;
                    for (int i = 0; i < 2; i++)
                        s.Shot(result, result == "early" ? "short" : "reversed", 16, coverage: coverage);
                }
                foreach (var (reverse, target) in new[] { (false, 8.0), (true, 4.0), (false, 6.0), (true, 5.0) })
                {
                    MissBy(reverse);
                    if (s.Current != sign * target) throw new Exception($"Normal reversals did not bisect the remaining interval (got {s.Current}, expected {sign * target}).");
                }
                for (int i = 0; i < 8; i++) MissBy(true);
                if (s.Current * sign > 0) throw new Exception("A stale bracket prevented normal timing from recovering.");

                s = new();
                for (int i = 0; i < 3; i++) s.Shot(grade, position, 32, coverage: coverage);
                if (s.Current != sign * 24)
                    throw new Exception($"A normal correction was restricted to its initial range (got {s.Current}).");
                for (int i = 0; i < 20; i++) s.Shot(grade, position, 32, coverage: coverage);
                if (s.Current != sign * (24 + 20 * 32))
                    throw new Exception($"The tuner clipped accumulated distance-based corrections (got {s.Current}).");
            }
        }
        Console.WriteLine("SUCCESS normal distance and coverage timing, fill precision and disputed results.");
    }

    private static void CompetitiveTravelTime()
    {
        foreach (bool late in new[] { false, true })
        foreach (bool minimal in new[] { false, true })
        foreach (bool hiddenTip in new[] { false, true })
        {
            var fixture = new Fixture(online: true) { Current = -1.5 };
            string grade = late ? "late" : "early", position = late ? "reversed" : "short";
            double expected = late ? -20 : 20, step = minimal ? Math.Sign(expected) * 8 : late ? -12 : 15;
            // At the same gap, both colors use the smaller of 25 and 20 ms.
            void Miss(double speed) => fixture.Shot(grade, position, 10, coverage: true, minimal: minimal,
                inferred: minimal, speed: hiddenTip ? null : speed, approachSpeed: hiddenTip ? speed : .8,
                retraction: late ? speed : null,
                fill: new(late ? 0 : 10, 110, 10, late ? 10 : 0, 15, 0, position, true));
            Miss(.4);
            if (fixture.Entry.GetProperty("adjustedTiming").GetBoolean())
                throw new Exception("A first small-gap result bypassed confirmation.");
            Miss(.5);
            if ((minimal ? fixture.MinimalMs : fixture.Current) != (minimal ? Math.Clamp(-1.5 + step, -1.5 - NbaShotTiming.MaxGroupTrimMs, -1.5 + NbaShotTiming.MaxGroupTrimMs) : -1.5 + step) ||
                Math.Abs(fixture.Entry.GetProperty("calculatedFillDeltaMs").GetDouble() - expected) > 1e-8 ||
                fixture.Entry.GetProperty("adjustmentMethod").GetString() != "travel" ||
                fixture.Entry.GetProperty("fillTravelMs").GetDouble() != 20 ||
                fixture.Entry.GetProperty("adjustmentSpeedSource").GetString() != (late ? "retraction" : hiddenTip ? "approach" : "endpoint") ||
                fixture.Entry.GetProperty("fillSpeedSource").GetString() != (hiddenTip ? "approach" : "endpoint"))
                throw new Exception("Competitive timing lost the corroborated travel estimate or its directional speed source.");

            foreach (var start in new[] { 95.125, 100, 100.125, 995.125, 1000 })
            {
                double previous = late ? -start : start;
                fixture = new Fixture(online: true) { Current = previous };
                Miss(.5);
                if ((minimal ? fixture.MinimalMs : fixture.Current) != previous)
                    throw new Exception("A prior correction bypassed the confirmation count.");
                Miss(.5);
                if ((minimal ? fixture.MinimalMs : fixture.Current) != Math.Clamp(previous + step, minimal ? previous - NbaShotTiming.MaxGroupTrimMs : double.NegativeInfinity, minimal ? previous + NbaShotTiming.MaxGroupTrimMs : double.PositiveInfinity))
                    throw new Exception("A measured adjustment was clipped or exceeded bounded minimal-green trim.");
                Miss(.5);
                double expected3 = minimal ? Math.Clamp(previous + 2 * step, previous - NbaShotTiming.MaxGroupTrimMs, previous + NbaShotTiming.MaxGroupTrimMs) : previous + step + expected;
                if ((minimal ? fixture.MinimalMs : fixture.Current) != expected3)
                    throw new Exception("Further measured changes stalled outside the old correction range.");
            }
        }
    }

    private static void CompetitiveShortfalls()
    {
        // Live shots 5 and 6 were both outside the tip scan. The recorded
        // strip was masked, but the wider scan followed the fill on both.
        var f = new Fixture { Current = -1.5 };
        void First() => f.Shot("early", "short", 30.257, bar: 17.439, closest: 24.985,
            minimal: true, coverage: true, inferred: true, lastLine: 2.5, samples: 24,
            fill: new(null, null, null, null, 0, 7, "unresolved", false));
        void Second() => f.Shot("early", "unresolved", 23, seconds: 30, bar: 17.439, closest: 22.662,
            minimal: true, coverage: true, inferred: true, lastLine: 15, samples: 30,
            fill: new(null, null, null, null, 0, 2, "unresolved", false));
        First();
        if (f.MinimalMs != -1.5 || f.Minimal.GetProperty("pendingCount").GetInt32() != 1)
            throw new Exception("One large minimal-green miss bypassed confirmation.");
        Second();
        if (f.MinimalMs != 4.5 || f.Current != -1.5 || f.Entry.GetProperty("minimalGreenDeltaMs").GetDouble() != 6 ||
            f.Entry.GetProperty("calibrationGroup").GetString() != "match.minimalGreen")
            throw new Exception($"The normalized gap fallback did not clamp minimal-green trim around shared timing: {f.MinimalMs}.");

        // The smaller measured miss sets the step regardless of order or scale.
        foreach (bool reverse in new[] { false, true })
        {
            f = new Fixture();
            void Large() => f.Shot("early", "short", 65, bar: 26, minimal: true, coverage: true, inferred: true);
            if (reverse) { First(); Large(); } else { Large(); First(); }
            if (f.MinimalMs != 6) throw new Exception($"The larger miss dominated the pair or escaped trim clamp: {f.MinimalMs}.");
            Large(); Large();
            if (f.MinimalMs != 6)
                throw new Exception("Minimal-green trim escaped ±MaxGroupTrimMs.");
        }

        foreach (var unreliable in new[] { "missing", "marker", "few readings", "near peak", "both unclear" })
        {
            f = new Fixture();
            if (unreliable == "both unclear") Second(); else First();
            f.Shot("early", unreliable == "missing" ? null : "unresolved", 23, minimal: true, coverage: true,
                inferred: true, closest: unreliable == "near peak" ? 2 : 22, lastLine: unreliable == "marker" ? 22 : null,
                samples: unreliable == "few readings" ? 3 : 24);
            if (f.MinimalMs != 1) throw new Exception($"An unreliable endpoint enlarged the step: {unreliable}.");
        }
        f = new Fixture();
        First();
        f.Shot("early", "short", 3, minimal: true, coverage: true, inferred: true,
            fill: new(3, 110, 3, 0, 15, 0, "short", true));
        if (f.MinimalMs != 4) throw new Exception($"A close finish lost its fine adjustment after a large miss: {f.MinimalMs}.");
        f = new Fixture();
        for (int i = 0; i < 2; i++)
            f.Shot("late", "unresolved", 24, minimal: true, coverage: true, inferred: true,
                fill: new(0, 110, 24, 24, 15, 0, "reversed", true));
        if (f.MinimalMs != -6) throw new Exception($"Two measured large reversals did not clamp to -6 ms trim: {f.MinimalMs}.");
        f = new Fixture();
        for (int i = 0; i < 2; i++) f.Shot("early", "short", 30, minimal: true, inferred: true);
        if (f.MinimalMs != 6) throw new Exception($"Practice minimal-green trim escaped +6 ms: {f.MinimalMs}.");

        // Keep geometry and timing units paired for each shot. Two gaps in
        // the same former band must yield distinct unrounded corrections.
        double Delta(double gap, double width, double rate, bool late = false)
        {
            var fixture = new Fixture();
            for (int i = 0; i < 2; i++)
                fixture.Shot(late ? "late" : "early", late ? "reversed" : "short", gap,
                    bar: width, minimal: true, coverage: true, speed: rate, retraction: late ? rate : null);
            var entry = fixture.Entry;
            if (entry.GetProperty("fillErrorPx").GetDouble() != gap ||
                entry.GetProperty("fillSpeedPxPerMs").GetDouble() != rate ||
                Math.Abs(entry.GetProperty("fillTravelMs").GetDouble() - gap / rate) > 1e-8)
                throw new Exception("The fill time was not calculated from this shot's distance and speed.");
            return Math.Sign(fixture.MinimalMs) * fixture.Confirmed;
        }
        double reference = Delta(24, 18, .5);
        if (reference != 48 || Delta(23, 18, .5) >= reference || Delta(24, 18, .6) >= reference ||
            Delta(24, 18, .4) <= reference || Delta(48, 36, 1) != reference || Delta(24, 18, .5, true) != -reference)
            throw new Exception("Timing did not respond to fill distance, speed, zoom or direction.");
        f = new Fixture();
        f.Shot("early", "short", 24, minimal: true, coverage: true, speed: .6);
        f.Shot("early", "short", 23, minimal: true, coverage: true, speed: .4);
        if (f.Confirmed != Delta(24, 18, .6))
            throw new Exception("A pair combined distance from one shot with speed from the other.");
        f = new Fixture(online: true, required: 1);
        f.Shot("early", "short", 24, coverage: true, speed: .5);
        const double standing = 36; // 24 px at .5 px/ms is 48 ms, damped 0.75x on miss #1
        if (f.Current != standing || f.Confirmed != 48) throw new Exception("Standing timing lost its measured travel time.");
        f.Shot("early", "short", 24, coverage: true, speed: .6, motion: "stop");
        if (f.Baseline != f.Current || f.Current != 76 || f.Confirmed != 40 ||
            f.Entry.GetProperty("calibrationGroup").ValueKind != JsonValueKind.Null)
            throw new Exception("Quick-stop timing did not tune the unified shared timing.");
        f = new Fixture(online: false);
        for (int i = 0; i < 2; i++) f.Shot("early", "short", 24, minimal: true, coverage: true, speed: .5);
        if (f.MinimalMs != 6 || f.Confirmed != 48 || f.Entry.GetProperty("competitive").GetBoolean() ||
            f.Entry.GetProperty("calibrationGroup").ValueKind != JsonValueKind.Null)
            throw new Exception("An offline shot lost its measured timing or inherited a match group.");

        // Offline recording 230432, attempts 69 and 71. Both scans agreed
        // even though the individual endpoint labels were unresolved.
        f = new Fixture(online: false) { Current = 56 };
        f.Shot("early", "unresolved", 17, closest: 12, bar: 17.1, coverage: true, approachSpeed: .350,
            fill: new(12, 207, 17, 5, 31, 7, "unresolved", false));
        f.Shot("early", "unresolved", 19, closest: 13, bar: 17.5, coverage: true, approachSpeed: .363,
            fill: new(13, 128, 19, 6, 32, 7, "unresolved", false));
        // The smaller travel estimate is 12 / .350, or 34.3 ms, damped 0.75x to 25.75 ms.
        if (f.Current != 81.75 || Math.Abs(f.Confirmed - 12 / .350) > 1e-8 || f.Entry.GetProperty("competitive").GetBoolean() ||
            f.Entry.GetProperty("adjustmentSpeedSource").GetString() != "approach")
            throw new Exception("The offline grade lost the smaller corroborated travel estimate.");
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
        if (s.Current != 8) throw new Exception("Two competitive possessions did not form a pair.");
        s = new();
        s.Shot("early", "short", 11, coverage: true);
        s.Shot("early", "unresolved", coverage: true, motion: "stop", stream: 2);
        if (s.Entry.GetProperty("normalTiming").GetProperty("pendingCount").GetInt32() != 1)
            throw new Exception("A change in stream delay did not reset the previous pending grade before starting a new one.");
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
            if (s.Current != sign * 16) throw new Exception("The third matching miss failed to adjust again.");
            for (int i = 0; i < 32; i++) Miss();
            if (s.Current != sign * 34 * 8) throw new Exception("Repeated match misses stopped adjusting.");
        }

        s = new Fixture { Current = 6.5 };
        for (int i = 0; i < 6; i++) s.Shot("late", "unresolved", minimal: true);
        if (s.MinimalMs != 6.5 - NbaShotTiming.MaxGroupTrimMs) throw new Exception($"Missing bounded negative trim: {s.MinimalMs}.");
        foreach (string kind in new[] { "sprint", "stop", "noise", "old" })
        {
            double beforeShared = s.Current;
            s.Shot("early", "unresolved", seconds: 32, minimal: true, coverage: true, motion: kind);
            string? expected = kind is "sprint" or "stop" ? null : "match.minimalGreen";
            string? actual = s.Entry.GetProperty("calibrationGroup").ValueKind == JsonValueKind.Null
                ? null : s.Entry.GetProperty("calibrationGroup").GetString();
            if (actual != expected || s.Entry.GetProperty("effectiveCorrectionMs").GetDouble() != beforeShared)
                throw new Exception($"Misrouted {kind} with a hidden cap (got {actual}, expected {expected}).");
        }
        if (s.Current != 8.5 || s.MinimalMs != 9.5)
            throw new Exception($"Expected sprint+stop to tune shared (8.5) and noise+old to tune match.minimalGreen trim (9.5), got shared={s.Current}, min={s.MinimalMs}.");
        s.Shot("early", "unresolved", seconds: 52, coverage: true, motion: "stop");
        if (s.Current <= 8.5 || s.MinimalMs != s.Current + 1)
            throw new Exception("A quick stop did not move shared timing and carry bounded minimal-green trim along.");
        Console.WriteLine("SUCCESS competitive possessions, moving and contested shots and drift.");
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
                double rawDist = n switch { 1 => 0, 2 => 1, _ => 3 + (n - 3) * 4 };
                double expected = Math.Clamp(1.5 + sign * rawDist, 3.5 - NbaShotTiming.MaxGroupTrimMs, 3.5 + NbaShotTiming.MaxGroupTrimMs);
                if (s.MinimalMs != expected || s.Current != 3.5 || s.Baseline != 3.5 ||
                    plan.ProposedCorrectionMs != (n == 1 ? (double?)3.5 : null))
                    throw new Exception($"Unexpected bounded minimal-green trim after {n} {grade} results: got {s.MinimalMs}, expected {expected}.");
            }
            for (int i = 0; i < 3; i++) s.Shot(grade, "unresolved", minimal: true, coverage: true);
            if (s.MinimalMs != 3.5 + sign * 3)
                throw new Exception("The first match copied the earlier minimal-green correction.");
            for (int i = 0; i < 28; i++) s.Shot(grade, "unresolved", minimal: true, coverage: true);
            var continued = s.Shot(grade, "unresolved", minimal: true, coverage: true);
            double clamped = 3.5 + sign * NbaShotTiming.MaxGroupTrimMs;
            if (s.MinimalMs != clamped || continued.Message.Contains("limit"))
                throw new Exception($"Minimal-green trim escaped ±{NbaShotTiming.MaxGroupTrimMs} ms bound: {s.MinimalMs}.");
            string opposite = sign < 0 ? "early" : "late";
            s.Shot(opposite, "unresolved", minimal: true, coverage: true);
            if (s.MinimalMs != clamped || s.Minimal.GetProperty("pendingCount").GetInt32() != 1)
                throw new Exception("A reversal after repeated misses skipped confirmation.");
            s.Shot(opposite, "unresolved", minimal: true, coverage: true);
            if (s.MinimalMs != clamped - sign * .5 || s.Current != 3.5)
                throw new Exception("A reversal did not bisect with its fine step.");
        }

        // Preserve acceleration across a defensive possession while clamped at ±6 ms trim.
        var f = new Fixture { Current = -1.5 };
        void Shot(string grade) => f.Shot(grade, "unresolved", minimal: true);
        for (int i = 0; i < 4; i++) Shot("late");
        f.Shot("late", "unresolved", minimal: true, seconds: 52);
        if (f.MinimalMs != -1.5 - NbaShotTiming.MaxGroupTrimMs) throw new Exception("Minimal-green trim did not clamp at -6 ms.");
        f = new();
        Shot("late"); Shot("late"); Shot("early");
        if (f.MinimalMs != -3 || f.Minimal.GetProperty("pendingDirection").GetString() != "early")
            throw new Exception("A reversal must first confirm the new direction.");
        Shot("early");
        if (f.MinimalMs != -2.5) throw new Exception("Opposing grades did not bisect the 1 ms interval.");
        Shot("late"); Shot("early"); Shot("late");
        if (f.MinimalMs != -2.5) throw new Exception("Alternating single grades moved the correction.");
        if (f.Minimal.GetProperty("pendingCount").GetInt32() != 1 ||
            f.Minimal.GetProperty("requiredCount").GetInt32() != 2 ||
            !f.Entry.GetProperty("message").GetString()!.Contains("1 of 2"))
            throw new Exception("A disputed correction overrode the selected count.");
        Shot("late");
        if (f.MinimalMs != -2.75 || f.Minimal.GetProperty("pendingCount").GetInt32() != 0)
            throw new Exception("A half-millisecond bracket failed to narrow.");
        Shot("early"); Shot("early");
        if (f.MinimalMs != -2.625 || !f.Entry.GetProperty("message").GetString()!.Contains("-2.625"))
            throw new Exception("A repeated reversal failed to resolve or report eighth-millisecond precision.");
        Shot("late"); Shot("early"); Shot("late");
        if (f.MinimalMs != -2.625) throw new Exception("Mixed evidence moved an eighth-millisecond setting.");
        for (int n = 0; n < 8; n++) Shot("late");
        if (f.MinimalMs != -NbaShotTiming.MaxGroupTrimMs || f.Current != 0) throw new Exception("Persistent misses failed to clamp trim cleanly.");
        f = new();
        Shot("late"); Shot("late"); Shot("slightlyLate");
        if (f.MinimalMs != -4) throw new Exception("A slight miss lost the confirmed direction.");
        Shot("slightlyLate"); Shot("slightlyLate"); Shot("slightlyLate");
        if (f.MinimalMs != -NbaShotTiming.MaxGroupTrimMs) throw new Exception("Matching slight misses exceeded trim bound.");

        f = new();
        Shot("late"); Shot("late");
        f.Shot("excellent", "unresolved", minimal: true);
        Shot("late");
        if (f.MinimalMs != -4) throw new Exception("A single inconclusive finish erased the confirmed direction.");
        foreach (string interrupted in new[] { "layout", "stream", "generation", "contradiction", "top" })
        {
            f = new();
            Shot("late"); Shot("late");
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
        if (f.MinimalMs != -3 || f.Current != -2) throw new Exception($"Groups did not retain bounded trims across shared updates (min={f.MinimalMs}, shared={f.Current}).");
        Console.WriteLine("SUCCESS minimal-green bounded ±6 ms trims, reversals and independent feedback statuses.");
    }

    private static void TempoJitterAndCrossGroupOnlineCatchUp()
    {
        string dir = Directory.CreateTempSubdirectory("nba-tempo-jitter-").FullName;
        try
        {
            const string key = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            var profile = Nba2K27ShotProfile.Create() with { UsesShotMeter = true, MeterTimingDirectory = dir };
            var settings = VisionSettings.Default with
            {
                PluginAssistance = new NbaMeterSettings { ConsecutiveMissesRequired = 1, GameMode = "theater" }.Export(),
            };
            var evidence = new NbaMeterEvidence();
            var policy = new NbaFeedbackSession(settings, evidence, online: true, profile: profile);
            double current = 0;
            long clock = 10 * Stopwatch.Frequency;
            long tick = Stopwatch.Frequency / 1000;
            int id = 0;

            JsonElement Eval(string grade, string tempo, string position, double gapPx, double speed,
                double timingJitterMs = 0, double tempoJitterMs = 0, bool isOutlier = false,
                string? motion = null, bool coverage = true, double? anchorFromHalfMs = null)
            {
                clock += 2 * Stopwatch.Frequency;
                int shotId = ++id;
                long press = clock - 500 * tick;
                var trigger = new VisionTriggerSample(press, 0, 0, 0, motion == "sprint" ? short.MaxValue : (short)0);
                if (motion == "stop")
                {
                    var polls = new List<VisionMovementSample>();
                    for (int age = 500; age >= 0; age -= 5)
                        polls.Add(new(press - age * tick, 0, age > 240 ? short.MaxValue : (short)0, 0, 0));
                    trigger = trigger with { MovementHistory = polls };
                }
                double strokeMs = 56 + tempoJitterMs;
                var receipt = new VisionActionReceipt(shotId, 1, shotId, clock, clock + 46 * tick,
                    clock + 65 * tick, strokeMs, .85, key, "stream")
                {
                    EligibleForFeedback = true,
                    TriggerSample = trigger,
                    ActualStartedTimestamp = clock,
                    ActualAnchorTimestamp = clock + 46 * tick,
                    AnchorLatenessMs = 0,
                    CorrectionMs = current,
                    TempoCorrectionMs = settings.TempoCorrectionMs,
                    AppliedTimingJitterMs = timingJitterMs,
                    AppliedTempoJitterMs = tempoJitterMs,
                    IsJitterOutlier = isOutlier,
                    StreamTelemetry = new("stable", "", true, 0, null, 3),
                };
                var opening = evidence.Timing.Begin(new(default(ControllerState), clock, 1, shotId, clock, true)
                    { TriggerSample = trigger }, key, NbaShotTiming.Moving(trigger), scoreboard: coverage, online: true);
                for (int i = 0; i < 3; i++) opening = evidence.Timing.ObserveGreen(opening, key, .3);
                evidence.Publish(new(1, shotId, receipt.AnchorTimestamp, clock - 90 * tick, position,
                    position == "short" ? gapPx : 0, gapPx, 18, 25)
                { FillSpeedPxPerMs = speed, AnchorFromHalfMs = anchorFromHalfMs, SourceWidth = 2560, SourceHeight = 1440 });
                var banner = new ShotFeedbackAnalysis.ParsedBanner("rhythm", grade, tempo, "RHYTHM", null,
                    coverage ? null : "25'0", coverage ? "Open" : null);
                var context = new FeedbackContext(receipt, banner, clock + Stopwatch.Frequency, 0, null,
                    settings, current, true, true, profile.Id, profile.Name);
                var plan = policy.Evaluate(context);
                if (plan.ProposedCorrectionMs is { } proposed)
                {
                    current = proposed;
                    settings = settings.WithFeedbackCorrection(key, proposed);
                    if (plan.AcceptTimingSettings?.Invoke() is { } combined)
                        settings = settings with { PluginAssistance = combined };
                }
                if (plan.ProposedTempoCorrectionMs is { } proposedTempo)
                    settings = settings.WithFeedbackTempoCorrection(key, proposedTempo) with { TempoCorrectionMs = proposedTempo };
                return JsonSerializer.SerializeToElement(plan.Describe(current, plan.Message), NbaMeterSettings.Json);
            }

            // 1. Tempo-jittered shots must keep one response identity, accelerate 8 -> 16 -> 31,
            // accumulate responsePairs, and hold tempo when negative tempo jitter explains 'fast'.
            double[] jitterSeq = [-0.42, 1.37, -0.61];
            double[] gaps = [22, 18.8, 12.4]; // 55 ms, 47 ms, 31 ms at 0.4 px/ms
            double[] deltas = new double[3];
            bool[] tempoAdjusted = new bool[3];
            int responsePairs = 0;
            for (int i = 0; i < 3; i++)
            {
                var entry = Eval("early", "fast", "short", gaps[i], 0.4, tempoJitterMs: jitterSeq[i], anchorFromHalfMs: 40 + current);
                deltas[i] = entry.GetProperty("deltaMs").GetDouble();
                tempoAdjusted[i] = entry.GetProperty("adjustedTempo").GetBoolean();
                responsePairs = entry.GetProperty("releaseResponse").GetProperty("responsePairs").GetInt32();
            }
            if (deltas[0] != 40 || deltas[1] != 47 || deltas[2] < 30 || deltas[2] > 48)
                throw new Exception($"Tempo-jittered shots failed to accelerate: [{string.Join(", ", deltas)}].");
            if (responsePairs < 2)
                throw new Exception($"Tempo-jittered shots did not pool responsePairs (got {responsePairs}).");
            if (tempoAdjusted.Any(x => x) || settings.TempoCorrectionMs != 0)
                throw new Exception($"Negative tempo jitter should have held 'fast' tempo grades (cur={settings.TempoCorrectionMs}).");
            // Two fast grades with non-negative tempo jitter do auto-tune tempo +4 ms.
            _ = Eval("excellent", "fast", "top", 0, 0.4, tempoJitterMs: 0);
            var fast2 = Eval("excellent", "fast", "top", 0, 0.4, tempoJitterMs: 1.37);
            if (!fast2.GetProperty("adjustedTempo").GetBoolean() || fast2.GetProperty("tempoDeltaMs").GetDouble() != 4 || settings.TempoCorrectionMs != 4)
                throw new Exception($"Two non-negative fast grades failed to auto-tune tempo +4 ms (cur={settings.TempoCorrectionMs}).");
            // Slightly slow grades auto-tune by -2 ms after 2 matching grades.
            _ = Eval("excellent", "slightlySlow", "top", 0, 0.4);
            var slow2 = Eval("excellent", "slightlySlow", "top", 0, 0.4);
            if (!slow2.GetProperty("adjustedTempo").GetBoolean() || slow2.GetProperty("tempoDeltaMs").GetDouble() != -2 || settings.TempoCorrectionMs != 2)
                throw new Exception($"Two slightlySlow grades failed to adjust tempo by -2 ms (cur={settings.TempoCorrectionMs}).");
            // Repeated slow grades clamp cleanly at -30 ms.
            for (int i = 0; i < 20; i++) _ = Eval("excellent", "slow", "top", 0, 0.4);
            if (settings.TempoCorrectionMs != -30)
                throw new Exception($"Tempo auto-tune escaped -30 ms lower clamp (got {settings.TempoCorrectionMs}).");
            settings = settings with { TempoCorrectionMs = 0 };

            // 2. Tiny opposite-direction outlier must not be rejected as an outlier.
            // Because the baseline is already proven by repeated Excellents, noisy shots ask for 2 matching grades.
            var opposite1 = Eval("early", "fast", "short", 10, 0.4, timingJitterMs: 1.28, isOutlier: true);
            string oppMsg1 = opposite1.GetProperty("message").GetString() ?? "";
            if (oppMsg1.Contains("outlier", StringComparison.OrdinalIgnoreCase) || !oppMsg1.Contains("1 of 2", StringComparison.Ordinal))
                throw new Exception($"Opposite-direction outlier was handled unexpectedly: {oppMsg1}");
            var opposite = Eval("early", "fast", "short", 10, 0.4, timingJitterMs: 1.28, isOutlier: true);
            if (!opposite.GetProperty("adjustedTiming").GetBoolean() || opposite.GetProperty("deltaMs").GetDouble() <= 0)
                throw new Exception($"Opposite-direction outlier blocked learning: {opposite.GetProperty("message").GetString()}");

            // Ensure response cache consolidated cleanly instead of creating separate files per jittered/scaled stroke.
            var responseFiles = Directory.GetFiles(Path.Combine(dir, "MeterTiming"), $"{profile.Id:N}.response-v1.*.json");
            if (responseFiles.Length != 1)
                throw new Exception($"Expected 1 response file for tempo-jittered/scaled shots, found {responseFiles.Length}.");

            // 3. Cross-pose online misses (quick-stop -> standing -> sprint) share one unified
            // mode history and accelerate 8 -> 16 -> 48 seamlessly, resetting on excellent.
            profile = profile with { Id = Guid.NewGuid() };
            settings = VisionSettings.Default with
            {
                PluginAssistance = new NbaMeterSettings { ConsecutiveMissesRequired = 1, GameMode = "theater" }.Export(),
            };
            evidence = new NbaMeterEvidence();
            policy = new NbaFeedbackSession(settings, evidence, online: true, profile: profile);
            current = 0;
            var g1 = Eval("early", "none", "short", 20, 0.4, motion: "stop", coverage: true);
            var g2 = Eval("early", "none", "short", 20, 0.4, coverage: true);
            var g3 = Eval("early", "none", "short", 22, 0.4, motion: "sprint", coverage: true);
            double m1 = g1.GetProperty("deltaMs").GetDouble();
            double m2 = g2.GetProperty("deltaMs").GetDouble();
            double m3 = g3.GetProperty("deltaMs").GetDouble();
            if (m1 != 37.5 || m2 != 48 || m3 != 48)
                throw new Exception($"Unified online misses failed to accelerate: [{m1}, {m2}, {m3}].");
            _ = Eval("excellent", "none", "top", 0, 0.4, coverage: true);
            var afterExc = Eval("early", "none", "short", 20, 0.4, motion: "stop", coverage: true);
            double resetStep = afterExc.GetProperty("deltaMs").GetDouble();
            if (resetStep != 37.5)
                throw new Exception($"Session miss streak did not reset on Excellent (got step {resetStep}).");

            // 4. Late reversed shots without RetractionSpeedPxPerMs fall back to FillSpeedPxPerMs
            // instead of the 4 ms/width placeholder (7 px at 0.35 px/ms = -20 ms travel, not -1.6 ms).
            profile = profile with { Id = Guid.NewGuid() };
            evidence = new NbaMeterEvidence();
            policy = new NbaFeedbackSession(settings, evidence, online: true, profile: profile);
            current = 20;
            _ = Eval("excellent", "none", "top", 0, 0.35);
            _ = Eval("excellent", "none", "top", 0, 0.35);
            var lateRev = Eval("late", "fast", "reversed", 7, 0.35, anchorFromHalfMs: 52);
            double lateCalc = lateRev.GetProperty("calculatedFillDeltaMs").GetDouble();
            double lateDelta = lateRev.GetProperty("deltaMs").GetDouble();
            string lateMeth = lateRev.GetProperty("adjustmentMethod").GetString() ?? "";
            string lateSrc = lateRev.GetProperty("adjustmentSpeedSource").GetString() ?? "";
            if (lateMeth != "travel" || lateSrc != "endpoint" || Math.Abs(lateCalc + 20) > 0.01 || lateDelta != -8)
                throw new Exception($"Late reversal without retraction speed failed to use fill speed: meth={lateMeth}, src={lateSrc}, calc={lateCalc}, delta={lateDelta}.");

            // 5. Zeno's Paradox bracket trap: after a single stale Late bound at 0,
            // 3+ consecutive large Early misses (15+ ms short) retire the stale bound
            // once the bracket narrows to <= 2 ms instead of halving down to 0.125 ms.
            var bracketTrap = new NbaLiveTiming(coverage: true);
            int trapDir = 0, trapTempo = 0, trapExc = 0;
            double trapCurr = -4.0;
            var lateFinish = new NbaMeterFinish(1, 1, 100, 0, "reversed", 0, 8, 18, 25) { FillSpeedPxPerMs = 0.4 };
            var earlyFinish = new NbaMeterFinish(1, 2, 100, 0, "short", 8, 8, 18, 25) { FillSpeedPxPerMs = 0.4 };
            var firstLate = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(trapCurr, 0,
                new(1, "r", "rhythm", "late", "none", "LATE", 1, 1, Coverage: "Wide Open"),
                false, ref trapDir, ref trapTempo, ref trapExc, true, bracketTrap, lateFinish, consecutiveMissesRequired: 1);
            trapCurr = firstLate.Timing.NextCorrectionMs; // -12 -> _late = -4
            trapCurr = -5.0; // within 1.0 ms of stale _late bound at -4
            double[] trapSteps = new double[4];
            for (int i = 0; i < 4; i++)
            {
                var step = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(trapCurr, 0,
                    new(i + 2, "r", "rhythm", "early", "none", "EARLY", i + 2, 1, Coverage: "Wide Open"),
                    false, ref trapDir, ref trapTempo, ref trapExc, true, bracketTrap, earlyFinish, consecutiveMissesRequired: 1);
                trapSteps[i] = step.Timing.DeltaMs;
                trapCurr = step.Timing.NextCorrectionMs;
            }
            if (trapSteps[2] < 8.0)
                throw new Exception($"Stale opposite bound trapped 3+ large Early misses: steps=[{string.Join(", ", trapSteps)}].");

            Console.WriteLine("SUCCESS tempo jitter keeps response binding, accelerates online catch-up across groups, ignores tiny opposite outliers, and uses fill speed for late reversals.");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
