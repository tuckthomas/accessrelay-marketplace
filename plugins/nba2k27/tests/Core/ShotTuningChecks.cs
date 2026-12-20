using System.Diagnostics;
using System.Text.Json;
using EliteScriptStudio.Core;
using EliteScriptStudio.Packs.Nba2K27;

internal static class ShotTuningChecks
{
    internal static void Run()
    {
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Online", 78, 85, "Base", "A", "B", true, "Push", IsOnline: true);
        IVisionCaptureProfile capture = profile;
        var meter = new NbaMeterSettings { Enabled = true, TargetProgress = .75, AnchorFraction = .85 };
        var settings = VisionSettings.Default with { PluginAssistance = meter.Export(), CaptureSourceKey = "test-source" };
        string key = meter.Key(profile, settings);
        using var live = capture.CreateLivePredictor(settings)!;
        var timing = profile.MeterEvidence.Timing;
        const double normal = 12.625, moving = 5.125, minimal = -3.375, pullUp = 4.875;
        IVisionFeedbackSession policy = new NbaFeedbackSession(settings, profile.MeterEvidence);
        int id = 0;
        long generation = 3;
        VisionActionReceipt Shot(bool motion = false, bool tiny = false, bool match = false)
        {
            long start = Stopwatch.GetTimestamp() + ++id * Stopwatch.Frequency;
            var trigger = new VisionTriggerSample(start, 0, 0, motion ? short.MaxValue : (short)0, 0);
            var opening = timing.Begin(new(null, start, generation, id, start, true) { TriggerSample = trigger },
                key, motion, scoreboard: match);
            for (int i = 0; i < 3; i++) opening = timing.ObserveGreen(opening, key, tiny ? 0 : .3);
            return new(id, generation, id, start + 1, start + 2, start + 3, 54, .85, key, "run")
            {
                TriggerSample = trigger, EligibleForFeedback = true, CorrectionMs = normal,
                StreamTelemetry = new("stable", "", true, 1, null, 2)
            };
        }
        FeedbackDecision Grade(VisionActionReceipt shot)
        {
            var banner = new ShotFeedbackAnalysis.ParsedBanner("rhythm", "early", "none", "RHYTHM EARLY", null, "26'0", null);
            return policy.Evaluate(new(shot, banner, shot.CompletedTimestamp + 1, 0, null, settings,
                normal, true, true, profile.Id, profile.Name));
        }

        timing.Applied(Shot(true), normal, moving);
        timing.Applied(Shot(tiny: true), normal, null, minimal);
        timing.Applied(Shot(true, match: true), normal, pullUp);
        if (Grade(Shot()).ProposedCorrectionMs.HasValue) throw new Exception("A single ordinary grade adjusted timing.");
        // Pause assistance, then freeze before the next press. The controller
        // advances its generation even though the same predictor remains live.
        generation++;
        settings = settings.WithFeedbackCorrection(key, normal);
        settings = settings with { PluginAssistance = capture.ConfigureFeedbackTuning(settings, false, generation) };
        policy.FeedbackTuningChanged(settings);
        var frozen = NbaMeterSettings.Read(settings);
        if (frozen.AutoOcrTiming || !policy.Enabled || frozen.Key(profile, settings) != live.Action.ConfigurationKey ||
            frozen.TimingPresets?[key] is not { Moving: moving, MinimalGreen: minimal } saved ||
            saved.Variants?["match.pullUp"] != pullUp)
            throw new Exception("Turning off tuning lost feedback, the action key or learned corrections.");

        void CheckFrozen()
        {
            foreach (var (motion, tiny, match, expected) in new[] { (false, false, false, normal),
                (true, false, false, moving), (false, true, false, minimal), (true, false, true, pullUp) })
            for (int i = 0; i < 4; i++)
            {
                var shot = Shot(motion, tiny, match);
                var decision = Grade(shot);
                var detail = JsonSerializer.SerializeToElement(decision.Describe(normal, decision.Message), NbaMeterSettings.Json);
                if (decision.ProposedCorrectionMs.HasValue || detail.GetProperty("adjustedTiming").GetBoolean() ||
                    detail.GetProperty("effectiveCorrectionMs").GetDouble() != expected ||
                    detail.GetProperty("autoTuneEnabled").GetBoolean() || detail.GetProperty("timing").GetString() != "early" ||
                    !decision.Message.Contains("Auto-tuning is off") || timing.Confirmed(generation, shot.ShotToken))
                    throw new Exception($"Disabled tuning changed or lost the {expected} ms correction or its grade.");
            }
        }
        CheckFrozen();
        generation++;
        CheckFrozen();

        // The settings parser also accepts .NET property casing in imported profiles.
        settings = settings with { PluginAssistance = JsonSerializer.SerializeToElement(new { AutoOcrTiming = false }) };
        if (Grade(Shot()).ProposedCorrectionMs.HasValue || Grade(Shot()).ProposedCorrectionMs.HasValue)
            throw new Exception("An imported disabled tuner adjusted timing.");
        settings = settings with { PluginAssistance = frozen.Export() };

        // Simulate a fresh process with no evidence retained from the previous profile object.
        settings = JsonSerializer.Deserialize<VisionSettings>(JsonSerializer.Serialize(settings))!;
        profile = JsonSerializer.Deserialize<Nba2K27ShotProfile>(JsonSerializer.Serialize(profile))!;
        capture = profile;
        timing = profile.MeterEvidence.Timing;
        using var reopened = capture.CreateLivePredictor(settings)!;
        policy = new NbaFeedbackSession(settings, profile.MeterEvidence);
        generation++;
        CheckFrozen();

        settings = settings with { PluginAssistance = capture.ConfigureFeedbackTuning(settings, true, generation) };
        policy.FeedbackTuningChanged(settings);
        var old = Shot() with { TriggerSample = new VisionTriggerSample(1, 0, 0, 0, 0) };
        if (Grade(old).ProposedCorrectionMs.HasValue || Grade(Shot()).ProposedCorrectionMs.HasValue ||
            Grade(Shot()).ProposedCorrectionMs is not > normal)
            throw new Exception("Resuming tuning reused a delayed grade or failed to learn from two fresh ones.");
        var other = settings with { CaptureSourceKey = "different-source" };
        using var changed = capture.CreateLivePredictor(other)!;
        var different = timing.Begin(new(null, 1, ++generation, ++id, 1, true), changed.Action.ConfigurationKey, true);
        if (changed.Action.ConfigurationKey == key || different.Offset != 0 || other.FeedbackCorrection(changed.Action.ConfigurationKey, true) != 0)
            throw new Exception("A timing preset crossed into a different configuration.");
        Console.WriteLine("SUCCESS Independent tuning, live grade capture, exact profile timing reload and fresh confirmations.");
    }
}
