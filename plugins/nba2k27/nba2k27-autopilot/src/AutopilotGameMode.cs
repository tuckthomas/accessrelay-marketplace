namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>What each game mode keeps for itself. Goal counts, restarts and the court overlay are shared.</summary>
internal sealed record GameModeSettings(bool DontPass, double CallForPassIntervalSeconds, string ShotSelection);

/// <summary>The game modes on the Autopilot page. Ids match Auto-Green's game modes.</summary>
internal static class AutopilotGameMode
{
    internal const string StreetKings = "street-kings", OpenCourtAthletics = "open-court-athletics";
    internal static IReadOnlyList<string> All { get; } = [StreetKings, OpenCourtAthletics];

    internal static string Validate(string? value) => value != null && All.Contains(value)
        ? value : throw new InvalidDataException("Choose a supported game mode.");
}
