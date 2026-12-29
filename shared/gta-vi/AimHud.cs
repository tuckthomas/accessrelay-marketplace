namespace AccessRelay.GtaVi;

// Both HUD checks sample BGRA at reference pixel centers. Presence may be
// enough for a head lock. Only a decoded count may authorize a trigger pulse.
internal readonly ref partial struct AimHud
{
    private readonly ReadOnlySpan<byte> frame;
    private readonly int width, height, stride;

    internal AimHud(ReadOnlySpan<byte> frame, int width, int height, int stride)
    {
        this.frame = frame;
        this.width = width;
        this.height = height;
        this.stride = stride;
    }

    private bool Valid => width >= 640 && height >= 360 && stride >= width * 4L && frame.Length >= (long)stride * height;
    internal bool Visible() => Valid && (Ammo(46) || Ammo(71) || Reticle());

    private int Index(int x, int y, int scale = 1) =>
        (int)((y + .5) * height / (720 * scale)) * stride + (int)((x + .5) * width / (1280 * scale)) * 4;

    private bool Ink(int x, int y, int scale, int threshold, int spread)
    {
        int i = Index(x, y, scale);
        int min = Math.Min(frame[i], Math.Min(frame[i + 1], frame[i + 2]));
        int max = Math.Max(frame[i], Math.Max(frame[i + 1], frame[i + 2]));
        return min > threshold && max - min < spread;
    }

    private bool Ammo(int top)
    {
        int rows = 0, broad = 0, above = 0, below = 0, right = 0;
        for (int y = -4; y < 18; y++)
        {
            int count = 0;
            for (int x = 1196; x < 1256; x++)
            {
                int white = Ink(x, top + y, 1, 143, 34) ? 1 : 0;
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
    private bool Reticle()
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
