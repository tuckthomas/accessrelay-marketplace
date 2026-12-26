using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelay.QuickStop;

// Only the pose worker touches the scratch buffers. The input poller reads one immutable sample.
internal sealed class BallHandSignal : IControllerPoseSignal
{
    private sealed record Estimate(int Hand, long Ticks);
    private Estimate? _last;
    private long _source, _ticks;
    private int _subject, _pending;
    private byte[] _mask = [];
    private int[] _queue = [];

    public double Read(long ticks)
    {
        var sample = Volatile.Read(ref _last);
        return sample != null && ticks >= sample.Ticks &&
            Stopwatch.GetElapsedTime(sample.Ticks, ticks).TotalMilliseconds <= 320 ? sample.Hand : 0;
    }

    public void Observe(in VisionSceneInput f, VisionScenePerson subject, long source)
    {
        long now = f.Sample.CaptureTicks;
        if (_source != source || _subject != subject.Id)
        {
            _source = source;
            _subject = subject.Id;
            _ticks = 0;
            _pending = 0;
            Volatile.Write(ref _last, null);
        }
        if (now <= _ticks) return;
        if (Stopwatch.GetElapsedTime(_ticks, now).TotalMilliseconds > 220) _pending = 0;
        _ticks = now;
        int hand = Locate(f, subject.Pose);
        if (hand != 0 && (hand == _pending || hand == Read(now)))
            Volatile.Write(ref _last, new Estimate(hand, now));
        _pending = hand;
    }

    private int Locate(in VisionSceneInput f, VisionPersonPose person)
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
            double Distance(double x, double y) => Math.Sqrt((cx-x)*(cx-x) + (cy-y)*(cy-y)) / height;
            double l = Distance(lx, ly), r = Distance(rx, ry);
            if (Math.Min(l, r) > .19 || Math.Abs(l - r) < .05) continue;
            int candidate = l < r ? -1 : 1;
            if (hand != 0 && candidate != hand) return 0;
            hand = candidate;
        }
        return hand;
    }
}
