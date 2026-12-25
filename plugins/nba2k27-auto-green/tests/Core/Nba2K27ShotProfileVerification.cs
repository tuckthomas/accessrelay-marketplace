using AccessRelayStudio.Packs.Nba2K27;
using System.IO;
using System.Text.Json.Nodes;
using AccessRelayStudio.Core;

internal static class Nba2K27ShotProfileVerification
{
    internal static void Run()
    {
        ValidationAndFingerprints();
        PersistenceAndSelection();
        BoundedReadsAndIdentity();
        MeterSpeedBlendAndLegacyDefaults();
        CameraViewsAndMigration();
        ProfileMigrationChecks.Run();
        PluginOwnsProfileData();
        Nicknames();
        LastNames();
        SharedGameSettingsAcrossProfiles();
        GoatBuildValidationAndPersistence();
    }

    private static void PluginOwnsProfileData() => WithDirectory(directory =>
    {
        IVisionGamePlugin plugin = new Nba2K27VisionPlugin(directory);
        Equal("nba2k27-auto-green", plugin.Id);
        Check(plugin.ReplayPractice is NbaReplayPractice, "The installed game did not supply its practice policy.");
        Equal("feedback", ((IGameControllerPlugin)plugin).ResolveLegacyControllerAction("nbaFeedback"));
        Check(((IGameControllerPlugin)plugin).ResolveLegacyControllerAction("other") is null, "An unrecognized controller command was accepted.");
        ShotFeedbackVerification.CheckPolicy(plugin);
        Expect<InvalidOperationException>(() => ((IGameControllerPlugin)plugin).ApplyControllerAction(
            StudioProfile.CreateDefault(), "feedback", System.Text.Json.JsonSerializer.SerializeToElement(new { })));
        Check(plugin.SelectedProfile is null && plugin.Profiles.Count == 0, "A plugin starts without inventing a profile.");
        var original = Complete();
        var saved = plugin.SaveProfile(System.Text.Json.JsonSerializer.SerializeToElement(original), "");
        Equal("nba2k27:" + original.ConfigurationFingerprint, saved.AnimationProfile);
        var exported = System.Text.Json.JsonSerializer.SerializeToElement(saved.ExportProfile());
        Equal(original.Base, exported.GetProperty("Base").GetString());
        Equal(original.ThreePointRating, exported.GetProperty("ThreePointRating").GetInt32());
        IVisionGamePlugin reopened = new Nba2K27VisionPlugin(directory);
        Equal(original.Id, reopened.SelectedProfile!.Id);
        var changed = original with { Base = "Another base" };
        plugin.SaveProfile(System.Text.Json.JsonSerializer.SerializeToElement(changed), original.ConfigurationFingerprint);
        Expect<InvalidOperationException>(() => plugin.SaveProfile(System.Text.Json.JsonSerializer.SerializeToElement(original), original.ConfigurationFingerprint));
        var copy = plugin.DuplicateProfile(original.Id, "Copy");
        Check(copy.Id != original.Id, "Duplicating a plugin profile creates a new identity.");
        plugin.DeleteProfile(copy.Id);
        Check(plugin.SelectedProfile is null && plugin.Profiles.Count == 1, "Deleting the selected plugin profile leaves other saved data intact.");
    });

    private static void LastNames() => WithDirectory(directory =>
    {
        IVisionGamePlugin plugin = new Nba2K27VisionPlugin(directory);
        Nba2K27ShotProfile Save(Nba2K27ShotProfile p) => (Nba2K27ShotProfile)plugin.SaveProfile(System.Text.Json.JsonSerializer.SerializeToElement(p), "").ExportProfile();
        var store = new Nba2K27ShotProfileStore(directory);
        store.SaveGameSettings(new("DrakulaVlad2"));
        var settings = VisionSettings.Default;
        var plain = Save(Complete());
        var meter = new NbaMeterSettings { GameMode = "mycareer" };
        var (fingerprint, key, group) = (plain.ConfigurationFingerprint, meter.Key(plain, settings), meter.ShotGroupKey(plain, settings));
        var named = Save(plain with { LastName = "  Tepes III " });
        Equal("Tepes III", ((Nba2K27ShotProfile)new Nba2K27VisionPlugin(directory).Profiles.Single()).LastName);
        Check(plain != named, "A Last Name edit was not a profile change.");
        // Saved timing is found through these keys.
        Equal((fingerprint, key, group), (named.ConfigurationFingerprint, meter.Key(named, settings), meter.ShotGroupKey(named, settings)));
        Expect<InvalidDataException>(() => Save(plain with { LastName = new string('a', 33) }));
        Equal("Tepes III", ((Nba2K27ShotProfile)plugin.DuplicateProfile(named.Id, "Copy").ExportProfile()).LastName);

        string[] byLastName = ["mycareer", "street-kings", "open-court-athletics", "starting-5"];
        foreach (var mode in Nba2K27GameModes.All)
        {
            store.SaveGameSettings(store.TryLoadGameSettings()! with { GameMode = mode.Id });
            plugin.SelectProfile(named.Id);
            Equal(byLastName.Contains(mode.Id) ? new NbaPlayerLabel("Tepes III", true) : new NbaPlayerLabel("DrakulaVlad2", false),
                ((Nba2K27ShotProfile)plugin.SelectedProfile!).PlayerLabel(settings));
        }
        IVisionCaptureProfile Unnamed(string mode)
        {
            store.SaveGameSettings(store.TryLoadGameSettings()! with { GameMode = mode });
            Save(plain with { LastName = "" });
            return plugin.SelectedProfile!;
        }
        Unnamed("rec").PrepareAutomaticCapture(settings);
        Expect<InvalidDataException>(() => Unnamed("starting-5").PrepareAutomaticCapture(settings));
    });

    private static void Nicknames() => WithDirectory(directory =>
    {
        IVisionGamePlugin plugin = new Nba2K27VisionPlugin(directory);
        Nba2K27ShotProfile Save(Nba2K27ShotProfile p) => (Nba2K27ShotProfile)plugin.SaveProfile(System.Text.Json.JsonSerializer.SerializeToElement(p), "").ExportProfile();
        var plain = Save(Complete());
        Equal("Custom - Point Guard - 6'6 (6'6 WS)", plain.Name);
        var named = Save(plain with { Nickname = "  Quick pull-up " });
        Equal("Quick pull-up", named.Nickname);
        Equal("Quick pull-up · Custom - Point Guard - 6'6 (6'6 WS)", named.Name);
        Equal(plain.ConfigurationFingerprint, named.ConfigurationFingerprint);
        var copies = Enumerable.Range(0, 2).Select(_ => (Nba2K27ShotProfile)plugin.DuplicateProfile(plain.Id, "Copy").ExportProfile()).ToArray();
        Equal("Quick pull-up copy", copies[0].Nickname);
        Equal("Quick pull-up copy 2", copies[1].Nickname);
        var other = Save(copies[0] with { Nickname = "Deep threes", Base = "Another base" });
        Equal("Another base", ((Nba2K27ShotProfile)new Nba2K27VisionPlugin(directory).Profiles.Single(p => p.Id == other.Id)).Base);
        Equal(plain.Base, ((Nba2K27ShotProfile)plugin.Profiles.Single(p => p.Id == plain.Id)).Base);
        Expect<InvalidDataException>(() => Save(plain with { Nickname = new string('a', 33) }));
        string longest = new('a', 32);
        Check(((Nba2K27ShotProfile)plugin.DuplicateProfile(Save(plain with { Nickname = longest }).Id, "Copy").ExportProfile()).Nickname.Length == 32, "A copy of a long nickname is too long.");
        Equal("Copy", ((Nba2K27ShotProfile)plugin.DuplicateProfile(Save(plain with { Nickname = "" }).Id, "Copy").ExportProfile()).Nickname);
    });

    private static Nba2K27ShotProfile Complete(string name = "Standing jumper") =>
        Nba2K27ShotProfile.Create() with
        {
            Name = name, HeightInches = 78, ThreePointRating = 85,
            Base = "Custom base", UpperRelease1 = "Custom upper one", UpperRelease2 = "Custom upper two"
        };

    private static void ValidationAndFingerprints()
    {
        var profile = Complete();
        profile.Validate();
        Check(profile.ConfigurationFingerprint.Length == 64, "Configuration identity is SHA-256.");
        Equal(profile.ConfigurationFingerprint, (profile with { Id = Guid.NewGuid(), Name = "Renamed" }).ConfigurationFingerprint);
        Equal(profile.ConfigurationFingerprint, (profile with { Base = " Custom base " }).ConfigurationFingerprint);
        foreach (var changed in new[]
        {
            profile with { HeightInches = 79 }, profile with { WingspanInches = 84 },
            profile with { IsOnline = true }, profile with { ThreePointRating = 86 },
            profile with { Base = "Different base" }, profile with { UpperRelease1 = "Different upper one" },
            profile with { UpperRelease2 = "Different upper two" },
            profile with { UsesShotMeter = true, MeterReleaseType = "Custom release type" },
            profile with { ShotSpeed = 3 }, profile with { Release1Percent = 40 },
            profile with { CameraView = "2K Low" }, profile with { CameraView = "2K Legacy" }
        }) Check(profile.ConfigurationFingerprint != changed.ConfigurationFingerprint, "Every game-setting edit invalidates configuration identity.");
        foreach (var invalid in new[]
        {
            Nba2K27ShotProfile.Create() with { Name = "" }, profile with { Id = Guid.Empty }, profile with { Name = " " },
            profile with { Name = "bad\nname" }, profile with { HeightInches = int.MaxValue },
            profile with { HeightInches = 0 }, profile with { HeightInches = 68 },
            profile with { HeightInches = 89 }, profile with { WingspanInches = 77 },
            profile with { HeightInches = 88, WingspanInches = 95 }, profile with { ThreePointRating = -1 },
            profile with { ThreePointRating = 101 }, profile with { Base = "bad\nbase" },
            profile with { Base = "\ud800" },
            profile with { UsesShotMeter = true, MeterReleaseType = "bad\nrelease" },
            profile with { ShotSpeed = -1 }, profile with { ShotSpeed = 5 },
            profile with { Release1Percent = -1 }, profile with { Release1Percent = 101 },
            profile with { CameraView = "" }, profile with { CameraView = "2k" },
            profile with { CameraView = "2K low" }, profile with { CameraView = " 2K" },
            profile with { CameraView = "Broadcast" }, profile with { CameraView = null! },
            profile with { UpperRelease1 = new string('x', 121) }, profile with { UpperRelease2 = "bad\tupper" }
        }) Expect<InvalidDataException>(invalid.Validate);
        (Nba2K27ShotProfile.Create() with { Name = "Minimal meter-on", UsesShotMeter = true }).Validate();
        (Complete() with { HeightInches = 69, WingspanInches = 69 }).Validate();
        (Complete() with { HeightInches = 88, WingspanInches = 94, IsOnline = true }).Validate();
        Equal("6' 6\"", Nba2K27ShotProfile.FormatHeight(78));
        Equal("7' 10\"", Nba2K27ShotProfile.FormatHeight(94));
        Equal(profile.ConfigurationFingerprint, (profile with { MeterReleaseType = "Dormant off-mode text" }).ConfigurationFingerprint);
        var meter = profile with { UsesShotMeter = true, MeterReleaseType = "Custom type" };
        Check(meter.ConfigurationFingerprint != (meter with { MeterReleaseType = "Another type" }).ConfigurationFingerprint,
            "Active meter release type changes invalidate configuration identity.");
    }

    private static void MeterSpeedBlendAndLegacyDefaults()
    {
        WithDirectory(directory =>
        {
            var store = new Nba2K27ShotProfileStore(directory);
            var profile = Complete() with { UsesShotMeter = true, MeterReleaseType = "User-entered meter release", ShotSpeed = 2, Release1Percent = 65 };
            store.Save(profile);
            Equal(profile, store.Load(profile.Id));
            Equal(35, store.Load(profile.Id).Release2Percent);
            foreach (int percent in new[] { 0, 1, 50, 99, 100 })
            {
                var blend = profile with { Release1Percent = percent };
                blend.Validate();
                Equal(100, blend.Release1Percent + blend.Release2Percent);
            }
            foreach (int speed in new[] { 0, 1, 2, 3, 4 }) (profile with { ShotSpeed = speed }).Validate();
            var off = profile with { UsesShotMeter = false, MeterReleaseType = "Ignored old meter setting" };
            store.Save(off);
            Equal("", store.Load(off.Id).MeterReleaseType);
            Equal(off.ConfigurationFingerprint, store.Load(off.Id).ConfigurationFingerprint);

            string path = Path.Combine(directory, profile.Id.ToString("N") + ".json");
            var document = JsonNode.Parse(File.ReadAllText(path))!;
            var legacy = document["profile"]!.AsObject();
            foreach (string field in new[] { "usesShotMeter", "meterReleaseType", "shotSpeed", "release1Percent", "release2Percent" })
                legacy.Remove(field);
            File.WriteAllText(path, document.ToJsonString());
            var restored = store.Load(profile.Id);
            Equal(false, restored.UsesShotMeter);
            Equal("", restored.MeterReleaseType);
            Equal(4, restored.ShotSpeed);
            Equal(50, restored.Release1Percent);
            Equal(50, restored.Release2Percent);
            store.Select(restored.Id);
            Equal<Guid?>(restored.Id, store.LoadSelectedId());
        });
    }

    private static void CameraViewsAndMigration()
    {
        Equal("2K", Nba2K27ShotProfile.Create().CameraView);
        Check(Nba2K27ShotProfile.CameraViews.SequenceEqual(new[] { "2K", "2K Low", "2K Legacy" }),
            "Exactly the requested camera views are exposed.");
        var profile = Complete();
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        WithDirectory(directory =>
        {
            var store = new Nba2K27ShotProfileStore(directory);
            foreach (string camera in Nba2K27ShotProfile.CameraViews)
            {
                var edited = profile with { CameraView = camera };
                edited.Validate();
                fingerprints.Add(edited.ConfigurationFingerprint);
                store.Save(edited); store.Select(edited.Id);
                Equal(edited, new Nba2K27ShotProfileStore(directory).Load(edited.Id));
                Equal<Guid?>(edited.Id, store.LoadSelectedId());
            }
            Equal(3, fingerprints.Count);
            var duplicate = store.Duplicate(profile.Id, "Copied legacy-camera shot");
            Equal("2K Legacy", duplicate.CameraView);
            Equal(store.Load(profile.Id).ConfigurationFingerprint, duplicate.ConfigurationFingerprint);

            string path = Path.Combine(directory, profile.Id.ToString("N") + ".json");
            var document = JsonNode.Parse(File.ReadAllText(path))!;
            document["profile"]!.AsObject().Remove("cameraView");
            File.WriteAllText(path, document.ToJsonString());
            var legacy = store.Load(profile.Id);
            Equal("2K", legacy.CameraView);
            Equal(profile.ConfigurationFingerprint, legacy.ConfigurationFingerprint);
            document["profile"]!["cameraView"] = "Unsupported view";
            File.WriteAllText(path, document.ToJsonString());
            Expect<InvalidDataException>(() => store.Load(profile.Id));
            Equal<Guid?>(null, store.LoadSelectedId());
        });
    }

    private static void PersistenceAndSelection()
    {
        WithDirectory(directory =>
        {
            var store = new Nba2K27ShotProfileStore(directory);
            Equal(0, store.LoadAll().Count);
            Equal<Guid?>(null, store.LoadSelectedId());
            Expect<InvalidDataException>(() => store.Save(Nba2K27ShotProfile.Create() with { Name = "" }));
            var first = Complete();
            var second = Complete("Moving jumper") with { Base = "Another custom base", HeightInches = 80 };
            store.Save(first); store.Save(second); store.Select(first.Id);
            Equal(2, store.LoadAll().Count);
            Equal<Guid?>(first.Id, new Nba2K27ShotProfileStore(directory).LoadSelectedId());
            var edit = first with { ThreePointRating = 92, UpperRelease2 = "Updated upper" };
            store.Save(edit);
            Equal(edit, store.Load(first.Id));
            Equal<Guid?>(first.Id, store.LoadSelectedId());
            var copy = store.Duplicate(first.Id, " Copy ");
            Equal("Copy", copy.Name);
            Check(copy.Id != first.Id, "Duplicate gets a new ID.");
            Equal(edit.ConfigurationFingerprint, copy.ConfigurationFingerprint);
            Equal(3, store.LoadAll().Count);
            store.Select(copy.Id);
            store.Delete(first.Id);
            Equal<Guid?>(copy.Id, store.LoadSelectedId());
            store.Delete(copy.Id);
            Equal<Guid?>(null, store.LoadSelectedId());
            Equal(second, store.LoadAll().Single());
            Expect<FileNotFoundException>(() => store.Select(first.Id));
            Expect<ArgumentException>(() => store.Delete(Guid.Empty));
            Check(!Directory.EnumerateFiles(directory, "*.tmp").Any(), "Atomic writes leave no temporary files.");
        });
    }

    private static void BoundedReadsAndIdentity()
    {
        WithDirectory(directory =>
        {
            var store = new Nba2K27ShotProfileStore(directory);
            var first = Complete();
            store.Save(first); store.Select(first.Id);
            string path = Path.Combine(directory, first.Id.ToString("N") + ".json");
            string original = File.ReadAllText(path);
            var document = JsonNode.Parse(original)!;
            document["version"] = 999;
            File.WriteAllText(path, document.ToJsonString());
            Expect<InvalidDataException>(() => store.Load(first.Id));
            Equal<Guid?>(null, store.LoadSelectedId());
            document["version"] = 1;
            document["profile"]!["id"] = Guid.NewGuid().ToString();
            File.WriteAllText(path, document.ToJsonString());
            Expect<InvalidDataException>(() => store.Load(first.Id));
            File.WriteAllText(path, new string(' ', 65537));
            Expect<InvalidDataException>(() => store.Load(first.Id));
            Equal(0, store.LoadAll().Count);
            File.WriteAllText(path, original);
            Equal(first, store.Load(first.Id));
            File.WriteAllText(Path.Combine(directory, "selected-shot-profile.txt"), "../outside");
            Equal<Guid?>(null, store.LoadSelectedId());
            var macroStore = new ProfileStore(Path.Combine(directory, "macros"));
            Equal(0, macroStore.LoadAll().Count); // Separate storage does not enumerate shot documents.
            // Existing entries may still be edited at capacity; new IDs are bounded.
            for (int i = 1; i < Nba2K27ShotProfile.MaximumProfiles; i++) store.Save(Complete("Profile " + i));
            Expect<InvalidOperationException>(() => store.Save(Complete("One too many")));
            store.Save(first with { Name = "Existing profile edited at capacity" });
            Equal(Nba2K27ShotProfile.MaximumProfiles, store.LoadAll().Count);
        });
    }

    private static void SharedGameSettingsAcrossProfiles() => WithDirectory(directory =>
    {
        var plugin = new Nba2K27VisionPlugin(directory);
        var profileA = Nba2K27ShotProfile.Create() with { Name = "Offline Big", UsesShotMeter = true };
        var profileB = Nba2K27ShotProfile.Create() with { Name = "Online Guard", UsesShotMeter = true, IsOnline = true };
        var savedA = (Nba2K27ShotProfile)plugin.SaveProfile(System.Text.Json.JsonSerializer.SerializeToElement(profileA), "");
        var savedB = (Nba2K27ShotProfile)plugin.SaveProfile(System.Text.Json.JsonSerializer.SerializeToElement(profileB), "");

        var settings = VisionSettings.Default;
        var proposed = new NbaMeterSettings { Enabled = true, ShotMeterGraphic = "Arrow 2", Gamertag = "DrakulaVlad2" }.Export();
        var updatedJson = ((IVisionCaptureProfile)savedA).ConfigureLiveAssistance(settings, proposed);
        var updatedSettings = settings with { PluginAssistance = updatedJson };
        Equal("DrakulaVlad2", ((Nba2K27ShotProfile)((IVisionCaptureProfile)savedB).ExportProfile()).Gamertag);

        var reloaded = new Nba2K27VisionPlugin(directory);
        reloaded.SelectProfile(savedB.Id);
        var activeB = (Nba2K27ShotProfile)reloaded.SelectedProfile!;
        Equal("DrakulaVlad2", activeB.Gamertag);
        var auto = Nba2K27CaptureConfiguration.Read(((IVisionCaptureProfile)activeB).PrepareAutomaticCapture(VisionSettings.Default).TrainingCapture.PluginConfiguration);
        var description = System.Text.Json.JsonSerializer.SerializeToElement(((IVisionCaptureProfile)activeB).DescribeLiveAssistance(VisionSettings.Default));
        Equal("DrakulaVlad2", description.GetProperty("gameSettings").GetProperty("gamertag").GetString());
        Equal("Arrow 2", description.GetProperty("gameSettings").GetProperty("shotMeterGraphic").GetString());
        Check(((IVisionCaptureProfile)activeB).PrepareAutomaticCapture(updatedSettings).TrainingCapture.PluginConfiguration!.Value.GetProperty("gamertag").GetString() == "DrakulaVlad2",
            "Expected shared gamertag in automatic capture configuration.");
        _ = auto;
    });

    private static void GoatBuildValidationAndPersistence() => WithDirectory(directory =>
    {
        Equal(29, Nba2K27GoatBuilds.All.Count);
        foreach (var preset in Nba2K27GoatBuilds.All)
        {
            var sample = new Nba2K27ShotProfile(Guid.NewGuid(), preset.Name, preset.HeightInches, preset.ThreePointRating,
                preset.Base, preset.UpperRelease1, preset.UpperRelease2, UsesShotMeter: true, MeterReleaseType: "Push",
                ShotSpeed: preset.DefaultShotSpeed, Release1Percent: preset.Release1Percent, WingspanInches: preset.WingspanInches,
                BuildType: "goat", GoatBuild: preset.Id);
            sample.Validate();
        }

        var wilt = Nba2K27GoatBuilds.Find("wilt-chamberlain")!;
        var wiltProfile = new Nba2K27ShotProfile(Guid.NewGuid(), "Wilt GOAT", wilt.HeightInches, wilt.ThreePointRating,
            wilt.Base, wilt.UpperRelease1, wilt.UpperRelease2, UsesShotMeter: true, MeterReleaseType: "Release",
            ShotSpeed: 4, Release1Percent: wilt.Release1Percent, WingspanInches: wilt.WingspanInches,
            BuildType: "goat", GoatBuild: wilt.Id);
        var store = new Nba2K27ShotProfileStore(directory);
        store.Save(wiltProfile);
        var loaded = store.Load(wiltProfile.Id);
        Equal(wiltProfile, loaded);
        Equal(96, loaded.EffectiveWingspanInches);
        Equal("Release", loaded.MeterReleaseType);
        Equal(4, loaded.ShotSpeed);

        Expect<InvalidDataException>(() => (wiltProfile with { GoatBuild = "unknown-goat" }).Validate());
        Expect<InvalidDataException>(() => (wiltProfile with { HeightInches = 86 }).Validate());
        Expect<InvalidDataException>(() => (wiltProfile with { WingspanInches = 90 }).Validate());
        Expect<InvalidDataException>(() => (wiltProfile with { Base = "Jump Shot 3" }).Validate());
        Expect<InvalidDataException>(() => (wiltProfile with { UpperRelease1 = "Kobe Bryant" }).Validate());
        Expect<InvalidDataException>(() => (wiltProfile with { Release1Percent = 60 }).Validate());

        var custom = Complete();
        Check(custom.ConfigurationFingerprint != wiltProfile.ConfigurationFingerprint, "GOAT profile fingerprint should differ from custom.");
    });

    private static void WithDirectory(Action<string> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "AccessRelay.ShotProfile.Verify." + Guid.NewGuid().ToString("N"));
        try { action(directory); }
        finally
        {
            if (Directory.Exists(directory))
            {
                foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
                // Tests never delete recursively; remove only their empty named test folder.
                Directory.Delete(directory);
            }
        }
    }
    private static void Equal<T>(T expected, T actual) => Check(EqualityComparer<T>.Default.Equals(expected, actual), $"Expected {expected}, got {actual}.");
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
