using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AccessRelayStudio.Packs.Nba2K27;

// The calibration file contains signed milliseconds per saved action, including
// inactive modes. Apply deltas to the latest values so later feedback survives.
internal static class NbaPhysicalFillCalibration
{
    private sealed record Copy(Guid SourceCopyId, Guid CopyId, string SourceKey, string DestinationKey);
    private sealed record Profile(Dictionary<string, double> ShiftsMs, Dictionary<string, Copy> Copies);
    private sealed record Plan(int Version, Dictionary<Guid, Profile> Profiles,
        Dictionary<string, Dictionary<string, double>> SharedShiftsMs);

    internal static void Apply(Nba2K27ShotProfileStore store, IEnumerable<Nba2K27ShotProfile> profiles)
    {
        try
        {
            var pending = new FileInfo(Path.Combine(AppContext.BaseDirectory, "AutoGreen-PhysicalFill.json"));
            if (!pending.Exists || pending.LinkTarget is not null || pending.Length is <= 0 or > 65536) return;
            var plan = JsonSerializer.Deserialize<Plan>(File.ReadAllBytes(pending.FullName), NbaMeterSettings.Json);
            if (plan is not { Version: 2, Profiles: not null, SharedShiftsMs: not null }) return;

            string vision = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AccessRelayStudio", "Vision");
            foreach (var profile in profiles)
            {
                if (!plan.Profiles.TryGetValue(profile.Id, out var entry) ||
                    entry is not { ShiftsMs: not null, Copies: not null }) continue;
                Rewrite(Path.Combine(vision, profile.Id.ToString("N") + ".json"), 1048576,
                    root => AdjustProfile(root, profile.Id, entry));
            }
            Rewrite(Path.Combine(store.DirectoryPath, "game-settings.json"), 65536,
                root => AdjustShared(root, plan.SharedShiftsMs));
        }
        catch (Exception error) when (Unavailable(error)) { Report(error); }
    }

    private static bool AdjustProfile(JsonObject root, Guid id, Profile entry)
    {
        if (!Guid.TryParse(root["profileId"]?.GetValue<string>(), out var actual) || actual != id ||
            root["settings"] is not JsonObject data || data["pluginAssistance"] is not JsonObject meter ||
            meter["shotMeterGraphic"]?.GetValue<string>() != "Curve" ||
            meter["targetProgress"]?.GetValue<double>() != 1) return false;

        var corrections = data["feedbackTimingCorrections"] as JsonObject;
        var presets = meter["timingPresets"] as JsonObject;
        bool changed = false;
        foreach (var (key, delta) in entry.ShiftsMs)
        {
            RequireShift(key, delta);
            changed |= Shift(corrections, key, delta);
            if (presets?[key] is not JsonObject preset) continue;
            changed |= Shift(preset, "moving", delta);
            changed |= Shift(preset, "minimalGreen", delta);
            if (preset["variants"] is JsonObject variants)
                foreach (string name in variants.Select(pair => pair.Key).ToArray())
                    changed |= Shift(variants, name, delta);
        }

        // Changing a copied baseline also changes its action key. Carry its
        // tempo record unchanged. ShotGroupDeltas are already relative.
        foreach (var (mode, move) in entry.Copies)
        {
            if (move is null || meter["baselines"]?[mode] is not JsonObject baseline ||
                !Guid.TryParse(baseline["copyId"]?.GetValue<string>(), out var copy) || copy != move.SourceCopyId ||
                !entry.ShiftsMs.TryGetValue(move.SourceKey, out double delta)) continue;
            RequireShift(move.DestinationKey, delta);
            if (move.CopyId == Guid.Empty || move.CopyId == copy || !Shift(baseline, "timingMs", delta))
                throw new InvalidDataException("Invalid physical fill baseline.");
            baseline["copyId"] = move.CopyId;
            foreach (var map in new[] { corrections, presets, data["feedbackTempoCorrections"] as JsonObject })
            {
                if (map?[move.SourceKey] is not { } value) continue;
                map.Remove(move.SourceKey);
                map.Add(move.DestinationKey, value);
            }
            changed = true;
        }
        return changed;
    }

    private static bool AdjustShared(JsonObject root, Dictionary<string, Dictionary<string, double>> modes)
    {
        if (root["settings"] is not JsonObject data || data["modeShotTimings"] is not JsonObject groups ||
            data["modeTimingOffsets"] is not JsonObject offsets) return false;
        bool changed = false;
        foreach (var (mode, shifts) in modes)
        {
            if (shifts is null || groups[mode] is not JsonObject shots) continue;
            bool updated = false;
            foreach (var (key, delta) in shifts)
            {
                RequireShift(key, delta);
                updated |= Shift(shots, key, delta);
            }
            if (!updated) continue;
            // RecordModeTiming defines the mode default as the median across shots.
            offsets[mode] = Nba2K27GameSettings.Median(shots.Select(pair => pair.Value!.GetValue<double>()));
            changed = true;
        }
        if (changed) data.Deserialize<Nba2K27GameSettings>(NbaMeterSettings.Json)!.Validate();
        return changed;
    }

    private static void RequireShift(string key, double delta)
    {
        if (key is not { Length: 64 } || !key.All(char.IsAsciiHexDigit) ||
            !double.IsFinite(delta) || delta is >= 0 or < -100)
            throw new InvalidDataException("Invalid physical fill timing adjustment.");
    }

    private static bool Shift(JsonObject? map, string key, double delta)
    {
        if (map?[key] is not JsonValue value) return false;
        map[key] = value.GetValue<double>() + delta;
        return true;
    }

    // Each replacement and its completion marker (the original backup) are
    // atomic. A locked profile can retry independently at the next startup.
    private static void Rewrite(string path, int limit, Func<JsonObject, bool> update)
    {
        try
        {
            string backup = path + ".before-physical-fill-all.bak";
            var file = new FileInfo(path);
            if (File.Exists(backup) || !file.Exists || file.LinkTarget is not null || file.Length <= 0 || file.Length > limit) return;
            byte[] original = File.ReadAllBytes(path);
            if (JsonNode.Parse(original) is not JsonObject root || root["version"]?.GetValue<int>() != 1 || !update(root)) return;
            byte[] updated = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
            if (updated.Length > limit) throw new InvalidDataException("Shot settings exceed the size limit.");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, updated);
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original) || File.Exists(backup)) return;
                File.Replace(temp, path, backup);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception error) when (Unavailable(error)) { Report(error); }
    }

    private static bool Unavailable(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or InvalidOperationException or ArgumentException or FormatException;
    private static void Report(Exception error) =>
        Trace.TraceWarning("Auto-Green physical timing update deferred. {0}", error.Message);
}
