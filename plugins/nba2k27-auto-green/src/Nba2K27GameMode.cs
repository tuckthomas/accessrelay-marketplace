namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record Nba2K27GameMode(
    string Id,
    string Label,
    bool IsOnline,
    bool IsCompetitive,
    string Description,
    string IconGeometry,
    // The text under the controlled player is the build's Last Name, not the gamertag.
    bool ShowsLastName = false,
    string? Venue = null,
    int? TeamSize = null);

/// <summary>Catalog of NBA 2K27 shooting environments so latency/mode baselines stay separate from jump-shot settings.</summary>
internal static class Nba2K27GameModes
{
    internal const string DefaultId = "mycareer";

    // Existing venue keys keep the original 1v1 calibration and feedback history.
    private static string FormatId(string venue, int size) => size == 1 ? venue : $"{venue}-{size}v{size}";

    private static IEnumerable<Nba2K27GameMode> Formats(string venue, string label, string icon, int minimumSize = 1, bool competitive = true)
    {
        for (int size = minimumSize; size <= 3; size++)
            yield return new(FormatId(venue, size), $"{label} {size}v{size}", true, competitive,
                $"{size}v{size} matchmaking in {label}.", icon, Venue: venue, TeamSize: size);
    }

    internal static IReadOnlyList<Nba2K27GameMode> All { get; } =
    [
        new("mycareer", "MyCAREER", false, false,
            "Offline NBA / story games with zero server delay.",
            "M12,2 L14.5,7.2 L20.2,8 L16,12 L17,17.8 L12,15 L7,17.8 L8,12 L3.8,8 L9.5,7.2 Z M7,21 H17", ShowsLastName: true),
        new("mycourt", "MyCOURT", false, false,
            "Private apartment court for local shootaround or linked practice.",
            "M3,11 L12,3 L21,11 M5,10 V20 H19 V10 M9,20 V15 A3,3 0 0 1 15,15 V20"),
        new("street-kings", "Street Kings", false, false,
            "3v3 CPU boss streetball courts across The City.",
            "M6,8.5 L7.5,3.5 L12,6.5 L16.5,3.5 L18,8.5 Z M12,9 A6.5,6.5 0 1 1 11.99,9 Z M6,15.5 H18 M12,9 V22", ShowsLastName: true),
        new("gatorade", "Gatorade", true, false,
            "Gatorade Training Facility rental courts and workout spaces.",
            "M13.5,2 L6,13 H12 L10.5,22 L18,11 H12 Z"),
        new("crew-hq", "CrewHQ", true, false,
            "Squad headquarters practice and crew home courts.",
            "M12,3 L20,6.2 V12.2 C20,17 16.5,20 12,22 C7.5,20 4,17 4,12.2 V6.2 Z M15,9.5 A3.5,3.5 0 1 0 15,14.5"),
        .. Formats("theater", "The Theater",
            "M3,10 A9,6.5 0 0 1 21,10 V19 H3 Z M6,10 H18 M8.5,13 V17 M12,13 V17 M15.5,13 V17"),
        .. Formats("park", "The Park",
            "M4,4 H20 V13 H4 Z M9,9 H15 V13 H9 Z M8,13 H16 M9,13 L10.5,20 H13.5 L15,13 M10,16.5 H14",
            minimumSize: 2, competitive: false),
        new("casual-corner", "Casual Corner", true, false,
            "Casual Corner courts in The City.",
            "M3,20 V4 H21 V20 Z M3,12 H21 M12,4 V20"),
        new("open-court-athletics", "Open Court Athletics", true, false,
            "Open Court Athletics courts in The City.",
            "M3,20 L12,4 L21,20 Z M8,14 H16", ShowsLastName: true),
        new("rec", "REC", true, true,
            "5v5 online pickup matchmaking arena.",
            "M3,5 H21 V19 H3 Z M9,5 V19 M6,10.5 A1.2,1.2 0 1 1 5.99,10.5 Z M4.5,16 C4.5,13.2 7.5,13.2 7.5,16 M12,9.5 H18 M12,12.5 H17 M12,15.5 H18"),
        new("starting-5", "Starting 5", true, true,
            "5v5 online matchmaking with a full squad.",
            "M12,3 A2,2 0 1 1 11.99,3 Z M5,8 A2,2 0 1 1 4.99,8 Z M19,8 A2,2 0 1 1 18.99,8 Z M8,16 A2,2 0 1 1 7.99,16 Z M16,16 A2,2 0 1 1 15.99,16 Z", ShowsLastName: true),
        .. Formats("proving-grounds", "Proving Grounds",
            "M12,2.5 L19.5,5.5 V11.5 C19.5,16.5 16.2,19.8 12,21.5 C7.8,19.8 4.5,16.5 4.5,11.5 V5.5 Z M8,14 L16,7 M16,14 L8,7"),
    ];

    private static readonly Dictionary<string, Nba2K27GameMode> ById =
        All.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

    static Nba2K27GameModes()
    {
        foreach (var mode in All.Where(m => m.TeamSize.HasValue))
        {
            ById[mode.Label] = mode;
            if (mode.TeamSize == 1) ById[mode.Venue + "-1v1"] = mode;
        }
    }

    internal static string DefaultFor(bool isOnline) => isOnline ? "theater" : DefaultId;

    internal static Nba2K27GameMode? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string normalized = id.Trim().ToLowerInvariant() switch
        {
            "crewhq" or "crew hq" or "crew_hq" => "crew-hq",
            "streetkings" or "street kings" or "street_kings" => "street-kings",
            "casualcorner" or "casual corner" or "casual_corner" => "casual-corner",
            "openrunathletics" or "openrun athletics" or "open run athletics" or "opencourtathletics" or "open court athletics" or "open_court_athletics" => "open-court-athletics",
            "provinggrounds" or "proving grounds" or "proving_grounds" => "proving-grounds",
            "my career" or "my_career" => "mycareer",
            "my court" or "my_court" => "mycourt",
            "the theater" => "theater",
            "park" or "the park" => "park-2v2",
            "the rec" => "rec",
            "starting5" or "starting 5" or "starting_5" or "starting five" => "starting-5",
            "gatorade training center" or "gatorade training facility" => "gatorade",
            var key => key
        };
        return ById.GetValueOrDefault(normalized);
    }

    internal static string? Normalize(string? id) => Find(id)?.Id;
}
