using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    private long _lastIndicatorScan, _lastIndicatorSeen;
    private (double X, double Y)? _indicator;
    private int _localMisses;
    internal VisionCrop? AcquisitionArea { get; private set; }
    public NbaNameTracker? Names { get; set; }

    // Cropping must not shift the detector's subsampling grid. A one-pixel
    // change at the foot of a gray ribbon can delay acquisition by a frame.
    internal static void AlignSeeds(VisionCrop origin, int width, int height, int step, ref int left, ref int top)
    {
        if (step <= 1) return;
        left = Align(left, (int)(origin.Left * width), width);
        top = Align(top, (int)(origin.Top * height), height);
        int Align(int start, int reference, int size)
        {
            int shift = ((reference - start) % step + step) % step;
            return start + shift < size ? start + shift : start;
        }
    }

    private void ClearSearchHint()
    {
        _lastIndicatorScan = _lastIndicatorSeen = 0;
        _indicator = null;
        AcquisitionArea = null;
        _localMisses = 0;
    }

    // The thin gold stamina bar under the player is a cheap position hint only.
    // Never pass idle pixels to the meter estimator or keep a hint across a camera cut.
    internal void ObserveIndicator(MeterPixels pixels, int width, int height, int stride, long ticks)
    {
        if (ticks <= 0) return;
        if (ticks < _lastIndicatorScan || (_lastIndicatorSeen > 0 && ticks - _lastIndicatorSeen > Stopwatch.Frequency * .15))
            ClearSearchHint();
        if (_lastIndicatorScan > 0 && ticks - _lastIndicatorScan < Stopwatch.Frequency * .04) return;
        _lastIndicatorScan = ticks;
        var found = Names is { } names ? names.Find(pixels, width, height, stride, ticks) : FindIndicator(pixels, width, height, stride);
        if (found is not { } center)
        {
            AcquisitionArea = null;
            _indicator = null;
            return;
        }
        bool consistent = _indicator is { } last && Math.Abs(last.X - center.X) < .08 && Math.Abs(last.Y - center.Y) < .08;
        _lastIndicatorSeen = ticks;
        _indicator = center;
        var viewport = settings.Viewport;
        if (!consistent || center.X < viewport.Left || center.X > viewport.Left + viewport.Width)
        {
            AcquisitionArea = null;
            return;
        }
        double w = Math.Min(.20, viewport.Width), h = Math.Min(.28, viewport.Height);
        double left = Math.Clamp(center.X - w * .5, viewport.Left, viewport.Left + (viewport.Width - w));
        double top = Math.Clamp(center.Y - .25 - h * .5, viewport.Top, viewport.Top + (viewport.Height - h));
        AcquisitionArea = new(left, top, w, h);
    }

    internal static (double X, double Y)? FindIndicator(MeterPixels pixels, int width, int height, int stride)
        => FindIndicators(pixels, width, height, stride, 2) is [var only] ? only : null;

    /// <summary>Every separate gold strip that has the shape of a stamina bar, up to a limit.</summary>
    internal static List<(double X, double Y)> FindIndicators(MeterPixels pixels, int width, int height, int stride, int limit)
    {
        int dx = Math.Max(2, height / 144), dy = Math.Max(1, height / 480);
        int offset = dy * 3;
        var found = new List<(double X, double Y)>();
        for (int y = Math.Max(offset, height / 3); y < height - offset; y += dy)
        {
            int start = -1;
            for (int x = 0; x < width + dx; x += dx)
            {
                if (x < width && Gold(pixels, y * stride + x * 4))
                {
                    if (start < 0) start = x;
                    continue;
                }
                if (start < 0) continue;
                int length = x - start, mid = start + (length - dx) / 2;
                start = -1;
                if (length < height * .055 || length > height * .21) continue;
                int at = y * stride + mid * 4;
                if (Gold(pixels, at - offset * stride) || Gold(pixels, at + offset * stride)) continue;
                double cx = (double)mid / width, cy = (double)y / height;
                int same = found.FindIndex(other => Math.Abs(cx - other.X) <= .055 && Math.Abs(cy - other.Y) <= .018);
                if (same >= 0) { found[same] = (cx, cy); continue; }
                found.Add((cx, cy));
                if (found.Count >= limit) return found;
            }
        }
        return found;

        static bool Gold(MeterPixels p, int i)
        {
            if (p.Classified) return (p.Flags(i) & 4) != 0;
            int b = p[i], g = p[i + 1], r = p[i + 2];
            return r >= 115 && r - b >= 85 && g - b >= 65 && r - g is >= 0 and <= 60;
        }
    }

    private VisionCrop ClipToViewport(VisionCrop area)
    {
        var v = settings.Viewport;
        double left = Math.Max(area.Left, v.Left), top = Math.Max(area.Top, v.Top);
        double right = Math.Min(area.Left + area.Width, v.Left + v.Width);
        double bottom = Math.Min(area.Top + area.Height, v.Top + v.Height);
        return right > left && bottom > top ? new(left, top, right - left, bottom - top) : v;
    }
}
