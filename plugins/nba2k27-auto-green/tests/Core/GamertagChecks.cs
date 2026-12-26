using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using System.Text.Json;

internal static class GamertagChecks
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("nba-gamertag-");
        try
        {
            string profiles = root.CreateSubdirectory("profiles").FullName;
            string vision = root.CreateSubdirectory("vision").FullName;
            var sync = new NbaGamertagSync(profiles, vision);
            var store = new Nba2K27ShotProfileStore(profiles, sync);
            var one = Nba2K27ShotProfile.Create() with { Gamertag = "First", UsesShotMeter = true };
            var two = one with { Id = Guid.NewGuid(), Nickname = "Second build" };
            store.Save(one);
            store.Save(two);
            store.Select(one.Id);
            string Shot(Guid id) => Path.Combine(profiles, id.ToString("N") + ".json");
            string Vision(Guid id) => Path.Combine(vision, id.ToString("N") + ".json");
            var orphan = Guid.NewGuid();
            var otherGame = Guid.NewGuid();
            var broken = Guid.NewGuid();
            string Data(Guid id, string animation, string tag) => JsonSerializer.Serialize(new {
                version = 1, profileId = id, settings = new {
                    animationProfile = animation, correctionMs = -7.5,
                    pluginAssistance = new { gamertag = tag, unrelated = new { gamertag = "First" } },
                    trainingCapture = new { pluginConfiguration = new { gamertag = tag, meterOn = true } },
                    samples = new[] { new { gamertag = "First" } }
                }
            });
            string Payload(Guid id, string tag) => Data(id, "nba2k27:test", tag);
            string other = Data(otherGame, "other-game:one", "First");
            File.WriteAllText(Vision(otherGame), other);
            File.WriteAllText(Vision(broken), "malformed");
            File.WriteAllText(Shot(two.Id) + ".bak", "First");
            foreach (var id in new[]{one.Id,two.Id,orphan}) File.WriteAllText(Vision(id), Payload(id, "First"));
            var plugin = new Nba2K27VisionPlugin(profiles, sync);
            var active = plugin.SelectedProfile!;
            var current = VisionSettings.Default;
            string tag = "New Name 42";
            var updated = active.ConfigureLiveAssistance(current, new NbaMeterSettings { Gamertag = tag, Enabled = true }.Export());
            foreach (var id in new[]{one.Id,two.Id,orphan})
                Equal(Payload(id,tag), File.ReadAllText(Vision(id)));
            foreach (var id in new[]{one.Id,two.Id})
                Equal(tag, JsonDocument.Parse(File.ReadAllBytes(Shot(id))).RootElement.GetProperty("profile").GetProperty("gamertag").GetString());
            Equal(other,File.ReadAllText(Vision(otherGame)));
            Equal("malformed",File.ReadAllText(Vision(broken)));
            Equal("First",File.ReadAllText(Shot(two.Id)+".bak"));
            Equal(one.Id, store.LoadSelectedId());
            // The existing animation identity incorporates the effective gamertag.
            Equal((one with { Gamertag = tag }).ConfigurationFingerprint, store.Load(one.Id).ConfigurationFingerprint);

            // Simulate Studio saving its stale capture payload after the plugin returned.
            File.WriteAllText(Vision(one.Id), Payload(one.Id,"First"));
            var stale = current with { PluginAssistance = updated, TrainingCapture = current.TrainingCapture with {
                PluginConfiguration = JsonSerializer.SerializeToElement(new { gamertag = "First" }) } };
            active.DescribeLiveAssistance(stale);
            Equal(Payload(one.Id,tag), File.ReadAllText(Vision(one.Id)));

            // A repair on load must be idempotent and must not require another edit.
            File.WriteAllText(Vision(orphan),Payload(orphan,"First"));
            var originalWrite = File.GetLastWriteTimeUtc(Shot(one.Id));
            _ = new Nba2K27VisionPlugin(profiles,sync);
            Equal(Payload(orphan,tag),File.ReadAllText(Vision(orphan)));
            Equal(originalWrite,File.GetLastWriteTimeUtc(Shot(one.Id)));
            string unicode = "Player + Å";
            active.ConfigureLiveAssistance(current, new NbaMeterSettings { Gamertag = unicode }.Export());
            Equal(Payload(orphan,unicode),File.ReadAllText(Vision(orphan)));
            Equal(unicode,store.Load(two.Id).Gamertag);
            Console.WriteLine("SUCCESS shared gamertag updates, late writes, startup repair and isolation.");
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception("Gamertag synchronization mismatch: " + actual);
    }
}
