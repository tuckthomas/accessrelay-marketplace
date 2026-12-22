using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>What the game itself draws on the floor: the stamina bar under the user's player, and
/// on defense a navy arrow at the feet of the assigned matchup (with a second one at the user's).
/// These name the two players outright, so tracking does not have to guess who is who.</summary>
internal sealed record NbaDefenseMarks(VisionPoint? Bar, VisionPoint[] Arrows)
{
    /// <summary>Unlike the shot meter's marker search, other gold in the picture does not hide the bar.
    /// The candidate nearest the last one wins, and without a last one it must be the only one.</summary>
    internal static NbaDefenseMarks Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, VisionPoint? last)
    {
        var bars = FindBars(bgra, width, height, stride);
        VisionPoint? bar = null;
        if (last is { } old)
        {
            var near = bars.Where(b => Math.Abs(b.X - old.X) < .07 && Math.Abs(b.Y - old.Y) < .09).ToArray();
            if (near.Length > 0) bar = near.MinBy(b => Math.Abs(b.X - old.X) + Math.Abs(b.Y - old.Y));
        }
        else if (bars.Count == 1) bar = bars[0];
        return new(bar, FindArrows(bgra, width, height, stride));
    }

    private static List<VisionPoint> FindBars(ReadOnlySpan<byte> bgra, int width, int height, int stride)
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

    private static VisionPoint[] FindArrows(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        int cell = Math.Max(1, height / 720), columns = width / cell, first = height / 5 / cell, rows = (int)(height * .88) / cell - first;
        var navy = new bool[columns * rows];
        for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
        {
            int i = (first + y) * cell * stride + x * cell * 4;
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            navy[y * columns + x] = b is > 80 and < 190 && b - r > 48 && b - g > 52 && Math.Abs(r - g) < 34;
        }
        var arrows = new List<VisionPoint>();
        var queue = new Queue<int>();
        for (int seed = 0; seed < navy.Length; seed++)
        {
            if (!navy[seed]) continue;
            int x0 = columns, x1 = 0, y0 = rows, y1 = 0, count = 0;
            navy[seed] = false;
            queue.Enqueue(seed);
            while (queue.TryDequeue(out int at))
            {
                int cx = at % columns, cy = at / columns;
                (x0, x1, y0, y1) = (Math.Min(x0, cx), Math.Max(x1, cx), Math.Min(y0, cy), Math.Max(y1, cy));
                count++;
                for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= columns || ny >= rows || !navy[ny * columns + nx]) continue;
                    navy[ny * columns + nx] = false;
                    queue.Enqueue(ny * columns + nx);
                }
            }
            double w = (x1 - x0 + 1) * cell / (double)height, h = (y1 - y0 + 1) * cell / (double)height;
            // Flat on the floor and drawn in thin lines, unlike clothing.
            if (w is < .012 or > .075 || h is < .006 or > .05 || h > w * 1.6 || count > .62 * (x1 - x0 + 1) * (y1 - y0 + 1)) continue;
            if (count * cell * cell < height * .04) continue;
            arrows.Add(new((x0 + x1 + 1) * cell / 2.0 / width, (first + (y0 + y1 + 1) / 2.0) * cell / height));
        }
        return arrows.ToArray();
    }

    private static bool Gold(ReadOnlySpan<byte> p, int i) => p[i + 2] >= 115 && p[i + 2] - p[i] >= 85 && p[i + 1] - p[i] >= 65 && p[i + 2] - p[i + 1] is >= 0 and <= 60;
    private static bool Teal(ReadOnlySpan<byte> p, int i) => p[i] >= 105 && p[i + 1] >= 95 && p[i] - p[i + 2] >= 35 && p[i + 1] - p[i + 2] >= 22;
}
