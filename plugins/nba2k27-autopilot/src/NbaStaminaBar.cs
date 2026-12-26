using AccessRelayStudio.Core;

namespace AccessRelay.Nba2k27Autopilot;

/// <summary>Finds the stamina bar the game draws on the floor under the user's player (no jerseys, no defensive arrow).
/// Rejects thick graffiti patches on outdoor Street Kings courts by requiring clear vertical borders above and below.</summary>
internal static class NbaStaminaBar
{
    internal static VisionPoint? Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, VisionPoint? last)
    {
        var bars = FindAll(bgra, width, height, stride);
        if (bars.Count == 0) return null;
        if (last is not { } old)
        {
            if (bars.Count == 1) return bars[0].Point;
            var ordered = bars.OrderByDescending(b => b.Score).ToArray();
            return ordered[0].Score >= ordered[1].Score + 0.25 ? ordered[0].Point : null;
        }
        var near = bars.Where(b => Math.Abs(b.Point.X - old.X) < .08 && Math.Abs(b.Point.Y - old.Y) < .10).ToArray();
        return near.Length > 0
            ? near.MinBy(b => Math.Abs(b.Point.X - old.X) + Math.Abs(b.Point.Y - old.Y)).Point
            : null;
    }

    private static List<(VisionPoint Point, double Score)> FindAll(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        int dx = Math.Max(2, height / 480);
        int dy = Math.Max(1, height / 480);
        int offset = Math.Max(4, height * 8 / 1440);
        var found = new List<(VisionPoint Point, double Score)>();
        if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < (long)stride * height) return found;

        double idealTotal = height * 0.105;
        for (int y = Math.Max(offset, height / 4); y < Math.Min(height - offset, (int)(height * .9)); y += dy)
        {
            int start = -1;
            for (int x = 0; x < width; x += dx)
            {
                if (Gold(bgra, y * stride + x * 4)) { if (start < 0) start = x; continue; }
                if (start < 0) continue;
                int from = start, length = x - start;
                start = -1;
                if (length < height * .03 || length > height * .13) continue;

                int right = x;
                while (right < width && right - from < height * .14 && (Teal(bgra, y * stride + right * 4) || Gold(bgra, y * stride + right * 4)))
                    right += dx;
                int teal = right - x;
                if (teal < height * .006)
                {
                    if (x + 3 * dx >= width || !Teal(bgra, y * stride + (x + 3 * dx) * 4)) continue;
                    right = x + 3 * dx;
                    while (right < width && Teal(bgra, y * stride + right * 4)) right += dx;
                    teal = right - (x + 3 * dx);
                }

                int totalWidth = right - from;
                if (totalWidth < height * .055 || totalWidth > height * .15) continue;

                // Reject thick yellow/cyan floor graffiti (such as Claremont Court): a real stamina bar
                // is only ~3–4 px tall at 720p (~7–8 px at 1440p), so probes above and below must clear it.
                int above = 0, below = 0;
                foreach (int at in stackalloc[] { from + length / 4, from + length / 2, from + length * 3 / 4 })
                {
                    if (at >= width) continue;
                    int ai = (y - offset) * stride + at * 4;
                    int bi = (y + offset) * stride + at * 4;
                    if (Gold(bgra, ai) || Teal(bgra, ai)) above++;
                    if (Gold(bgra, bi) || Teal(bgra, bi)) below++;
                }
                if (above > 1 || below > 1) continue;

                double widthFit = Math.Max(0.0, 1.0 - Math.Abs(totalWidth - idealTotal) / (height * 0.06));
                double cleanBorder = 1.0 - 0.35 * (above + below);
                double tealBonus = teal >= height * 0.008 ? 0.35 : 0.0;
                double goldBonus = length >= height * 0.03 ? 0.25 : 0.0;
                double score = widthFit + cleanBorder + tealBonus + goldBonus;

                var point = new VisionPoint((from + right) / 2.0 / width, y / (double)height);
                int same = found.FindIndex(b => Math.Abs(b.Point.X - point.X) < .02 && Math.Abs(b.Point.Y - point.Y) < .012);
                if (same < 0) found.Add((point, score));
                else if (score > found[same].Score) found[same] = (point, score);
            }
        }
        return found;
    }

    private static bool Gold(ReadOnlySpan<byte> p, int i) =>
        p[i + 2] >= 115 && p[i + 2] - p[i] >= 85 && p[i + 1] - p[i] >= 65 && p[i + 2] - p[i + 1] is >= 0 and <= 60;

    private static bool Teal(ReadOnlySpan<byte> p, int i) =>
        p[i] >= 105 && p[i + 1] >= 95 && p[i] - p[i + 2] >= 35 && p[i + 1] - p[i + 2] >= 22;
}
