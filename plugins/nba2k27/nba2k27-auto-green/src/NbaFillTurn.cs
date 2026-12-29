namespace AccessRelayStudio.Packs.Nba2K27;

// Both timestamps describe visible motion relative to the scheduled anchor.
// Their difference measures time at the rim, never controller timing error.
internal sealed record NbaFillTurn(double PeakFromAnchorMs, double ReversalFromAnchorMs,
    double UncertaintyMs, bool Reliable, string Source, double PeakGapPx, int PeakSamples, string Method);

internal sealed class NbaFillTurnTrace
{
    private readonly record struct Sample(double Ms, double Gap, bool Corroborated);
    // Retain the entire 680 ms endpoint window, including obscured frames,
    // so missing tip observations cannot become adjacent during interpolation.
    private readonly Sample[] _frames = new Sample[128];
    private int _count, _peak = -1;

    internal void Reset()
    {
        _count = 0;
        _peak = -1;
    }

    internal void Observe(double ms, double? ribbon, NbaFillEdge edge, double? marker, double bar)
    {
        if (_count >= _frames.Length || !double.IsFinite(ms) || ms < 0 ||
            _count > 0 && ms <= _frames[_count - 1].Ms) return;
        double gap = ribbon ?? double.NaN;
        bool agrees = edge.GapPx is { } tip && Math.Abs(tip - gap) <= Math.Max(1.5, .09 * bar);
        bool obscured = edge.Masked || !agrees && (edge.GapPx.HasValue ||
            marker is { } tick && Math.Abs(tick - gap) <= .35 * bar);
        if (obscured || gap < 0 || !double.IsFinite(gap)) gap = double.NaN;
        _frames[_count] = new(ms, gap, agrees);
        if (double.IsFinite(gap) && (_peak < 0 || gap < _frames[_peak].Gap)) _peak = _count;
        _count++;
    }

    internal NbaFillTurn? Measure(double closest, double stop, double bar, string position,
        NbaFillTrajectory? strip, bool discontinuous)
    {
        if (_peak < 1 || _peak >= _count - 1 || !double.IsFinite(closest + stop + bar)) return null;
        var tip = _frames[_peak];
        double tolerance = Math.Max(1.5, .09 * bar);
        if (tip.Gap > tolerance + .5 || Math.Abs(closest - tip.Gap) > tolerance ||
            stop - tip.Gap < Math.Max(2.5, .14 * bar)) return null;

        // A top held over several frames can move by a scan row as the
        // shell shifts. Find the edges of that plateau around the best tip.
        double noise = Math.Max(1, .06 * bar);
        int first = _peak, last = _peak;
        while (first > 0 && _frames[first - 1].Gap <= tip.Gap + noise) first--;
        while (last + 1 < _count && _frames[last + 1].Gap <= tip.Gap + noise) last++;
        if (first == 0 || last + 1 >= _count) return null;
        var left = _frames[first - 1];
        var right = _frames[last + 1];
        if (!double.IsFinite(left.Gap + right.Gap)) return null;
        for (int i = first; i <= last + 1; i++)
            if (_frames[i].Ms - _frames[i - 1].Ms > 42) return null;

        double peakMs, reversalMs, uncertainty;
        if (first == last)
        {
            // Fit the local minimum of the gap using the actual capture
            // intervals. Retain the measured gap even if the curve dips below it.
            double dtLeft = tip.Ms - left.Ms, dtRight = right.Ms - tip.Ms;
            double approach = (left.Gap - tip.Gap) / dtLeft;
            double departure = (right.Gap - tip.Gap) / dtRight;
            double curvature = (approach + departure) / (dtLeft + dtRight);
            peakMs = reversalMs = tip.Ms + (approach / curvature - dtLeft) * .5;
            if (!(peakMs > left.Ms && peakMs < right.Ms)) return null;
            uncertainty = Math.Max(peakMs - left.Ms, right.Ms - peakMs);
        }
        else
        {
            // The first and last plateau samples bound different events.
            // Report the midpoint and half-width of each observed interval.
            peakMs = (left.Ms + _frames[first].Ms) * .5;
            reversalMs = (_frames[last].Ms + right.Ms) * .5;
            uncertainty = Math.Max(peakMs - left.Ms, right.Ms - reversalMs);
        }

        // Reject flashes: require a rising approach and a return that persists
        // beyond the next frame. A hidden neighbor cannot confirm either side.
        bool rising = first >= 2 && left.Ms - _frames[first - 2].Ms <= 42 &&
            _frames[first - 2].Gap - left.Gap > noise;
        bool returning = last + 2 < _count && _frames[last + 2].Ms - right.Ms <= 42 &&
            _frames[last + 2].Gap >= right.Gap - noise && right.Gap <= stop + tolerance;
        // A clear, independently observed crossing can resolve an uncertain
        // cap reading only when the strip also saw the tip and the return.
        bool bracket = returning && tip.Corroborated && tip.Gap <= tolerance && (right.Corroborated || _frames[last + 2].Corroborated)
            && strip is { SettledGapPx: { } settled } && Math.Abs(settled - stop) <= tolerance;
        bool supported = (position == "reversed" || strip is { Reliable: true, Position: "reversed" } || bracket) &&
            (position is "reversed" or "unresolved") && strip is not { Reliable: true, Position: not "reversed" };
        bool reliable = !discontinuous && supported && rising && returning;
        return new(peakMs, reversalMs, uncertainty, reliable, tip.Corroborated ? "ribbon+strip" : "ribbon",
            tip.Gap, last - first + 1, first == last ? "quadratic" : "plateau");
    }
}
