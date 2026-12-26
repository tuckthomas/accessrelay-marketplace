using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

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
        if (!edited.ControlChanges.Select(x => x.Setting).SequenceEqual(["Pose detection", "Meter search", "Miss threshold"]))
            throw new Exception("The control log did not identify the three changed preferences.");
        if ((edited with { ControlChanges = [] }).Export().GetRawText() != expectedPreferences.Export().GetRawText() ||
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
        const double normal = 12.625, minimal = 10.625, postFade = 16.625;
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

        // Moving and match pull-ups share the normal timing directly; only minimalGreen and postFade keep bounded ±6 ms trims.
        timing.Applied(Shot(tiny: true), normal, null, minimal);
        var fadeShot = Shot();
        timing.LockPostFade(timing.Find(generation, fadeShot.ShotToken)!, key);
        timing.Applied(fadeShot, normal, postFade);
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
            frozen.TimingPresets?[key] is not { Moving: null, MinimalGreen: minimal } saved ||
            saved.Variants?["postFade"] != postFade)
            throw new Exception("Turning off tuning lost feedback, the action key or bounded trim corrections.");

        // Any extreme trim delta is clamped to ±MaxGroupTrimMs so no shot type can drift far from mode timing.
        var clampedTiming = new NbaShotTiming();
        var clampedPreset = new NbaTimingPreset(999, 50, new() { ["postFade"] = -999, ["match.pullUp"] = 80, [NbaShotTiming.MatchMinimal] = 50 });
        clampedTiming.StartPredictor(key, settings.WithFeedbackCorrection(key, 10),
            frozen.WithTimingPreset(key, clampedPreset), profile);
        var clampedProj = clampedTiming.Project(new(1, 1, 1, 1, 2, 3, 54, .85, key, "clamp") { CorrectionMs = 10 },
            20, null, null, true);
        if (clampedProj.Moving is not null ||
            clampedProj.MinimalGreen != 20 + NbaShotTiming.MaxGroupTrimMs ||
            clampedProj.Variants?["postFade"] != 20 - NbaShotTiming.MaxGroupTrimMs ||
            clampedProj.Variants.ContainsKey("match.pullUp") ||
            clampedProj.Variants[NbaShotTiming.MatchMinimal] != 20 + NbaShotTiming.MaxGroupTrimMs)
            throw new Exception($"Trim clamping failed: {clampedProj}");

        void CheckFrozen()
        {
            foreach (var (motion, tiny, match, expected) in new[] { (false, false, false, normal),
                (true, false, false, normal), (false, true, false, minimal), (true, false, true, normal) })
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

        // While tuning stays on, a moving shot updates the shared timing directly
        // and carries the bounded minimalGreen / postFade trims along with it.
        if (!Grade(Shot(motion: true)).SessionOnly)
            throw new Exception("A single moving miss updated timing before confirmation.");
        var movingResult = Feedback(Shot(motion: true));
        var change = policy.Evaluate(movingResult);
        if (change.SessionOnly || change.ProposedCorrectionMs is not > normal ||
            change.AcceptTimingSettings?.Invoke() is not { } snapshot)
            throw new Exception("A confirmed moving correction did not update shared timing.");
        double movedShared = change.ProposedCorrectionMs.Value;
        double delta = movedShared - normal;
        settings = JsonSerializer.Deserialize<VisionSettings>(
            JsonSerializer.Serialize(settings.WithFeedbackCorrection(key, movedShared) with { PluginAssistance = snapshot }))!;
        profile = JsonSerializer.Deserialize<Nba2K27ShotProfile>(JsonSerializer.Serialize(profile))!;
        capture = profile;
        timing = profile.MeterEvidence.Timing;
        using var restored = capture.CreateLivePredictor(settings)!;
        generation++;
        var next = Shot(motion: true);
        if (!NbaMeterSettings.Read(settings).AutoOcrTiming || settings.FeedbackCorrection(key, true) != movedShared ||
            timing.Find(generation, next.ShotToken)?.Offset != 0 ||
            timing.Snapshot(key, generation, movedShared) is not { MinimalGreen: var savedMin, Variants: { } variants } ||
            savedMin != minimal + delta || variants["postFade"] != postFade + delta)
            throw new Exception("Reloading with auto-tuning enabled lost the unified shared timing or bounded trims.");
        var other = settings with { CaptureSourceKey = "different-source" };
        using var changed = capture.CreateLivePredictor(other)!;
        var different = timing.Begin(new(null, 1, ++generation, ++id, 1, true), changed.Action.ConfigurationKey, true);
        if (changed.Action.ConfigurationKey == key || different.Offset != 0 || other.FeedbackCorrection(changed.Action.ConfigurationKey, true) != 0)
            throw new Exception("A timing preset crossed into a different configuration.");
        GameModeIsolationAndBaselineChecks();
        Console.WriteLine("SUCCESS Unified mode timing, bounded ±6 ms trims, live grade capture, exact profile reload and fresh confirmations.");
    }

    private static void GameModeIsolationAndBaselineChecks()
    {
        var dir = Directory.CreateTempSubdirectory("AccessRelay.GameModes.");
        try
        {
            var store = new Nba2K27ShotProfileStore(dir.FullName);
            var magic = new Nba2K27ShotProfile(Guid.NewGuid(), "Magic", 78, 85, "Base", "A", "B", true, "Push")
                { MeterTimingDirectory = dir.FullName };
            var stretch = new Nba2K27ShotProfile(Guid.NewGuid(), "Stretch Big", 84, 82, "Base2", "A", "B", true, "Push")
                { MeterTimingDirectory = dir.FullName };
            store.Save(magic);
            store.Save(stretch);
            store.Select(magic.Id);

            var plugin = new Nba2K27VisionPlugin(dir.FullName);
            var ivp = (IVisionGamePlugin)plugin;
            if (!ivp.PlayerControlRequiresRestart("gameMode") || ivp.PlayerControlRequiresRestart("poseMeterSearch"))
                throw new Exception("gameMode player control did not declare restart requirement.");

            var baseSettings = VisionSettings.Default with
            {
                PluginAssistance = new NbaMeterSettings { Enabled = true, TargetProgress = .75, AnchorFraction = .85, GameMode = "crew-hq" }.Export(),
                CaptureSourceKey = "xbox-direct"
            };
            var menu = ivp.DescribePlayerMenu(baseSettings, outputArmed: false)!;
            if (menu.QuickChoiceControlId != "gameMode")
                throw new Exception("Player menu did not advertise gameMode as its QuickChoiceControlId.");
            var modeControl = menu.Controls.FirstOrDefault(c => c.Id == "gameMode")
                ?? throw new Exception("Player menu omitted gameMode selector.");
            if (modeControl.Options is not { Count: 17 } ||
                modeControl.Options.Any(o => o.IconGeometry?.StartsWith("data:image/png;base64,", StringComparison.Ordinal) != true))
                throw new Exception("Every game mode in the player menu must have an embedded PNG icon.");

            // Tuning is shown on only while assistance is on, and keeps the saved choice for when it returns.
            foreach (bool armed in new[] { false, true })
                if (ivp.DescribePlayerMenu(baseSettings, armed)!.Controls.Single(c => c.Id == "autoTune") is var tune &&
                    (tune.Enabled != armed || tune.BoolValue != armed))
                    throw new Exception($"Auto-tune did not follow auto-assistance in the player menu: assistance {armed}, tuning {tune.BoolValue}.");

            // CrewHQ and Theater must resolve to distinct ConfigurationKeys even when both are online.
            var theaterSettings = baseSettings with
            {
                PluginAssistance = ((IVisionCaptureProfile)magic).ConfigureFeedbackPreferences(baseSettings,
                    ivp.PreparePlayerControlPreferences("gameMode", JsonSerializer.SerializeToElement("theater"))!.Value)
            };
            string theaterKey = magic.ResolveMeter(theaterSettings).Key(magic, theaterSettings);
            var streetMeter = magic.ResolveMeter(theaterSettings) with { GameMode = "street-kings" };
            string streetKey = streetMeter.Key(magic, theaterSettings);
            var reportSettings = theaterSettings with
            {
                FeedbackTimingCorrections = new() { [theaterKey] = -21.1875, [streetKey] = .875 }
            };
            var report = new NbaModeReport(() => [magic], null);
            var modes = JsonSerializer.SerializeToElement(report.Describe(magic, reportSettings, null), JsonSerializerOptions.Web)[0].GetProperty("modes");
            double? Correction(string id) => modes.EnumerateArray().Single(m => m.GetProperty("id").GetString() == id)
                .GetProperty("correction").Deserialize<double?>();
            if (modes.GetArrayLength() != 17 || Correction("theater") != -21.1875 || Correction("street-kings") != .875 ||
                Correction("rec") != null || magic.ResolveMeter(theaterSettings).GameMode != "theater")
                throw new Exception("Game mode inspection changed modes or confused saved and uncalibrated timing.");
            var sizedModes = Nba2K27GameModes.All.Where(m => m.TeamSize.HasValue).ToArray();
            var formatKeys = sizedModes.Select(m => (streetMeter with { GameMode = m.Id }).Key(magic, theaterSettings)).ToArray();
            if (sizedModes.Length != 8 || formatKeys.Distinct().Count() != 8 || formatKeys[0] != theaterKey ||
                !sizedModes.Where(m => m.Venue == "park").Select(m => m.Id).SequenceEqual(["park-2v2", "park-3v3"]) ||
                sizedModes.Skip(1).Any(m => Correction(m.Id) is not null))
                throw new Exception("Team formats shared timing or lost the original Theater 1v1 calibration.");
            var copyRequest = JsonSerializer.SerializeToElement(new
            {
                copyCalibration = new { from = "theater", to = "proving-grounds", timing = true, tempo = true }
            });
            var copySource = reportSettings with { FeedbackTempoCorrections = new() { [theaterKey] = 6 } };
            var copied = copySource with { PluginAssistance = ((IVisionCaptureProfile)magic).ConfigureLiveAssistance(copySource, copyRequest) };
            var afterCopy = magic.ResolveMeter(copied);
            var proving = afterCopy with { GameMode = "proving-grounds" };
            if (afterCopy.GameMode != "theater" || afterCopy.Key(magic, copied) != theaterKey ||
                proving.Baseline?.TimingMs != -21.1875 || proving.Baseline.TempoMs + copied.TempoCorrectionMs != 6 ||
                afterCopy.Baselines?.Count != 1 || magic.InitialCorrectionForMode(proving, copied, proving.Key(magic, copied)) != -21.1875)
                throw new Exception("Copying Theater 1v1 did not isolate the Proving Grounds timing and tempo.");
            var trained = copied with { FeedbackTimingCorrections = new() { [theaterKey] = -21.1875, [proving.Key(magic, copied)] = 9 } };
            var replaced = trained with { PluginAssistance = ((IVisionCaptureProfile)magic).ConfigureLiveAssistance(trained, copyRequest) };
            var reset = magic.ResolveMeter(replaced) with { GameMode = "proving-grounds" };
            if (magic.InitialCorrectionForMode(reset, replaced, reset.Key(magic, replaced)) != -21.1875)
                throw new Exception("The previous destination correction masked the copied baseline.");
            var crewPrefs = ((IVisionCaptureProfile)magic).ConfigureFeedbackPreferences(baseSettings,
                ivp.PreparePlayerControlPreferences("gameMode", JsonSerializer.SerializeToElement("crew-hq"))!.Value);
            var crewSettings = baseSettings with { PluginAssistance = crewPrefs };
            string crewKey = magic.ResolveMeter(crewSettings).Key(magic, crewSettings);
            if (crewKey == theaterKey)
                throw new Exception("CrewHQ and Theater shared the same configuration key.");

            // Shifting stationary in Theater carries bounded minimalGreen & postFade trims along AND records Theater's mode baseline.
            var timing = magic.MeterEvidence.Timing;
            var crewShotGroupKey = magic.ResolveMeter(crewSettings).ShotGroupKey(magic, crewSettings);
            var seededCrew = NbaMeterSettings.Read(crewSettings).WithShotGroupDeltas(crewShotGroupKey,
                new() { ["moving"] = 12.0, ["minimalGreen"] = -3.0, ["postFade"] = 4.0 });
            crewSettings = crewSettings with { PluginAssistance = seededCrew.Export() };
            timing.StartPredictor(crewKey, crewSettings, magic.ResolveMeter(crewSettings), magic);
            var theaterMeter = magic.ResolveMeter(theaterSettings) with { ShotGroupDeltas = seededCrew.ShotGroupDeltas };
            theaterSettings = theaterSettings with { PluginAssistance = theaterMeter.Export() };
            timing.StartPredictor(theaterKey, theaterSettings, theaterMeter, magic);
            var receipt = new VisionActionReceipt(1, 5, 1, 100, 200, 300, 54, .85, theaterKey, "run") { CorrectionMs = 0 };
            var projected = timing.Project(receipt, 64.5, null, null, shareMatch: true);
            if (projected.Moving is not null || projected.MinimalGreen != 61.5 || projected.Variants?["postFade"] != 68.5)
                throw new Exception($"Mode shift did not move bounded trims cleanly: Moving={projected.Moving}, MinimalGreen={projected.MinimalGreen}, Variants={projected.Variants?.Count}.");

            // Only minimalGreen and postFade/match.minimalGreen trims survive a save, clamped to ±6 ms.
            var learned = new NbaTimingPreset(null, 11, new()
            {
                ["pullUp.contest"] = 40, ["match.pullUp.contest"] = 40, ["postFade"] = 25, [NbaShotTiming.MatchMinimal] = 18
            });
            foreach (var preset in new[] { learned, learned with { Variants = new(learned.Variants!.Reverse()) } })
            {
                var reopened = Reopen(NbaShotTiming.ExtractGroupDeltas(preset, 10));
                if (reopened.LaneOffset(0, theaterKey, "pullUp.contest") != 0 ||
                    reopened.LaneOffset(0, theaterKey, "match.pullUp.contest") != 0 ||
                    reopened.MinimalGreenOffset(0, theaterKey) != 1 ||
                    reopened.LaneOffset(0, theaterKey, "postFade") != NbaShotTiming.MaxGroupTrimMs ||
                    reopened.LaneOffset(0, theaterKey, NbaShotTiming.MatchMinimal) != NbaShotTiming.MaxGroupTrimMs)
                    throw new Exception("Saved bounded trims did not clamp or exclude normal shot groups.");
                // A shared timing change carries every bounded trim along.
                var shifted = reopened.Project(receipt, 25, null, null, shareMatch: true);
                if (shifted.Variants!["postFade"] != 25 + NbaShotTiming.MaxGroupTrimMs ||
                    shifted.Variants[NbaShotTiming.MatchMinimal] != 25 + NbaShotTiming.MaxGroupTrimMs ||
                    shifted.MinimalGreen != 26)
                    throw new Exception("A shared timing change absorbed a saved bounded trim.");
            }
            NbaShotTiming Reopen(Dictionary<string, double> deltas)
            {
                var saved = NbaMeterSettings.Parse((theaterMeter with { ShotGroupDeltas = null })
                    .WithShotGroupDeltas(theaterMeter.ShotGroupKey(magic, theaterSettings), deltas).Export());
                saved.Validate();
                var result = new NbaShotTiming();
                result.StartPredictor(theaterKey, theaterSettings, saved, magic);
                return result;
            }

            // Saving Theater's baseline lets a second jumper inherit +64.5 ms when switching into Theater.
            store.RecordModeTiming("theater", "magic", 64.5);
            ((IVisionCaptureProfile)magic).ConfigureFeedbackPreferences(baseSettings,
                ivp.PreparePlayerControlPreferences("gameMode", JsonSerializer.SerializeToElement("theater"))!.Value);
            ivp.SelectProfile(stretch.Id);
            var stretchTheaterKey = stretch.ResolveMeter(theaterSettings).Key(stretch, theaterSettings);
            if (ivp.InitialFeedbackCorrection(theaterSettings, stretchTheaterKey) != 64.5)
                throw new Exception("Second profile did not inherit saved Theater baseline.");
            ((IVisionCaptureProfile)magic).ConfigureFeedbackPreferences(baseSettings,
                ivp.PreparePlayerControlPreferences("gameMode", JsonSerializer.SerializeToElement("crew-hq"))!.Value);
            ivp.SelectProfile(magic.Id);
            if (ivp.InitialFeedbackCorrection(crewSettings, crewKey) != 64.5)
                throw new Exception("Untuned online CrewHQ did not inherit same-class Theater timing.");
            var mycourtPrefs = ((IVisionCaptureProfile)magic).ConfigureFeedbackPreferences(baseSettings,
                ivp.PreparePlayerControlPreferences("gameMode", JsonSerializer.SerializeToElement("mycourt"))!.Value);
            var mycourtSettings = baseSettings with { PluginAssistance = mycourtPrefs };
            string mycourtKey = magic.ResolveMeter(mycourtSettings).Key(magic, mycourtSettings);
            if (ivp.InitialFeedbackCorrection(mycourtSettings, mycourtKey) is not null)
                throw new Exception("Offline MyCOURT inherited online Theater timing.");
            ModeDelayChecks();
            GameModeAutoDetectionChecks();
            Console.WriteLine("PASS Game mode isolation, player menu icons, mode baseline inheritance, relative shot deltas, and auto-check.");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void ModeDelayChecks()
    {
        var dir = Directory.CreateTempSubdirectory("AccessRelay.ModeDelay.");
        try
        {
            var store = new Nba2K27ShotProfileStore(dir.FullName);
            void Expect(string mode, string shot, double? expected, string reason)
            {
                double? actual = store.TryLoadGameSettings()?.StartingCorrection(mode, shot);
                if (actual != expected) throw new Exception($"{reason}: {actual} instead of {expected}.");
            }
            // Files from earlier versions only hold the last value tuned in each mode.
            store.SaveGameSettings(new(GameMode: "theater", ModeTimingOffsets: new() { ["street-kings"] = 95 }));
            Expect("street-kings", "center", 95, "An earlier saved mode value was lost");
            store.RecordModeTiming("crew-hq", "center", -26);
            store.RecordModeTiming("theater", "center", 50);
            Expect("theater", "guard", 50, "A new jump shot did not start from the mode's delay");
            // The guard releases 10 ms later than the center in CrewHQ, so also in Theater.
            store.RecordModeTiming("crew-hq", "guard", -16);
            Expect("theater", "guard", 60, "A jump shot's own timing did not follow it into another mode");
            Expect("theater", "center", 50, "Tuning another jump shot changed a saved starting point");
            Expect("theater", "wing", 50, "One jump shot's timing leaked into the mode's delay");
            Expect("rec", "guard", -16, "Untuned online REC did not inherit same-class exact-shot timing from CrewHQ");
            store.RecordModeTiming("theater", "guard", 61);
            Expect("theater", "guard", 61, "A measured starting point was replaced by an estimate");
            var saved = store.TryLoadGameSettings()!;
            if (saved.ModeTimingOffsets!["theater"] != 55.5 || saved.ModeTimingOffsets["crew-hq"] != -21 ||
                saved.ModeTimingOffsets["street-kings"] != 95 || saved.GameMode != "theater")
                throw new Exception("The mode's own delay did not combine every jump shot tuned there.");
            // Saving the meter appearance keeps both, and the file stays bounded.
            store.SaveGameSettings(new(ShotMeterSize: "Large", GameMode: "crew-hq"));
            Expect("theater", "guard", 61, "Saving game settings discarded the jump-shot timing");
            for (int i = 0; i < 200; i++) store.RecordModeTiming("theater", "shot" + i, i);
            if (store.TryLoadGameSettings()!.ModeShotTimings!["theater"].Count != 64)
                throw new Exception("Saved jump-shot timings were not limited.");
            Expect("theater", "shot199", 199, "The newest jump shot was dropped");

            // Online lobby ping differences must never poison offline modes or exceed MaxCrossModeShotDeltaMs.
            var guarded = new Nba2K27ShotProfileStore(Directory.CreateTempSubdirectory("AccessRelay.ModeGuard.").FullName);
            try
            {
                guarded.RecordModeTiming("mycourt", "shotA", -90);
                guarded.RecordModeTiming("mycourt", "shotC", -100);
                guarded.RecordModeTiming("theater", "shotA", -15.75);
                guarded.RecordModeTiming("theater", "shotC", -38.625);
                guarded.RecordModeTiming("theater", "shotB", -94.6875);
                double? offlineStart = guarded.TryLoadGameSettings()?.StartingCorrection("mycourt", "shotB");
                if (offlineStart != -95)
                    throw new Exception($"Online Theater spread poisoned offline MyCOURT start: {offlineStart} instead of -95.");

                guarded.RecordModeTiming("crew-hq", "shotX", -20);
                guarded.RecordModeTiming("crew-hq", "shotY", -80);
                guarded.RecordModeTiming("rec", "shotX", -30);
                double? largeOnlineDelta = guarded.TryLoadGameSettings()?.StartingCorrection("rec", "shotY");
                if (largeOnlineDelta != -30)
                    throw new Exception($"Cross-mode delta > {Nba2K27GameSettings.MaxCrossModeShotDeltaMs} ms was applied: {largeOnlineDelta} instead of -30.");
            }
            finally { Directory.Delete(guarded.DirectoryPath, recursive: true); }

            // Same-class fallback: online<->online inherits exact shot first then mode median; offline/online never mix.
            var sameClass = new Nba2K27ShotProfileStore(Directory.CreateTempSubdirectory("AccessRelay.SameClass.").FullName);
            try
            {
                sameClass.RecordModeTiming("theater", "mainShot", -21.1875);
                var gs = sameClass.TryLoadGameSettings()!;
                if (gs.StartingCorrection("rec", "mainShot") != -21.1875)
                    throw new Exception($"Untuned online REC did not inherit exact Theater shot: {gs.StartingCorrection("rec", "mainShot")}.");
                if (gs.StartingCorrection("rec", "otherShot") != -21.1875)
                    throw new Exception($"Untuned online REC did not inherit Theater mode offset: {gs.StartingCorrection("rec", "otherShot")}.");
                if (gs.StartingCorrection("mycourt", "mainShot") is not null)
                    throw new Exception("Offline MyCOURT inherited online Theater timing.");

                var offlineOnly = new Nba2K27ShotProfileStore(Directory.CreateTempSubdirectory("AccessRelay.OfflineOnly.").FullName);
                try
                {
                    offlineOnly.RecordModeTiming("mycourt", "mainShot", -90);
                    if (offlineOnly.TryLoadGameSettings()!.StartingCorrection("rec", "mainShot") is not null)
                        throw new Exception("Online REC inherited offline MyCOURT timing.");
                }
                finally { Directory.Delete(offlineOnly.DirectoryPath, recursive: true); }
            }
            finally { Directory.Delete(sameClass.DirectoryPath, recursive: true); }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("PASS Mode delay stays separate from each jump shot's own timing.");
    }

    private static void GameModeAutoDetectionChecks()
    {
        string currentMode = "crew-hq";
        var detector = new Nba2K27GameModeDetector(() => currentMode);
        if (detector.CheckInterval != TimeSpan.FromSeconds(60))
            throw new Exception("Auto-check polling interval must default to 60 seconds.");
        var crop = detector.SearchRegion;
        byte[] blank = new byte[120 * 40 * 4];

        // 1. Scoreboard OCR detects Theater when currently CrewHQ.
        var theaterText = new[]
        {
            new VisionTextRegion("THE", 0.95, new VisionCrop(0.24, 0.30, 0.04, 0.12)),
            new VisionTextRegion("THEATER", 0.98, new VisionCrop(0.22, 0.42, 0.08, 0.22)),
            new VisionTextRegion("1v1", 0.98, new VisionCrop(0.32, 0.42, 0.08, 0.22)),
        };
        var update = detector.Observe(crop, blank, 120, 40, 120 * 4, theaterText, null)
            ?? throw new Exception("Theater scoreboard text failed to trigger mode switch.");
        if (update.ControlId != "detectedMode" || update.OptionId != "theater" || update.RequiredConfirmations < 2)
            throw new Exception($"Unexpected mode update: {update}");

        // 2. When already in Theater, no update is raised.
        currentMode = "theater";
        if (detector.Observe(crop, blank, 120, 40, 120 * 4, theaterText, null) is not null)
            throw new Exception("Already active Theater mode should not emit an update.");

        currentMode = "theater-3v3";
        if (detector.Observe(crop, blank, 120, 40, 120 * 4, theaterText[..2], null) is not null)
            throw new Exception("A venue-only banner changed the chosen team size.");

        // 3. Explicit mode banners: REC, Proving Grounds, Casual Corner, Gatorade, Park.
        currentMode = "mycareer";
        foreach (var (text, expected) in new[]
        {
            ("THE REC", "rec"),
            ("PROVING GROUNDS 1v1", "proving-grounds"),
            ("PROVING GROUNDS 2 VS 2", "proving-grounds-2v2"),
            ("3v3 PROVING GROUNDS", "proving-grounds-3v3"),
            ("THE THEATER 2v2", "theater-2v2"),
            ("THEATER 3 ON 3", "theater-3v3"),
            ("CASUAL CORNER", "casual-corner"),
            ("GATORADE", "gatorade"),
            ("THE REC STARTING 5", "starting-5"),
            ("OPENRUN ATHLETICS", "open-court-athletics"),
        })
        {
            var hit = detector.Observe(crop, blank, 120, 40, 120 * 4, [new(text, 0.9, new VisionCrop(0.2, 0.4, 0.15, 0.2))], null);
            if (hit?.OptionId != expected)
                throw new Exception($"Expected '{expected}' from '{text}', got '{hit?.OptionId}'.");
        }
        foreach (var (banner, expected) in new[] {
            ("THE PARK 2v2", "park-2v2"), ("PARK 3 ON 3", "park-3v3"),
            ("PARK", null), ("PARK 1v1", null), ("PARK 2v2 3v3", null)
        })
        {
            var parkHit = detector.Observe(crop, blank, 120, 40, 120 * 4,
                [new(banner, 0.9, new VisionCrop(0.24, 0.4, 0.08, 0.2)), new("14", 0.9, new VisionCrop(0.28, 0.5, 0.05, 0.2))], null);
            if (parkHit?.OptionId != expected)
                throw new Exception($"Incorrect Park format for {banner}: {parkHit?.OptionId}.");
        }

        // 4. Stylized Street Kings fallback: empty OCR + dark metallic scoreboard bar + gold crown + orange ball.
        int w = 400, h = 120, stride = w * 4;
        byte[] bgra = new byte[stride * h];
        // Fill dark metallic bar across center (x: 0.40..0.60, y: 0.89..0.98)
        int bx0 = (int)((0.40 - crop.Left) / crop.Width * w);
        int bx1 = (int)((0.60 - crop.Left) / crop.Width * w);
        int by0 = (int)((0.89 - crop.Top) / crop.Height * h);
        int by1 = (int)((0.98 - crop.Top) / crop.Height * h);
        for (int y = by0; y < by1; y++)
            for (int x = bx0; x < bx1; x++)
            {
                int i = y * stride + x * 4;
                bgra[i] = 42; bgra[i + 1] = 36; bgra[i + 2] = 32; bgra[i + 3] = 255;
            }
        // Paint crown gold & ball orange-red inside central badge box (x: 0.48..0.52, y: 0.91..0.97)
        int gx0 = (int)((0.485 - crop.Left) / crop.Width * w);
        int gx1 = (int)((0.515 - crop.Left) / crop.Width * w);
        int gy0 = (int)((0.912 - crop.Top) / crop.Height * h);
        int gy1 = (int)((0.935 - crop.Top) / crop.Height * h);
        int oy1 = (int)((0.960 - crop.Top) / crop.Height * h);
        for (int y = gy0; y < gy1; y++)
            for (int x = gx0; x < gx1; x++)
            {
                int i = y * stride + x * 4;
                bgra[i] = 30; bgra[i + 1] = 175; bgra[i + 2] = 215; bgra[i + 3] = 255; // Gold BGR
            }
        for (int y = gy1; y < oy1; y++)
            for (int x = gx0; x < gx1; x++)
            {
                int i = y * stride + x * 4;
                bgra[i] = 35; bgra[i + 1] = 65; bgra[i + 2] = 190; bgra[i + 3] = 255; // Basketball orange-red BGR
            }
        var streetKings = detector.Observe(crop, bgra, w, h, stride, Array.Empty<VisionTextRegion>(), null);
        if (streetKings?.OptionId != "street-kings")
            throw new Exception($"Street Kings visual scoreboard fallback failed: {streetKings?.OptionId}");

        // Repeated scoreboard reads must never replace a saved game or shot-profile choice.
        var directory = Directory.CreateTempSubdirectory("ModeSelection-");
        try
        {
            var plugin = new Nba2K27VisionPlugin(directory.FullName);
            var settings = VisionSettings.Default with { PluginAssistance = new NbaMeterSettings().Export() };
            var fresh = plugin.CreateEnvironmentMonitor(settings)!;
            if (fresh.Observe(crop, bgra, w, h, stride, [], null)?.OptionId != "street-kings")
                throw new Exception("A new setup cannot detect the scoreboard.");
            var theater = settings with { PluginAssistance = new NbaMeterSettings { GameMode = "theater" }.Export() };
            AssertPinned(plugin.CreateEnvironmentMonitor(theater)!);
            var store = new Nba2K27ShotProfileStore(directory.FullName);
            store.SaveGameSettings(new(GameMode: "theater"));
            AssertPinned(new Nba2K27VisionPlugin(directory.FullName).CreateEnvironmentMonitor(settings)!);
            if (store.TryLoadGameSettings()?.GameMode != "theater") throw new Exception("Theater was overwritten.");

            void AssertPinned(IVisionEnvironmentMonitor monitor)
            {
                for (int i = 0; i < 3; i++)
                    if (monitor.Observe(monitor.SearchRegion, bgra, w, h, stride, [], null) != null ||
                        monitor.Observe(monitor.SearchRegion, blank, 120, 40, 480,
                            [new("STREET KINGS", .99, new VisionCrop(.4, .3, .2, .1))], null) != null)
                        throw new Exception("Scoreboard overrode a saved Theater selection.");
            }
        }
        finally { directory.Delete(true); }

        // 5. Unrelated court text must not falsely switch.
        if (detector.Observe(crop, blank, 120, 40, 120 * 4, [new("Exit", 0.95, new VisionCrop(0.9, 0.7, 0.08, 0.2))], null) is not null)
            throw new Exception("Generic 'Exit' button should never switch game mode.");
    }
}
