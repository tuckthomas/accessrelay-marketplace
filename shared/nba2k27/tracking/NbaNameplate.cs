using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal readonly record struct NameplateStar(int X, int Y, int Radius);

/// <summary>Finds the star beside a player's name and, above it, the stamina gauge of the controlled player.
/// Both work from edges, so a floor in the colors of the gauge cannot hide them.</summary>
internal static class NbaNameplate
{
    internal static int FindStars(ReadOnlySpan<byte> frame, int w, int h, int stride, Span<NameplateStar> stars,
        double bottom = .89)
    {
        int min = Math.Max(3, h / 310), max = Math.Max(min, h / 88);
        int step = Math.Max(1, h / 720);
        int count = 0;
        for (int y = h / 4; y < h * bottom; y += step)
        {
            // Locate the center of a white run surrounded by the black disk.
            int row = y * stride;
            for (int x = max * 2; x < w - max * 2; x += step)
            {
                int i = row + x * 4;
                if (frame[i+1] < 154 || frame[i] < 143 || frame[i+2] < 143 ||
                    frame[i-step*4+1] > 106) continue;
                int end = x + 1;
                while (end < x + max * 2 && frame[row + end * 4 + 1] >= 125) end++;
                int length = end - x;
                if (length < min || length > max * 2 - 1 || frame[row + end * 4 + 1] > 100) continue;
                int cx = (x + end - 1) / 2;
                for (int cy = y - step; cy <= y + step; cy++)
                // The holes in nameplate lettering can pass the star pattern at
                // a much smaller radius. Scale the minimum with court depth.
                for (int r = Math.Max(Math.Max(min, y / 132), length / 2); r <= Math.Min(max, length + 2); r++)
                {
                    int k = cy * stride + cx * 4 + 1;
                    int a = (int)Math.Round(.31 * r) * stride, b = (int)Math.Round(.81 * r) * stride;
                    int c = (int)Math.Round(.59 * r) * 4, d = (int)Math.Round(.95 * r) * 4;
                    if (frame[k + r * stride] > 90 || frame[k + a + d] > 90 || frame[k + a - d] > 90 ||
                        frame[k - b + c] > 90 || frame[k - b - c] > 90) continue;
                    if (frame[k - r * stride] < 122 || frame[k - a + d] < 122 || frame[k - a - d] < 122 ||
                        frame[k + b + c] < 122 || frame[k + b - c] < 122) continue;
                    // Tiny star-like fragments also occur inside lettering,
                    // shoes and the crowd. Require a solid white star center.
                    int inner = Math.Max(1, r / 4);
                    if (frame[k - inner * 4] < 125 || frame[k + inner * 4] < 125 ||
                        frame[k - inner * stride] < 125 || frame[k + inner * stride] < 125) continue;
                    bool duplicate = false;
                    foreach (var star in stars[..count])
                        if (Math.Abs(cx-star.X) + Math.Abs(cy-star.Y) <= max * 1.5) duplicate = true;
                    if (!duplicate) stars[count++] = new(cx,cy,r);
                    if (count == stars.Length) return count;
                    break;
                }
            }
        }
        return count;
    }

    // The ball handler and the controlled player can both have stars. Only
    // the controlled player has the wide, shaded stamina gauge with a cyan
    // end cap. Its width scales with depth. The gold fill can go to zero,
    // and the animated ring often covers the center of the gauge.
    internal static VisionPoint? FindGauge(ReadOnlySpan<byte> p, int w, int h, int stride,
        ReadOnlySpan<NameplateStar> stars)
    {
        VisionPoint? found = null;
        int best = 0;
        foreach (var star in stars)
        {
            int minY = Math.Max(h/5, star.Y - star.Y/8);
            for (int y = minY; y < star.Y - star.Y/32; y++)
            {
                int length = (int)Math.Round(y * .218);
                int depth = Math.Max(2, (int)Math.Round(length * .038));
                int row = y*stride;
                int right = Math.Min(w-length, star.X+length/10);
                for (int left = Math.Max(0, star.X-length/2); left <= right; left += Math.Max(1,length/60))
                {
                    int cap = row + (left+length*9/10)*4;
                    if (!Cyan(p,cap)) continue;
                    // At the far end the lower edge can be only one row high.
                    int edge = p[cap+1+depth*stride] <= p[cap+1+(depth-1)*stride] ? depth : depth-1;
                    if (p[cap+1] - p[cap+1+edge*stride] < 32) continue;
                    // Check the same two horizontal edges across the body and
                    // cap, allowing one third to be lost to the floor effects.
                    int shaded = 0, top = 0, teal = 0, score = 0;
                    for (int j = 0; j < 15; j++)
                    {
                        int k = row + (left+(2*j+1)*length/30)*4;
                        int g = p[k+1], bottom = p[k+1+edge*stride];
                        if (g < 125 || bottom > 140 || g-bottom < 38) continue;
                        if (j >= 12 && Cyan(p,k)) teal++;
                        if (g - p[k+1 - Math.Max(2,depth/3)*stride] >= 31) top++;
                        shaded++;
                        score += Math.Min(105,g-bottom);
                    }
                    if (shaded < 10 || top < 5 || teal < 2) continue;
                    score += 40*top + 110*teal;
                    if (score <= best) continue;
                    best = score;
                    found = new((left + length*.5)/w,(y + depth*.4)/h);
                }
            }
        }
        return found ?? FindFaintGauge(p, w, h, stride, stars);
    }

    // On a floor as bright as the gold fill the outline is only a little darker
    // than its surroundings. Ask for less contrast, but on both edges at once.
    // Painted lines and lettering match at most three of the fifteen points.
    private static VisionPoint? FindFaintGauge(ReadOnlySpan<byte> p, int w, int h, int stride,
        ReadOnlySpan<NameplateStar> stars)
    {
        VisionPoint? found = null;
        int best = 0;
        foreach (var star in stars)
        for (int y = Math.Max(h/5, star.Y - star.Y/8); y < star.Y - star.Y/32; y++)
        {
            int length = (int)Math.Round(y * .218);
            int depth = Math.Max(2, (int)Math.Round(length * .038));
            int row = y*stride, right = Math.Min(w-length, star.X+length/10);
            for (int left = Math.Max(0, star.X-length/2); left <= right; left += Math.Max(1,length/60))
            {
                if (!Cyan(p, row + (left+length*9/10)*4)) continue;
                for (int edge = depth-1; edge <= depth+1; edge++)
                {
                    int matched = 0, teal = 0, score = 0;
                    for (int j = 0; j < 15; j++)
                    {
                        int k = row + (left+(2*j+1)*length/30)*4;
                        if (j >= 12 && Cyan(p,k)) teal++;
                        int below = p[k+1] - p[k+1+edge*stride], above = 0;
                        if (below < 14) continue;
                        for (int up = 2; up < Math.Max(3,depth); up++) above = Math.Max(above, p[k+1] - p[k+1-up*stride]);
                        if (above < 8) continue;
                        matched++;
                        score += Math.Min(40,below) + Math.Min(40,above);
                    }
                    score += 200*matched;
                    if (matched < 9 || teal < 2 || score <= best) continue;
                    best = score;
                    found = new((left + length*.5)/w,(y + depth*.4)/h);
                }
            }
        }
        return found;
    }

    private static bool Cyan(ReadOnlySpan<byte> p, int k) =>
        p[k+1] >= 123 && p[k] >= p[k+2]+22 && p[k+1] >= p[k+2]+18;
}
