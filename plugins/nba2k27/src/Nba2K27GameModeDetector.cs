using System.Text.RegularExpressions;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Periodically inspects the NBA 2K27 scoreboard/HUD strip when armed and idle to detect mode transitions.</summary>
internal sealed partial class Nba2K27GameModeDetector(Func<string> currentModeId) : IVisionEnvironmentMonitor
{
    public VisionCrop SearchRegion { get; } = new(0.32f, 0.82f, 0.66f, 0.18f);
    public TimeSpan CheckInterval { get; } = TimeSpan.FromSeconds(60);
    public bool UsesTextRecognition => true;

    public VisionEnvironmentUpdate? Observe(VisionCrop crop, ReadOnlySpan<byte> pixels, int width, int height,
        int stride, VisionTextRegion[]? text, StreamTelemetryAssessment? telemetry)
    {
        string? detected = ClassifyFromText(crop, text);
        detected ??= DetectStreetKingsScoreboard(crop, pixels, width, height, stride);
        if (string.IsNullOrEmpty(detected)) return null;

        string active = currentModeId();
        return string.Equals(detected, active, StringComparison.OrdinalIgnoreCase)
            ? null
            : new VisionEnvironmentUpdate("gameMode", detected, RequiredConfirmations: 2);
    }

    internal static string? ClassifyFromText(VisionCrop crop, VisionTextRegion[]? regions)
    {
        if (regions is not { Length: > 0 }) return null;
        string combined = string.Join(" ", regions
            .Where(r => !string.IsNullOrWhiteSpace(r.Text))
            .Select(r => NormalizeText(r.Text)));
        if (combined.Length == 0) return null;

        if (CasualCornerRegex().IsMatch(combined)) return "casual-corner";
        if (OpenCourtRegex().IsMatch(combined)) return "open-court-athletics";
        if (TheaterRegex().IsMatch(combined)) return "theater";
        if (StreetKingsRegex().IsMatch(combined)) return "street-kings";
        if (ProvingGroundsRegex().IsMatch(combined)) return "proving-grounds";
        if (GatoradeRegex().IsMatch(combined)) return "gatorade";
        if (StartingFiveRegex().IsMatch(combined)) return "starting-5";
        if (RecRegex().IsMatch(combined)) return "rec";

        // Only match Park when it appears alongside numeric scorebug tokens inside the center scoreboard strip.
        bool hasCenterScoreboardDigits = regions.Any(r =>
        {
            double absX = crop.Left + (r.Bounds.Left + r.Bounds.Width * 0.5) * crop.Width;
            return absX is >= 0.35 and <= 0.65 && DigitsRegex().IsMatch(r.Text);
        });
        if (hasCenterScoreboardDigits && ParkRegex().IsMatch(combined))
            return "park";

        return null;
    }

    /// <summary>Matches Street Kings' graffiti center emblem when stylized font skips OCR:
    /// dark metallic bar in the center scoreboard plus gold crown and orange/red basketball pixels.</summary>
    internal static string? DetectStreetKingsScoreboard(VisionCrop crop, ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        if (width < 48 || height < 24 || stride < width * 4 || pixels.Length < stride * (height - 1) + width * 4)
            return null;

        int barX0 = Math.Clamp((int)Math.Floor(((0.40 - crop.Left) / crop.Width) * width), 0, width - 1);
        int barX1 = Math.Clamp((int)Math.Ceiling(((0.60 - crop.Left) / crop.Width) * width), barX0 + 1, width);
        int barY0 = Math.Clamp((int)Math.Floor(((0.89 - crop.Top) / crop.Height) * height), 0, height - 1);
        int barY1 = Math.Clamp((int)Math.Ceiling(((0.98 - crop.Top) / crop.Height) * height), barY0 + 1, height);

        int barSamples = 0, darkPixels = 0;
        for (int y = barY0; y < barY1; y += 2)
        {
            int row = y * stride;
            for (int x = barX0; x < barX1; x += 2)
            {
                int i = row + x * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                barSamples++;
                if (max <= 68 && max - min <= 26) darkPixels++;
            }
        }
        if (barSamples < 40 || darkPixels * 100 / barSamples < 42) return null;

        int badgeX0 = Math.Clamp((int)Math.Floor(((0.470 - crop.Left) / crop.Width) * width), 0, width - 1);
        int badgeX1 = Math.Clamp((int)Math.Ceiling(((0.530 - crop.Left) / crop.Width) * width), badgeX0 + 1, width);
        int badgeY0 = Math.Clamp((int)Math.Floor(((0.905 - crop.Top) / crop.Height) * height), 0, height - 1);
        int badgeY1 = Math.Clamp((int)Math.Ceiling(((0.975 - crop.Top) / crop.Height) * height), badgeY0 + 1, height);

        int badgeSamples = 0, goldPixels = 0, ballPixels = 0;
        for (int y = badgeY0; y < badgeY1; y++)
        {
            int row = y * stride;
            for (int x = badgeX0; x < badgeX1; x++)
            {
                int i = row + x * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                badgeSamples++;
                // Crown gold: bright yellow-amber (r high, g moderately high, b noticeably lower)
                if (r >= 135 && g >= 95 && b <= g - 35 && r >= b + 65)
                    goldPixels++;
                // Basketball orange-red: high red, low-to-mid green & low blue
                else if (r >= 120 && g >= 20 && g <= r * 65 / 100 && b <= 75 && r - Math.Max(g, b) >= 40)
                    ballPixels++;
            }
        }

        if (badgeSamples < 60) return null;
        return goldPixels * 1000 / badgeSamples >= 15 && ballPixels * 1000 / badgeSamples >= 12
            ? "street-kings"
            : null;
    }

    private static string NormalizeText(string raw) =>
        WhitespaceRegex().Replace(raw.Trim().ToUpperInvariant(), " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\b(?:THE\s+)?THEAT(?:ER|RE)\b")]
    private static partial Regex TheaterRegex();

    [GeneratedRegex(@"\bSTREET\b.*\bKINGS\b|\bKINGS\b.*\bSTREET\b")]
    private static partial Regex StreetKingsRegex();

    [GeneratedRegex(@"\bPROVING\s+GROUNDS?\b")]
    private static partial Regex ProvingGroundsRegex();

    [GeneratedRegex(@"\bGATORADE\b")]
    private static partial Regex GatoradeRegex();

    [GeneratedRegex(@"\b(?:THE\s+)?REC\b")]
    private static partial Regex RecRegex();

    [GeneratedRegex(@"\bSTARTING\s*(?:5|FIVE)\b")]
    private static partial Regex StartingFiveRegex();

    [GeneratedRegex(@"\bCASUAL\s+CORNER\b")]
    private static partial Regex CasualCornerRegex();

    [GeneratedRegex(@"\bOPEN\s*(?:COURT|RUN)\s+ATHLETICS\b")]
    private static partial Regex OpenCourtRegex();

    [GeneratedRegex(@"\b(?:THE\s+)?PARK\b")]
    private static partial Regex ParkRegex();

    [GeneratedRegex(@"\b\d{1,3}\b")]
    private static partial Regex DigitsRegex();
}
