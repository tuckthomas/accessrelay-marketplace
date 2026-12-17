namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    internal NbaMeterRails? Rails { get; private set; }
    internal bool RailsChanged { get; private set; }
    private NbaMeterRails _candidateRails;
    private int _railSamples;
    private double _firstRailProgress;

    internal void RestoreRails(NbaMeterRails? rails)
    {
        Rails = rails;
        RailsChanged = false;
        _railSamples = 0;
    }

    // Estimate the outside-to-outside span of the actual gray strip. The cap
    // provides orientation but its colored length is not a width measurement.
    internal void ObserveRails(ReadOnlySpan<byte> pixels, int width, int height, int stride, Measurement m)
    {
        if (!m.MeasuredFill || m.Score < .85 || m.Progress is < .15 or > .85 || m.Thickness < 4) return;
        Span<double> spans = stackalloc double[7];
        int count = 0;
        for (int i = 0; i < spans.Length; i++)
        {
            double t = .20 + i * .10;
            double x = m.TargetX + m.Bow * 4 * t * (1 - t) + m.End * t, y = m.TargetY + m.Height * t;
            double slope = (m.Bow * 4 * (1 - 2 * t) + m.End) / m.Height;
            double nx = 1 / Math.Sqrt(1 + slope * slope), ny = -slope * nx;
            double left = RailEdge(pixels, width, height, stride, x, y, -nx, -ny, m.Thickness, out double a);
            double right = RailEdge(pixels, width, height, stride, x, y, nx, ny, m.Thickness, out double b);
            if (left > 0 && right > 0 && Math.Abs(a - b) < 15)
                spans[count++] = (left + right) / 1.10; // The outside edges are at ±0.55 of the fitted bar.
        }
        if (count < 4) return;
        spans[..count].Sort();
        var sample = new NbaMeterRails(m.Height, spans[count / 2]);
        if (!sample.ValidFor(height)) return;
        if (_railSamples == 0 || !Similar(sample, _candidateRails))
        {
            _candidateRails = sample;
            _firstRailProgress = m.Progress;
            _railSamples = 1;
            return;
        }
        _candidateRails = Blend(_candidateRails, sample, 1d / ++_railSamples);
        if (_railSamples < 3 || m.Progress - _firstRailProgress < .06) return;
        // A sustained scale change can replace a stale calibration.
        Rails = Rails is { } prior && Similar(prior, _candidateRails)
            ? Blend(prior, _candidateRails, .15) : _candidateRails;
        RailsChanged = true;

        static bool Similar(NbaMeterRails a, NbaMeterRails b) =>
            Math.Abs(a.HeightPx / b.HeightPx - 1) <= .08 && Math.Abs(a.ThicknessPx / b.ThicknessPx - 1) <= .20;
        static NbaMeterRails Blend(NbaMeterRails a, NbaMeterRails b, double weight) =>
            new(a.HeightPx + (b.HeightPx - a.HeightPx) * weight, a.ThicknessPx + (b.ThicknessPx - a.ThicknessPx) * weight);
    }

    private static double RailEdge(ReadOnlySpan<byte> pixels, int width, int height, int stride,
        double x, double y, double nx, double ny, double bar, out double shade)
    {
        double start = bar * .36;
        var inside = Pixel(pixels, width, height, stride, x + start * nx, y + start * ny);
        shade = inside.Luma;
        if (inside.Chroma >= 25 || shade is < 62 or > 168) return 0;
        for (double d = start + 1; d <= .9 * bar; d++)
        {
            var p = Pixel(pixels, width, height, stride, x + d * nx, y + d * ny);
            if (p.Chroma >= 30 || Math.Abs(p.Luma - shade) > 15) return d - .5;
        }
        return 0;
    }
}
