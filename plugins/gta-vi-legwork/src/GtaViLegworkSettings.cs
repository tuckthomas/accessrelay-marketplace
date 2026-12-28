using System.Text.Json;

namespace AccessRelay.GtaViLegwork;

internal sealed record LegSettings(int ShotsPerTarget = 2, int Strength = 65, int Radius = 16)
{
    internal static LegSettings Parse(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object ||
            !settings.TryGetProperty("control", out var control) || control.ValueKind != JsonValueKind.String ||
            control.GetString() != "LeftTrigger") throw new InvalidDataException("Hold LT to use Legwork.");
        int Read(string key, int min, int max)
        {
            if (!settings.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetInt32(out int n) || n < min || n > max)
                throw new InvalidDataException($"Invalid {key}.");
            return n;
        }
        return new(Read("shotsPerTarget", 1, 10), Read("strength", 10, 100), Read("radius", 5, 25));
    }
}
