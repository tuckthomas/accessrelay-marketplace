namespace AccessRelayStudio.Packs.Nba2K27;

// Anchor depth to the full painted stripe when a partial ring makes rim width unreliable.
internal static class StreetLane
{
    private const double HalfLane = 8, FreeThrow = 19 - 5.25;
    internal static ProjectedCourt? Measure(NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        if (rim.Y is < .18 or > .32 || w < 640 || h < 360 ||
            stride < w * 4 || pixels.Length < (long)stride * h) return null;
        int step = Math.Max(2, h / 180), previous = -1, best = 0;
        ProjectedCourt? result = null;
        double aspect = w / (double)h;
        for (int n = 0; n <= h / 5; n++)
        {
            double width = rim.Y * (.13 + n * .3 / h) / aspect;
            if (ProjectedCourt.From(rim with { Width = width }, aspect) is not { } floor) continue;
            var left = floor.OnScreen(new(-HalfLane, FreeThrow));
            var right = floor.OnScreen(new(HalfLane, FreeThrow));
            int y = (int)Math.Round(left.Y * h);
            if (y == previous || y < step || y >= .85 * h || left.X < .01 || right.X > .99) continue;
            previous = y;
            // Require a bright, narrow ridge on both halves. Players may
            // cover part of the line. A curved arc only hits a few probes.
            int l = 0, r = 0;
            for (int k = 0; k < 48; k++)
            {
                int x = (int)((left.X + (right.X - left.X) * (k + .5) / 48) * w);
                int at = y * stride + x * 4;
                int white = Low(pixels, at);
                if (white < 143 || white - Low(pixels, at - step * stride) < 18 ||
                    white - Low(pixels, at + step * stride) < 18) continue;
                if (k < 24) l++; else r++;
            }
            if (l < 5 || r < 5 || l + r < 20 || l + r <= best) continue;
            best = l + r;
            result = floor;
        }
        return result;
    }

    private static int Low(ReadOnlySpan<byte> p, int at) => Math.Min(p[at], Math.Min(p[at + 1], p[at + 2]));
}
