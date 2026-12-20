namespace EliteScriptStudio.Packs.Nba2K27;

// One track per HUD layout for the current assistance session. The host still
// validates every change and is the only owner of the active correction.
internal sealed class NbaLiveTiming(bool coverage, bool minimalGreen = false)
{
    private double? _early, _late;
    private bool _established;
    private double? _limitCenter;
    private string? _pending;
    private double? _pendingError;
    private double? _lastTopProgress, _verifiedProgress;
    internal double? ExpectedCorrection { get; private set; }
    // A positive run means Early, a negative run means Late. Unlike the
    // confirmation pair, this count can follow an accepted change of timing.
    internal int FullMissRun { get; private set; }
    internal bool AtLimit { get; private set; }
    private bool _mixed;
    internal void StopAcceleration() => FullMissRun = 0;

    // Switching layouts or a rejected host update breaks a run of misses.
    // Retain only a setting that produced two Excellent grades on this layout.
    internal void Restart(bool resetBaseline = false)
    {
        _early = _late = ExpectedCorrection = null;
        _pending = null;
        _pendingError = null;
        _lastTopProgress = null;
        FullMissRun = 0;
        AtLimit = _mixed = false;
        if (resetBaseline)
        {
            _limitCenter = _verifiedProgress = null;
            _established = false;
        }
    }

    // Normalize by meter width. A given pixel count does not represent a
    // fixed number of milliseconds across cameras, motion or shot types.
    private static double? Error(string timing, NbaMeterFinish? finish)
    {
        if (finish is not { InferredCap: false, CapWidthPx: >= 5, Samples: >= 6 } f ||
            !double.IsFinite(f.StoppedPx + f.ClosestPx + f.CapWidthPx)) return null;
        return (f.Position, timing) switch
        {
            ("short", "early" or "slightlyEarly") => Math.Min(f.ClosestPx, f.StoppedPx) / f.CapWidthPx,
            ("reversed", "late" or "slightlyLate") => (f.StoppedPx - f.ClosestPx) / f.CapWidthPx,
            _ => null
        };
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
        return timing is "early" or "late" && Error(timing, finish) >= 1 && !OpposesPhase(timing, finish) &&
            (timing == "early" ? _late : _early) is null;
    }

    internal AdaptiveTimingStep Refine(AdaptiveTimingStep step, string timing, bool clamped, NbaMeterFinish? finish = null)
    {
        double current = step.PreviousCorrectionMs;
        _limitCenter ??= current;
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
                if (confirmed)
                {
                    _limitCenter = current;
                    _established = true;
                }
            }
            return step;
        }
        AtLimit = false;
        if (minimalGreen)
        {
            int full = FullDirection(timing);
            // Conflicting observations at one setting are weak evidence,
            // even if the next two eventually agree.
            if ((_pending is "early" or "slightlyEarly" or "late" or "slightlyLate") &&
                (_pending is "early" or "slightlyEarly") != (timing is "early" or "slightlyEarly"))
                _mixed = true;
            FullMissRun = full != 0 && Math.Sign(FullMissRun) == full ? FullMissRun + full : full;
        }
        // The minimal-green seed comes from normal shots. It gives us a
        // starting point, but says nothing about how far this group can move.
        double lower = Math.Min(current, -ShotFeedbackAnalysis.MaxAutoCorrectionMs);
        double upper = Math.Max(current, ShotFeedbackAnalysis.MaxAutoCorrectionMs);
        if (!minimalGreen)
        {
            double limit = _established ? 8 : 16;
            lower = Math.Max(lower, _limitCenter.Value - limit);
            upper = Math.Min(upper, _limitCenter.Value + limit);
        }
        bool earlier = timing is "late" or "slightlyLate";
        if (earlier ? current <= lower : current >= upper)
        {
            // A second matching grade cannot authorize a move past the limit.
            AtLimit = true;
            ExpectedCorrection = current;
            _pending = null;
            _pendingError = null;
            return new(current, current, 0, $"Timing held at the {current:+0.#;-0.#;0} ms limit.");
        }
        var measured = Error(timing, finish);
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
        double magnitude = measured switch
        {
            < .4 => 1,
            < .85 => 2,
            < 1 => 4,
            < 1.5 => 6,
            >= 1.5 => 8,
            _ => finish is { Position: "unresolved", CapWidthPx: > 0 } f && f.StoppedPx < f.CapWidthPx * .85
                ? 2 : Math.Min(4, Math.Abs(step.DeltaMs))
        };
        if (slight || OpposesPhase(timing, finish)) magnitude = Math.Min(2, magnitude);
        if (minimalGreen)
        {
            // Only uninterrupted full misses can accelerate. A reversed
            // direction needs a new pair and never jumps past the other bound.
            magnitude = _mixed ? .5 : slight || opposite.HasValue ? 1 :
                Math.Abs(FullMissRun) switch { <= 2 => 1, 3 => 2, _ => 4 };
            if (_mixed || slight) FullMissRun = 0;
            _mixed = false;
        }
        if (opposite is { } bound)
        {
            // Stay in the bracket, including when the endpoints are only half
            // a millisecond apart. A small miss never increases the base step.
            double gap = Math.Abs(bound - current);
            double half = Math.Min(gap, Math.Max(.5, Math.Round(gap) / 2));
            magnitude = Math.Min(half, magnitude);
        }
        double next = Math.Clamp(current + direction * magnitude, lower, upper);
        ExpectedCorrection = next;
        AtLimit = direction < 0 ? next <= lower : next >= upper;
        if (next == current)
            return new(current, current, 0, $"Timing held at the {current:+0.#;-0.#;0} ms limit.");
        if (next == step.NextCorrectionMs) return step;
        return new(current, next, next - current,
            $"{(coverage ? "Coverage" : "Distance")} feedback moved the correction from {current:+0.#;-0.#;0} to {next:+0.#;-0.#;0} ms.");
    }
}
