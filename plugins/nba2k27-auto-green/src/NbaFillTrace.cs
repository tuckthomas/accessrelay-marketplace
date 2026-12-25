namespace AccessRelayStudio.Packs.Nba2K27;

internal readonly record struct NbaFillEdge(double? GapPx, bool Masked = false)
{
    // A covered tip can exclude fill in the clear rows above the marker.
    // This is a lower bound on the gap, never a measured position.
    internal int ClearRows { get; init; }
}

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
        const byte strip = 1, mask = 2, uncertain = 3;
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
                !White(left) && !White(right) ? strip : uncertain;
        }
        int first = -1, support = 0, above = 0, lastMask = -1;
        for (int d = depth; d >= 0; d--)
        {
            if (rows[d] == mask)
            {
                // When the parked marker is still above the rising strip,
                // empty rows beyond its dark border separate the two.
                if (lastMask < 0 && first - d > Math.Max(4, .24 * bar) &&
                    !rows[(d + 1)..first].ContainsAnyExcept((byte)0)) break;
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
        if (lastMask >= 0 && (above < 2 || first >= lastMask))
        {
            int clear = 0;
            if (support >= Math.Max(4, .42 * bar))
                while (clear < lastMask && rows[clear] == 0) clear++;
            return new(null, true) { ClearRows = clear };
        }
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
    private int _count, _masked;
    private double _peak, _at, _last, _prior, _high, _lastFrame;
    private double _beforePeak, _afterPeak;
    private bool _rose, _regularRise, _confirmed, _bounded, _bridged, _coveredAfterPeak;

    internal void Reset()
    {
        _count = _masked = 0;
        _peak = _prior = _beforePeak = _afterPeak = double.PositiveInfinity;
        _high = _last = _at = 0;
        _lastFrame = -1;
        _rose = _regularRise = _confirmed = _bounded = _bridged = _coveredAfterPeak = false;
    }

    internal void Observe(NbaFillEdge edge, double ms, double bar)
    {
        if (!double.IsFinite(ms) || ms < 0 || ms <= _lastFrame || !double.IsFinite(bar) || bar < 5) return;
        double tolerance = Math.Max(1.5, .09 * bar);
        bool missingFrame = ms - _lastFrame > 42;
        if (missingFrame)
        {
            _bounded = _coveredAfterPeak = false;
            if (_peak > tolerance) _confirmed = _bridged = false;
        }
        _lastFrame = ms;
        if (edge.Masked || edge.GapPx is not { } gap || !double.IsFinite(gap) || gap < 0)
        {
            if (edge.Masked) _masked++;
            if (!edge.Masked) _coveredAfterPeak = false;
            else if (!missingFrame && _last == _at && _lastFrame - _at <= 42 &&
                _bounded && _regularRise) _coveredAfterPeak = true;
            // Only a contiguous run of inspected frames can bridge an
            // occlusion. A marker near the rim could hide a different peak.
            _bounded &= edge.Masked && edge.ClearRows > tolerance &&
                edge.ClearRows >= _peak - tolerance - .5;
            if (!_bounded && _peak > tolerance) _confirmed = _bridged = false;
            return;
        }
        bool continuous = _count > 0 && ms - _last <= 42;
        if (!continuous) _high = gap;
        _high = Math.Max(_high, gap);
        if (gap < _peak)
        {
            bool same = _peak - gap <= tolerance;
            _rose = same && _rose || continuous && _high - gap >= .30 * bar;
            _confirmed = same && (_confirmed || _bounded && _prior - gap <= tolerance);
            _bounded = true;
            _bridged = _coveredAfterPeak = false;
            _beforePeak = _prior;
            _afterPeak = double.PositiveInfinity;
            _regularRise = false;
            // At 60 Hz the strip can reach the rim and reverse between
            // adjacent samples. Check that the approach actually led into
            // the observed peak, rather than accepting one bright flash.
            if (_count >= 2 && continuous && _prior - gap > tolerance)
            {
                var earlier = _tail[(_count - 2) % _tail.Length];
                double dt = _last - earlier.Ms;
                if (dt <= 42 && earlier.Gap - _prior > tolerance)
                {
                    double rate = (earlier.Gap - _prior) / dt;
                    _regularRise = _prior - gap <= rate * (ms - _last) + tolerance;
                }
            }
            _peak = gap;
            _at = ms;
        }
        else if (_last == _at && _bounded)
        {
            if (continuous && gap - _peak <= tolerance) _confirmed = true;
            // Integer scan rows have half a pixel of rounding uncertainty.
            // Both sides must show real fill, with no possible hidden top.
            if (_peak > tolerance && gap - _peak <= tolerance + .5)
                _bridged = true;
            if (continuous && _regularRise && gap - _peak > tolerance) _afterPeak = gap;
        }
        _tail[_count++ % _tail.Length] = (ms, gap);
        _last = ms;
        _prior = gap;
    }

    internal NbaFillTrajectory? Measure(double ms, double bar,
        double? ribbonPeak = null, double? ribbonPeakMs = null, double? ribbonStop = null)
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
        bool clear = _count >= 5 && _rose && stop.HasValue;
        // A single-frame peak also needs a real change of direction. A
        // momentary flash returning to the same plateau cannot qualify.
        bool turn = double.IsFinite(_afterPeak) && _afterPeak <= stop + tolerance &&
            (stop > _afterPeak + tolerance || stop > _beforePeak + tolerance);
        // A marker can cover the entire descent. Only corroborate an already
        // visible near-rim peak when the foot-connected scan independently
        // finds the same peak on that frame and agrees on the stable finish.
        bool coveredReturn = _coveredAfterPeak && _peak <= tolerance + .5 &&
            ribbonPeak is { } closest && Math.Abs(closest - _peak) <= tolerance &&
            ribbonPeakMs is { } at && Math.Abs(at - _at) < .001 &&
            stop is { } settled && ribbonStop is { } endGap && Math.Abs(settled - endGap) <= tolerance;
        string position = !clear ? "unresolved" : _confirmed && stop <= tolerance ? "top" :
            (_confirmed || turn || coveredReturn) && _peak <= tolerance + .5 && ms - _at >= 50 &&
                retreat >= Math.Max(2.5, .14 * bar) ? "reversed" :
            (_confirmed || _bridged) && _peak > tolerance &&
                retreat <= tolerance + (_bridged ? .5 : 0) ? "short" : "unresolved";
        return new(_count > 0 ? _peak : null, _count > 0 ? _at : null, stop, retreat, _count, _masked,
            position, position != "unresolved");
    }
}
