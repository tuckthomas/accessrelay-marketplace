using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// A pan moves the scenery on both sides of the meter. Match small textured
// patches outside the rails. A single moving player cannot supply a pan.
internal sealed class NbaMeterMotion
{
    private const int Size = 5;
    private readonly byte[] _samples = new byte[4 * Size * Size];
    private readonly (int X, int Y)[] _centers = new (int, int)[4];
    private int _count;
    internal void Reset() => _count = 0;

    private static int Luma(MeterPixels pixels, int stride, int x, int y)
    {
        uint pixel = pixels.Pixel(y * stride + 4 * x);
        return (int)(((pixel & 255) + 2 * ((pixel >> 8) & 255) + ((pixel >> 16) & 255)) >> 2);
    }

    internal void Capture(MeterPixels pixels, int width, int height, int stride, VisionCrop bounds)
    {
        Reset();
        int spacing = Math.Max(2, height / 180);
        int border = 2 * spacing;
        for (int i = 0; i < 4; i++)
        {
            int x = (int)((bounds.Left + bounds.Width * .5) * width + ((i & 1) == 0 ? -1 : 1) * height * .19);
            int y = (int)((bounds.Top + bounds.Height * (i < 2 ? -.25 : 1.25)) * height);
            if (x < border || y < border || x + border >= width || y + border >= height) continue;
            pixels.Queue(x, y, border, border, border);
            int low = 255, high = 0, index = _count * Size * Size;
            for (int row = -2; row <= 2; row++)
            for (int col = -2; col <= 2; col++)
            {
                int value = Luma(pixels, stride, x + col * spacing, y + row * spacing);
                _samples[index++] = (byte)value;
                low = Math.Min(low, value);
                high = Math.Max(high, value);
            }
            if (high - low >= 40) _centers[_count++] = (x, y);
        }
    }

    internal (double X, double Y)? Pan(MeterPixels pixels, int width, int height, int stride)
    {
        if (_count < 2) return null;
        int spacing = Math.Max(2, height / 180);
        int step = Math.Max(2, spacing / 2), radius = step * 10;
        Span<(int X, int Y)> votes = stackalloc (int, int)[4];
        int count = 0;
        for (int i = 0; i < _count; i++)
        {
            var (x, y) = _centers[i];
            int margin = radius + 2 * spacing;
            if (x < margin || y < margin || x + margin >= width || y + margin >= height) continue;
            pixels.Queue(x, y, margin, margin, margin);
            int best = 18 * Size * Size, bx = 0, by = 0, original = 0;
            for (int dy = -step * 4; dy <= step * 4; dy += step)
            for (int dx = -radius; dx <= radius; dx += step)
            {
                int error = 0, index = i * Size * Size;
                for (int row = -2; row <= 2; row++)
                for (int col = -2; col <= 2; col++)
                    error += Math.Abs(Luma(pixels, stride, x + dx + col * spacing, y + dy + row * spacing) - _samples[index++]);
                if (dx == 0 && dy == 0) original = error;
                if (error < best) { best = error; bx = dx; by = dy; }
            }
            if (best >= 18 * Size * Size || best + 3 * Size * Size >= original) continue;
            for (int j = 0; j < count; j++)
                if (Math.Abs(votes[j].X - bx) <= step && Math.Abs(votes[j].Y - by) <= step)
                    return ((votes[j].X + bx) * .5, (votes[j].Y + by) * .5);
            votes[count++] = (bx, by);
        }
        return null;
    }

    // Cover a meter on either side even when no pose sample is available.
    internal static VisionCrop BothSides(VisionCrop predicted, int width, int height)
    {
        double w = Math.Min(1, Math.Max(.24, predicted.Height * height / width * 3.2));
        double h = Math.Min(1, predicted.Height * 1.8);
        return new(Math.Clamp(predicted.Left + (predicted.Width - w) / 2, 0, 1 - w),
            Math.Clamp(predicted.Top + (predicted.Height - h) / 2, 0, 1 - h), w, h);
    }
}
