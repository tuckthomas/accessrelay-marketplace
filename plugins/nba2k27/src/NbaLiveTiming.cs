namespace EliteScriptStudio.Packs.Nba2K27;

// One track per HUD layout for the current assistance session. The host still
// validates every change and is the only owner of the active correction.
internal sealed class NbaLiveTiming(bool coverage, bool minimalGreen = false)
{
    private double? _early, _late;
    private string? _pending;
    private double? _pendingError;
    private double? _lastTopProgress, _verifiedProgress;
    internal double? ExpectedCorrection { get; private set; }
    // A positive run means Early, a negative run means Late. Unlike the
    // confirmation pair, this count can follow an accepted change of timing.
    internal int FullMissRun { get; private set; }
    internal bool AtLimit { get; private set; }
    private bool _mixed;
    private int _lastAdjustment;
    private double _fineStep;
    internal int RequiredCount => _mixed ? 3 : 2;
    internal void StopAcceleration() => FullMissRun = 0;

    // Switching layouts or a rejected host update breaks a run of misses.
    // Only retain the phase of two verified top finishes on this layout.
    internal void Restart(bool resetBaseline = false)
    {
        _early = _late = ExpectedCorrection = null;
        _pending = null;
        _pendingError = null;
        _lastTopProgress = null;
        StopAcceleration();
        _lastAdjustment = 0;
        _fineStep = 0;
        AtLimit = _mixed = false;
        if (resetBaseline) _verifiedProgress = null;
    }

    // Normalize by meter width. A given pixel count does not represent a
    // fixed number of milliseconds across cameras, motion or shot types.
    private static double? Error(string timing, NbaMeterFinish? finish)
    {
        if (finish is not { InferredCap: false, CapWidthPx: >= 5, Samples: >= 6, ClosestPx: >= 0 } f ||
            f.StoppedPx < f.ClosestPx ||
            !double.IsFinite(f.StoppedPx + f.ClosestPx + f.CapWidthPx)) return null;
        double? endpoint = (f.Position, timing) switch
        {
            ("short", "early" or "slightlyEarly") => Math.Min(f.ClosestPx, f.StoppedPx) / f.CapWidthPx,
            ("reversed", "late" or "slightlyLate") => (f.StoppedPx - f.ClosestPx) / f.CapWidthPx,
            _ => null
        };
        if (StripError(timing, f) is { } strip)
            return endpoint is { } ratio ? Math.Min(ratio, strip) : strip;
        if (endpoint is not null || f.Position != "unresolved" ||
            f.Fill is not { VisibleSamples: >= 6, PeakGapPx: { } peak, SettledGapPx: { } end } ||
            !double.IsFinite(peak + end) || peak < 0 || end < peak) return endpoint;

        // A moving marker can obscure the exact endpoint. Only use the smaller
        // error when the connected strip and the cap agree at peak and at rest.
        double tolerance = Math.Max(1.5, .09 * f.CapWidthPx);
        if (Math.Abs(f.ClosestPx - peak) > tolerance || Math.Abs(f.StoppedPx - end) > tolerance) return null;
        if (timing is "early" or "slightlyEarly")
        {
            double gap = Math.Min(peak, f.ClosestPx);
            return gap > tolerance ? gap / f.CapWidthPx : null;
        }
        double retreat = Math.Min(end - peak, f.StoppedPx - f.ClosestPx);
        return Math.Max(peak, f.ClosestPx) <= tolerance && retreat > tolerance ? retreat / f.CapWidthPx : null;
    }

    // Only the independent, visible strip may narrow a minimal-green step.
    // A masked stop alone carries no directional or distance information.
    private static double? StripError(string timing, NbaMeterFinish? finish)
    {
        if (finish is not { CapWidthPx: >= 5, Fill: { Reliable: true } f }) return null;
        var gap = (f.Position, timing) switch
        {
            ("short", "early" or "slightlyEarly") => f.PeakGapPx,
            ("reversed", "late" or "slightlyLate") => f.RetreatPx,
            _ => null
        };
        return gap is > 0 && double.IsFinite(gap.Value) ? gap / finish.CapWidthPx : null;
    }

    // A stroke already farther along than a pair of verified top finishes
    // is weak evidence for a large move later. Use the same check in reverse.
    private bool OpposesPhase(string timing, NbaMeterFinish? finish) =>
        _verifiedProgress is { } good && finish?.StrokeShell is { } shell &&
        (timing == "early" && shell.Progress > good + .03 || timing == "late" && shell.Progress < good - .03);

    private static int FullDirection(string timing) => timing switch { "early" => 1, "late" => -1, _ => 0 };

    internal bool CanMoveWithoutPair(string timing, NbaMeterFinish? finish)
    {
        if (minimalGreen)
            return FullMissRun * FullDirection(timing) >= 2 && !_mixed && (_early is null || _late is null);
        return !_mixed && FullDirection(timing) != 0 && finish is { Position: "short" or "reversed" } &&
            Error(timing, finish) >= 1 && !OpposesPhase(timing, finish) &&
            (timing == "early" ? _late : _early) is null;
    }

    internal AdaptiveTimingStep Refine(AdaptiveTimingStep step, string timing, bool clamped, int confirmations, NbaMeterFinish? finish = null)
    {
        double current = step.PreviousCorrectionMs;
        if (clamped || timing == "excellent")
        {
            bool confirmed = _pending == "excellent" && ExpectedCorrection == current;
            var priorPhase = _lastTopProgress;
            Restart();
            if (!clamped)
            {
                ExpectedCorrection = current;
                _pending = timing;
                _lastTopProgress = finish?.StrokeShell?.Progress;
                if (confirmed && priorPhase is { } a && _lastTopProgress is { } b && Math.Abs(a - b) <= .05)
                    _verifiedProgress = (a + b) / 2;
            }
            return step;
        }
        AtLimit = false;
        int full = FullDirection(timing);
        bool earlier = timing is "late" or "slightlyLate";
        // A different grade at the same correction, including a previously
        // visited bracket endpoint, requires three votes in the new direction.
        bool disputed = _pending is "early" or "slightlyEarly" or "late" or "slightlyLate" &&
            (_pending is "late" or "slightlyLate") != earlier;
        if (disputed || (earlier ? _early : _late) == current)
            _mixed = true;
        FullMissRun = full != 0 && Math.Sign(FullMissRun) == full ? FullMissRun + full : full;

        // A previous success informs stroke phase, never a local timing limit.
        double lower = Math.Min(current, -ShotFeedbackAnalysis.MaxAutoCorrectionMs);
        double upper = Math.Max(current, ShotFeedbackAnalysis.MaxAutoCorrectionMs);
        if (earlier ? current <= lower : current >= upper)
        {
            // The absolute safety bound is never widened.
            AtLimit = true;
            ExpectedCorrection = current;
            _pending = null;
            _pendingError = null;
            return new(current, current, 0, $"Timing held at the {current:+0.###;-0.###;0} ms automatic limit.");
        }
        var measured = minimalGreen ? StripError(timing, finish) : Error(timing, finish);
        if (_mixed && confirmations < RequiredCount)
        {
            if (confirmations > 1 && _pendingError is { } previous)
                measured = Math.Min(previous, measured ?? previous);
            _pending = timing;
            _pendingError = measured;
            ExpectedCorrection = current;
            return new(current, current, 0, $"Mixed grades at {current:+0.###;-0.###;0} ms. " +
                $"{confirmations} of {RequiredCount} matching {(earlier ? "Late" : "Early")} grades.");
        }
        ExpectedCorrection = step.NextCorrectionMs;
        if (step.DeltaMs == 0)
        {
            _pending = timing;
            _pendingError = measured;
            return step;
        }

        // A near miss in either observation limits the size of a paired step.
        bool slight = timing is "slightlyEarly" or "slightlyLate" || _pending is "slightlyEarly" or "slightlyLate";
        if (_pendingError is { } prior) measured = Math.Min(prior, measured ?? prior);
        _pending = null;
        _pendingError = null;
        int direction = Math.Sign(step.DeltaMs);
        double? opposite = direction > 0 ? _late : _early;
        if (direction > 0) _early = current;
        else _late = current;
        if (opposite is { } stale && direction * (stale - current) <= 0)
        {
            if (direction > 0) _late = null;
            else _early = null;
            opposite = null;
        }
        // A confirmed change of direction halves the previous fine step.
        // Repeated misses in one direction can resume larger corrections.
        const double quantum = .125;
        bool reversal = _lastAdjustment == -direction;
        if (_mixed || reversal) _fineStep = _fineStep == 0 ? .5 : Math.Max(quantum, _fineStep / 2);
        else if (!minimalGreen || !opposite.HasValue) _fineStep = 0;
        _lastAdjustment = direction;
        double magnitude;
        if (minimalGreen)
        {
            magnitude = _fineStep > 0 ? _fineStep : slight || opposite.HasValue ? 1 :
                Math.Abs(FullMissRun) switch { <= 2 => 1, 3 => 2, _ => 4 };
            // Width fractions are a ceiling, never a conversion to milliseconds.
            // Retain the faster coarse search for large or unmeasurable misses.
            magnitude = Math.Min(magnitude, measured switch { < .18 => .25, < .35 => .5, < .60 => 1, _ => 4 });
        }
        else
        {
            magnitude = measured switch
            {
                < .15 => quantum,
                < .18 => .25,
                < .35 => .5,
                < .4 => 1,
                < .85 => 2,
                < 1 => 4,
                < 1.5 => 6,
                >= 1.5 => 8,
                _ => finish is { Position: "unresolved", CapWidthPx: > 0 } f && f.StoppedPx < f.CapWidthPx * .85
                    ? 2 : Math.Min(4, Math.Abs(step.DeltaMs))
            };
            if (slight || OpposesPhase(timing, finish) || finish?.Position == "unresolved" && measured.HasValue)
                magnitude = Math.Min(2, magnitude);
            if (_fineStep > 0) magnitude = Math.Min(_fineStep, magnitude);
        }
        if (_mixed || slight) FullMissRun = 0;
        _mixed = false;
        if (opposite is { } bound)
        {
            double gap = Math.Abs(bound - current);
            double half = Math.Min(gap, Math.Max(quantum, Math.Round(gap / (2 * quantum)) * quantum));
            magnitude = Math.Min(half, magnitude);
        }
        double next = Math.Clamp(current + direction * magnitude, lower, upper);
        ExpectedCorrection = next;
        AtLimit = direction < 0 ? next <= lower : next >= upper;
        if (next == current)
            return new(current, current, 0, $"Timing held at the {current:+0.###;-0.###;0} ms limit.");
        if (next == step.NextCorrectionMs) return step;
        return new(current, next, next - current,
            $"{(coverage ? "Coverage" : "Distance")} feedback moved the correction from {current:+0.###;-0.###;0} to {next:+0.###;-0.###;0} ms.");
    }
}
