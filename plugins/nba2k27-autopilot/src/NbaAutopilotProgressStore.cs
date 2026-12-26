using System.Text.Json;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record NbaAutopilotState(
    int MidRangeDone = 0,
    int ThreePointDone = 0,
    int MidRangeTarget = 600,
    int ThreePointTarget = 600,
    NbaAutopilotDefenseMode DefenseMode = NbaAutopilotDefenseMode.SagZone,
    bool AutoRematch = true);

/// <summary>Atomically saves and restores Autopilot shooting-goal counts and preferences across games and restarts.</summary>
internal sealed class NbaAutopilotProgressStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path = Path.Combine(directory, "autopilot-progress.json");

    internal NbaAutopilotState Load()
    {
        try
        {
            if (!File.Exists(_path)) return new();
            var loaded = JsonSerializer.Deserialize<NbaAutopilotState>(File.ReadAllBytes(_path), Json);
            if (loaded is null || loaded.MidRangeDone < 0 || loaded.ThreePointDone < 0
                || loaded.MidRangeTarget <= 0 || loaded.ThreePointTarget <= 0)
                return new();
            return loaded;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    internal void Save(NbaAutopilotState state)
    {
        Directory.CreateDirectory(directory);
        string temp = _path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Json));
        File.Move(temp, _path, overwrite: true);
    }
}
