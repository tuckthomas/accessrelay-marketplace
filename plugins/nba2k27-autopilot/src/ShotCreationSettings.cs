using System.Text.Json;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record ShotCreationSettings
{
    public bool CreateSpace { get; init; } = true;
    public bool UseScreens { get; init; } = true;
    public bool UseDribbleMoves { get; init; } = true;
    public bool AllowCounters { get; init; } = true;
    public bool AllowStepbacks { get; init; } = true;
    public bool AllowHesitations { get; init; } = true;
    public bool QuickStop { get; init; } = true;
    public bool ShootWhenOpen { get; init; } = true;
    public bool AvoidContestedShots { get; init; } = true;
    public bool VaryShotLocations { get; init; } = true;
    public double MinDistanceFt { get; init; } = 12;
    public double MaxDistanceFt { get; init; } = 21;
    public double MaxMidRangeShotFt { get; init; } = 23.75;
    public double MaxThreePointShotFt { get; init; } = 27.5;
    public int CornerThreePreference { get; init; } = 25;
    public double SeparationFt { get; init; } = 4.5;
    public int MaxMoves { get; init; } = 3;
    public int PredictionMs { get; init; } = 250;
    public int UrgencySeconds { get; init; } = 5;
    public int Aggressiveness { get; init; } = 70;

    internal double Limit(string goal) => goal == NbaThreePointGoal.Kind ? MaxThreePointShotFt : MaxMidRangeShotFt;

    internal CourtPoint WithinLimit(string goal, CourtPoint target) =>
        target.Length <= Limit(goal) ? target : target.Unit() * (Limit(goal) - .1);

    internal ShotCreationSettings Merge(JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected shot creation settings.");
        var fields = JsonSerializer.SerializeToElement(this, JsonSerializerOptions.Web)
            .EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        foreach (var p in patch.EnumerateObject())
            if (fields.ContainsKey(p.Name)) fields[p.Name] = p.Value;
        var next = JsonSerializer.SerializeToElement(fields).Deserialize<ShotCreationSettings>(JsonSerializerOptions.Web)!;
        if (next.MinDistanceFt < 1 || next.MaxDistanceFt > 23.75 || next.MinDistanceFt > next.MaxDistanceFt ||
            next.MaxMidRangeShotFt is < 10 or > 23.75 || next.MaxThreePointShotFt is < 23 or > 41.75 ||
            next.SeparationFt is < 1 or > 12 || next.MaxMoves is < 1 or > 6 ||
            next.PredictionMs is < 0 or > 1000 || next.UrgencySeconds is < 1 or > 23 ||
            next.Aggressiveness is < 0 or > 100 || next.CornerThreePreference is < 0 or > 100)
            throw new InvalidDataException("Check the shot creation ranges and preferred distances.");
        return next;
    }
}
