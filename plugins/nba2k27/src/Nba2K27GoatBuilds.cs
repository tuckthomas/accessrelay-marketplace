namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed record Nba2K27GoatBuild(
    string Id,
    string Name,
    string Position,
    int HeightInches,
    int WingspanInches,
    int ThreePointRating,
    string Base,
    string UpperRelease1,
    string UpperRelease2,
    int Release1Percent,
    int DefaultShotSpeed);

/// <summary>
/// Verified catalog of all 29 official NBA 2K27 GOAT builds (Season 2 + Season 3).
/// See docs/goat-builds.md for unlock paths and source notes.
/// </summary>
internal static class Nba2K27GoatBuilds
{
    public static IReadOnlyList<Nba2K27GoatBuild> All { get; } = Array.AsReadOnly(new Nba2K27GoatBuild[]
    {
        // Point Guards (PG · 8)
        new("magic-johnson", "Magic Johnson", "PG", 81, 85, 70, "Magic Johnson", "Magic Johnson", "Magic Johnson", 50, 2),
        new("penny-hardaway", "Penny Hardaway", "PG", 79, 83, 80, "Penny Hardaway", "Penny Hardaway", "Penny Hardaway", 50, 2),
        new("gilbert-arenas", "Gilbert Arenas", "PG", 75, 82, 89, "Ayo Dosunmu", "Marcus Smart", "Marcus Smart", 50, 2),
        new("derrick-rose", "Derrick Rose", "PG", 75, 80, 70, "Derrick Rose", "Derrick Rose", "Derrick Rose", 50, 2),
        new("allen-iverson", "Allen Iverson", "PG", 72, 75, 80, "Allen Iverson", "Allen Iverson", "Allen Iverson", 50, 2),
        new("luka-doncic", "Luka Doncic", "PG", 80, 83, 89, "Luka Doncic", "Luka Doncic", "Luka Doncic", 50, 2),
        new("russell-westbrook", "Russell Westbrook", "PG", 75, 80, 65, "Russell Westbrook", "Russell Westbrook", "Russell Westbrook", 50, 2),
        new("shai-gilgeous-alexander", "Shai Gilgeous-Alexander", "PG", 78, 84, 80, "Shai Gilgeous-Alexander", "Shai Gilgeous-Alexander", "Shai Gilgeous-Alexander", 50, 2),

        // Shooting Guards (SG · 6)
        new("klay-thompson", "Klay Thompson", "SG", 79, 81, 99, "Klay Thompson", "Klay Thompson", "Klay Thompson", 50, 2),
        new("kobe-bryant", "Kobe Bryant", "SG", 78, 83, 75, "Kobe Bryant", "Kobe Bryant", "Kobe Bryant", 50, 3),
        new("ray-allen", "Ray Allen", "SG", 77, 80, 97, "Ray Allen", "Ray Allen", "Ray Allen", 50, 4),
        new("michael-jordan", "Michael Jordan", "SG", 78, 83, 70, "Michael Jordan", "Michael Jordan", "Michael Jordan", 50, 3),
        new("anthony-edwards", "Anthony Edwards", "SG", 76, 81, 91, "Anthony Edwards", "Anthony Edwards", "Anthony Edwards", 50, 2),
        new("james-harden", "James Harden", "SG", 77, 83, 93, "James Harden", "James Harden", "James Harden", 50, 2),

        // Small Forwards (SF · 6)
        new("carmelo-anthony", "Carmelo Anthony", "SF", 80, 84, 85, "Carmelo Anthony", "Carmelo Anthony", "Carmelo Anthony", 50, 2),
        new("andrei-kirilenko", "Andrei Kirilenko", "SF", 81, 84, 83, "Haywood Highsmith", "Miles Bridges", "Miles Bridges", 50, 2),
        new("kawhi-leonard", "Kawhi Leonard", "SF", 79, 87, 83, "Kawhi Leonard", "Kawhi Leonard", "Kawhi Leonard", 50, 2),
        new("lebron-james", "LeBron James", "SF", 80, 84, 80, "LeBron James", "LeBron James", "LeBron James", 50, 2),
        new("elgin-baylor", "Elgin Baylor", "SF", 77, 80, 80, "Brook Lopez", "Jabari Smith Jr.", "Jabari Smith Jr.", 50, 2),
        new("paul-george", "Paul George", "SF", 81, 83, 85, "Paul George", "Paul George", "Paul George", 50, 2),

        // Power Forwards (PF · 4)
        new("anthony-davis", "Anthony Davis", "PF", 82, 86, 70, "Anthony Davis", "Anthony Davis", "Anthony Davis", 50, 2),
        new("dirk-nowitzki", "Dirk Nowitzki", "PF", 85, 88, 96, "Dirk Nowitzki", "Dirk Nowitzki", "Dirk Nowitzki", 50, 3),
        new("kevin-garnett", "Kevin Garnett", "PF", 83, 89, 75, "Kevin Garnett", "Kevin Garnett", "Kevin Garnett", 50, 2),
        new("zion-williamson", "Zion Williamson", "PF", 78, 82, 60, "Zion Williamson", "Zion Williamson", "Zion Williamson", 50, 2),

        // Centers (C · 5)
        new("dwight-howard", "Dwight Howard", "C", 83, 89, 25, "Dwight Howard", "Dwight Howard", "Dwight Howard", 50, 2),
        new("hakeem-olajuwon", "Hakeem Olajuwon", "C", 84, 87, 60, "Nikola Vucevic", "DeMarcus Cousins", "DeMarcus Cousins", 50, 2),
        new("wilt-chamberlain", "Wilt Chamberlain", "C", 85, 96, 25, "Patrick Ewing", "Sam Perkins", "Sam Perkins", 50, 2),
        new("karl-anthony-towns", "Karl-Anthony Towns", "C", 84, 88, 90, "Karl-Anthony Towns", "Karl-Anthony Towns", "Karl-Anthony Towns", 50, 2),
        new("shaquille-oneal", "Shaquille O'Neal", "C", 85, 91, 25, "Shaquille O'Neal 38", "Shaquille O'Neal", "Shaquille O'Neal", 50, 3),
    });

    private static readonly Dictionary<string, Nba2K27GoatBuild> ById =
        All.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);

    public static Nba2K27GoatBuild? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return ById.TryGetValue(id.Trim(), out var match) ? match : null;
    }
}
