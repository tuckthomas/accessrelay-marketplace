namespace AccessRelay.GtaViDeadeye;

// LT also brakes and opens conversations. Look for the three shared reticle
// arms, or the two ammo counts when the reticle blends into bright scenery.
internal static class AimHud
{
    internal static bool Visible(ReadOnlySpan<byte> frame, int width, int height, int stride)
    {
        if (width < 640 || height < 360 || stride < width * 4L || frame.Length < (long)stride * height) return false;
        var view = new Pixels(frame, width, height, stride);
        return view.Ammo(46) || view.Ammo(71) || view.Reticle();
    }

    private readonly ref struct Pixels(ReadOnlySpan<byte> data, int width, int height, int stride)
    {
        private readonly ReadOnlySpan<byte> frame = data;
        // Coordinates are in a 1280 x 720 reference frame, sampled at pixel centers.
        private int Index(int x, int y) => (int)((y + .5) * height / 720) * stride + (int)((x + .5) * width / 1280) * 4;
        private int White(int x, int y)
        {
            int i = Index(x, y);
            int min = Math.Min(frame[i], Math.Min(frame[i + 1], frame[i + 2]));
            int max = Math.Max(frame[i], Math.Max(frame[i + 1], frame[i + 2]));
            return min > 143 && max - min < 34 ? 1 : 0;
        }
        internal bool Ammo(int top)
        {
            int rows = 0, broad = 0, above = 0, below = 0, right = 0;
            for (int y = -4; y < 18; y++)
            {
                int count = 0;
                for (int x = 1196; x < 1256; x++)
                {
                    int white = White(x, top + y);
                    count += white;
                    if (x >= 1243 && x < 1255 && y is >= 0 and < 14) right += white;
                }
                if (y < -1) above += count;
                if (y > 14) below += count;
                if (above >= 50 || below >= 50) return false;
                if (y is >= 0 and < 14)
                {
                    if (count >= 9) rows++;
                    if (count > 50) broad++;
                }
            }
            return rows >= 11 && broad <= 2 && right > 28;
        }
        private int Pair(bool vertical, int along, int across)
        {
            int i = vertical ? Index(640 + across, 360 + along) : Index(640 + along, 360 + across);
            return frame[i + 1];
        }
        private int Contrast(bool vertical, int at) =>
            2 * (Pair(vertical, at, -1) + Pair(vertical, at, 0))
            - Pair(vertical, at, -4) - Pair(vertical, at, -3) - Pair(vertical, at, 2) - Pair(vertical, at, 3);
        internal bool Reticle()
        {
            for (int start = 3; start <= 24; start++)
            {
                int left = 0, right = 0, down = 0;
                for (int i = start; i < start + 5; i++)
                {
                    left += Contrast(false, -i - 1);
                    right += Contrast(false, i);
                    down += Contrast(true, i);
                }
                if (Math.Min(left, Math.Min(right, down)) > 360) return true;
            }
            return false;
        }
    }
}
