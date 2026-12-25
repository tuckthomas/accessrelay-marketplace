using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal readonly record struct NbaMeterRails(double HeightPx, double ThicknessPx)
{
    public bool ValidFor(int height) => HeightPx >= height * .035 && HeightPx <= height * .38
        && ThicknessPx >= 2 && HeightPx / ThicknessPx is >= 5 and <= 14;
}

// This cache holds rail geometry and milliseconds at observed fill levels. A different player setup,
// capture route or picture size has a separate entry. It never arms the controller.
internal sealed class NbaMeterTimingStore(string profileDirectory, Guid profileId, string contextKey,
    string? graphic = null, string? size = null, string? placement = null, string? camera = null)
{
    private sealed record Document(int Version, string ContextKey, int Width, int Height,
        double[][]? Sweeps = null, NbaMeterSweep[]? References = null, NbaMeterRails? Rails = null,
        NbaMeterSweep[]? Moving = null, NbaMeterSweep[]? MinimalGreen = null,
        string? Graphic = null, string? Size = null, string? Placement = null, string? Camera = null,
        NbaMeterSweep[]? PostFade = null, NbaMeterSweep[]? MatchPostFade = null,
        Dictionary<string, NbaMeterSweep[]?>? Groups = null);
    // Room for every pose and match shot type with a full set of sweeps.
    internal const int MaximumGroups = 64;
    private const int MaximumBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string PathFor(int width, int height) => Path.Combine(profileDirectory, "MeterTiming",
        $"{profileId:N}.{contextKey}.{width}x{height}.json");

    internal NbaMeterSweep[] Load(int width, int height) => Load(width, height, out _);

    internal NbaMeterSweep[] Load(int width, int height, out NbaMeterRails? rails)
        => Load(width, height, out rails, out _, out _);

    internal NbaMeterSweep[] Load(int width, int height, out NbaMeterRails? rails,
        out NbaMeterSweep[] moving, out NbaMeterSweep[] minimalGreen)
        => Load(width, height, out rails, out moving, out minimalGreen, out _, out _);

    internal NbaMeterSweep[] Load(int width, int height, out NbaMeterRails? rails,
        out NbaMeterSweep[] moving, out NbaMeterSweep[] minimalGreen,
        out NbaMeterSweep[] postFade, out NbaMeterSweep[] matchPostFade)
    {
        rails = null;
        moving = minimalGreen = postFade = matchPostFade = [];
        if (Read(width, height) is not { } doc) return [];
        var references = ExtractReferences(doc);
        if (doc.Version is 3 or 4 or 5 && doc.Rails is { } saved && saved.ValidFor(height)) rails = saved;
        if (doc.Version is 4 or 5 && Valid(doc.Moving)) moving = doc.Moving!;
        if (doc.Version == 5)
        {
            if (Valid(doc.MinimalGreen)) minimalGreen = doc.MinimalGreen!;
            if (Valid(doc.PostFade)) postFade = doc.PostFade!;
            if (Valid(doc.MatchPostFade)) matchPostFade = doc.MatchPostFade!;
        }
        return references.All(NbaMeterSweep.IsValid) ? references : [];
    }

    // Sweeps for pose and match shot types, by group name.
    internal Dictionary<string, NbaMeterSweep[]> LoadGroups(int width, int height) =>
        Read(width, height) is { Version: 5, Groups: { } groups } ? Usable(groups) : [];

    private static bool IsUsableGroup(string key, NbaMeterSweep[]? sweeps) =>
        key.Length is > 0 and <= 128 && sweeps is { Length: > 0 } && Valid(sweeps);

    private static Dictionary<string, NbaMeterSweep[]> Usable(Dictionary<string, NbaMeterSweep[]?> groups) =>
        groups.Where(static group => IsUsableGroup(group.Key, group.Value))
            .Take(MaximumGroups).ToDictionary(static group => group.Key, static group => group.Value!, StringComparer.Ordinal);

    private Document? Read(int width, int height)
    {
        try
        {
            using var input = new FileStream(PathFor(width, height), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is <= 0 or > MaximumBytes) return null;
            var doc = JsonSerializer.Deserialize<Document>(input, Json);
            return doc is not null && doc.ContextKey == contextKey && doc.Width == width && doc.Height == height ? doc : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal NbaMeterSweep[] LoadBaseline(int width, int height, Nba2K27ShotProfile profile,
        NbaMeterSettings configuration, VisionSettings settings)
    {
        if (profile.Id != profileId || configuration.TuningContextKey(profile, settings) != contextKey) return [];
        string directory = Path.Combine(profileDirectory, "MeterTiming");
        if (!Directory.Exists(directory)) return [];
        // Older profiles stored measured standing curves before a mode was selected.
        // Reconstruct that exact key. Only use those curves as a provisional seed,
        // never as graded results, offsets, or evidence for a competitive mode.
        if (Nba2K27GameModes.Find(configuration.GameMode) is { IsCompetitive: false } mode &&
            profile.IsOnline == mode.IsOnline)
        {
            string legacyKey = (configuration with { GameMode = "" }).TuningContextKey(profile, settings);
            var legacy = new NbaMeterTimingStore(profileDirectory, profileId, legacyKey).Load(width, height);
            if (legacy.Length >= 2) return legacy;
        }
        var allowed = new Dictionary<Guid, string[]>();
        try
        {
            var files = new DirectoryInfo(directory).EnumerateFiles($"*.{width}x{height}.json")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Take(64);
            foreach (var file in files)
            {
                var parts = file.Name.Split('.');
                if (parts.Length != 4 || !Guid.TryParseExact(parts[0], "N", out Guid id) ||
                    id == Guid.Empty || parts[1].Length != 64 ||
                    id == profileId && parts[1] == contextKey) continue;
                // Sweep levels are relative to the configured target. Recreate the exact
                // capture-time key, even for legacy files without meter metadata. The
                // sibling's current profile cannot tell us how a past shot was measured.
                if (!allowed.TryGetValue(id, out var keys))
                {
                    var sibling = profile with { Id = id, LegacySetup = null };
                    if (id == profileId)
                    {
                        // Reuse this same profile's visual fill curves from another mode
                        // as a provisional seed (never graded timings, offsets, or feedback)
                        // so switching modes does not stall on "0 of 2 completed sweeps".
                        allowed[id] = keys = Nba2K27GameModes.All
                            .Where(other => !string.Equals(other.Id, configuration.GameMode, StringComparison.OrdinalIgnoreCase))
                            .Select(other => (configuration with { GameMode = other.Id }).TuningContextKey(sibling, settings))
                            .Concat([(configuration with { GameMode = "" }).TuningContextKey(sibling, settings)])
                            .Distinct(StringComparer.Ordinal)
                            .ToArray();
                    }
                    else
                    {
                        allowed[id] = keys =
                        [
                            configuration.TuningContextKey(sibling, settings),
                            configuration.TuningContextKey(sibling with { IsOnline = !sibling.IsOnline }, settings),
                            configuration.TuningContextKey(sibling with { LegacySetup = new(sibling.IsOnline, sibling.HeightInches) }, settings)
                        ];
                    }
                }
                if (!keys.Contains(parts[1])) continue;
                try
                {
                    using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (input.Length is <= 0 or > MaximumBytes) continue;
                    var doc = JsonSerializer.Deserialize<Document>(input, Json);
                    if (doc is null || doc.ContextKey != parts[1] || doc.Width != width || doc.Height != height ||
                        doc.Graphic is not null && doc.Graphic != configuration.ShotMeterGraphic ||
                        doc.Size is not null && doc.Size != configuration.ShotMeterSize ||
                        doc.Placement is not null && doc.Placement != configuration.ShotMeterPlacement ||
                        doc.Camera is not null && doc.Camera != profile.CameraView) continue;
                    var references = ExtractReferences(doc);
                    // Only measured standing curves can cross profiles or modes.
                    if (references.Length < 2 || !references.All(NbaMeterSweep.IsValid)) continue;
                    return references.Take(NbaMeterSweepTiming.Capacity).ToArray();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return [];
    }

    private static NbaMeterSweep[] ExtractReferences(Document doc) => doc switch
    {
        { Version: 1, Sweeps.Length: > 0 and <= NbaMeterSweepTiming.Capacity } =>
            doc.Sweeps.Select(NbaMeterSweep.FromLegacy).ToArray(),
        { Version: 2 or 3 or 4 or 5, References.Length: > 0 and <= NbaMeterSweepTiming.Capacity } => doc.References,
        _ => []
    };

    private static bool Valid(NbaMeterSweep[]? curves) =>
        curves is { Length: <= NbaMeterSweepTiming.Capacity } && curves.All(NbaMeterSweep.IsValid);

    internal void Save(int width, int height, NbaMeterSweep[] sweeps, NbaMeterRails? rails = null,
        NbaMeterSweep[]? moving = null, NbaMeterSweep[]? minimalGreen = null,
        NbaMeterSweep[]? postFade = null, NbaMeterSweep[]? matchPostFade = null,
        Dictionary<string, NbaMeterSweep[]>? groups = null)
    {
        if (rails is { } saved && !saved.ValidFor(height)) rails = null;
        moving ??= [];
        minimalGreen ??= [];
        postFade ??= [];
        matchPostFade ??= [];
        var named = groups is null ? null : groups
            .Where(static group => IsUsableGroup(group.Key, group.Value))
            .Take(MaximumGroups)
            .ToDictionary(static group => group.Key, static group => (NbaMeterSweep[]?)group.Value, StringComparer.Ordinal);
        if ((named?.Count ?? 0) + sweeps.Length + moving.Length + minimalGreen.Length + postFade.Length + matchPostFade.Length == 0 && rails is null ||
            !Valid(sweeps) || !Valid(moving) || !Valid(minimalGreen) || !Valid(postFade) || !Valid(matchPostFade)) return;
        try
        {
            string path = PathFor(width, height);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var document = new Document(5, contextKey, width, height, References: sweeps, Rails: rails, Moving: moving,
                MinimalGreen: minimalGreen, Graphic: graphic, Size: size, Placement: placement, Camera: camera,
                PostFade: postFade, MatchPostFade: matchPostFade, Groups: named is { Count: > 0 } ? named : null);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, Json);
            Nba2K27ShotProfileStore.WriteAtomically(path, bytes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* In-memory timing remains usable. */ }
    }

    internal static void DeleteProfile(string profileDirectory, Guid profileId)
    {
        string directory = Path.Combine(profileDirectory, "MeterTiming");
        if (!Directory.Exists(directory)) return;
        foreach (string file in Directory.EnumerateFiles(directory, $"{profileId:N}.*.json")) File.Delete(file);
    }
}
