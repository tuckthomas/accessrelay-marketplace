using AccessRelay.GtaVi;
using System.Text.Json;

namespace AccessRelay.GtaViLegwork;

internal sealed record LegSettings(int ShotsPerTarget = LegSettings.DefaultShots, int Strength = AimSettings.DefaultStrength, int Radius = AimSettings.DefaultRadius)
{
    internal const int DefaultShots = 2;
    internal static LegSettings Parse(JsonElement settings)
    {
        var aim = AimSettings.Read(settings, requireAll: true);
        return new(AimSettings.Number(settings, "shotsPerTarget", 1, 10), aim.Strength, aim.Radius);
    }
}
