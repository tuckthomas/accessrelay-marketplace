namespace EliteScriptStudio.Packs.Nba2K27;

// Estimate the approach to the rim, then retain that speed while the
// endpoint settles. All samples belong to one shot and use its capture clock.
internal sealed class NbaFillSpeed
{
    private const int Window = 5;
    private readonly (double Rate, double Travel)[] _intervals = new (double, double)[Window];
    private int _count, _quiet;
    private double _lastMs = -1, _gap;
    private bool _finished;

    internal double? PixelsPerMs { get; private set; }

    internal double? FromApproach(ReadOnlySpan<(double Time, double Progress)> samples, double travelPx, double bar)
    {
        Reset();
        foreach (var (ms, progress) in samples)
        {
            // Only differences matter. Use a single scale for the whole rise
            // so a zoom does not look like extra fill travel.
            if (progress is > 0 and < 1) Observe(ms, (1 - progress) * travelPx, bar);
        }
        return PixelsPerMs;
    }

    internal void Reset()
    {
        _count = _quiet = 0;
        _lastMs = -1;
        _finished = false;
        PixelsPerMs = null;
    }

    internal void Observe(double ms, double gapPx, double bar)
    {
        if (_finished || !double.IsFinite(ms) || ms < 0 || ms <= _lastMs ||
            !double.IsFinite(gapPx) || gapPx < 0 || !double.IsFinite(bar) || bar < 5) return;
        double dt = ms - _lastMs, travel = _gap - gapPx;
        bool restart = _lastMs < 0 || dt > 42;
        _lastMs = ms;
        _gap = gapPx;
        if (restart)
        {
            // Never bridge a missing stretch of the approach or a hidden peak.
            _finished = PixelsPerMs.HasValue;
            _count = _quiet = 0;
            return;
        }

        // A single bad reading can produce one large positive rate and one
        // negative rate. Keep its neighbors, but never count retreat as rise.
        double rate = travel / dt, noise = Math.Max(1, .06 * bar);
        bool rising = travel > noise && double.IsFinite(rate);
        _intervals[_count++ % Window] = (rising ? rate : 0, travel);
        if (!rising)
        {
            if (++_quiet >= 2)
            {
                // A sustained retreat can also occur when the initial rise
                // was hidden. Do not fit a later bounce as the approach.
                _finished = PixelsPerMs.HasValue || _count >= 2 && travel < -noise &&
                    _intervals[(_count - 2) % Window].Travel < -noise;
                _count = _quiet = 0;
            }
            return;
        }
        _quiet = 0;
        Span<double> risingRates = stackalloc double[Window];
        int n = 0;
        double net = 0;
        for (int i = 0; i < Math.Min(_count, Window); i++)
        {
            var interval = _intervals[i];
            net += interval.Travel;
            if (interval.Rate > 0) risingRates[n++] = interval.Rate;
        }
        if (n < 3 || net < .30 * bar) return;
        risingRates[..n].Sort();
        PixelsPerMs = risingRates[(n - 1) / 2] * .5 + risingRates[n / 2] * .5;
    }
}
