namespace EliteScriptStudio.Packs.Nba2K27;

// One track per HUD layout for the current assistance session. The host still
// validates every change and is the only owner of the active correction.
internal sealed class NbaLiveTiming(bool coverage, bool minimalGreen = false)
{
    private double? _established, _early, _late, _initial;
    private string? _pending;
    private double? _pendingError;
    private double? _lastTopProgress, _verifiedProgress;
    internal double? ExpectedCorrection { get; private set; }

    // Switching layouts or a rejected host update breaks a run of misses.
    // Retain only a setting that produced two Excellent grades on this layout.
    internal void Restart(bool resetBaseline = false)
    {
        _early = _late = ExpectedCorrection = null;
        _pending = null;
        _pendingError = null;
        _lastTopProgress = null;
        if (resetBaseline) _initial = _established = _verifiedProgress = null;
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

    internal bool ClearMiss(string timing, NbaMeterFinish? finish) =>
        !minimalGreen && timing is "early" or "late" && Error(timing, finish) >= 1 && !OpposesPhase(timing, finish) &&
        (timing == "early" ? _late : _early) is null;

    internal AdaptiveTimingStep Refine(AdaptiveTimingStep step, string timing, bool clamped, NbaMeterFinish? finish = null)
    {
        double current = step.PreviousCorrectionMs;
        _initial ??= current;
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
                if (confirmed) _established = current;
            }
            return step;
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
        if (minimalGreen) magnitude = 1;
        else if (opposite is { } bound)
        {
            // Stay in the bracket, including when the endpoints are only half
            // a millisecond apart. A small miss never increases the base step.
            double gap = Math.Abs(bound - current);
            double half = Math.Min(gap, Math.Max(.5, Math.Round(gap) / 2));
            magnitude = Math.Min(half, magnitude);
        }
        double next = current + direction * magnitude;

        // A run of misses cannot erase a verified setting. Move the center
        // only after another two verified finishes or an explicit adjustment.
        double limit = minimalGreen || _established.HasValue ? 8 : 16;
        double center = _established ?? _initial.Value;
        next = Math.Clamp(next, center - limit, center + limit);
        next = Math.Clamp(next, Math.Min(current, -100), Math.Max(current, 100));
        ExpectedCorrection = next;
        if (next == current)
            return new(current, current, 0, "Timing held at the limit around the last verified setting.");
        if (next == step.NextCorrectionMs) return step;
        return new(current, next, next - current,
            $"{(coverage ? "Coverage" : "Distance")} feedback moved the correction from {current:+0.#;-0.#;0} to {next:+0.#;-0.#;0} ms.");
    }
}
