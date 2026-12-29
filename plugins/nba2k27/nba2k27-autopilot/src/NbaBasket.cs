namespace AccessRelayStudio.Packs.Nba2K27;

// Indoor courts have red paint, clothing and lettering in the picture. The
// ring finder can settle on any of it. A white-framed backboard can't be
// mistaken for paint, and its frame also gives the exact place of the rim.
internal sealed class NbaBasket
{
    // Measured on the frame: the rim's center and width relative to the board.
    private const double RimDrop = .567, RimWidth = 1 / 3.6;
    // Once a framed board was seen, other red marks need to be where it was.
    private const double Remember = 10, Near = .04;
    private NbaHoop _framed;
    private double _seen = double.NegativeInfinity;

    internal NbaHoop? Find(double now, ReadOnlySpan<byte> pixels, int w, int h, int stride, NbaHoop? last)
    {
        if (Framed(pixels, w, h, stride) is { } board)
        {
            _seen = now;
            return _framed = board;
        }
        var found = StreetBasket.Find(pixels, w, h, stride, last);
        if (now - _seen is not (>= 0 and <= Remember) || found is not { } rim) return found;
        return Math.Abs(rim.X - _framed.X) < Near && Math.Abs(rim.Y - _framed.Y) < Near ? found : null;
    }

    internal static NbaHoop? Framed(ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        if (w < 640 || h < 360 || w < h || stride < w * 4 || pixels.Length < (long)h * stride) return null;
        double best = 0;
        NbaHoop? basket = null;
        int gap = Math.Max(3, h / 160);
        for (int y = Math.Max(gap, h / 25); y < h * .28; y++)
        for (int x = w / 4; x < w * 3 / 4; x++)
        {
            if (!White(pixels, y * stride + x * 4)) continue;
            int left = x;
            while (x + 1 < w && White(pixels, y * stride + (x + 1) * 4)) x++;
            int length = x - left + 1;
            // The size of the board follows from the height of its rim in the picture.
            double expected = .152 / RimWidth * (y + RimDrop * length);
            if (length < h * .04 || length < expected * .8 || length > expected * 1.2) continue;
            // The outside rows of the frame are blurred and come out short.
            if (length <= best || y + .6 * length >= h) continue;
            int score = 0;
            for (int k = 1; k <= 8; k++)
            {
                int across = left + length * k / 9, down = y + (int)(.56 * length * k / 9);
                if (Edge(pixels, y * stride + across * 4, gap * stride)) score++;
                if (Side(pixels, down * stride, left, gap)) score++;
                if (Side(pixels, down * stride, x, gap)) score++;
            }
            if (score < 18) continue;
            double rim = y + RimDrop * length;
            if (!Ring(pixels, stride, (left + x) / 2, (int)rim, length)) continue;
            best = length;
            basket = new((left + x + 1) / 2d / w, rim / h, length * RimWidth / w);
        }
        return basket;
    }

    private static int Low(ReadOnlySpan<byte> p, int i) => Math.Min(p[i], Math.Min(p[i + 1], p[i + 2]));
    private static bool White(ReadOnlySpan<byte> p, int i) => Low(p, i) > 140;

    // Bright with something darker on both sides.
    private static bool Edge(ReadOnlySpan<byte> p, int i, int step) =>
        Low(p, i) > 140 && Low(p, i - step) < Low(p, i) - 40 && Low(p, i + 2 * step) < Low(p, i) - 40;

    // The end of the top run is the outside of the frame.
    private static bool Side(ReadOnlySpan<byte> p, int row, int x, int gap)
    {
        for (int d = -gap; d <= gap; d++)
        {
            int i = row + (x + d) * 4;
            if (Low(p, i) > 140 && Low(p, i - 3 * gap * 4) < Low(p, i) - 40 && Low(p, i + 3 * gap * 4) < Low(p, i) - 40) return true;
        }
        return false;
    }

    private static bool Ring(ReadOnlySpan<byte> p, int stride, int x, int y, int board)
    {
        int red = 0, half = board / 8, tall = Math.Max(2, board / 14);
        for (int row = y - tall; row <= y + tall; row++)
        for (int at = x - half; at <= x + half; at++)
        {
            int i = row * stride + at * 4;
            if (p[i + 2] > 120 && p[i + 2] - Math.Max(p[i], p[i + 1]) > 45) red++;
        }
        return red * 8 >= (2 * tall + 1) * (2 * half + 1);
    }
}
