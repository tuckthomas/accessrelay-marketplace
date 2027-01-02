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
    public bool IgnoreControllerInput { get; init; }
    public double CallForPassIntervalSeconds { get; init; } = 2;
    public string ShotSelection { get; init; } = Nba2K27.ShotSelection.Sequential;

    /// <summary>The mode Autopilot plays. Its own settings are the ones above.</summary>
    public string GameMode { get; init; } = AutopilotGameMode.StreetKings;
    /// <summary>What the modes that are not selected keep until they are.</summary>
    public IReadOnlyDictionary<string, GameModeSettings> OtherModes { get; init; } = new Dictionary<string, GameModeSettings>();

    internal NbaAutopilotState Select(string mode)
    {
        if (mode == GameMode) return this;
        var own = new GameModeSettings(DontPass, CallForPassIntervalSeconds, ShotSelection);
        var others = new Dictionary<string, GameModeSettings>(OtherModes) { [GameMode] = own };
        var next = others.Remove(mode, out var kept) ? kept : own;
        return this with
        {
            GameMode = mode, OtherModes = others, DontPass = next.DontPass,
            CallForPassIntervalSeconds = next.CallForPassIntervalSeconds, ShotSelection = next.ShotSelection
        };
    }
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
            var own = Usable(new(loaded.DontPass, loaded.CallForPassIntervalSeconds, loaded.ShotSelection));
            string mode = AutopilotGameMode.All.Contains(loaded.GameMode) ? loaded.GameMode : AutopilotGameMode.StreetKings;
            // A mode without settings of its own starts from the selected one's, before anything is edited.
            return loaded with
            {
                GameMode = mode, CallForPassIntervalSeconds = own.CallForPassIntervalSeconds, ShotSelection = own.ShotSelection,
                OtherModes = AutopilotGameMode.All.Where(id => id != mode).ToDictionary(id => id,
                    id => loaded.OtherModes?.GetValueOrDefault(id) is { } kept ? Usable(kept) : own)
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new() { ShotSelection = ShotSelection.MidRange };
        }
    }

    private static GameModeSettings Usable(GameModeSettings settings) => settings with
    {
        CallForPassIntervalSeconds = Math.Clamp(settings.CallForPassIntervalSeconds, .5, 10),
        ShotSelection = settings.ShotSelection is ShotSelection.MidRange or ShotSelection.ThreePoint or ShotSelection.Sequential
            ? settings.ShotSelection : ShotSelection.MidRange
    };

    internal void Save(NbaAutopilotState state)
    {
        Directory.CreateDirectory(directory);
        string temp = _path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Json));
        File.Move(temp, _path, overwrite: true);
    }
}
