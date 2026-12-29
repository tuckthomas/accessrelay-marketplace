using AccessRelayStudio.Core;
using System.Numerics;

namespace AccessRelayStudio.Packs.Nba2K27;

// A stable change in the REB counter belongs to the controlled player,
// even while the camera turns and the scoreboard covers the player marker.
internal readonly record struct ReboundGlyph(ulong Upper, ulong Lower)
{
    internal int Difference(ReboundGlyph other) =>
        BitOperations.PopCount(Upper ^ other.Upper) + BitOperations.PopCount(Lower ^ other.Lower);

    internal static ReboundGlyph? Read(ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        if (w < 640 || h < 360 || stride < w * 4 || pixels.Length < (long)stride * h) return null;
        // Require the fixed REB caption and its dark stat panel. The number
        // is a shape, not an OCR value, so double digits work the same way.
        int ink = 0, panel = 0;
        for (int x = 2305; x < 2338; x += 2)
        {
            for (int y = 93; y < 107; y += 2)
                if (pixels[(y * h / 1440) * stride + (x * w / 2560) * 4 + 1] >= 102) ink++;
            if (pixels[(114 * h / 1440) * stride + (x * w / 2560) * 4 + 1] < 85) panel++;
        }
        if (ink is < 30 or > 100 || panel < 14) return null;
        ulong upper = 0, lower = 0;
        for (int row = 0; row < 8; row++)
        for (int col = 0; col < 16; col++)
        {
            int x = (2306 + col * 2) * w / 2560, y = (62 + row * 3) * h / 1440;
            int k = y * stride + x * 4;
            if (pixels[k + 1] < 125 || pixels[k + 2] < 110) continue;
            if (row < 4) upper |= 1UL << (row * 16 + col);
            else lower |= 1UL << ((row - 4) * 16 + col);
        }
        var glyph = new ReboundGlyph(upper, lower);
        return glyph.Difference(default) is >= 8 and <= 92 ? glyph : null;
    }
}

internal readonly record struct HandlerBadges(bool Own, bool Other, bool Overlapping = false,
    VisionPoint? OtherFoot = null);

internal readonly record struct NameplateStar(int X, int Y, int Radius);

internal static class NbaCatchGuard
{
    internal static int Wrist(ReadOnlySpan<byte> pixels, int width, int height, int stride, VisionPersonPose player) =>
        StreetBall.Wrist(pixels, width, height, stride, player);

    // The controlled name stays visible. The dribbler gets a second
    // star/nameplate. Check the current pixels before allowing another A:
    // the OCR result may describe the frame before the pass arrived.
    internal static HandlerBadges ReadBadges(ReadOnlySpan<byte> frame, int w, int h, int stride, VisionPoint? marker)
    {
        Span<NameplateStar> stars = stackalloc NameplateStar[6];
        int count = FindStars(frame, w, h, stride, stars);
        return Classify(stars[..count], w, h, marker);
    }

    internal static int FindStars(ReadOnlySpan<byte> frame, int w, int h, int stride, Span<NameplateStar> stars)
    {
        int min = Math.Max(3, h / 310), max = Math.Max(min, h / 88);
        int step = Math.Max(1, h / 720);
        int count = 0;
        for (int y = h / 4; y < h * .89; y += step)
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

    internal static HandlerBadges Classify(ReadOnlySpan<NameplateStar> stars, int w, int h, VisionPoint? marker)
    {
        NameplateStar? own = null, other = null;
        bool overlap = false;
        foreach (var star in stars)
        {
            bool aligned = marker is { } bar && (double)star.X / w - bar.X is > -.087 and < .035 &&
                (double)star.Y / h - bar.Y is > .006 and < .098;
            if (aligned && !own.HasValue) own = star;
            else
            {
                other ??= star;
                overlap |= aligned;
            }
        }
        if (other is not { } second) return new(own.HasValue,false);
        if (own is { } first)
            overlap |= Math.Abs(first.X-second.X) + Math.Abs(first.Y-second.Y) <= Math.Max(3,h/88)*3;
        // Without the player's reference point a lone label is unassigned.
        // Do not search around it as if a teammate were holding the ball.
        if (!marker.HasValue && stars.Length == 1) return new(false,true);
        var foot = new VisionPoint((second.X + 6.0*second.Radius) / w, (second.Y - 5.0*second.Radius) / h);
        return new(own.HasValue,true,overlap,foot);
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
        return found;
    }

    // The personal grade ribbon slides in from the right. Match the four
    // rows through "Hold Ball Too Long" on the current frame so a delayed
    // OCR result cannot give the next possession to the previous handler.
    internal static bool HoldNotice(ReadOnlySpan<byte> p, int w, int h, int stride)
    {
        if (w < 640 || h < 360 || stride < w*4 || p.Length < (long)stride*h) return false;
        ReadOnlySpan<ulong> lettering =
        [
            0x0002003c50788811, 0xdce239c85748e9d3, 0x5322064857489a51, 0xd0ee39c85d78e9d1
        ];
        // Sample the densest row first to discard empty ribbons immediately.
        for (int x = 1760*w/2560; x <= 2290*w/2560; x++)
        {
            int mismatches = 0;
            for (int row = 3; row >= 0; row--)
            {
                int left = (143+4*row)*h/1440*stride + x*4;
                ulong bits = 0;
                for (int j = 0; j < 64; j++)
                {
                    int k = left + (j*3*w/2560)*4;
                    int g = p[k+1];
                    if (g > 141 && p[k] > 141 && p[k+2] > 141 &&
                        Math.Max(g,Math.Max(p[k],p[k+2])) - Math.Min(g,Math.Min(p[k],p[k+2])) < 32)
                        bits |= 1UL << j;
                }
                int errors = BitOperations.PopCount(bits ^ lettering[row]);
                mismatches += errors;
                if (errors > 12 || mismatches > 32) break;
                if (row == 0) return true;
            }
        }
        return false;
    }

    private static bool Cyan(ReadOnlySpan<byte> p, int k) =>
        p[k+1] >= 123 && p[k] >= p[k+2]+22 && p[k+1] >= p[k+2]+18;
}
