using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Finds the stamina bar the game draws on the floor under the user's player (no jerseys, no defensive arrow).
/// Rejects thick graffiti patches on outdoor Street Kings courts by requiring clear vertical borders above and below.</summary>
internal static class NbaStaminaBar
{
    internal static VisionPoint? Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, VisionPoint? last,
        bool useNameplate = false)
    {
        var bars = FindAll(bgra, width, height, stride, useNameplate);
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

    private static List<(VisionPoint Point, double Score)> FindAll(ReadOnlySpan<byte> bgra, int width, int height, int stride, bool useNameplate)
    {
        int dx = Math.Max(2, height / 480);
        int dy = Math.Max(1, height / 720);
        int offset = Math.Max(5, height * 12 / 1440);
        var found = new List<(VisionPoint Point, double Score)>();
        if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < (long)stride * height) return found;

        double idealTotal = height * 0.105;
        for (int y = Math.Max(offset, useNameplate ? height / 11 : height / 5); y < Math.Min(height - offset, (int)(height * .9)); y += y < height / 2 ? 1 : dy)
        {
            int start = -1;
            for (int x = 0; x < width; x += dx)
            {
                if (Gold(bgra, y * stride + x * 4)) { if (start < 0) start = x; continue; }
                if (start < 0) continue;
                int from = start, length = x - start;
                start = -1;
                if (length < height * (useNameplate ? .022 : .03) || length > height * .15) continue;

                // Reject thick yellow/cyan floor graffiti (such as Claremont Court): a real stamina bar
                // is only ~3–4 px tall at 720p (~7–8 px at 1440p), so probes above and below must clear it.
                int above = 0, below = 0;
                for (int sample = 1; sample <= 3; sample++)
                {
                    int at = from + length * sample / 4;
                    if (at >= width) continue;
                    int ai = (y - offset) * stride + at * 4;
                    int bi = (y + offset) * stride + at * 4;
                    if (Gold(bgra, ai) || Teal(bgra, ai)) above++;
                    if (Gold(bgra, bi) || Teal(bgra, bi)) below++;
                }
                if (above > 1 || below > 1) continue;

                // The floor logo can contain both fill colors. The thin dark
                // lower edge of the gauge also has to run under the gold.
                bool edge = false;
                for (int row = y + 1; row <= y + offset && !edge; row++)
                {
                    int dark = 0;
                    for (int k = 1; k <= 7; k++)
                    {
                        int at = row * stride + (from + length * k / 8) * 4;
                        if (bgra[at] + bgra[at + 1] + bgra[at + 2] < 360) dark++;
                    }
                    edge = dark >= 5;
                }
                if (!edge) continue;

                // The cap can disappear under a runner or be only one pixel high in a wide shot.
                // In the defensive fallback require the adjacent black and white nameplate badge.
                if (useNameplate)
                {
                    if (NameplateCenter(bgra, width, height, stride, from, y, length) is { } center)
                    {
                        var recovered = new VisionPoint(center / width, y / (double)height);
                        if (Near(found, recovered) < 0)
                            found.Add((recovered, 1.0));
                    }
                    continue;
                }

                // A few transition pixels separate the two fills on compressed streams.
                // On the far end a 1440p capture can contain just one row of unsmeared
                // fill. Require a longer cap when accepting the less saturated teal there.
                bool distant = y < height * .5 && length < height * .085;
                int split = x;
                while (split < width && split - x <= height * .012 && !Teal(bgra, y * stride + split * 4, distant)) split++;
                int right = split;
                while (right < width && Teal(bgra, y * stride + right * 4, distant)) right++;
                int teal = right - split;
                if (teal < Math.Max(2, height * (distant ? .005 : .003))) continue;

                int totalWidth = right - from;
                if (totalWidth < height * .055 || totalWidth > height * .18) continue;

                double widthFit = Math.Max(0.0, 1.0 - Math.Abs(totalWidth - idealTotal) / (height * 0.06));
                double cleanBorder = 1.0 - 0.35 * (above + below);
                double tealBonus = teal >= height * 0.008 ? 0.35 : 0.0;
                double goldBonus = length >= height * 0.03 ? 0.25 : 0.0;
                double score = widthFit + cleanBorder + tealBonus + goldBonus;

                var point = new VisionPoint((from + right) / 2.0 / width, y / (double)height);
                int same = Near(found, point);
                if (same < 0) found.Add((point, score));
                else if (score > found[same].Score) found[same] = (point, score);
            }
        }
        return found;
    }

    // Keep this a plain loop. A lambda in the scan captures the point, and C# then allocates
    // an object for every sampled pixel, about 44 MB per 1440p frame.
    private static int Near(List<(VisionPoint Point, double Score)> found, VisionPoint point)
    {
        for (int i = 0; i < found.Count; i++)
            if (Math.Abs(found[i].Point.X - point.X) < .02 && Math.Abs(found[i].Point.Y - point.Y) < .012) return i;
        return -1;
    }

    // Probe alternating white points and black gaps around the star. Its scale gives the
    // width of the obscured bar without depending on the player's name or its OCR spelling.
    private static double? NameplateCenter(ReadOnlySpan<byte> frame, int w, int h, int stride, int left, int row, int length)
    {
        int min = Math.Max(2, Math.Max(h / 360, length / 17));
        int max = Math.Min(h / 100, length / 5);
        for (int y = row + min * 2; y <= Math.Min(row + max * 6, h - max - 1); y++)
        for (int x = Math.Max(max, left - max * 2); x <= Math.Min(left + max * 6, w - max - 1); x++)
        {
            int i = y * stride + x * 4;
            if (frame[i] < 150 || frame[i + 1] < 150 || frame[i + 2] < 150) continue;
            for (int r = min; r <= max; r++)
            {
                if (y - row > 6 * r || y - row < 2 * r || x - left > 6 * r || left - x > 2 * r) continue;
                int a = (int)Math.Round(.31 * r) * stride, b = (int)Math.Round(.81 * r) * stride;
                int c = (int)Math.Round(.59 * r) * 4, d = (int)Math.Round(.95 * r) * 4;
                // The five gaps are diametrically opposite the five tips.
                if (frame[i + r * stride + 1] > 85 || frame[i + a + d + 1] > 85 || frame[i + a - d + 1] > 85 ||
                    frame[i - b + c + 1] > 85 || frame[i - b - c + 1] > 85) continue;
                if (frame[i - r * stride + 1] < 120 || frame[i - a + d + 1] < 120 || frame[i - a - d + 1] < 120 ||
                    frame[i + b + c + 1] < 120 || frame[i + b - c + 1] < 120) continue;
                double center = left + 9.0 * r;
                if (center < w) return center;
            }
        }
        return null;
    }

    private static bool Gold(ReadOnlySpan<byte> p, int i) =>
        p[i + 2] >= 105 && p[i + 2] - p[i] >= 65 && p[i + 1] - p[i] >= 48 && p[i + 2] - p[i + 1] is >= -7 and <= 60;

    private static bool Teal(ReadOnlySpan<byte> p, int i, bool distant = false) =>
        p[i] >= 95 && p[i + 1] >= 90 &&
        p[i] - p[i + 2] >= (distant ? 5 : 28) && p[i + 1] - p[i + 2] >= (distant ? 14 : 20);
}
