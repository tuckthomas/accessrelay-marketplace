using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Detects an orange basketball near a player's left or right wrist.
/// Runs only on the pose worker thread using reusable scratch buffers.</summary>
internal sealed class NbaBallHandDetector
{
    private byte[] _mask = [];
    private int[] _queue = [];

    internal int Detect(in VisionSceneInput f, VisionPersonPose person)
    {
        if (person.Keypoints.Length < 11 || f.Pixels.IsEmpty || f.Width <= 0 || f.Height <= 0 ||
            f.Region.Width <= 0 || f.Region.Height <= 0 || f.SourceHeight <= 0) return 0;
        var left = person.Keypoints[9];
        var right = person.Keypoints[10];
        if (left.Confidence < .4 || right.Confidence < .4) return 0;
        double height = person.Bounds.Height * f.SourceHeight;
        double dx = f.SourceWidth * f.Region.Width / f.Width, dy = f.SourceHeight * f.Region.Height / f.Height;
        if (height < 24 * Math.Max(dx, dy) || dx <= 0 || dy <= 0) return 0;
        double lx = (left.X - f.Region.Left) * f.SourceWidth, rx = (right.X - f.Region.Left) * f.SourceWidth;
        double ly = (left.Y - f.Region.Top) * f.SourceHeight, ry = (right.Y - f.Region.Top) * f.SourceHeight;
        int x0 = Math.Max(0, (int)((Math.Min(lx, rx) - .29 * height) / dx));
        int y0 = Math.Max(0, (int)((Math.Min(ly, ry) - .29 * height) / dy));
        int w = Math.Min(f.Width, (int)((Math.Max(lx, rx) + .29 * height) / dx)) - x0;
        int h = Math.Min(f.Height, (int)((Math.Max(ly, ry) + .29 * height) / dy)) - y0;
        if (w < 3 || h < 3) return 0;
        int stride = w + 2, size = stride * (h + 2);
        if (_mask.Length < size) { _mask = new byte[size]; _queue = new int[size]; }
        Array.Clear(_mask, 0, size);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y + y0) * f.Stride + (x + x0) * 4;
                if (i + 3 >= f.Pixels.Length) continue;
                int b = f.Pixels[i], g = f.Pixels[i + 1], r = f.Pixels[i + 2];
                if (r >= 90 && r - g >= 24 && g - b >= 10 && r - b >= 50 && b <= 110)
                    _mask[(y + 1) * stride + x + 1] = 1;
            }

        int hand = 0;
        for (int i = stride; i < size - stride; i++)
        {
            if (_mask[i] == 0) continue;
            int n = 0, xmin = stride, xmax = 0, ymin = h + 1, ymax = 0;
            void Visit(int index)
            {
                if (_mask[index] == 0) return;
                _mask[index] = 0;
                _queue[n++] = index;
            }
            Visit(i);
            for (int j = 0; j < n; j++)
            {
                int k = _queue[j], x = k % stride, y = k / stride;
                xmin = Math.Min(xmin, x); xmax = Math.Max(xmax, x);
                ymin = Math.Min(ymin, y); ymax = Math.Max(ymax, y);
                Visit(k - 1); Visit(k + 1); Visit(k - stride); Visit(k + stride);
            }
            double width = (xmax - xmin + 1) * dx, length = (ymax - ymin + 1) * dy;
            double diameter = (width + length) / height / 2;
            if (n < 6 || diameter is < .065 or > .21 || width / length is < .65 or > 1.55 ||
                n * dx * dy < width * length * .47) continue;
            double cx = (x0 + (xmin + xmax - 1) * .5) * dx, cy = (y0 + (ymin + ymax - 1) * .5) * dy;
            double Distance(double px, double py) => Math.Sqrt((cx - px) * (cx - px) + (cy - py) * (cy - py)) / height;
            double l = Distance(lx, ly), rDist = Distance(rx, ry);
            if (Math.Min(l, rDist) > .19 || Math.Abs(l - rDist) < .05) continue;
            int candidate = l < rDist ? -1 : 1;
            if (hand != 0 && candidate != hand) return 0;
            hand = candidate;
        }
        return hand;
    }
}
