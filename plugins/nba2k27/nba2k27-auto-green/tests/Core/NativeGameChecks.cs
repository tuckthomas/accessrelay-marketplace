using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// No hardware is opened. Profile writes are limited to a private copy of the recorded setup.
// Use a packaged library, so every runtime and resource hash is checked before the test starts.
internal static class NativeGameChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
    internal static void Run(string package, string clips, string output, string[] options,
        Func<string, long, int, int, VisionColorRules, IVisionClassifiedFrame>? gpu = null)
    {
        var pack = GamePackDefinition.Read(Path.Combine(package, "pack.json"));
        var factory = new NativeVisionRuntime(pack);
        using var input = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(clips, "diagnostic.json")));
        var context = input.RootElement.GetProperty("context");
        var data = context.GetProperty("selection").GetProperty("profile");
        var settings = context.GetProperty("settings").Deserialize<VisionSettings>(NbaMeterSettings.Json)!;
        var folder = Directory.CreateTempSubdirectory("native-game-");
        try
        {
            int names = Array.IndexOf(options, "--names");
            if (gpu != null && names < 0) throw new ArgumentException("Supply --names with a saved NameImages directory.");
            if (names >= 0)
            {
                var source = options[names + 1];
                var dest = Directory.CreateDirectory(Path.Combine(folder.FullName, "NameImages"));
                int copied = 0;
                // The folder is shared by every profile. Mirror the native key derivation
                // for this profile's two possible labels. The mode selects one at runtime.
                foreach (var (field, category) in new[] { ("gamertag", "tag"), ("lastName", "last") })
                {
                    if (!data.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String) continue;
                    var text = value.GetString()!.Trim().Normalize();
                    if (text.Length == 0) continue;
                    var key = System.Text.Encoding.UTF8.GetBytes($"{category}\n{text}");
                    var file = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(key))[..32] + ".name";
                    var image = new FileInfo(Path.Combine(source, file));
                    if (!image.Exists || image.Length is <= 0 or >= 65536) continue;
                    image.CopyTo(Path.Combine(dest.FullName, file));
                    copied++;
                }
                Require(copied > 0, "No saved name images matched the recorded profile.");
                Console.WriteLine($"Copied {copied} matching profile images. The active mode selects one name.");
            }
            var location = new GamePluginContext(pack.DirectoryPath, folder.FullName);
            var plugin = factory.Create(location);
            Require(plugin.Id == pack.Manifest.GameId && plugin.OutputContract == pack.Manifest.VisionAdapter &&
                plugin.TrainingWorkflowFile == pack.Manifest.Runtime!.TrainingEntry.Split('/').Last(), "Wrong plugin loaded.");
            var saved = plugin.SaveProfile(data, "");
            var native = factory.Create(location);
            var selected = native.SelectedProfile ?? throw new InvalidDataException("Profile not selected on reopen.");
            Require(selected.Id == saved.Id && selected.ConfigurationFingerprint == saved.ConfigurationFingerprint, "Profile changed after reopen.");
            selected.Validate();
            selected.ValidateLiveAssistance(settings);
            var menu = native.DescribePlayerMenu(settings);
            Require(menu is { Controls.Count: > 0 }, "Player controls missing.");
            Require(native is IHistoryPlugin { History.Tables.Count: > 0 }, "History schema missing.");
            Require(selected.DescribeLiveAssistance(settings) != null, "Missing live configuration.");
            var feedback = native.CreateFeedbackSession(settings)!;
            _ = feedback.SearchRegion(null);
            var monitor = native.CreateEnvironmentMonitor(settings)!;
            _ = monitor.SearchRegion;
            _ = selected.CreateSceneAnalyzer(settings);
            var baseline = new NbaPluginFactory().Create(location).Profiles.Single(p => p.Id == saved.Id);
            using var expected = baseline.CreateLivePredictor(settings) ?? throw new InvalidDataException("No baseline predictor.");
            using var predictor = selected.CreateLivePredictor(settings) ?? throw new InvalidDataException("No native predictor.");
            Console.WriteLine($"Profile and runtime loaded. Fingerprint equal={baseline.ConfigurationFingerprint == saved.ConfigurationFingerprint}.");
            Console.WriteLine($"Baseline action {expected.Action.ConfigurationKey}, native {predictor.Action.ConfigurationKey}.");
            File.WriteAllText(output + ".actions.json", JsonSerializer.Serialize(new { expected = expected.Action, native = predictor.Action }, NativeVisionRuntime.Json));
            if (!options.Contains("--measure"))
            {
                Require(baseline.ConfigurationFingerprint == saved.ConfigurationFingerprint, "Profile fingerprint changed.");
                Require(expected.Action.ConfigurationKey == predictor.Action.ConfigurationKey, "Existing timing key was lost.");
            }
            var blank = new byte[1280 * 720 * 4];
            var now = Stopwatch.GetTimestamp();
            var signal = new VisionSignalContext(default(ControllerState), now, 1, 0, 0, true)
            {
                TriggerSample = new(now, 0, 0, 0, 0) { MovementHistory = [new(now, 0, 0, 0, 0)] }
            };
            var idle = predictor.Observe(blank, 1280, 720, 5120, 1, 1, now, signal);
            Require(!idle.HasDecision, "Untriggered prediction.");
            var classified = new ClassifiedMeterFrame(blank, 1280, 720, new());
            now += Stopwatch.Frequency / 20;
            var mask = ((IVisionClassifiedPredictor)predictor).ObserveClassified(classified, 1280, 720, 2, 1, now, signal with { InputTimestamp = now });
            Require(!mask.HasDecision && classified.Reads == 0, "Invalid classified prediction or individual pixel callback.");
            predictor.Reset();
            if (!options.Contains("--smoke"))
                MeterDiagnosticChecks.Inspect(clips, output, replayShots: true,
                    implementation: options.Contains("--baseline") ? baseline.CreateLivePredictor(settings)! : selected.CreateLivePredictor(settings)!,
                    recordedStream: !options.Contains("--recompute-stream"), gpu: gpu,
                    classifiedCpu: options.Contains("--classified"));
            int expectedShots = Array.IndexOf(options, "--expect-shots");
            if (expectedShots >= 0)
            {
                using var report = JsonDocument.Parse(File.ReadAllBytes(output));
                var expectedNumbers = options[expectedShots + 1].Split(',').Select(int.Parse).ToHashSet();
                var shots = report.RootElement.GetProperty("shots").EnumerateArray().ToArray();
                foreach (var shot in shots)
                {
                    int number = shot.GetProperty("number").GetInt32();
                    bool started = shot.GetProperty("startMs").ValueKind == JsonValueKind.Number;
                    Require(expectedNumbers.Remove(number) == started, $"Unexpected scheduling outcome on shot {number}.");
                    Require(shot.GetProperty("backup").ValueKind != JsonValueKind.True, $"Unexpected timing backup on shot {number}.");
                }
                Require(expectedNumbers.Count == 0, "Expected shots missing from diagnostic.");
                Console.WriteLine($"PASS {shots.Length} expected scheduling outcomes without backup timing.");
            }
            Console.WriteLine("SUCCESS native plugin loaded, profile round-tripped, settings and idle predictions checked.");
        }
        finally { folder.Delete(recursive: true); }
    }
}
