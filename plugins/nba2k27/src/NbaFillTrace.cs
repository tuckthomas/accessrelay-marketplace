namespace EliteScriptStudio.Packs.Nba2K27;

internal readonly record struct NbaFillEdge(double? GapPx, bool Masked = false);

internal sealed record NbaFillTrajectory(double? PeakGapPx, double? PeakFromAnchorMs, double? SettledGapPx,
    double? RetreatPx, int VisibleSamples, int MaskedSamples, string Position, bool Reliable);

internal sealed partial class NbaMeterDetector
{
    // Work inward from the connected strip below the cap. The transverse
    // marker covers both rails and has a dark trailing border. Bridge it only
    // when the narrow strip is visible on BOTH sides. Never report its edge.
    internal static NbaFillEdge ReadFillEdge(MeterPixels pixels, int width, int height, int stride,
        double x, double y, double nx, double ny, double bar)
        => ReadFillEdge(pixels, width, height, stride, x, y, nx, ny, bar, null);

    private static NbaFillEdge ReadFillEdge(MeterPixels pixels, int width, int height, int stride,
        double x, double y, double nx, double ny, double bar, Arc? shape)
    {
        if (bar < 5 || !double.IsFinite(bar)) return default;
        int depth = Math.Clamp((int)Math.Ceiling(1.75 * bar), 10, 96);
        Span<byte> rows = stackalloc byte[depth + 1];
        const byte strip = 1, mask = 2;
        for (int d = 0; d <= depth; d++)
        {
            double cx = x - ny * d, cy = y + nx * d;
            if (shape is { } arc)
            {
                // Every row is a vertical pixel of travel, sampled across
                // the actual tangent at that point on the curved channel.
                cy = arc.Rim + d;
                cx = arc.Center(cy);
                double slope = arc.Tangent(cy);
                nx = 1 / Math.Sqrt(1 + slope * slope);
                ny = -slope * nx;
            }
            var left = Pixel(pixels, width, height, stride, cx - .40 * bar * nx, cy - .40 * bar * ny);
            var right = Pixel(pixels, width, height, stride, cx + .40 * bar * nx, cy + .40 * bar * ny);
            int bright = 0;
            for (int k = -1; k <= 1; k++)
            {
                var v = Pixel(pixels, width, height, stride, cx + k * .11 * bar * nx, cy + k * .11 * bar * ny);
                if (White(v)) bright++;
            }
            rows[d] = bright < 2 ? (byte)0 : White(left) && White(right) ? mask :
                !White(left) && !White(right) ? strip : (byte)0;
        }
        int first = -1, support = 0, above = 0, lastMask = -1;
        for (int d = depth; d >= 0; d--)
        {
            if (rows[d] == mask)
            {
                if (first < 0 || first - d > .65 * bar) return new(null, true);
                lastMask = d;
                above = 0;
                continue;
            }
            if (rows[d] != strip) continue;
            if (first < 0 && d < 1.18 * bar) return default;
            if (first >= 0 && first - d > (lastMask >= d && lastMask < first ? .65 * bar : 2)) break;
            first = d;
            support++;
            above++;
        }
        if (lastMask >= 0 && (above < 2 || first >= lastMask)) return new(null, true);
        if (support < Math.Max(4, .42 * bar) || first < 0 || first > 1.24 * bar) return default;
        return new(first);

        static bool White((double Luma, int Chroma) p) => p.Luma >= 155 && p.Chroma <= 40;
    }
}

// A gap measured on one frame is only an observation. A timing signal needs a
// visible rise to a corroborated peak and an independently settled endpoint.
internal sealed class NbaFillTrace
{
    private readonly (double Ms, double Gap)[] _tail = new (double, double)[5];
    private int _count, _masked, _support;
    private double _peak, _at, _last, _prior, _high;
    private bool _rose, _obscured;

    internal void Reset()
    {
        _count = _masked = _support = 0;
        _peak = _prior = double.PositiveInfinity;
        _high = _last = _at = 0;
        _rose = _obscured = false;
    }

    internal void Observe(NbaFillEdge edge, double ms, double bar)
    {
        if (edge.Masked) _masked++;
        if (edge.Masked || edge.GapPx is not { } gap || !double.IsFinite(gap) || gap < 0)
        {
            if (_count > 0 && _support < 2) _obscured = true;
            return;
        }
        if (_count > 0 && ms <= _last) return;
        double tolerance = Math.Max(1.5, .09 * bar);
        bool continuous = _count > 0 && ms - _last <= 42;
        if (!continuous) _high = gap;
        _high = Math.Max(_high, gap);
        if (gap < _peak)
        {
            bool same = _peak - gap <= tolerance;
            _rose = same && _rose || continuous && _high - gap >= .30 * bar;
            _support = continuous && _prior - gap <= tolerance ? _support + 1 : 1;
            _peak = gap;
            _at = ms;
            if (!same) _obscured = false;
        }
        else if (continuous && gap - _peak <= tolerance && _prior - _peak <= tolerance) _support++;
        if (!continuous && _count > 0 && _support < 2) _obscured = true;
        _tail[_count++ % _tail.Length] = (ms, gap);
        _last = ms;
        _prior = gap;
    }

    internal NbaFillTrajectory? Measure(double ms, double bar)
    {
        if (_count == 0 && _masked == 0) return null;
        Span<double> tail = stackalloc double[5];
        int n = 0;
        for (int i = 0; i < Math.Min(_tail.Length, _count); i++)
            if (ms - _tail[i].Ms <= 100) tail[n++] = _tail[i].Gap;
        tail[..n].Sort();
        double tolerance = Math.Max(1.5, .09 * bar);
        double? stop = n >= 3 && tail[n - 2] - tail[1] <= tolerance &&
            (n > 3 || tail[2] - tail[0] <= tolerance) ? tail[n / 2] : null;
        double? retreat = stop is { } end ? Math.Max(0, end - _peak) : null;
        bool clear = _count >= 5 && _rose && !_obscured && _support >= 2 && stop.HasValue;
        string position = !clear ? "unresolved" : stop <= tolerance ? "top" :
            _peak <= tolerance && ms - _at >= 50 && retreat >= Math.Max(2.5, .14 * bar) ? "reversed" :
            _peak > tolerance && retreat <= tolerance ? "short" : "unresolved";
        return new(_count > 0 ? _peak : null, _count > 0 ? _at : null, stop, retreat, _count, _masked,
            position, position != "unresolved");
    }
}
