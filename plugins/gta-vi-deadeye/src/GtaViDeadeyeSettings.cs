using System.Text.Json;

namespace AccessRelay.GtaViDeadeye;

internal sealed record AimOptions(int Strength = 65, int Radius = 16)
{
    public static AimOptions Parse(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object || settings.TryGetProperty("control", out var control)
            && control.GetString() != "LeftTrigger") throw new InvalidDataException("Use LT for Deadeye.");
        int Read(string name, int min, int max, int fallback)
        {
            if (!settings.TryGetProperty(name, out var value)) return fallback;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min || number > max)
                throw new InvalidDataException($"Invalid {name}.");
            return number;
        }
        return new(Read("strength", 10, 100, 65), Read("radius", 5, 25, 16));
    }
}
