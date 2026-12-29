using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class ProfileMigrationChecks
{
    internal static void Run()
    {
        CheckProfile("Jumper (The Theater)", true);
        CheckProfile("Jumper (CrewHQ)", true);
        CheckProfile("Jumper (Offline)", false);
        CheckProfile("Jumper", false);
        CheckProfile("Guard", true, initialOnline: true);
        CheckProfile("Legacy height", false, 68);
        Console.WriteLine("SUCCESS Legacy shot profiles retain model identity, original timing and selection across migration.");
    }

    private static void CheckProfile(string name, bool online, int height = 78, bool? initialOnline = null)
    {
        var directory = Directory.CreateTempSubdirectory("AccessRelay.ProfileMigration.");
        try
        {
            var id = Guid.NewGuid();
            string path = Path.Combine(directory.FullName, $"{id:N}.json");
            // Do not use the current profile serializer to construct a pre-upgrade file.
            var legacy = new
            {
                id, name, heightInches = height, threePointRating = 87, @base = "Synthetic",
                upperRelease1 = "First", upperRelease2 = "Second", usesShotMeter = true,
                meterReleaseType = "Push", shotSpeed = 3, release1Percent = 61, cameraView = "2K Low", gamertag = "Fixture"
            };
            byte[] original = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, profile = legacy });
            File.WriteAllBytes(path, original);
            File.WriteAllText(Path.Combine(directory.FullName, "selected-shot-profile.txt"), id.ToString("N"));
            var store = new Nba2K27ShotProfileStore(directory.FullName);
            var profile = store.Load(id, initialOnline);
            Check(profile.Name == name && profile.Id == id && profile.HeightInches == height &&
                profile.WingspanInches == height && profile.IsOnline == online, "Legacy fields were inferred incorrectly.");
            byte[] migrated = File.ReadAllBytes(path);
            using var document = JsonDocument.Parse(migrated);
            var saved = document.RootElement.GetProperty("profile");
            var setup = saved.GetProperty("legacySetup");
            Check(document.RootElement.GetProperty("version").GetInt32() == 1 &&
                saved.GetProperty("isOnline").GetBoolean() == online && saved.GetProperty("wingspanInches").GetInt32() == height &&
                setup.GetProperty("isOnline").GetBoolean() == online && setup.GetProperty("heightInches").GetInt32() == height,
                "Migration did not persist the original setup in the compatible v1 document.");
            Check(store.LoadAll().Single() == profile && store.Load(id, !online) == profile && store.LoadSelectedId() == id &&
                migrated.SequenceEqual(File.ReadAllBytes(path)), "Reopening the library changed the migrated file or lost selection.");
            Check(original.SequenceEqual(File.ReadAllBytes(path + ".before-player-fields.bak")),
                "The original profile backup changed on a second import.");

            // The old v3 animation identity includes the tag but excludes the profile's name and ID.
            string fingerprint = Hash(JsonSerializer.Serialize(new
            {
                version = 3, legacy.heightInches, legacy.threePointRating, legacy.cameraView, legacy.@base,
                legacy.upperRelease1, legacy.upperRelease2, legacy.usesShotMeter, legacy.meterReleaseType,
                legacy.shotSpeed, legacy.release1Percent, release2Percent = 39
            }) + "\nidentity-tag-v1:Fixture");
            var meter = new NbaMeterSettings { Enabled = true, StrokeDurationMs = 56, AnchorFraction = .85, TargetProgress = .75 };
            // The action still uses the original key. Only the Curve sweep
            // cache changed when the reference moved to the physical rim.
            string action = LegacyKey(id, 56, -4.5), sweep = Hash("physical-span-v1:" + LegacyKey(id, 80, 0));
            var settings = (VisionSettings.Default with { CaptureSourceKey = "fixture", CorrectionMs = -4.5,
                EstimatedVideoDelayMs = 60, EstimatedInputDelayMs = 15 }).WithFeedbackCorrection(action, 6.25);
            Verify(profile, online);
            if (height == 68) return;
            profile = Save(profile, "PG", "Custom - Point Guard - 6'6 (6'6 WS)", online);
            profile = Save(profile, "PF", "Custom - Power Forward - 6'6 (6'6 WS)", !online);
            Save(profile, "C", "Custom - Center - 6'6 (6'6 WS)", online);

            Nba2K27ShotProfile Save(Nba2K27ShotProfile current, string position, string expectedName, bool mode)
            {
                var plugin = new Nba2K27VisionPlugin(directory.FullName);
                var draft = JsonSerializer.SerializeToNode(plugin.SelectedProfile!.ExportProfile(), JsonSerializerOptions.Web)!.AsObject();
                draft["name"] = "Typed name"; // Saved names come from the player's position and size.
                draft["position"] = position;
                draft["isOnline"] = mode;
                draft.Remove("legacySetup"); // The editor need not echo private migration data.
                var result = plugin.SaveProfile(JsonSerializer.SerializeToElement(draft), current.ConfigurationFingerprint);
                var reopened = (Nba2K27ShotProfile)new Nba2K27VisionPlugin(directory.FullName).SelectedProfile!;
                Check(result.Id == id && reopened.Id == id && reopened.Name == expectedName && reopened.Position == position && reopened.WingspanInches == height &&
                    reopened.IsOnline == mode, "The saved profile lost an edit on reopen.");
                Verify(reopened, mode);
                return reopened;
            }

            void Verify(Nba2K27ShotProfile current, bool mode)
            {
                Check((current.ConfigurationFingerprint == fingerprint) == (mode == online) &&
                    ((IVisionCaptureProfile)current).AnimationProfile == "nba2k27:" + current.ConfigurationFingerprint,
                    "Only the original mode should retain the existing animation identity.");
                string key = meter.Action(current, settings).ConfigurationKey;
                Check((key == action) == (mode == online) && (meter.TuningContextKey(current, settings) == sweep) == (mode == online) &&
                    settings.FeedbackCorrection(key, true) == (mode == online ? 6.25 : -4.5),
                    "The original mode lost its timing keys or the other mode reused them.");
            }
            void Check(bool valid, string error)
            {
                if (!valid) throw new InvalidOperationException($"{name}: {error}");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    // Frozen direct-meter-fill-v7 payload, independent of the current key generator.
    private static string LegacyKey(Guid id, double strokeDurationMs, double correctionMs) => Hash(JsonSerializer.Serialize(new
    {
        policy = "direct-meter-fill-v7", profileId = id, cameraView = "2K Low", inputMode = "rhythm", trigger = "largeRight",
        shotMeterGraphic = "Curve", shotMeterSize = "Large", shotMeterPlacement = "To The Side",
        viewport = new { left = 0, top = 0, width = 1, height = 1 }, targetRed = 80, targetGreen = 210, targetBlue = 95,
        colorToleranceDegrees = 30, holdMs = 70, acquisitionWindowMs = 800, strokeDurationMs, anchorFraction = .85,
        upHoldMs = 48, targetProgress = .75, smoothStroke = false, gameBuild = "", captureSourceKey = "fixture",
        shootButton = 16384, minimumConfidence = .9, maximumUncertaintyMs = 5, maximumFrameAgeMs = 80,
        maximumLatenessMs = 5, estimatedVideoDelayMs = 60, estimatedInputDelayMs = 15, correctionMs, tempoCorrectionMs = 0,
        shotCategory = "Mixed / unclassified"
    }));

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
