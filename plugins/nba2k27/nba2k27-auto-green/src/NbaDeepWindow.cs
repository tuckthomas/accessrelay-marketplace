namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    // Some boosts (heat check, for example) lengthen the green window far down
    // the ribbon. Its size and centroid then say nothing about the tip, so only
    // the outer end of the colored area may locate the fixed ribbon.
    private const double DeepestWindow = .62;
    // The white tempo tick, with its dark edges, along the ribbon.
    private const double TickLength = .06;
    private const int MaxDeepCaps = 12;
    private readonly List<(double X, double Y, int Side, int Area)> _deepCaps = [];

    // Reads the component left in the queue by ReadComponent.
    private void SeedDeepCap(int left, int top, int step, int columns, int count, double w, double h)
    {
        double length = _shape.RibbonHeight, bar = _shape.Bar;
        if (h < 1.1 * bar || h > (DeepestWindow + .12) * length || w < .6 * bar || w > .42 * length) return;
        double area = (double)count * step * step;
        if (area < .3 * bar * h || area > 1.6 * bar * Math.Max(h, bar)) return;
        double norm = Math.Sqrt(1 + .69 * .69);
        for (int side = -1; side <= 1; side += 2)
        {
            double tx = side * .69 / norm, ty = 1 / norm, tip = double.PositiveInfinity;
            for (int k = 0; k < count; k++)
                tip = Math.Min(tip, _queue[k] % columns * tx + _queue[k] / columns * ty);
            double limit = tip + .45 * bar / step, min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int k = 0; k < count; k++)
            {
                int x = _queue[k] % columns, y = _queue[k] / columns;
                if (x * tx + y * ty > limit) continue;
                double across = x * ty - y * tx;
                min = Math.Min(min, across); max = Math.Max(max, across);
            }
            if ((max - min) * step < .5 * bar || (max - min) * step > 1.7 * bar) continue;
            // The ribbon's origin sits just inside the outer rim.
            double along = tip + .22 * bar / step, mid = (min + max) / 2;
            _deepCaps.Add((left + (along * tx + mid * ty) * step, top + (along * ty - mid * tx) * step, side, count));
        }
        if (_deepCaps.Count <= MaxDeepCaps) return;
        _deepCaps.Sort((a, b) => b.Area.CompareTo(a.Area));
        _deepCaps.RemoveRange(MaxDeepCaps, _deepCaps.Count - MaxDeepCaps);
    }

    private Measurement? ReadDeepCap(MeterPixels pixels, int width, int height, int stride, double x, double y, int side)
    {
        double h = _shape.RibbonHeight, bar = _shape.Bar;
        if (y + .96 * h >= height) return null;
        // The coarse seed is within about a pixel or two of the tip. Require the
        // full outline of the remaining gray ribbon at every offset.
        foreach (double offset in (ReadOnlySpan<double>)[0, -.18, .18, -.36, .36])
            if (ReadRibbon(pixels, width, height, stride, x + side * .69 * offset * bar, y + offset * bar,
                side, bar, h, verifyOutline: true, out _) is { } measured) return measured;
        return null;
    }
}
