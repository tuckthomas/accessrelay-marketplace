using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class CalibrationRegressionChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class Harness
    {
        private long _clock = 10 * Stopwatch.Frequency;
        private readonly long _tick = Stopwatch.Frequency / 1000;
        private int _id;
        internal readonly string Dir;
        internal readonly Nba2K27ShotProfile Profile;
        internal readonly NbaMeterEvidence Evidence = new();
        internal NbaMeterSettings Meter;
        internal VisionSettings Settings;
        internal NbaFeedbackSession Session;
        internal double Current;
        internal JsonElement Entry;
        private FeedbackContext? _lastContext;

        internal Harness(NbaMeterSettings meter, bool online = true)
        {
            Dir = Directory.CreateTempSubdirectory("nba-cal-reg-").FullName;
            Meter = meter;
            Profile = Nba2K27ShotProfile.Create() with
            {
                Name = "Regression",
                UsesShotMeter = true,
                MeterTimingDirectory = Dir,
                IsOnline = online,
            };
            Settings = VisionSettings.Default with { PluginAssistance = meter.Export() };
            Session = new NbaFeedbackSession(Settings, Evidence, online: online, profile: Profile);
        }

        internal string Key => Meter.Key(Profile, Settings);

        internal FeedbackDecision Shot(string grade, string tempo = "excellent", string position = "top",
            double gapPx = 0, double speed = 0.4, double timingJitterMs = 0, double tempoJitterMs = 0,
            bool isOutlier = false, double strokeDurationMs = 56, long? forecastOffsetMs = null,
            double anchorShiftMs = 0, double anchorLatenessMs = 0, double? retraction = null,
            double bar = 18, bool coverage = true, bool review = false,
            double? nominalForecastStrokeMs = null, double axisDrift = 0,
            double advanceSeconds = 2, string? coverageLabel = "Open", long sessionGeneration = 1)
        {
            _clock += (long)Math.Round(advanceSeconds * Stopwatch.Frequency);
            int id = ++_id;
            string key = Key;
            long started = _clock;
            long anchor = started + (long)Math.Round(46 * _tick + anchorShiftMs * _tick);
            long? forecastTarget = forecastOffsetMs.HasValue ? started + forecastOffsetMs.Value * _tick : null;
            if (nominalForecastStrokeMs.HasValue && forecastTarget.HasValue)
                Evidence.NoteStroke(sessionGeneration, id, forecastTarget.Value, nominalForecastStrokeMs.Value);

            var receipt = new VisionActionReceipt(id, sessionGeneration, id, started, anchor,
                started + 65 * _tick, strokeDurationMs, .85, key, "stream")
            {
                Outcome = VisionActionOutcome.Completed,
                EligibleForFeedback = true,
                ActualStartedTimestamp = started,
                ActualAnchorTimestamp = anchor,
                AnchorLatenessMs = anchorLatenessMs,
                ForecastTargetTimestamp = forecastTarget,
                CorrectionMs = Current,
                TempoCorrectionMs = Settings.TempoCorrectionMs,
                AppliedTimingJitterMs = timingJitterMs,
                AppliedTempoJitterMs = tempoJitterMs,
                AppliedAxisDrift = axisDrift,
                IsJitterOutlier = isOutlier,
                StreamTelemetry = new("stable", "", true, 0, null, 3),
            };
            var opening = Evidence.Timing.Begin(new(default(ControllerState), started, sessionGeneration, id, started, true),
                key, false, scoreboard: coverage, online: Profile.IsOnline);
            for (int i = 0; i < 3; i++) opening = Evidence.Timing.ObserveGreen(opening, key, .3);
            double closest = position == "short" ? gapPx : 0;
            Evidence.Publish(new(sessionGeneration, id, anchor, started - 90 * _tick, position, closest, gapPx, bar, 25)
            {
                FillSpeedPxPerMs = position == "reversed" && retraction.HasValue ? null : speed,
                RetractionSpeedPxPerMs = retraction,
                AnchorFromHalfMs = 60 + Current,
                SourceWidth = 2560,
                SourceHeight = 1440,
            });
            var banner = new ShotFeedbackAnalysis.ParsedBanner("rhythm", grade, tempo, "RHYTHM", null,
                coverage ? null : "25'0", coverage ? coverageLabel : null);
            var ctx = new FeedbackContext(receipt, banner, started + Stopwatch.Frequency, 0, null,
                Settings, Current, true, true, Profile.Id, Profile.Name);
            if (!review) _lastContext = ctx;
            var decision = review ? Session.ReviewLast(ctx)! : Session.Evaluate(ctx);
            if (decision.ProposedCorrectionMs is { } next)
            {
                Current = next;
                if (!decision.SessionOnly)
                {
                    Settings = Settings.WithFeedbackCorrection(key, next);
                    if (decision.AcceptTimingSettings?.Invoke() is { } combined)
                        Settings = Settings with { PluginAssistance = combined };
                }
            }
            if (decision.ProposedTempoCorrectionMs is { } nextTempo)
                Settings = Settings.WithFeedbackTempoCorrection(key, nextTempo) with { TempoCorrectionMs = nextTempo };
            Entry = JsonSerializer.SerializeToElement(decision.Describe(Current, decision.Message), NbaMeterSettings.Json);
            return decision;
        }

        internal FeedbackDecision ReviewLast()
        {
            var last = _lastContext ?? throw new InvalidOperationException("No previous shot to review.");
            var ctx = last with
            {
                Receipt = last.Receipt with { CorrectionMs = Current },
                Settings = Settings,
                CurrentCorrectionMs = Current,
            };
            var decision = Session.ReviewLast(ctx)!;
            if (decision.ProposedCorrectionMs is { } next)
            {
                Current = next;
                if (!decision.SessionOnly)
                {
                    Settings = Settings.WithFeedbackCorrection(Key, next);
                    if (decision.AcceptTimingSettings?.Invoke() is { } combined)
                        Settings = Settings with { PluginAssistance = combined };
                }
            }
            Entry = JsonSerializer.SerializeToElement(decision.Describe(Current, decision.Message), NbaMeterSettings.Json);
            return decision;
        }

        internal void Dispose()
        {
            if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true);
        }
    }

    internal static void Run()
    {
        HumanizationDoesNotCorruptBaseline();
        OscillationPrevention();
        TempoJitterIndependentOfOutlierFlag();
        ActualJitterFromForecastTimestamp();
        HumanizationIsolationAndModePreservation();
        ManualReviewRespectsJitterAndOutliers();
        DynamicTempoScalingFullRange();
        ProvenTimingProtection();
        LobbyLatencyBiasDecoupledFromBaseline();
        MeasuredTravelAndStaleEpochIsolation();
        RecLargeLateAndJitterHold();
        OptionC_LargeLateJumpGuardedAfterSuccesses();
        Console.WriteLine("SUCCESS calibration regression checks passed (all 12 audit & lobby-latency scenarios).");
    }

    // 1. Humanization must not corrupt a calibrated baseline, and measured error subtracts applied shift.
    private static void HumanizationDoesNotCorruptBaseline()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var h = new Harness(meter);
        try
        {
            h.Shot("excellent", "top");
            h.Shot("excellent", "top");
            // +2 ms applied timing jitter explains a Slight Late categorical grade -> hold at 0 ms.
            h.Shot("slightlyLate", position: "unresolved", timingJitterMs: 2.0);
            Check(h.Current == 0, $"Slight Late explained by +2 ms jitter corrupted baseline: {h.Current}.");

            // +5 ms Early (2.0 px @ 0.4 on 18 px bar, uncertainty 2.12 px = 5.3 ms) with -3 ms jitter:
            // residual (+2 ms) is inside meter uncertainty -> hold, and do not pollute response cache.
            var h2 = new Harness(meter);
            try
            {
                h2.Shot("early", position: "short", gapPx: 2.0, speed: 0.4, timingJitterMs: -3.0);
                Check(h2.Current == 0,
                    $"Residual +2 ms inside 5.3 ms meter uncertainty should hold, got {h2.Current}.");
                // Response cache must not learn from jittered shots.
                string cacheDir = Path.Combine(h2.Dir, "MeterTiming");
                var cacheFiles = Directory.Exists(cacheDir) ? Directory.GetFiles(cacheDir, "*.response-v1.*.json") : [];
                Check(cacheFiles.Length == 0, $"Jittered shot polluted response cache ({cacheFiles.Length} file(s)).");
            }
            finally { h2.Dispose(); }

            // +10 ms Early (4.0 px @ 0.4 -> 5.3 ms uncertainty) with -3 ms jitter -> residual +7 ms > 5.3 ms.
            var h2b = new Harness(meter);
            try
            {
                h2b.Shot("early", position: "short", gapPx: 4.0, speed: 0.4, timingJitterMs: -3.0);
                Check(Math.Abs(h2b.Current - 7.0) < 0.01,
                    $"Expected +7 ms adjusted step for +10 ms gap with -3 ms jitter, got {h2b.Current} (method={h2b.Entry.GetProperty("adjustmentMethod")}, msg={h2b.Entry.GetProperty("message")}, shift={h2b.Entry.GetProperty("releaseShiftMs")}, calc={h2b.Entry.GetProperty("calculatedFillDeltaMs")}, rr={h2b.Entry.GetProperty("releaseResponse")}).");
            }
            finally { h2b.Dispose(); }

            // Measured +6 ms Early (2.4 px @ 0.4) with +2 ms opposite-direction jitter -> baseline error is +8 ms.
            var h3 = new Harness(meter);
            try
            {
                h3.Shot("early", position: "short", gapPx: 2.4, speed: 0.4, timingJitterMs: 2.0);
                Check(Math.Abs(h3.Current - 8.0) < 0.01,
                    $"Expected +8 ms adjustment for +6 ms gap with +2 ms opposite jitter, got {h3.Current}.");
            }
            finally { h3.Dispose(); }
        }
        finally { h.Dispose(); }
    }

    // 2. Alternating opposing misses must narrow monotonically instead of oscillating -30.5 <-> -22.5.
    private static void OscillationPrevention()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var h = new Harness(meter) { Current = -30.5 };
        try
        {
            var seen = new List<double> { h.Current };
            bool hitLimit = false;
            for (int i = 0; i < 16; i++)
            {
                bool early = i % 2 == 0;
                // Large 15 ms measured shortfall/reversal on every shot (6.0 px at 0.4 px/ms).
                h.Shot(early ? "early" : "late", position: early ? "short" : "reversed",
                    gapPx: 6.0, speed: 0.4, retraction: early ? null : 0.4);
                if (h.Entry.TryGetProperty("bracketDecision", out var bd) && bd.GetString() == "resolutionLimit")
                {
                    hitLimit = true;
                    break;
                }
                seen.Add(h.Current);
            }
            Check(seen[1] == -19.25, $"Expected first step -30.5 -> -19.25, got {seen[1]}.");
            Check(seen[2] == -24.875, $"Expected narrowed midpoint -24.875, got {seen[2]}.");
            Check(seen.Skip(2).All(v => v != -30.5 && v != -19.25),
                $"Oscillated back to boundary: [{string.Join(", ", seen)}].");
            Check(hitLimit || Math.Abs(seen[^1] - seen[^2]) <= NbaLiveTiming.Quantum,
                $"Bracket failed to converge (hitLimit={hitLimit}, tail=[{string.Join(", ", seen.TakeLast(4))}]).");
        }
        finally { h.Dispose(); }
    }

    // 3. Tempo jitter holds matching tempo grades even when IsJitterOutlier is false.
    private static void TempoJitterIndependentOfOutlierFlag()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var h = new Harness(meter);
        try
        {
            h.Shot("excellent", tempo: "fast", tempoJitterMs: -2.5, isOutlier: false);
            h.Shot("excellent", tempo: "fast", tempoJitterMs: -2.5, isOutlier: false);
            Check(h.Settings.TempoCorrectionMs == 0,
                $"Non-outlier negative tempo jitter altered tempo: {h.Settings.TempoCorrectionMs}.");

            h.Shot("excellent", tempo: "slow", tempoJitterMs: 2.5, isOutlier: false);
            h.Shot("excellent", tempo: "slow", tempoJitterMs: 2.5, isOutlier: false);
            Check(h.Settings.TempoCorrectionMs == 0,
                $"Non-outlier positive tempo jitter altered tempo: {h.Settings.TempoCorrectionMs}.");

            // Saturated duration (8 ms) without matching nominal forecast yields TempoMs == null -> hold.
            h.Shot("excellent", tempo: "fast", tempoJitterMs: -3.0, strokeDurationMs: 8, isOutlier: false);
            h.Shot("excellent", tempo: "fast", tempoJitterMs: -3.0, strokeDurationMs: 8, isOutlier: false);
            Check(h.Settings.TempoCorrectionMs == 0,
                $"Saturated unmatched tempo stroke altered tempo: {h.Settings.TempoCorrectionMs}.");
        }
        finally { h.Dispose(); }
    }

    // 4. Actual applied timing jitter is computed from ForecastTargetTimestamp / AnchorTimestamp.
    private static void ActualJitterFromForecastTimestamp()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var h = new Harness(meter);
        try
        {
            // Forecast target at +46 ms with 0 video/input delay & 0 correction.
            // Anchor shifted +0.6 ms later than forecast despite AppliedTimingJitterMs = -3.0.
            h.Shot("slightlyLate", position: "unresolved", timingJitterMs: -3.0,
                forecastOffsetMs: 46, anchorShiftMs: 0.6);
            double effective = h.Entry.GetProperty("effectiveTimingJitterMs").GetDouble();
            Check(Math.Abs(effective - 0.6) < 0.05,
                $"Expected effectiveTimingJitterMs ~ +0.6 ms, got {effective}.");
            Check(h.Current == 0,
                $"Slight Late explained by actual +0.6 ms shift corrupted baseline: {h.Current}.");
        }
        finally { h.Dispose(); }
    }

    // 5. Humanized tuning uses its own key and never writes shared mode timing averages.
    private static void HumanizationIsolationAndModePreservation()
    {
        var clean = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var varied = clean with { HumanizationEnabled = true, TimingJitterMs = 2.0 };
        var h = new Harness(clean);
        try
        {
            string cleanKey = clean.Key(h.Profile, h.Settings);
            string variedKey = varied.Key(h.Profile, h.Settings);
            Check(cleanKey != variedKey, "Varied stroke must have a separate configuration key.");

            h.Settings = h.Settings.WithFeedbackCorrection(cleanKey, 12.0);
            h.Meter = varied;
            h.Settings = h.Settings with { PluginAssistance = varied.Export() };
            h.Current = h.Profile.InitialCorrectionForMode(varied, h.Settings, variedKey) ?? 0;
            Check(h.Current == 12.0, $"Varied profile did not seed from clean baseline 12.0 (got {h.Current}).");

            h.Shot("early", position: "short", gapPx: 4.0, speed: 0.4, timingJitterMs: 0);
            Check(h.Current == 20.0, $"Expected varied baseline to advance to 20.0, got {h.Current}.");
            Check(h.Settings.FeedbackCorrection(cleanKey, true) == 12.0,
                "Varied tuning overwrote clean baseline correction.");
            var savedModes = new Nba2K27ShotProfileStore(h.Dir).TryLoadGameSettings();
            Check(savedModes?.ModeTimingOffsets is null && savedModes?.ModeShotTimings is null,
                "Varied tuning polluted shared mode timing averages.");
        }
        finally { h.Dispose(); }
    }

    // 6. Manual ReviewLast rejects outliers and subtracts applied release shift.
    private static void ManualReviewRespectsJitterAndOutliers()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var h = new Harness(meter);
        try
        {
            h.Shot("early", position: "short", gapPx: 4.8, speed: 0.4, isOutlier: true, timingJitterMs: -4.0);
            double before = h.Current;
            var outlierReview = h.ReviewLast();
            Check(outlierReview.ProposedCorrectionMs is null && h.Current == before,
                $"Manual review did not reject deliberate outlier: {outlierReview.Message}");

            // +12 ms Early gap (4.8 px @ 0.4) with -3 ms applied jitter -> +9 ms target (0 + 9).
            var h2 = new Harness(meter);
            try
            {
                h2.Shot("early", position: "short", gapPx: 4.8, speed: 0.4, timingJitterMs: -3.0);
                var reviewed = h2.ReviewLast();
                Check(reviewed.ProposedCorrectionMs is { } proposed && Math.Abs(proposed - 9.0) < 0.01,
                    $"Expected manual review correction +9 ms (+12 - 3), got {reviewed.ProposedCorrectionMs} ({reviewed.Message}).");
            }
            finally { h2.Dispose(); }

            // -3 ms Late reversal (1.2 px @ 0.4) with +3 ms applied jitter -> held.
            var h3 = new Harness(meter);
            try
            {
                h3.Shot("late", position: "reversed", gapPx: 1.2, retraction: 0.4, timingJitterMs: 3.0);
                var reviewed = h3.ReviewLast();
                Check(reviewed.ProposedCorrectionMs is null,
                    $"Manual review did not hold Late miss explained by +3 ms jitter: {reviewed.Message}");
            }
            finally { h3.Dispose(); }

            // Studio passes the updated correction back on review. The
            // schedule from the original forecast must retain its own shift.
            var forecast = new Harness(meter);
            try
            {
                forecast.Shot("late", position: "reversed", gapPx: 19.7, speed: .4, bar: 17.5,
                    forecastOffsetMs: 46, anchorShiftMs: .089, coverageLabel: "Wide Open");
                Check(forecast.Current < 0, "The recorded Late reversal did not adjust automatically.");
                forecast.ReviewLast();
                Check(Math.Abs(forecast.Current + 49.125) < .01 && forecast.ReviewLast().ProposedCorrectionMs is null,
                    $"Review counted the previous correction as jitter or applied it twice: {forecast.Current}.");
            }
            finally { forecast.Dispose(); }
        }
        finally { h.Dispose(); }
    }

    // 7. Dynamic tempo scaling must never throw across the full 8–500 ms UI range.
    private static void DynamicTempoScalingFullRange()
    {
        var profile = Nba2K27ShotProfile.Create() with { Name = "Range", UsesShotMeter = true };
        foreach (double baseMs in new[] { 8d, 11d, 20d, 56d, 277d, 500d })
        {
            var meter = new NbaMeterSettings { Enabled = true, StrokeDurationMs = baseMs, DynamicTempoScaling = true };
            var settings = VisionSettings.Default with { PluginAssistance = meter.Export() };
            var predictor = new NbaMeterPredictor(profile, meter, settings);
            foreach (double rate in new[] { 0.0005, 0.00196, 0.008 })
            {
                double scaled = predictor.ComputeScaledStrokeMs(rate);
                Check(double.IsFinite(scaled) && scaled >= 8 && scaled <= 500,
                    $"ComputeScaledStrokeMs({rate}) out of range for base {baseMs}: {scaled}.");
            }
        }
    }

    // 8. After 2+ Excellents, a single unmeasured Slight Late is held even with required=1.
    private static void ProvenTimingProtection()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var h = new Harness(meter);
        try
        {
            h.Shot("excellent", "top");
            h.Shot("excellent", "top");
            h.Shot("slightlyLate", position: "unresolved", timingJitterMs: 0);
            Check(h.Current == 0, $"Single unmeasured Slight Late corrupted proven baseline: {h.Current}.");
            Check(h.Entry.GetProperty("message").GetString()?.Contains("1 of 2", StringComparison.Ordinal) == true,
                $"Expected '1 of 2' hold message, got: {h.Entry.GetProperty("message").GetString()}");

            // After 2+ Excellents, a single contested miss with a measured gap must also hold (1 of 2).
            foreach (string cov in new[] { "Bothered", "Light Contest" })
            {
                var hc = new Harness(meter);
                try
                {
                    hc.Shot("excellent", "top", coverageLabel: "Wide Open");
                    hc.Shot("excellent", "top", coverageLabel: "Wide Open");
                    hc.Shot("late", position: "reversed", gapPx: 6.0, retraction: 0.4, coverageLabel: cov);
                    Check(hc.Current == 0, $"Single {cov} miss corrupted proven baseline: {hc.Current}.");
                    Check(hc.Entry.GetProperty("message").GetString()?.Contains("1 of 2", StringComparison.Ordinal) == true,
                        $"Expected '1 of 2' hold for {cov}, got: {hc.Entry.GetProperty("message").GetString()}");
                }
                finally { hc.Dispose(); }
            }

            // Coupled FAST EARLY during a large timing catch-up step (>= 8 ms) must hold tempo.
            var ht = new Harness(meter);
            try
            {
                ht.Shot("early", tempo: "fast", position: "short", gapPx: 12.0, speed: 0.4, coverageLabel: "Wide Open");
                ht.Shot("early", tempo: "fast", position: "short", gapPx: 12.0, speed: 0.4, coverageLabel: "Wide Open");
                Check(ht.Settings.TempoCorrectionMs == 0,
                    $"Coupled FAST EARLY on large timing miss drifted tempo to {ht.Settings.TempoCorrectionMs}.");
            }
            finally { ht.Dispose(); }
        }
        finally { h.Dispose(); }
    }

    // 9. Online lobby latency jumps adjust transient LobbyLatencyBiasMs without poisoning BaseOffsetMs.
    private static void LobbyLatencyBiasDecoupledFromBaseline()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };
        var h = new Harness(meter) { Current = -26.6875 };
        try
        {
            string key = h.Key;
            h.Settings = h.Settings.WithFeedbackCorrection(key, -26.6875);

            // Shot 1 in a high-ping lobby: Wide Open, clean, 50.4 ms Late (18.0 px @ 0.357 px/ms).
            // 70% damped step = -35.25 ms -> -61.9375 ms, SessionOnly = true, base stays -26.6875 ms.
            var d1 = h.Shot("late", position: "reversed", gapPx: 18.0, retraction: 0.357, coverageLabel: "Wide Open");
            Check(d1.SessionOnly, "Lobby latency sync must be SessionOnly.");
            Check(d1.AcceptTimingSettings is null, "Lobby latency sync must not persist AcceptTimingSettings.");
            Check(h.Entry.GetProperty("adjustmentMethod").GetString() == "lobbyLatencySync",
                $"Expected lobbyLatencySync, got {h.Entry.GetProperty("adjustmentMethod")}.");
            Check(h.Entry.GetProperty("lobbySyncApplied").GetBoolean(), "Expected lobbySyncApplied=true.");
            Check(Math.Abs(h.Current - -61.9375) < 0.01,
                $"Expected damped step -26.6875 -> -61.9375 ms, got {h.Current}.");
            Check(Math.Abs(h.Entry.GetProperty("lobbyLatencyBiasMs").GetDouble() - -35.25) < 0.01,
                $"Expected lobbyLatencyBiasMs=-35.25, got {h.Entry.GetProperty("lobbyLatencyBiasMs")}.");
            Check(Math.Abs(h.Entry.GetProperty("baseOffsetMs").GetDouble() - -26.6875) < 0.01,
                $"Expected baseOffsetMs=-26.6875, got {h.Entry.GetProperty("baseOffsetMs")}.");
            Check(h.Settings.FeedbackCorrection(key, true) == -26.6875,
                $"Saved BaseOffsetMs was poisoned: {h.Settings.FeedbackCorrection(key, true)}.");
            var savedModes = new Nba2K27ShotProfileStore(h.Dir).TryLoadGameSettings();
            Check(savedModes?.ModeTimingOffsets is null && savedModes?.ModeShotTimings is null,
                "Lobby latency sync polluted shared mode timing averages.");

            // Subsequent Excellent and small fine-tune stay SessionOnly while bias != 0.
            var dExc = h.Shot("excellent", position: "top", coverageLabel: "Wide Open");
            Check(dExc.SessionOnly && h.Settings.FeedbackCorrection(key, true) == -26.6875,
                "Excellent in shifted lobby must stay SessionOnly and preserve BaseOffsetMs.");
            var dFine = h.Shot("late", position: "reversed", gapPx: 3.57, retraction: 0.357, coverageLabel: "Wide Open");
            Check(dFine.SessionOnly && h.Settings.FeedbackCorrection(key, true) == -26.6875,
                "Fine-tune in shifted lobby must stay SessionOnly and preserve BaseOffsetMs.");

            // Simulate >= 90 s inter-match gap returning to a low-ping server: 60 ms Early (24 px @ 0.4)
            // jumps +42 ms (70%) straight back toward BaseOffsetMs while staying SessionOnly.
            double beforeReturn = h.Current;
            var dReturn = h.Shot("early", position: "short", gapPx: 24.0, speed: 0.4,
                coverageLabel: "Wide Open", advanceSeconds: 120);
            Check(dReturn.SessionOnly && h.Entry.GetProperty("lobbySyncApplied").GetBoolean(),
                $"Post-gap Early miss did not trigger lobbyLatencySync: {dReturn.Message}");
            Check(Math.Abs((h.Current - beforeReturn) - 42.0) < 0.01,
                $"Expected +42 ms return jump, got {h.Current - beforeReturn}.");
            Check(h.Settings.FeedbackCorrection(key, true) == -26.6875,
                "Return lobby sync poisoned BaseOffsetMs.");

            // After another inter-match gap (>= 90 s), 2 consecutive Wide Open Excellents at the shifted
            // timing prove it across matches and promote it to BaseOffsetMs.
            double shifted = h.Current;
            var dExc1 = h.Shot("excellent", position: "top", coverageLabel: "Wide Open", advanceSeconds: 120);
            Check(dExc1.SessionOnly && h.Settings.FeedbackCorrection(key, true) == -26.6875,
                "First Excellent after inter-match gap promoted too early.");
            var dExc2 = h.Shot("excellent", position: "top", coverageLabel: "Wide Open", advanceSeconds: 6);
            Check(!dExc2.SessionOnly && Math.Abs(h.Settings.FeedbackCorrection(key, true) - shifted) < 0.01,
                $"Two Excellents across matches did not promote base timing (sessionOnly={dExc2.SessionOnly}, base={h.Settings.FeedbackCorrection(key, true)}, expected={shifted}, dExc1={dExc1.Message}, dExc2={dExc2.Message}).");
        }
        finally { h.Dispose(); }

        // Contested shot must NOT trigger 1-shot lobbyLatencySync.
        var hc = new Harness(meter) { Current = -26.6875 };
        try
        {
            hc.Settings = hc.Settings.WithFeedbackCorrection(hc.Key, -26.6875);
            hc.Shot("late", position: "reversed", gapPx: 18.0, retraction: 0.357, coverageLabel: "Heavy Contest");
            Check(hc.Entry.GetProperty("adjustmentMethod").GetString() != "lobbyLatencySync",
                "Contested shot must not trigger lobbyLatencySync.");
            Check(hc.Current == -34.6875, $"Expected bounded -8 ms step on contested shot, got {hc.Current}.");
        }
        finally { hc.Dispose(); }

        // Mid-match freak miss after 2 Excellents must NOT trigger 1-shot lobbyLatencySync on miss #1.
        var hm = new Harness(meter) { Current = -26.6875 };
        try
        {
            hm.Settings = hm.Settings.WithFeedbackCorrection(hm.Key, -26.6875);
            hm.Shot("excellent", position: "top", coverageLabel: "Wide Open");
            hm.Shot("excellent", position: "top", coverageLabel: "Wide Open", advanceSeconds: 4);
            hm.Shot("late", position: "reversed", gapPx: 18.0, retraction: 0.357, coverageLabel: "Wide Open", advanceSeconds: 4);
            Check(hm.Entry.GetProperty("adjustmentMethod").GetString() != "lobbyLatencySync",
                "Single mid-match miss after 2 Excellents must not trigger lobbyLatencySync.");
            Check(hm.Current == -34.6875, $"Expected bounded -8 ms step on single mid-match miss, got {hm.Current}.");
        }
        finally { hm.Dispose(); }
    }

    // 10. Proportional measured-travel scaling on unproven shots and isolation from stale epoch successes (045013).
    private static void MeasuredTravelAndStaleEpochIsolation()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "street-kings" };

        // (a) Unproven Wide Open Early miss with 27.31 ms measured travel moves +20.5 ms (0.75x damped), not +8 ms.
        var hDirect = new Harness(meter, online: false) { Current = -63.125 };
        try
        {
            hDirect.Shot("early", position: "short", gapPx: 11.588, speed: 0.42436, bar: 17.5, coverageLabel: "Wide Open");
            Check(Math.Abs((hDirect.Current - -63.125) - 20.5) < 0.01,
                $"Expected +20.5 ms damped travel step on unproven miss #1, got {hDirect.Current - -63.125} ms.");
            Check(hDirect.Current == -42.625, $"Expected -42.625 ms, got {hDirect.Current} ms.");
        }
        finally { hDirect.Dispose(); }

        // (b) Stale historical epoch successes at 0 ms must not poison unproven/proven checks or trigger stale recovery.
        var hStale = new Harness(meter, online: false) { Current = 0 };
        try
        {
            // Seed epoch 0 with 4 VerifiedTop Excellents at 0 ms.
            for (int i = 0; i < 4; i++)
                hStale.Shot("excellent", position: "top", bar: 17.5, coverageLabel: "Wide Open", sessionGeneration: 1);

            // New session generation shifts to -71.125 ms (simulating Street Kings cache from 045013).
            hStale.Current = -71.125;
            hStale.Shot("early", position: "short", gapPx: 11.12, speed: 0.4244, bar: 17.5,
                coverageLabel: "Wide Open", sessionGeneration: 2);
            double firstStep = hStale.Current - -71.125;
            Check(Math.Abs(firstStep - 19.625) < 0.15,
                $"Stale epoch 0 ms poisoned miss #1 at -71.125 ms: moved {firstStep} ms instead of ~19.625 ms.");

            // Second consecutive Early miss (16.05 ms travel) moves full unthrottled travel (~16 ms).
            double beforeSecond = hStale.Current;
            hStale.Shot("early", position: "short", gapPx: 7.0, speed: 0.4361, bar: 17.5,
                coverageLabel: "Wide Open", sessionGeneration: 2);
            double secondStep = hStale.Current - beforeSecond;
            Check(secondStep >= 15.0 && secondStep <= 17.0,
                $"Second consecutive Early miss was throttled by stale 0 ms: moved {secondStep} ms.");

            // After a VerifiedTop Excellent at -39.125 ms, an Early miss must NOT recover to stale 0 ms.
            hStale.Current = -39.125;
            hStale.Shot("excellent", position: "top", bar: 17.5, coverageLabel: "Open", sessionGeneration: 2);
            hStale.Shot("early", position: "short", gapPx: 12.0, speed: 0.3965, bar: 17.5,
                coverageLabel: "Wide Open", sessionGeneration: 2);
            Check(hStale.Entry.GetProperty("adjustmentMethod").GetString() != "recovery",
                "Early miss after current-epoch Excellent falsely recovered to stale 0 ms.");

            // A Late miss at -31.125 ms (far from stale 0 ms, required=1) must adjust immediately, not hold "1 of 2".
            hStale.Current = -31.125;
            hStale.Shot("late", position: "reversed", gapPx: 5.347, retraction: 0.3914, bar: 17.5,
                coverageLabel: "Semi Open", sessionGeneration: 2);
            Check(hStale.Current < -31.125,
                $"Late miss far from stale 0 ms falsely held instead of adjusting: {hStale.Entry.GetProperty("message").GetString()}");
        }
        finally { hStale.Dispose(); }

        // (c) Contested unproven miss must remain strictly capped at 8 ms (stepLimited).
        var hContested = new Harness(meter, online: false) { Current = -63.125 };
        try
        {
            hContested.Shot("early", position: "short", gapPx: 12.0, speed: 0.4, bar: 17.5, coverageLabel: "Heavy Contest");
            Check(hContested.Current == -55.125 && hContested.Entry.GetProperty("bracketDecision").GetString() == "stepLimited",
                $"Contested miss exceeded 8 ms cap: {hContested.Current} ({hContested.Entry.GetProperty("bracketDecision")}).");
        }
        finally { hContested.Dispose(); }
    }

    // 11. REC cold-start large Late cap, repeated large contested miss scaling, unresolved jitter hold bypass, and SkipMiss cleanup.
    private static void RecLargeLateAndJitterHold()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "rec" };

        // (a) Unproven Open Late 82.4 ms moves -48 ms (0.60x capped at 48 ms); miss #2 Bothered 52.7 ms moves -26.375 ms (0.50x).
        var hRec = new Harness(meter, online: true) { Current = 0 };
        try
        {
            hRec.Shot("late", position: "reversed", gapPx: 32.284, retraction: 0.3919, bar: 17.5, coverageLabel: "Open");
            Check(Math.Abs(hRec.Current - -48.0) < 0.01,
                $"Expected -48 ms capped Late step on unproven Open 82.4 ms miss, got {hRec.Current} ms.");

            hRec.Shot("late", position: "reversed", gapPx: 18.602, retraction: 0.3527, bar: 17.5, coverageLabel: "Bothered");
            double secondDelta = hRec.Current - -48.0;
            Check(Math.Abs(secondDelta - -26.375) < 0.15,
                $"Expected ~-26.375 ms (0.50x) on repeated large contested miss #2, got {secondDelta} ms.");
        }
        finally { hRec.Dispose(); }

        // (b) Miss #1 Heavy Contest remains capped at -8 ms.
        var hHeavy = new Harness(meter, online: true) { Current = -32 };
        try
        {
            hHeavy.Shot("late", position: "reversed", gapPx: 18.602, retraction: 0.3527, bar: 17.5, coverageLabel: "Heavy Contest");
            Check(hHeavy.Current == -40 && hHeavy.Entry.GetProperty("bracketDecision").GetString() == "stepLimited",
                $"Miss #1 Heavy Contest exceeded 8 ms cap: {hHeavy.Current} ({hHeavy.Entry.GetProperty("bracketDecision")}).");
        }
        finally { hHeavy.Dispose(); }

        // (c) Tiny +0.93 ms jitter must NOT hold an unresolved 25.6 px Late miss on a 17.5 px cap.
        var variation = new NbaShotVariation(0.93, 0.29, 0, 0, false);
        var unresolvedFinish = new NbaMeterFinish(1, 2, 100, 0, "unresolved", 0.43, 25.64, 17.5, 25);
        string? holdReason = variation.HoldTiming("late", null, null, unresolvedFinish);
        Check(holdReason is null, $"Tiny +0.93 ms jitter held massive unresolved 25.6 px Late miss: {holdReason}");

        // (d) SkipMiss clears stale Calculation, ConfirmedMagnitudeMs, and BracketDecision.
        var live = new NbaLiveTiming(coverage: true);
        live.Refine(new(0, -2.5, -2.5, ""), "late", false, 1, 1,
            new(1, 1, 100, 0, "reversed", 0, 32.284, 17.5, 25) { RetractionSpeedPxPerMs = 0.3919 });
        Check(live.Calculation is not null && live.ConfirmedMagnitudeMs is not null, "Expected Refine to populate Calculation.");
        live.SkipMiss();
        Check(live.Calculation is null && live.ConfirmedMagnitudeMs is null && live.BracketDecision is null,
            "SkipMiss did not clear stale Calculation / ConfirmedMagnitudeMs / BracketDecision.");
    }

    // 12. Option C: Large single-shot negative (Late) jumps are guarded once any prior success exists.
    private static void OptionC_LargeLateJumpGuardedAfterSuccesses()
    {
        var meter = new NbaMeterSettings { Enabled = true, ConsecutiveMissesRequired = 1, GameMode = "theater" };

        // Scenario 1 (theater-201151 #14/#17/#20): two nearby Excellents at -15.5625 and -11.5625
        // make -13.5625 proven, so a single Wide Open Late bounce (27.1 px @ 0.38 px/ms ~ 71 ms)
        // must be capped at -8 ms (-21.5625), NOT -48 ms (-61.5625).
        var hBracket = new Harness(meter, online: true) { Current = -15.5625 };
        try
        {
            hBracket.Shot("excellent", position: "top", bar: 17.5, coverageLabel: "Wide Open");
            hBracket.Current = -11.5625;
            hBracket.Shot("excellent", position: "top", bar: 17.5, coverageLabel: "Wide Open");
            hBracket.Current = -13.5625;
            hBracket.Shot("late", position: "reversed", gapPx: 27.1, retraction: 0.38, bar: 17.5, coverageLabel: "Wide Open");
            Check(Math.Abs(hBracket.Current - -21.5625) < 0.01,
                $"Expected -8 ms capped Late jump (-21.5625) after nearby Excellents, got {hBracket.Current} ms.");
        }
        finally { hBracket.Dispose(); }

        // Scenario 2: a single prior Excellent on the track caps a large Late bounce at -16 ms (-29.5625).
        var hSingle = new Harness(meter, online: true) { Current = -13.5625 };
        try
        {
            hSingle.Shot("excellent", position: "top", bar: 17.5, coverageLabel: "Wide Open");
            hSingle.Shot("late", position: "reversed", gapPx: 27.1, retraction: 0.38, bar: 17.5, coverageLabel: "Wide Open");
            Check(Math.Abs(hSingle.Current - -29.5625) < 0.01,
                $"Expected -16 ms capped Late jump (-29.5625) after 1 prior Excellent, got {hSingle.Current} ms.");
        }
        finally { hSingle.Dispose(); }
    }
}
