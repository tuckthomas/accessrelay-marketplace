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
        GameModeIsolationAndBaselineChecks();
        Console.WriteLine("SUCCESS Independent tuning, live grade capture, exact profile timing reload and fresh confirmations.");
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
            if (modeControl.Options is not { Count: 12 } ||
                modeControl.Options.Any(o => string.IsNullOrWhiteSpace(o.IconGeometry)))
                throw new Exception("Game mode options in player menu missed icons.");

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
            var crewPrefs = ((IVisionCaptureProfile)magic).ConfigureFeedbackPreferences(baseSettings,
                ivp.PreparePlayerControlPreferences("gameMode", JsonSerializer.SerializeToElement("crew-hq"))!.Value);
            var crewSettings = baseSettings with { PluginAssistance = crewPrefs };
            string crewKey = magic.ResolveMeter(crewSettings).Key(magic, crewSettings);
            if (crewKey == theaterKey)
                throw new Exception("CrewHQ and Theater shared the same configuration key.");

            // Shifting stationary in Theater carries moving & minimalGreen deltas along AND records Theater's mode baseline.
            var timing = magic.MeterEvidence.Timing;
            var crewShotGroupKey = magic.ResolveMeter(crewSettings).ShotGroupKey(magic, crewSettings);
            var seededCrew = NbaMeterSettings.Read(crewSettings).WithShotGroupDeltas(crewShotGroupKey, new() { ["moving"] = 1.5, ["minimalGreen"] = -3.0 });
            crewSettings = crewSettings with { PluginAssistance = seededCrew.Export() };
            timing.StartPredictor(crewKey, crewSettings, magic.ResolveMeter(crewSettings), magic);
            var theaterMeter = magic.ResolveMeter(theaterSettings) with { ShotGroupDeltas = seededCrew.ShotGroupDeltas };
            theaterSettings = theaterSettings with { PluginAssistance = theaterMeter.Export() };
            timing.StartPredictor(theaterKey, theaterSettings, theaterMeter, magic);
            var receipt = new VisionActionReceipt(1, 5, 1, 100, 200, 300, 54, .85, theaterKey, "run") { CorrectionMs = 0 };
            var projected = timing.Project(receipt, 64.5, null, null, shareMatch: true);
            if (projected.Moving != 66.0 || projected.MinimalGreen != 61.5)
                throw new Exception($"Mode shift did not move relative shot deltas cleanly: Moving={projected.Moving}, MinimalGreen={projected.MinimalGreen}.");

            // Practice and match timing for the same shot type survive a save as separate values.
            var learned = new NbaTimingPreset(null, 11, new()
            {
                ["pullUp.contest"] = 13, ["match.pullUp.contest"] = 30, [NbaShotTiming.MatchMinimal] = 18
            });
            foreach (var preset in new[] { learned, learned with { Variants = new(learned.Variants!.Reverse()) } })
            {
                var reopened = Reopen(NbaShotTiming.ExtractGroupDeltas(preset, 10));
                if (reopened.LaneOffset(0, theaterKey, "pullUp.contest") != 3 ||
                    reopened.LaneOffset(0, theaterKey, "match.pullUp.contest") != 20 ||
                    reopened.MinimalGreenOffset(0, theaterKey) != 1 ||
                    reopened.LaneOffset(0, theaterKey, NbaShotTiming.MatchMinimal) != 8)
                    throw new Exception("Practice and match timing offsets overwrote each other when saved.");
                // A saved match offset is relative, so a shift of the shared timing carries all of it.
                var shifted = reopened.Project(receipt, 25, null, null, shareMatch: true);
                if (shifted.Variants!["match.pullUp.contest"] != 45 || shifted.Variants["pullUp.contest"] != 28)
                    throw new Exception("A shared timing change absorbed a saved match offset.");
            }
            // Files written before the two were separated still seed a match shot.
            if (Reopen(new() { ["pullUp.contest"] = 3 }).LaneOffset(0, theaterKey, "match.pullUp.contest") != 3)
                throw new Exception("An older saved shot offset no longer applies to match shots.");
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
            if (ivp.InitialFeedbackCorrection(crewSettings, crewKey) is not null)
                throw new Exception("Unrelated CrewHQ baseline inherited Theater timing.");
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
            Expect("rec", "guard", null, "A mode without any result received a starting point");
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
        };
        var update = detector.Observe(crop, blank, 120, 40, 120 * 4, theaterText, null)
            ?? throw new Exception("Theater scoreboard text failed to trigger mode switch.");
        if (update.ControlId != "gameMode" || update.OptionId != "theater" || update.RequiredConfirmations < 2)
            throw new Exception($"Unexpected mode update: {update}");

        // 2. When already in Theater, no update is raised.
        currentMode = "theater";
        if (detector.Observe(crop, blank, 120, 40, 120 * 4, theaterText, null) is not null)
            throw new Exception("Already active Theater mode should not emit an update.");

        // 3. Explicit mode banners: REC, Proving Grounds, Casual Corner, Gatorade, Park.
        currentMode = "mycareer";
        foreach (var (text, expected) in new[]
        {
            ("THE REC", "rec"),
            ("PROVING GROUNDS", "proving-grounds"),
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
        var parkHit = detector.Observe(crop, blank, 120, 40, 120 * 4,
            [new("PARK", 0.9, new VisionCrop(0.24, 0.4, 0.08, 0.2)), new("14", 0.9, new VisionCrop(0.28, 0.5, 0.05, 0.2))], null);
        if (parkHit?.OptionId != "park")
            throw new Exception("Park scoreboard with score digits should detect 'park'.");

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

        // 5. Unrelated court text must not falsely switch.
        if (detector.Observe(crop, blank, 120, 40, 120 * 4, [new("Exit", 0.95, new VisionCrop(0.9, 0.7, 0.08, 0.2))], null) is not null)
            throw new Exception("Generic 'Exit' button should never switch game mode.");
    }
}
