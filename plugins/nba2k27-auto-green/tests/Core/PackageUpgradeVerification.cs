using System.Collections.Immutable;
using System.Text.Json;
using AccessRelayStudio.Core;

internal static class PackageUpgradeVerification
{
    // Import both actual publications through Studio's hash-checking loader. Do not use a user's library.
    internal static void Run(string priorManifest, string currentManifest, string fixture)
    {
        string root = Path.Combine(Path.GetTempPath(), "AccessRelay.Upgrade." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string directory = Path.Combine(root, "GamePacks");
            var packs = new GamePackLibrary(directory);
            var loader = new InstalledGamePlugins(directory, component => Path.Combine(root, component));
            var oldPack = packs.Import(Path.GetFullPath(priorManifest), default);
            loader.Reload();
            var old = loader.Plugins.Single();
            using var synthetic = JsonDocument.Parse(File.ReadAllBytes(fixture));
            var original = old.SaveProfile(synthetic.RootElement.GetProperty("profile"), "");
            var controller = oldPack.CreateProfile(ImmutableDictionary<string, double>.Empty);
            var recording = new MacroRecording(Guid.NewGuid(), "Replay", RecordingChannels.RightStick,
                [new(0, new() { RightY = -32768 }), new(400, new() { RightY = -20000 }),
                 new(420, default), new(440, new() { RightY = 32767 }), new(520, default)], 640);
            var action = oldPack.Manifest.ControllerTrainer!.Shots[0];
            var baseline = RecordedInputTraining.Create(oldPack.Manifest.Id, action.Id, "rightStick", recording, "late", "fast");
            var lua = baseline.ToScript(Guid.NewGuid(), action.Label);
            controller = controller.WithLuaScript(lua).WithBinding(ControlId.X, new(ScriptKind.Lua, LuaScriptId: lua.Id));
            var store = new ProfileStore(Path.Combine(root, "ControllerProfiles"));
            store.Save(controller);
            var current = packs.Import(Path.GetFullPath(currentManifest), default);
            var inventory = loader.Activate(packs.Refresh(controller.GamePack, (current.Manifest.Id, current.Manifest.Version)));
            Check(loader.Errors.Length == 0 && inventory.Packs.Length == 2 && inventory.Errors.IsEmpty,
                "The upgrade discarded a pinned version or could not activate the installed code.");
            var active = loader.Plugins.Single();
            Check(active.Id == old.Id && !ReferenceEquals(old, active) && active.GetType().Assembly != typeof(PackageUpgradeVerification).Assembly,
                "The installed implementation was not upgraded.");
            Check(active.SelectedProfile?.Id == original.Id && active.SelectedProfile.ConfigurationFingerprint == original.ConfigurationFingerprint,
                "Selected profile or fingerprint changed during upgrade.");
            var restored = store.Load(controller.Id);
            Check(restored.GamePack?.ManifestSha256 == oldPack.ManifestSha256 && restored.GamePack.Version == oldPack.Manifest.Version
                && restored.GetBinding(ControlId.X).LuaScriptId == lua.Id && restored.LuaScripts[lua.Id].Source == lua.Source,
                "A saved controller pin, assignment or replay changed.");
            Check(active.CreateFeedbackSession(VisionSettings.Default) is { Enabled: false },
                "The installed package did not supply an opt-in feedback session.");
            var practice = active.ReplayPractice ?? throw new Exception("Installed package is missing replay practice.");
            Check(practice.Accepts(restored.LuaScripts[lua.Id]), "An existing recorded baseline cannot be tuned after upgrading.");
            var change = practice.Adjust(restored.LuaScripts[lua.Id],
                JsonSerializer.SerializeToElement(new { shotType = "rhythm", timing = "late", tempo = "none" }));
            ReplayIdentity.ValidateAdjustment(restored.LuaScripts[lua.Id], change.Script);
            Check(change.Script.Training?.HoldMs == baseline.HoldMs - 8 && store.Load(controller.Id).LuaScripts[lua.Id].Source == lua.Source,
                "A policy changed local data without an explicit save.");
            Console.WriteLine($"PASS {oldPack.Manifest.Version} to {current.Manifest.Version} using installed assemblies, original profile, pinned trainer, assignment and replay.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
