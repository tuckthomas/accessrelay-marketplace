using AccessRelay.GtaVi;
using System.Text.Json;

namespace AccessRelay.GtaViDeadeye;

internal sealed record AimOptions(int Strength = AimSettings.DefaultStrength, int Radius = AimSettings.DefaultRadius)
{
    public static AimOptions Parse(JsonElement settings)
    {
        var aim = AimSettings.Read(settings, requireAll: false);
        return new(aim.Strength, aim.Radius);
    }
}
