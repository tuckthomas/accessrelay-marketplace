using System.Text.Json;

namespace EliteScriptStudio.Packs.Nba2K27;

internal readonly record struct NbaMeterRails(double HeightPx, double ThicknessPx)
{
    public bool ValidFor(int height) => HeightPx >= height * .035 && HeightPx <= height * .38
        && ThicknessPx >= 2 && HeightPx / ThicknessPx is >= 5 and <= 14;
}

// This cache holds rail geometry and milliseconds at observed fill levels. A different player setup,
// capture route or picture size has a separate entry. It never arms the controller.
internal sealed class NbaMeterTimingStore(string profileDirectory, Guid profileId, string contextKey)
{
    private sealed record Document(int Version, string ContextKey, int Width, int Height,
        double[][]? Sweeps = null, NbaMeterSweep[]? References = null, NbaMeterRails? Rails = null,
        NbaMeterSweep[]? Moving = null, NbaMeterSweep[]? MinimalGreen = null);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string PathFor(int width, int height) => Path.Combine(profileDirectory, "MeterTiming",
        $"{profileId:N}.{contextKey}.{width}x{height}.json");

    internal NbaMeterSweep[] Load(int width, int height) => Load(width, height, out _);

    internal NbaMeterSweep[] Load(int width, int height, out NbaMeterRails? rails)
        => Load(width, height, out rails, out _, out _);

    internal NbaMeterSweep[] Load(int width, int height, out NbaMeterRails? rails,
        out NbaMeterSweep[] moving, out NbaMeterSweep[] minimalGreen)
    {
        rails = null;
        moving = minimalGreen = [];
        try
        {
            using var input = new FileStream(PathFor(width, height), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is <= 0 or > 16384) return [];
            var doc = JsonSerializer.Deserialize<Document>(input, Json);
            if (doc is null || doc.ContextKey != contextKey || doc.Width != width || doc.Height != height) return [];
            var references = doc switch
            {
                { Version: 1, Sweeps.Length: > 0 and <= NbaMeterSweepTiming.Capacity } =>
                    doc.Sweeps.Select(NbaMeterSweep.FromLegacy).ToArray(),
                { Version: 2 or 3 or 4 or 5, References.Length: > 0 and <= NbaMeterSweepTiming.Capacity } => doc.References,
                _ => []
            };
            if (doc.Version is 3 or 4 or 5 && doc.Rails is { } saved && saved.ValidFor(height)) rails = saved;
            if (doc.Version is 4 or 5)
            {
                if (Valid(doc.Moving)) moving = doc.Moving!;
                if (doc.Version == 5 && Valid(doc.MinimalGreen)) minimalGreen = doc.MinimalGreen!;
            }
            return references.All(NbaMeterSweep.IsValid) ? references : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static bool Valid(NbaMeterSweep[]? curves) =>
        curves is { Length: <= NbaMeterSweepTiming.Capacity } && curves.All(NbaMeterSweep.IsValid);

    internal void Save(int width, int height, NbaMeterSweep[] sweeps, NbaMeterRails? rails = null,
        NbaMeterSweep[]? moving = null, NbaMeterSweep[]? minimalGreen = null)
    {
        if (rails is { } saved && !saved.ValidFor(height)) rails = null;
        moving ??= [];
        minimalGreen ??= [];
        if (sweeps.Length + moving.Length + minimalGreen.Length == 0 && rails is null ||
            !Valid(sweeps) || !Valid(moving) || !Valid(minimalGreen)) return;
        try
        {
            string path = PathFor(width, height);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var document = new Document(5, contextKey, width, height, References: sweeps, Rails: rails, Moving: moving, MinimalGreen: minimalGreen);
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
