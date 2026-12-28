namespace AccessRelayStudio.Packs.Nba2K27;

internal static class StreetBasket
{
    // A shaded net can be almost black against its support. Look for the
    // mounting plate under all three sides of the backboard's target box.
    internal static NbaHoop? Find(ReadOnlySpan<byte> pixels, int w, int h, int stride, NbaHoop? last)
    {
        if (w < 640 || h < 360 || w < h || stride < w * 4 || pixels.Length < (long)h * stride) return null;
        int best = 0;
        NbaHoop? basket = null;
        for (int y = h / 10; y < h * .34; y++)
        for (int x = w / 3; x < w * 2 / 3; x += 2)
        {
            int i = y * stride + x * 4;
            if (!Highlight(pixels, i)) continue;
            int left = x, right = x;
            while (left > 0 && Highlight(pixels, y * stride + (left - 1) * 4)) left--;
            while (right + 1 < w && Highlight(pixels, y * stride + (right + 1) * 4)) right++;
            x = right;
            int length = right - left + 1, center = (left + right) / 2;
            if (length < y * .022 || length > y * .09) continue;
            // The two near corners sit just outside the darker red ring.
            int radius = (int)Math.Round(.083 * y);
            int baseRow = y * stride + center * 4;
            if (pixels[baseRow + 4 * radius + 1] > 140 || pixels[baseRow - 4 * radius + 1] > 140) continue;
            for (int r = (int)(radius * .86); r <= radius * 1.17; r++)
            {
                int top = baseRow - (int)Math.Round(r * 1.5) * stride;
                int edge = Math.Max(2, r / 4);
                int score = 0;
                for (int k = -3; k <= 3; k++)
                {
                    if (Stripe(pixels, top + (k * r / 4) * 4, edge * stride)) score++;
                    int row = top + ((k + 4) * r * 3 / 16) * stride;
                    if (Stripe(pixels, row - r * 4, edge * 4)) score++;
                    if (Stripe(pixels, row + r * 4, edge * 4)) score++;
                }
                if (score < 14 || score <= best) continue;
                best = score;
                basket = new(center / (double)w, (y + r * .22) / h, 1.8 * r / w);
            }
        }
        return basket ?? ProjectedCourt.FindHoop(pixels, w, h, stride, last);
    }

    private static bool Highlight(ReadOnlySpan<byte> p, int i) =>
        p[i + 2] > 140 && p[i + 2] - Math.Max(p[i], p[i + 1]) > 38;

    private static bool Stripe(ReadOnlySpan<byte> p, int i, int step)
    {
        int green = p[i + 1];
        return green is >= 58 and <= 155 && Math.Abs(p[i] - green) < 22 && Math.Abs(p[i + 2] - green) < 22 &&
            green > p[i + 1 - step] + 14 && green > p[i + 1 + step] + 14;
    }
}
