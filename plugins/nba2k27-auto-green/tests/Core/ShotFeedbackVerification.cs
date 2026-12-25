using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class ShotFeedbackVerification
{
    internal static void Run()
    {
        BannerParsing();
        TheaterBannerParsing();
        LearningEvidence();
        SoloFeedback();
        LiveTempoFeedback();
        ShotTuningChecks.Run();
        RepeatedBanner();
        // Verify live auto-OCR feedback parsing & damped adaptive timing step.
        var rhythmSlightlyEarly = ShotFeedbackAnalysis.ParseFeedback([
            new("RHYTHM", .95, new(.42, .02, .10, .03)),
            new("SLIGHTLY EARLY", .92, new(.42, .06, .16, .03)),
            new("OPEN", .90, new(.42, .10, .06, .03))
        ]);
        Check(rhythmSlightlyEarly is { ShotType: "rhythm", Timing: "slightlyEarly", Tempo: "none" }, "RHYTHM slightlyEarly banner parse failed.");
        var rhythmTempo = ShotFeedbackAnalysis.ParseFeedback([
            new("RHYTHM", .95, new(.42, .02, .09, .03)),
            new("EXCELLENT", .95, new(.42, .06, .10, .03)),
            new("FAST", .91, new(.53, .06, .06, .03))
        ]);
        Check(rhythmTempo is { ShotType: "rhythm", Timing: "excellent", Tempo: "fast" }, "RHYTHM excellent + fast banner parse failed.");
        var timingOnly = ShotFeedbackAnalysis.ParseFeedback([
            new("T1M1NG", .88, new(.42, .02, .09, .03)),
            new("SLIGHTLY LATE", .93, new(.42, .06, .15, .03))
        ]);
        Check(timingOnly is { ShotType: "timing", Timing: "slightlyLate", Tempo: "none" }, "Normalized TIMING slightlyLate parse failed.");
        int streak = 0;
        var s1 = ShotFeedbackAnalysis.ComputeAdaptiveStep(3.5, "slightlyEarly", ref streak);
        Check(s1.NextCorrectionMs == 5.0 && streak == 1, $"First slightlyEarly step unexpected: {s1}");
        var s2 = ShotFeedbackAnalysis.ComputeAdaptiveStep(s1.NextCorrectionMs, "slightlyEarly", ref streak);
        Check(s2.NextCorrectionMs == 7.5 && streak == 2, $"Repeated slightlyEarly step unexpected: {s2}");
        var s3 = ShotFeedbackAnalysis.ComputeAdaptiveStep(s2.NextCorrectionMs, "excellent", ref streak);
        Check(s3.NextCorrectionMs == 7.5 && streak == 0, $"Excellent changed correction: {s3}");
        var distanceBanner = ShotFeedbackAnalysis.ParseFeedback([
            new("RHYTHM", .95, new(.42, .02, .09, .03)),
            new("DISTANCE", .93, new(.42, .05, .10, .03)),
            new("25'6", .91, new(.53, .05, .06, .03)),
            new("OPEN", .92, new(.42, .08, .06, .03)),
            new("FAST", .91, new(.42, .11, .06, .03)),
            new("LAT3", .91, new(.50, .11, .06, .03))
        ]);
        Check(distanceBanner is { ShotType: "rhythm", Timing: "late", Tempo: "fast", Distance: "25'6", Coverage: "Open" }
            && distanceBanner.RawText.Contains("25'6", StringComparison.Ordinal), "Distance/coverage OCR extraction altered feet-inches or failed.");
        var soloBanner = ShotFeedbackAnalysis.ParseFeedback([
            new("RHYTHM LATE", .96, new(.40, .02, .20, .03)),
            new("DISTANCE 26′ 7″", .95, new(.42, .05, .18, .03))
        ]);
        Check(soloBanner is { Timing: "late", Distance: "26'7", Coverage: null }, "Solo HUD distance lost inches or inferred coverage.");
        int tStreak = 0, tempoStreak = 0, excStreak = 0;
        var fastLate = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(-10, 0,
            new(1, "run", "rhythm", "late", "fast", "RHYTHM | FAST | LATE", 1, 1, "25'6", "Open"),
            strokeClamped: false, ref tStreak, ref tempoStreak, ref excStreak);
        Check(fastLate.Timing.NextCorrectionMs == -12.5 && fastLate.Tempo.NextCorrectionMs == 4.0,
            $"Combined FAST + LATE step unexpected: {fastLate}");
        int clampedT = 0, clampedTempo = 0, clampedExc = 0;
        var clampedEarly = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(-3.5, 0,
            new(2, "run", "rhythm", "early", "fast", "RHYTHM | FAST | EARLY", 1, 1, "25'6", "Open"),
            strokeClamped: true, ref clampedT, ref clampedTempo, ref clampedExc);
        Check(clampedEarly.TimingClampedSkipped && clampedEarly.Timing.NextCorrectionMs == -3.5 && clampedEarly.Tempo.NextCorrectionMs == 4.0,
            $"Clamped EARLY did not guard timing correction: {clampedEarly}");
        int hTiming = 0, hTempo = 0, hExc = 2;
        var heldMiss = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(-3.5, 4,
            new(3, "run", "rhythm", "early", "none", "RHYTHM | EARLY", 1, 1, "25'6"),
            strokeClamped: false, ref hTiming, ref hTempo, ref hExc);
        Check(heldMiss.Timing.NextCorrectionMs == -3.5 && hExc == 2 && hTiming == 1,
            $"Single miss after 2 Excellents did not hold correction: {heldMiss}");
        var confirmedMiss = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(-3.5, 4,
            new(4, "run", "rhythm", "early", "none", "RHYTHM | EARLY", 1, 1, "25'6"),
            strokeClamped: false, ref hTiming, ref hTempo, ref hExc);
        Check(confirmedMiss.Timing.NextCorrectionMs == 0.5 && hExc == 0 && hTiming == 2,
            $"Confirmed consecutive miss after Excellent streak failed to adjust: {confirmedMiss}");
        Check(ShotFeedbackAnalysis.BuildBannerSearchCrop(new(.41, .004, .197, .111)).Height >= .36, "Banner search crop too short for OCR detector threshold.");
        Check(ShotFeedbackAnalysis.SelectSearchCrop(3, new(.3, 0, .4, .36)).Top == .24, "Above-player middle band missing from OCR search rotation.");

        Console.WriteLine("SUCCESS shot feedback parsing, timing, association, learning and calibration history.");
    }

    private static void TheaterBannerParsing()
    {
        // Normalized positions from the six Theater banners. The distance value
        // sorts before the grade, even though the heading sorts after COVERAGE.
        static VisionTextRegion Line(string text, double x, double y, double width) =>
            new(text, .95, new(x, y, width, .035));
        foreach (var (heading, label, coverage, feet) in new[]
        {
            ("TIMING", "WIDEOPEN", "Wide Open", "28'3"),
            ("RHYTHM", "WIDEOPEN", "Wide Open", "27'9"),
            ("RHYTHM", "SOLIDCONTEST", "Solid Contest", "27'9"),
            ("RHYTHM", "LIGHT CONTEST", "Light Contest", "23'10"),
            ("RHYTHM", "SEMI-OPEN", "Semi Open", "20'2"),
            ("RHYTHM", "SEMI-OPEN", "Semi Open", "26'10"),
            ("RHYTHM", "LIGHTCONTEST", "Light Contest", "26'10"),
            ("RHYTHM", "BOTHERED", "Bothered", "17'5"),
            ("RHYTHM", "SOLID CONTEST", "Solid Contest", "27'9")
        })
        {
            var banner = ShotFeedbackAnalysis.ParseFeedback([
                Line(label, .40, .128, .16), Line("COVERAGE", .426, .081, .105),
                Line("DISTANCE", .654, .081, .095), Line("EARLY", .221, .125, .067),
                Line(heading, .222, .081, .067), Line(feet + "\"", .67, .122, .065)
            ]);
            Check(banner is { Timing: "early", Tempo: "none", BannerBounds: { } bounds }
                && banner.ShotType == heading.ToLowerInvariant() && banner.Coverage == coverage && banner.Distance == feet
                && banner.RawText.Contains("DISTANCE") && bounds.Left + bounds.Width > .73,
                $"Theater {label} at {feet} was misread: {banner}");
        }
        var unrelated = ShotFeedbackAnalysis.ParseFeedback([
            Line("RHYTHM", .22, .08, .08), Line("EARLY", .22, .12, .07), Line("COVERAGE", .43, .08, .10),
            Line("DISTANCE", .65, .08, .10), Line("LATE", .68, .12, .05), Line("42'6", .67, .29, .06)
        ]);
        Check(unrelated is { Timing: "early", Distance: null } && !unrelated.RawText.Contains("LATE"),
            "An unrelated HUD grade or misaligned distance leaked into Theater feedback.");
        var bare = ShotFeedbackAnalysis.ParseFeedback([
            Line("TIMING", .22, .08, .08), Line("EARLY", .22, .12, .07), Line("COVERAGE", .43, .08, .10),
            Line("DISTANCE", .65, .08, .10), Line("72", .45, .12, .04), Line("27", .68, .13, .04)
        ]);
        Check(bare?.Distance == "27 ft", "A number in the coverage column replaced the distance.");
        Check(ShotFeedbackAnalysis.ParseFeedback([
            Line("TIMING EARLY", .40, .08, .16), Line("DISTANCE", .40, .12, .1), Line("24", .51, .12, .04)
        ])?.Distance == "24 ft", "A distance printed beside its label was lost.");
    }

    private static void BannerParsing()
    {
        VisionTextRegion L(string text, double y, double x = .4, double confidence = .95) => new(text, confidence, new(x, y, .15, .03));
        Check(ShotFeedbackAnalysis.ParseFeedback([L("EXCELLENT", .1)]) is null, "Unheaded Excellent fabricated rhythm evidence.");
        var swapped = ShotFeedbackAnalysis.ParseFeedback([L("TEMPO EXCELLENT", .1), L("TIMING LATE", .2)]);
        Check(swapped is { Timing: "late", Tempo: "excellent", ShotType: "rhythm" }, "Tempo Excellent was mistaken for timing Excellent.");
        Check(ShotFeedbackAnalysis.ParseFeedback([L("TEMPO EXCELLENT / TIMING LATE", .1)]) is { Timing: "late", Tempo: "excellent" },
            "Combined OCR columns confused heading roles.");
        Check(ShotFeedbackAnalysis.ParseFeedback([L("RHYTHM LATE EXCELLENT", .1)]) is null, "Conflicting grades in one OCR line were accepted.");
        var distant = ShotFeedbackAnalysis.ParseFeedback([L("RHYTHM FAST LATE", .1), L("EXCELLENT", .6)]);
        Check(distant is { Timing: "late", Tempo: "fast" }, "A distant grade contaminated this banner.");
        Check(ShotFeedbackAnalysis.ParseFeedback([L("RHYTHM", .1), L("LATE", .14), L("EXCELLENT", .18)]) is null,
            "Contradictory nearby grades were accepted.");
        Check(ShotFeedbackAnalysis.ParseFeedback([L("RHYTHM", .1, confidence: .6), L("EXCELLENT", .14)]) is null,
            "Low confidence heading was accepted.");
        Check(ShotFeedbackAnalysis.ParseFeedback([L("RHYTHM", .1), L("FAST LAT3", .14)]) is { Timing: "late", Tempo: "fast" },
            "Combined tempo/timing line failed.");
        Check(ShotFeedbackAnalysis.ParseFeedback([L("RHYTHM", .1), L("EXCELLENT", .14), L("FAST", .14, .6)]) is { Timing: "excellent", Tempo: "fast" },
            "Separate timing and tempo grades failed.");
    }
    private static void LearningEvidence()
    {
        var gate = new ShotFeedbackLearningGate();
        var read = new OcrFeedbackRead(1, "run", "rhythm", "late", "none", "RHYTHM LATE", 100, 1, "25'6", "Open");
        var receipt = new VisionActionReceipt(1, 1, 1, 10, 20, 30, 56, .85, "key", "run") { EligibleForFeedback = true,
            StreamTelemetry = new("stable", "", true, 1, null, 2) };
        Check(gate.Check(receipt, read with { RunId = "previous" }) != null, "An earlier session supplied this shot's grade.");
        Check(gate.Check(receipt, read) == null, "A valid HUD grade could not qualify.");
        Check(gate.Check(receipt with { Id = 2 }, read) != null, "A previous shot supplied this shot's distance.");
        var next = read with { ReceiptId = 2, Distance = "12 ft", Coverage = null };
        Check(gate.Check(receipt with { Id = 2 }, next) == null, "Moving to another distance or missing coverage blocked feedback.");
        Check(gate.Check(receipt with { Id = 2 }, next) != null, "Duplicate receipt counted as new learning evidence.");
        Check(gate.Check(receipt with { Id = 3 }, read with { ReceiptId = 3, Distance = null }) == null, "An unreadable distance discarded a qualified grade.");
        Check(gate.Check(receipt with { Id = 4, Outcome = VisionActionOutcome.Cancelled }, read with { ReceiptId = 4 }) != null, "Cancelled shot qualified for adaptation.");
        Check(gate.Check(receipt with { Id = 5, StreamTelemetry = new("unstable", "spike", false, 30, null, 2) }, read with { ReceiptId = 5 }) == "spike",
            "Unstable stream qualified for adaptation.");
    }
    private static void SoloFeedback()
    {
        var read = new OcrFeedbackRead(1, "run", "rhythm", "late", "none", "", 5, 1, "24'3");
        int direction = 0, tempo = 0, excellent = 0;
        AdaptiveFeedbackResult Step(OcrFeedbackRead result) => ShotFeedbackAnalysis.ComputeAdaptiveFeedback(2, 6, result, false, ref direction, ref tempo, ref excellent, true);
        Check(!Step(read).Changed, "One Late changed the correction.");
        var second = Step(read with { ReceiptId = 2, Distance = "26'7" });
        Check(second.Timing.NextCorrectionMs < 2 && second.Tempo.NextCorrectionMs == 6, "Repeated Late did not advance timing independently of tempo.");
        var key = new string('a', 64);
        var settings = VisionSettings.Default with { CorrectionMs = 2, PracticeTimingCorrections = new() { [key + "/20"] = -18 },
            PluginAssistance = System.Text.Json.JsonSerializer.SerializeToElement(new { confirmed = true, practiceDistanceFeet = 20 }) };
        // A feedback fixture must never open or upgrade the user's profiles.
        var plugin = new Nba2K27VisionPlugin(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        Check(settings.FeedbackCorrection(key, plugin.UseSavedFeedback(settings)) == 2, "A historical distance-specific offset was applied to every shot.");
        var changed = settings.WithFeedbackCorrection(key, second.Timing.NextCorrectionMs);
        changed = System.Text.Json.JsonSerializer.Deserialize<VisionSettings>(System.Text.Json.JsonSerializer.Serialize(changed))!;
        changed.Validate();
        Check(changed.FeedbackCorrection(key, plugin.UseSavedFeedback(changed)) == second.Timing.NextCorrectionMs && changed.FeedbackCorrection("different-action", plugin.UseSavedFeedback(changed)) == 2
            && changed.PracticeTimingCorrections?[key + "/20"] == -18 && changed.CorrectionMs == 2,
            "Reloading changed another action, legacy history, or the confirmed baseline.");
        var trial = changed with { PluginAssistance = System.Text.Json.JsonSerializer.SerializeToElement(new { confirmed = true, calibrationTrial = true }) };
        Check(trial.FeedbackCorrection(key, plugin.UseSavedFeedback(trial)) == second.Timing.NextCorrectionMs, "An old profile lost its live timing correction.");
    }
    private static void Poll(ControllerOutputArbiter a, long t, bool held = true)
    {
        a.Sample(default, default, true, true, false, t, heldPaddles: held ? PaddleButtons.LargeRight : PaddleButtons.None);
        a.RecordOutputSubmitted(a.Output, t + 1);
    }
    private static VisionPrediction Prediction(ControllerOutputArbiter a, long seq, long t, double tau) =>
        new(a.Status.SessionGeneration, a.Status.ShotToken, seq, t, t, tau, .95, 2, true);
    internal static void CheckPolicy(IVisionGamePlugin plugin)
    {
        static VisionSettings Settings(bool enabled, bool confirmed, bool trial = false) => VisionSettings.Default with
        {
            PluginAssistance = System.Text.Json.JsonSerializer.SerializeToElement(new
                { inputMode = "rhythm", autoOcrTiming = enabled, confirmed, calibrationTrial = trial || !confirmed })
        };
        var live = Settings(true, true);
        var unconfirmed = Settings(true, false);
        var trial = Settings(true, true, trial: true);
        Check(plugin.UseSavedFeedback(live) && plugin.UseSavedFeedback(unconfirmed) && plugin.UseSavedFeedback(trial),
            "An old confirmation flag blocked live feedback.");
        Check(plugin.CreateFeedbackSession(Settings(false, true)) is { Enabled: true }, "Disabling tuning also disabled shot feedback.");
        var session = plugin.CreateFeedbackSession(live) ?? throw new Exception("Missing live recognition policy.");
        Check(session.Enabled && session.ReadWindow == TimeSpan.FromSeconds(3), "Feedback window changed.");
        var crop = session.SearchRegion(null);
        crop.Validate();
        VisionTextRegion[] banner = [new("RHYTHM LATE", .96, new(.40, .02, .20, .03)),
            new("DISTANCE 26′ 7″", .95, new(.42, .05, .18, .03))];
        session.Observe(crop, [], 10, 0);
        session.Observe(crop, [], 20, 0);
        Check(session.Observe(crop, banner, 40, 0).Result is null, "One image qualified a banner.");
        var fresh = session.Observe(crop, banner, 50, 0);
        Check(fresh.StartedAt == 40 && fresh.Result is not null, "Two matching observations did not qualify a fresh banner.");
        Check(session.Observe(crop, banner, 60, 0).Result is null, "A still-visible result was reused.");
        session.Observe(crop, banner, 90, 80);
        var second = session.Observe(crop, banner, 100, 80);
        Check(second.StartedAt == 90 && second.Result is not null, "A cleared banner did not become eligible.");
        var receipt = new VisionActionReceipt(1, 1, 1, 10, 20, 30, 56, .85, "key", "run") {
            EligibleForFeedback = true, StreamTelemetry = new("stable", "", true, 1, null, 2) };
        var first = new FeedbackContext(receipt, fresh.Result, 50, 1, null, live, 0, true, true, Guid.NewGuid(), "Test");
        var next = first with { Receipt = receipt with { Id = 2, ShotToken = 2, CompletedTimestamp = 70 }, CaptureTicks = 100, Result = second.Result };
        Check(session.Evaluate(first).ProposedCorrectionMs is null, "A single miss changed live timing.");
        Check(session.Evaluate(first).ProposedCorrectionMs is null, "A duplicate receipt counted as a second miss.");
        var plan = session.Evaluate(next);
        Check(plan.ProposedCorrectionMs is < 0 && next.CanAdjust(plan.ProposedCorrectionMs.Value), "The host rejected a qualified correction.");
        var history = System.Text.Json.JsonSerializer.SerializeToElement(plan.Describe(0, "withheld"));
        Check(history.GetProperty("ReceiptId").GetInt64() == 2 && history.GetProperty("Timing").GetString() == "late",
            "The plugin lost the original grade in its diagnostic history.");
        var independent = plugin.CreateFeedbackSession(live)!;
        Check(independent.Evaluate(next).ProposedCorrectionMs is null, "Learning leaked across sessions.");
        foreach (var settings in new[] { trial, unconfirmed, Settings(false, true) })
        {
            var policy = plugin.CreateFeedbackSession(settings)!;
            policy.Evaluate(first with { Settings = settings });
            var proposed = policy.Evaluate(next with { Settings = settings }).ProposedCorrectionMs;
            Check(settings.PluginAssistance!.Value.GetProperty("autoOcrTiming").GetBoolean() ? proposed is < 0 : proposed is null,
                "Feedback reading and automatic timing were coupled.");
        }
    }

    private static void LiveTempoFeedback()
    {
        var arbiter = new ControllerOutputArbiter(1000);
        arbiter.Configure(VisionSettings.Default with { CorrectionMs = -4, TempoCorrectionMs = 6 },
            new() { Kind = VisionActionKind.RightStickStroke, TriggerControl = ControlId.LargeRight,
                ContinueAfterTriggerRelease = true, StrokeDurationMs = 48, EndHoldMs = 6 });
        arbiter.BeginSession(); Poll(arbiter, 1, false);
        Check(arbiter.SetArmed(true), "Could not start calibrated assistance.");

        VisionActionReceipt Tap(int at)
        {
            Poll(arbiter, at); Poll(arbiter, at + 2, false);
            Check(arbiter.Submit(Prediction(arbiter, 1, at + 4, 75), at + 4), "Next P4 tap lost its forecast.");
            for (int t = at + 6; t <= at + 140; t += 2) Poll(arbiter, t, false);
            return arbiter.LastAction ?? throw new Exception("P4 tap did not complete its stroke.");
        }
        int timing = 0, tempo = 0, excellent = 0;
        AdaptiveFeedbackResult Grade(VisionActionReceipt shot, string speed, string grade) =>
            ShotFeedbackAnalysis.ComputeAdaptiveFeedback(shot.CorrectionMs, shot.TempoCorrectionMs,
                new(shot.Id, shot.RunId, "rhythm", grade, speed, "", shot.CompletedTimestamp, 1), false,
                ref timing, ref tempo, ref excellent, liveAssistance: true);

        var first = Grade(Tap(100), "slow", "late");
        Check(!first.Changed && first.SuggestedPracticeTempoMs is null, "One Slow/Late grade changed the setup.");
        var second = Tap(300);
        var update = Grade(second, "slow", "late");
        Check(second.Id == 2 && update.Timing.NextCorrectionMs == -8 && update.Tempo.NextCorrectionMs == 2
            && update.SuggestedPracticeTempoMs == 2
            && arbiter.StageFeedbackTiming(second, update.Timing.NextCorrectionMs, tempo: update.Tempo.NextCorrectionMs),
            $"Two Slow/Late grades failed to auto-tune timing and tempo: timing={update.Timing.NextCorrectionMs}, tempo={update.Tempo.NextCorrectionMs}.");
        var third = Tap(500);
        Check(arbiter.Status.Armed && third is { Id: 3, EligibleForFeedback: true, CorrectionMs: -8, TempoCorrectionMs: 2, StrokeDurationMs: 50 },
            $"The next tap lost assistance or missed auto-tuned tempo: {third}.");
        Grade(third, "fast", "excellent");
        var fourth = Grade(Tap(700), "fast", "excellent");
        Check(fourth.Changed && fourth.Tempo.DeltaMs == 4 && fourth.Tempo.NextCorrectionMs == 6 && fourth.SuggestedPracticeTempoMs == 6,
            $"Two Fast grades did not apply damped +4 ms tempo adjustment: {fourth}.");
    }
    private static void RepeatedBanner()
    {
        var seq = new ShotFeedbackBannerSequence();
        var late = new ShotFeedbackAnalysis.ParsedBanner("rhythm", "late", "none", "RHYTHM LATE", null, "23'9");
        Check(seq.Observe(1, late, true, true) == null && seq.Observe(2, late, true, true) == null, "An existing HUD was credited on startup.");
        seq.Observe(3, null, false, false); seq.Observe(4, null, false, false);
        Check(seq.Observe(5, late, true, true) == null, "A search outside the HUD manufactured a wipe.");
        seq.ConfirmClear(6); seq.Observe(7, late, true, true);
        Check(seq.Observe(8, late, true, true)?.StartedAt == 7 && seq.Observe(9, late, true, true) == null,
            "A repeated grade and distance were lost or counted twice.");
    }
    private static void Check(bool pass, string message) { if (!pass) throw new InvalidOperationException(message); }
}
