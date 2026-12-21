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
        if (NbaMeterSettings.Parse(JsonSerializer.SerializeToElement(new { enabled = true })).ConsecutiveMissesRequired != 2)
            throw new Exception("Profiles without a saved confirmation count must default to two.");
        var immediate = settings with { PluginAssistance = capture.ConfigureLiveAssistance(settings,
            (meter with { ConsecutiveMissesRequired = 1 }).Export()) };
        var imported = NbaMeterSettings.Parse(capture.ConfigureLiveAssistance(immediate,
            JsonSerializer.SerializeToElement(new { enabled = true, targetProgress = .75, anchorFraction = .85 })));
        if (imported.ConsecutiveMissesRequired != 1 || imported.Key(profile, settings) != key ||
            NbaMeterSettings.Parse(capture.ConfigureFeedbackTuning(immediate, false, null)).ConsecutiveMissesRequired != 1)
            throw new Exception("Changing the count lost the saved timing key or a subsequent edit lost the count.");
        foreach (int invalid in new[] { 0, -1 })
        {
            try
            {
                capture.ConfigureLiveAssistance(settings, (meter with { ConsecutiveMissesRequired = invalid }).Export());
                throw new Exception("A nonpositive confirmation count was accepted.");
            }
            catch (InvalidDataException) { }
        }
        using var live = capture.CreateLivePredictor(settings)!;
        var timing = profile.MeterEvidence.Timing;
        var preferences = settings with { PluginAssistance = profile.ConfigureFeedbackPreferences(settings,
            JsonSerializer.SerializeToElement(new { consecutiveMissesRequired = 1, poseDetection = false,
                poseMeterSearch = false, poseShotGrouping = true })) };
        var edited = NbaMeterSettings.Read(preferences);
        var expectedPreferences = meter with { ConsecutiveMissesRequired = 1, PoseDetection = false, PoseMeterSearch = false };
        if (edited.Export().GetRawText() != expectedPreferences.Export().GetRawText() ||
            edited.Key(profile, preferences) != key)
            throw new Exception("The plugin options changed unrelated profile settings or the timing key.");
        var resumed = NbaMeterSettings.Parse(profile.ConfigureFeedbackPreferences(preferences,
            JsonSerializer.SerializeToElement(new { poseDetection = true })));
        if (resumed.PoseOptions is not { Enabled: true, MeterSearch: false, ShotGrouping: true } ||
            resumed.ConsecutiveMissesRequired != 1)
            throw new Exception("Turning pose detection back on lost the per-profile choices.");
        foreach (var invalid in new object[] { new { poseDetection = 0 }, new { consecutiveMissesRequired = .5 },
            new { consecutiveMissesRequired = 0 }, new { poseMeterSearch = true, autoOcrTiming = false }, new { } })
        {
            try
            {
                profile.ConfigureFeedbackPreferences(settings, JsonSerializer.SerializeToElement(invalid));
                throw new Exception("Invalid preferences changed the profile.");
            }
            catch (InvalidDataException) { }
        }
        var posePolicy = new NbaFeedbackSession(settings, profile.MeterEvidence);
        posePolicy.FeedbackTuningChanged(preferences);
        if (live is not NbaMeterPredictor { PoseDetectionEnabled: false })
            throw new Exception("The running predictor missed the pose setting.");
        posePolicy.FeedbackTuningChanged(settings);
        const double normal = 12.625, moving = 1005.125, minimal = -1003.375, pullUp = 104.875;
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
        FeedbackContext Feedback(VisionActionReceipt shot)
        {
            var banner = new ShotFeedbackAnalysis.ParsedBanner("rhythm", "early", "none", "RHYTHM EARLY", null, "26'0", null);
            return new(shot, banner, shot.CompletedTimestamp + 1, 0, null, settings,
                normal, true, true, profile.Id, profile.Name);
        }
        FeedbackDecision Grade(VisionActionReceipt shot) => policy.Evaluate(Feedback(shot));

        timing.Applied(Shot(true), normal, moving);
        timing.Applied(Shot(tiny: true), normal, null, minimal);
        timing.Applied(Shot(true, match: true), normal, pullUp);
        // The fixture starts with an active correction that has not yet reached
        // the profile. A write can be retried without advancing the timing.
        var retry = Grade(Shot());
        retry.AcceptTimingSettings?.Invoke();
        if (retry.ProposedCorrectionMs != normal || retry.SessionOnly ||
            JsonSerializer.SerializeToElement(retry.Describe(normal, retry.Message), NbaMeterSettings.Json)
                .GetProperty("adjustedTiming").GetBoolean())
            throw new Exception("A pending grade changed the active correction or lost the pending save.");
        settings = settings.WithFeedbackCorrection(key, normal);
        // Pause assistance, then freeze before the next press. The controller
        // advances its generation even though the same predictor remains live.
        generation++;
        settings = settings with { PluginAssistance = capture.ConfigureFeedbackTuning(settings, false, generation) };
        policy.FeedbackTuningChanged(settings);
        var frozen = NbaMeterSettings.Read(settings);
        if (frozen.AutoOcrTiming || !policy.Enabled || frozen.Key(profile, settings) != live.Action.ConfigurationKey ||
            frozen.TimingPresets?[key] is not { Moving: moving, MinimalGreen: minimal } saved ||
            saved.Variants?["match.pullUp"] != pullUp)
            throw new Exception("Turning off tuning lost feedback, the action key or learned corrections.");

        // An old group already paid for the same delay. Absorb it on each
        // shared update, including after a settings round-trip between them.
        var legacy = new NbaShotTiming();
        var legacySettings = settings.WithFeedbackCorrection(key, 5.25);
        var prior = new NbaTimingPreset(null, null, new() { ["match.pullUp"] = 49.875, ["practice"] = 12 });
        foreach (var (before, after) in new[] { (5.25, 7.25), (7.25, 47.25), (47.25, 52.25) })
        {
            legacySettings = legacySettings.WithFeedbackCorrection(key, before);
            var loaded = NbaMeterSettings.Parse(frozen.WithTimingPreset(key, prior).Export());
            legacy.StartPredictor(key, legacySettings, loaded);
            prior = legacy.Project(new(1, 1, 1, 1, 2, 3, 54, .85, key, "legacy") { CorrectionMs = before },
                after, null, null, true);
            if (prior.Variants?["match.pullUp"] != Math.Max(after, 49.875) || prior.Variants?["practice"] != 12)
                throw new Exception("A previous independent adjustment was counted twice.");
        }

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
        policy = new NbaFeedbackSession(settings, profile.MeterEvidence, profile.IsOnline, profile);
        generation++;
        CheckFrozen();

        settings = settings with { PluginAssistance = capture.ConfigureFeedbackTuning(settings, true, generation) };
        policy.FeedbackTuningChanged(settings);
        var old = Shot() with { TriggerSample = new VisionTriggerSample(1, 0, 0, 0, 0) };
        if (Grade(old).ProposedCorrectionMs.HasValue || Grade(Shot()).ProposedCorrectionMs.HasValue ||
            Grade(Shot()).ProposedCorrectionMs is not > normal)
            throw new Exception("Resuming tuning reused a delayed grade or failed to learn from two fresh ones.");

        // While tuning stays on, a moving-only change must survive a reload
        // without overwriting the normal correction or the other groups.
        if (!Grade(Shot(motion: true)).SessionOnly)
            throw new Exception("An unchanged moving correction requested a redundant write.");
        var movingResult = Feedback(Shot(motion: true));
        var change = policy.Evaluate(movingResult);
        if (change.SessionOnly || change.ProposedCorrectionMs.HasValue ||
            policy.CaptureTimingSettings(movingResult) is not { } snapshot)
            throw new Exception("A moving correction did not request a separate profile save.");
        settings = JsonSerializer.Deserialize<VisionSettings>(
            JsonSerializer.Serialize(settings with { PluginAssistance = snapshot }))!;
        profile = JsonSerializer.Deserialize<Nba2K27ShotProfile>(JsonSerializer.Serialize(profile))!;
        capture = profile;
        timing = profile.MeterEvidence.Timing;
        using var restored = capture.CreateLivePredictor(settings)!;
        generation++;
        var next = Shot(motion: true);
        if (!NbaMeterSettings.Read(settings).AutoOcrTiming || settings.FeedbackCorrection(key, true) != normal ||
            normal + timing.Find(generation, next.ShotToken)?.Offset != moving + 4 ||
            timing.Snapshot(key, generation, normal) is not { MinimalGreen: minimal, Variants: { } variants } ||
            variants["match.pullUp"] != pullUp)
            throw new Exception("Reloading with auto-tuning enabled lost or mixed the saved timings.");
        var other = settings with { CaptureSourceKey = "different-source" };
        using var changed = capture.CreateLivePredictor(other)!;
        var different = timing.Begin(new(null, 1, ++generation, ++id, 1, true), changed.Action.ConfigurationKey, true);
        if (changed.Action.ConfigurationKey == key || different.Offset != 0 || other.FeedbackCorrection(changed.Action.ConfigurationKey, true) != 0)
            throw new Exception("A timing preset crossed into a different configuration.");
        Console.WriteLine("SUCCESS Independent tuning, live grade capture, exact profile timing reload and fresh confirmations.");
    }
}
