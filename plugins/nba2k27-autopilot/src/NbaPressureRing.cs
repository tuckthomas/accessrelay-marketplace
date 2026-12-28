using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// A takeover ring can remain visible around the feet while a defender is
// hidden behind the shooter. Use it as a local obstacle only, never as proof
// of ball ownership, team, or a hand suitable for a dribble.
internal static class NbaPressureRing
{
    private static readonly VisionPoint[] Outline = Enumerable.Range(0, 32)
        .Select(i => new VisionPoint(Math.Cos(i * Math.PI / 16), Math.Sin(i * Math.PI / 16))).ToArray();

    internal static CourtPoint? Find(ReadOnlySpan<byte> pixels, int w, int h, int stride,
        ProjectedCourt court, CourtPoint player)
    {
        var foot = court.OnScreen(player);
        double size = (court.OnScreen(player + new CourtPoint(1, 0)).X - foot.X) * w;
        if (size < 4 || size > w * .04 || stride < w * 4 || pixels.Length < (long)stride * h) return null;
        int cx = (int)(foot.X * w), cy = (int)(foot.Y * h);
        // Skip the ellipse scan entirely when the local floor has no red.
        int step = Math.Max(1, (int)(size * .15));
        int left = Math.Max(0, cx - (int)(size * 9)), right = Math.Min(w, cx + (int)(size * 9));
        int top = Math.Max(0, cy - (int)(size * 4)), bottom = Math.Min(h, cy + (int)(size * 4));
        int count = 0;
        for (int y = top; y < bottom; y += step)
        for (int x = left; x < right; x += step)
            if (Red(pixels, stride * y + x * 4)) count++;
        if (count < 28) return null;

        int best = 14;
        CourtPoint? found = null;
        for (int y = cy - (int)(size * 3); y <= cy + size * 3; y += step)
        for (int x = cx - (int)(size * 7); x <= cx + size * 7; x += step)
        {
            var at = court.OnFloor(x / (double)w, y / (double)h);
            if ((at - player).Length > 8 || Math.Abs(at.Across) > 25 || at.Out < -5.25) continue;
            double scale = (court.OnScreen(at + new CourtPoint(1, 0)).X - x / (double)w) * w;
            foreach (double radius in (ReadOnlySpan<double>)[2.1, 2.4, 2.7])
            {
                double rx = radius * scale, ry = rx * .48;
                if (x <= rx || x + rx >= w || y <= ry || y + ry >= h) continue;
                int hits = 0, quadrants = 0;
                for (int i = 0; i < Outline.Length; i++)
                {
                    int xx = (int)(x + rx * Outline[i].X), yy = (int)(y + ry * Outline[i].Y);
                    if (!Red(pixels, stride * yy + xx * 4)) continue;
                    hits++;
                    quadrants |= 1 << (i / 8);
                }
                // A strip of jersey or the ball cannot supply a closed rim.
                if (hits <= best || quadrants != 15) continue;
                best = hits;
                found = at;
            }
        }
        return found;
    }

    private static bool Red(ReadOnlySpan<byte> p, int i) =>
        p[i + 2] >= 155 && p[i + 2] - p[i + 1] > 84 && p[i + 2] - p[i] > 75;
}
