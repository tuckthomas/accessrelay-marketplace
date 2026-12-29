using System.Globalization;
using System.Text.Json;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Which shot results appear over the game in Studio's player. Shared by every shot profile.</summary>
internal sealed record NbaShotNotices(bool Enabled = true, bool MissAdjusted = true, bool ExcellentAdjusted = true,
    bool MissHeld = false, bool ExcellentHeld = false)
{
    internal bool Wants(bool excellent, bool adjusted) => Enabled && (excellent
        ? adjusted ? ExcellentAdjusted : ExcellentHeld
        : adjusted ? MissAdjusted : MissHeld);

    // Accept only the choices being changed, so two quick edits cannot undo each other.
    internal NbaShotNotices With(JsonElement changes)
    {
        if (changes.ValueKind != JsonValueKind.Object || !changes.EnumerateObject().Any())
            throw new InvalidDataException("Choose a shot notification to change.");
        var updated = this;
        foreach (var change in changes.EnumerateObject())
        {
            if (change.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Turn each shot notification on or off.");
            bool on = change.Value.GetBoolean();
            updated = change.Name switch
            {
                "enabled" => updated with { Enabled = on },
                "missAdjusted" => updated with { MissAdjusted = on },
                "excellentAdjusted" => updated with { ExcellentAdjusted = on },
                "missHeld" => updated with { MissHeld = on },
                "excellentHeld" => updated with { ExcellentHeld = on },
                _ => throw new InvalidDataException("Invalid shot notification.")
            };
        }
        return updated;
    }

    internal static string? Grade(string timing) => timing switch
    {
        "slightlyEarly" => "Slightly early", "slightlyLate" => "Slightly late",
        "early" => "Early", "late" => "Late", "excellent" => "Excellent", _ => null
    };

    /// <summary>The grade and the measured gap, such as "Excellent, 20 px short". The gap is left out when it is unclear.</summary>
    internal static string Result(string grade, NbaMeterFinish? finish)
    {
        if (finish is not { InferredCap: false, Conflicting: false, CapWidthPx: >= 5, Samples: >= 6, ClosestPx: >= 0 } f ||
            !double.IsFinite(f.StoppedPx + f.CapWidthPx)) return grade;
        double retreat = f.StoppedPx - f.ClosestPx;
        // The meter's outer edge is within about a pixel of the top.
        return f.MeasuredPosition switch
        {
            "reversed" when retreat > 0 => $"{grade}, dropped {Pixels(retreat)} px after the top",
            "short" when f.ClosestPx > .06 * f.CapWidthPx => $"{grade}, {Pixels(f.ClosestPx)} px short",
            "top" or "short" => $"{grade}, at the top",
            _ when f.SettledShortfallPx is { } stop => $"{grade}, stopped {Pixels(stop)} px below the top",
            _ => grade
        };
    }

    internal static string Change(double before, double after) =>
        $"Timing {Number(Math.Abs(after - before))} ms {(after > before ? "later" : "earlier")} ({Signed(before)} → {Signed(after)} ms).";

    internal static string Held(double timing) => $"Timing held at {Signed(timing)} ms.";

    private static string Pixels(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Signed(double value) => value.ToString("+0.###;-0.###;0", CultureInfo.InvariantCulture);
}
