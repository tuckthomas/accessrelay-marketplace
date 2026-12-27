using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// The dark Street Kings ball can be hidden between both hands or on a
// downward bounce. This evidence may suppress A, never trigger a shot.
internal static class NbaCatchGuard
{
    internal static int Wrist(ReadOnlySpan<byte> pixels, int width, int height, int stride, VisionPersonPose player)
    {
        if (player.Keypoints.Length < 11 || player.Bounds.Height < .06) return 0;
        double size = player.Bounds.Height * height;
        int radius = Math.Max(3, (int)Math.Round(size * .055));
        int step = Math.Max(1, radius / 5);
        for (int wrist = 9; wrist <= 10; wrist++)
        {
            var point = player.Keypoints[wrist];
            if (point.Confidence < .35) continue;
            int x = (int)(point.X * width), y = (int)(point.Y * height);
            for (int cy = y - radius * 2; cy <= y + radius * 4; cy += step)
            for (int cx = x - radius * 3; cx <= x + radius * 3; cx += step)
            {
                if (cx < radius || cy < radius || cx >= width - radius || cy >= height - radius) continue;
                int at = cy * stride + cx * 4;
                if (!Blue(pixels, at)) continue;
                int blue = 0, dark = 0, samples = 0;
                for (int j = -radius; j <= radius; j += step)
                for (int i = -radius; i <= radius; i += step)
                {
                    if (i * i + j * j > radius * radius) continue;
                    int k = at + j * stride + i * 4;
                    samples++;
                    if (Blue(pixels, k)) blue++;
                    if (pixels[k] < 137 && pixels[k + 1] < 83 && pixels[k + 2] < 83) dark++;
                }
                if (blue * 6 >= samples && dark * 2 >= samples) return wrist == 9 ? -1 : 1;
            }
        }
        return 0;
    }

    private static bool Blue(ReadOnlySpan<byte> p, int i) =>
        p[i] is > 35 and < 145 && p[i] > p[i + 1] + 8 && p[i] > p[i + 2] + 8;
}
