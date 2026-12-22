using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Finds the stamina bar the game draws on the floor under the user's player.</summary>
internal static class NbaStaminaBar
{
    /// <summary>Unlike the shot meter's marker search, other gold in the picture does not hide the bar.
    /// The candidate nearest the last one wins, and without a last one it must be the only one.</summary>
    internal static VisionPoint? Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, VisionPoint? last)
    {
        var bars = FindAll(bgra, width, height, stride);
        if (last is not { } old) return bars.Count == 1 ? bars[0] : null;
        var near = bars.Where(b => Math.Abs(b.X - old.X) < .07 && Math.Abs(b.Y - old.Y) < .09).ToArray();
        return near.Length > 0 ? near.MinBy(b => Math.Abs(b.X - old.X) + Math.Abs(b.Y - old.Y)) : null;
    }

    private static List<VisionPoint> FindAll(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        int dx = Math.Max(2, height / 480), dy = Math.Max(1, height / 480), offset = Math.Max(3, height * 9 / 1440);
        var found = new List<VisionPoint>();
        for (int y = height / 4; y < height * .9; y += dy)
        {
            int start = -1;
            for (int x = 0; x < width; x += dx)
            {
                if (Gold(bgra, y * stride + x * 4)) { if (start < 0) start = x; continue; }
                if (start < 0) continue;
                int from = start, length = x - start;
                start = -1;
                if (length < height * .03 || length > height * .13) continue;
                // The bar is a thin strip whose spent part continues in teal.
                int right = x;
                while (right < width && right - from < height * .14 && (Teal(bgra, y * stride + right * 4) || Gold(bgra, y * stride + right * 4))) right += dx;
                int teal = right - x;
                if (teal < height * .006) { if (x + 3 * dx >= width || !Teal(bgra, y * stride + (x + 3 * dx) * 4)) continue; right = x + 3 * dx; while (right < width && Teal(bgra, y * stride + right * 4)) right += dx; }
                int middle = from + length / 2, thick = 0;
                foreach (int at in stackalloc[] { from + length / 4, middle, from + length * 3 / 4 })
                    if (Gold(bgra, (y - offset) * stride + at * 4) && Gold(bgra, (y + offset) * stride + at * 4)) thick++;
                if (thick > 1 || right - from < height * .055 || right - from > height * .15) continue;
                var point = new VisionPoint((from + right) / 2.0 / width, y / (double)height);
                int same = found.FindIndex(b => Math.Abs(b.X - point.X) < .02 && Math.Abs(b.Y - point.Y) < .012);
                if (same < 0) found.Add(point);
            }
        }
        return found;
    }

    private static bool Gold(ReadOnlySpan<byte> p, int i) => p[i + 2] >= 115 && p[i + 2] - p[i] >= 85 && p[i + 1] - p[i] >= 65 && p[i + 2] - p[i + 1] is >= 0 and <= 60;
    private static bool Teal(ReadOnlySpan<byte> p, int i) => p[i] >= 105 && p[i + 1] >= 95 && p[i] - p[i + 2] >= 35 && p[i + 1] - p[i + 2] >= 22;
}
