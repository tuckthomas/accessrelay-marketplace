namespace EliteScriptStudio.Packs.Nba2K27;

// Estimate the approach to the rim, then retain that speed while the
// endpoint settles. All samples belong to one shot and use its capture clock.
internal sealed class NbaFillSpeed
{
    private const int Window = 5;
    private readonly (double Rate, double Travel, double Elapsed)[] _intervals = new (double, double, double)[Window];
    private int _count, _quiet;
    private double _lastMs = -1, _gap;
    private bool _finished;

    internal double? PixelsPerMs { get; private set; }
    internal bool Discontinuous { get; private set; }

    internal double? FromApproach(ReadOnlySpan<(double Time, double Progress)> samples, double travelPx, double bar)
    {
        Reset();
        foreach (var (ms, progress) in samples)
        {
            // Only differences matter. Use a single scale for the whole rise
            // so a zoom does not look like extra fill travel.
            if (progress is > 0 and < 1) Observe(ms, (1 - progress) * travelPx, bar);
        }
        return Discontinuous ? null : PixelsPerMs;
    }

    internal void Reset()
    {
        _count = _quiet = 0;
        _lastMs = -1;
        _finished = false;
        PixelsPerMs = null;
        Discontinuous = false;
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
        _intervals[_count++ % Window] = (rising ? rate : 0, travel, dt);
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
        double median = risingRates[(n - 1) / 2] * .5 + risingRates[n / 2] * .5;
        // A jump through multiple frames of progress invalidates a linear
        // time estimate even if a median can recover the ordinary speed.
        for (int i = 0; i < Math.Min(_count, Window); i++)
        {
            var interval = _intervals[i];
            if (interval.Travel > 2 * median * interval.Elapsed + 2 * noise) Discontinuous = true;
        }
        PixelsPerMs = median;
    }
}

// Fit the first continuous descent from the observed peak. The final resting
// reading can arrive hundreds of milliseconds later and is never a speed sample.
internal sealed class NbaRetractionSpeed
{
    private double _peak, _startMs, _lastMs, _end, _endMs;
    private int _intervals;
    private bool _ended;

    internal NbaRetractionSpeed() => Reset();

    internal void Reset()
    {
        _lastMs = -1;
        _peak = double.PositiveInfinity;
        _intervals = 0;
        _ended = false;
    }

    internal void Observe(double ms, double gap, double bar)
    {
        if (ms < 0 || ms <= _lastMs || gap < 0 || bar < 5 || !double.IsFinite(ms + gap + bar)) return;
        double noise = Math.Max(1, .06 * bar);
        if (gap < _peak || !_ended && _intervals == 0 && gap == _peak)
        {
            _peak = _end = gap;
            _startMs = _lastMs = _endMs = ms;
            _intervals = 0;
            _ended = false;
            return;
        }
        _lastMs = ms;
        if (_ended) return;
        double elapsed = ms - _endMs, travel = gap - _end;
        if (elapsed > 42 || travel <= noise)
        {
            _ended = true;
            return;
        }
        if (_intervals > 0)
        {
            // The previous point must agree with the segment to within
            // the uncertainty of two pixel-edge measurements.
            double projected = _peak + (gap - _peak) * (_endMs - _startMs) / (ms - _startMs);
            if (Math.Abs(_end - projected) > 2 * noise)
            {
                _ended = true;
                return;
            }
        }
        _end = gap;
        _endMs = ms;
        _intervals++;
    }

    internal double? Measure(double closest, double stop, double bar)
    {
        double tolerance = Math.Max(1.5, .09 * bar);
        if (_intervals < 2 || !double.IsFinite(closest + stop + bar) ||
            Math.Abs(_peak - closest) > tolerance || Math.Abs(_end - stop) > tolerance ||
            _end - _peak < Math.Max(2.5, .14 * bar)) return null;
        return (_end - _peak) / (_endMs - _startMs);
    }
}
