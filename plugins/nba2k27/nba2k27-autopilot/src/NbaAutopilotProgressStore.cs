using System.Text.Json;

namespace AccessRelayStudio.Packs.Nba2K27;

internal static class ShotSelection
{
    internal const string MidRange = "midRangeOnly", ThreePoint = "threePointOnly", Sequential = "sequential";

    internal static string Validate(string? value) => value is MidRange or ThreePoint or Sequential
        ? value : throw new InvalidDataException("Choose a valid shot selection.");
}

internal sealed record NbaAutopilotState(
    int MidRangeDone = 0,
    int ThreePointDone = 0,
    int MidRangeTarget = 600,
    int ThreePointTarget = 600,
    [property: System.Text.Json.Serialization.JsonIgnore] NbaAutopilotDefenseMode DefenseMode = NbaAutopilotDefenseMode.SagZone,
    bool AutoRematch = true,
    bool DontPass = true,
    [property: System.Text.Json.Serialization.JsonIgnore] bool Rebound = true,
    [property: System.Text.Json.Serialization.JsonIgnore] bool AttemptSteals = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public JsonElement MovementSettings { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ShotCreationSettings Creation { get; init; } = new();
    public bool AutoStartKingOfCourt { get; init; }
    public bool AutoStartOpenRun { get; init; }
    public double CallForPassIntervalSeconds { get; init; } = 2;
    public string ShotSelection { get; init; } = Nba2K27.ShotSelection.Sequential;
}

/// <summary>Atomically saves and restores Autopilot shooting-goal counts and preferences across games and restarts.</summary>
internal sealed class NbaAutopilotProgressStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path = Path.Combine(directory, "autopilot-progress.json");

    internal NbaAutopilotState Load()
    {
        try
        {
            if (!File.Exists(_path)) return new() { ShotSelection = ShotSelection.MidRange };
            var loaded = JsonSerializer.Deserialize<NbaAutopilotState>(File.ReadAllBytes(_path), Json);
            if (loaded is null || loaded.MidRangeDone < 0 || loaded.ThreePointDone < 0
                || loaded.MidRangeTarget <= 0 || loaded.ThreePointTarget <= 0)
                return new() { ShotSelection = ShotSelection.MidRange };
            loaded = loaded with { CallForPassIntervalSeconds = Math.Clamp(loaded.CallForPassIntervalSeconds, .5, 10) };
            return loaded.ShotSelection is ShotSelection.MidRange or ShotSelection.ThreePoint or ShotSelection.Sequential
                ? loaded : loaded with { ShotSelection = ShotSelection.MidRange };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new() { ShotSelection = ShotSelection.MidRange };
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
