namespace EliteScriptStudio.Packs.Nba2K27;

// One track per HUD layout for the current assistance session. The host still
// validates every change and is the only owner of the active correction.
internal sealed class NbaLiveTiming(bool coverage, bool minimalGreen = false)
{
    private readonly record struct MissSize(double Widths, bool Resolved);
    private bool _pendingResolved;
    internal readonly record struct FillAdjustment(double GapPx, double? TravelMs, double CalculatedDeltaMs);
    internal FillAdjustment? Calculation { get; private set; }
    private double? _early, _late;
    private string? _pending;
    private FillAdjustment? _pendingError;
    internal double? ExpectedCorrection { get; private set; }
    // Full misses control the fallback only when a gap cannot be measured.
    private int FullMissRun { get; set; }
    private bool _mixed;
    private int _lastAdjustment;
    private double _fineStep;
    internal void StopAcceleration()
    {
        FullMissRun = 0;
    }

    // Switching layouts or a rejected host update breaks a run of misses.
    internal void Restart()
    {
        _early = _late = ExpectedCorrection = null;
        _pending = null;
        _pendingError = null;
        _pendingResolved = false;
        StopAcceleration();
        _lastAdjustment = 0;
        _fineStep = 0;
        _mixed = false;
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

    // Only the independent, visible strip can resolve a small gap on a gray tip.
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

    // The tip scan ends at 1.24 widths. For a larger shortfall the curved
    // ribbon still gives a conservative distance, even on a gray meter.
    // Direction always comes from the grade. An unresolved endpoint may
    // corroborate another shot, but cannot establish a large miss by itself.
    private static MissSize? RibbonMiss(string timing, NbaMeterFinish? finish)
    {
        if (finish is not { CapWidthPx: >= 5 } f || !double.IsFinite(f.CapWidthPx)) return null;
        if (f.Fill is { Reliable: true })
            return StripError(timing, finish) is { } measured ? new(measured, true) : null;
        if (f.Samples < 6 || !double.IsFinite(f.ClosestPx + f.StoppedPx) || f.ClosestPx < 0 ||
            f.StoppedPx < f.ClosestPx) return null;
        if (timing is "late" or "slightlyLate" && !f.InferredCap && f.Position == "reversed")
            return new((f.StoppedPx - f.ClosestPx) / f.CapWidthPx, true);
        if (timing is not ("early" or "slightlyEarly") || f.Position is not ("short" or "unresolved") ||
            !NbaMeterFinish.Distant(f.ClosestPx, f.StoppedPx, f.CapWidthPx) ||
            f.CapRetreat || f.FillRetreatPx > 0 ||
            f.LastWhiteLinePx is { } tick && Math.Abs(tick - f.StoppedPx) <= .35 * f.CapWidthPx ||
            f.Fill?.PeakGapPx < f.CapWidthPx) return null;
        return new(f.ClosestPx / f.CapWidthPx, f.Position == "short");
    }

    // Keep the time estimate in milliseconds through confirmation. Each
    // shot supplies its own scale and velocity, including after a zoom.
    internal static FillAdjustment Calculate(double widths, double bar, double? speed, bool late)
    {
        double gap = widths * bar;
        double? travel = speed is > 0 && double.IsFinite(speed.Value) && double.IsFinite(gap / speed.Value)
            ? gap / speed.Value : null;
        // Only when neither phase has a usable speed, scale the ordinary
        // repeated-grade adjustment by distance. Reduce pixel noise close
        // to the top and keep increasing linearly beyond one channel width.
        double magnitude = travel ?? ShotFeedbackAnalysis.RepeatedMissMs * widths * Math.Min(1, widths);
        return new(gap, travel, late ? -magnitude : magnitude);
    }

    internal static FillAdjustment? Measure(string timing, NbaMeterFinish? finish, out bool resolved)
    {
        resolved = false;
        if (finish is null) return null;
        var error = Error(timing, finish) ?? StripError(timing, finish);
        var size = error is > 0 ? new MissSize(error.Value, true) : RibbonMiss(timing, finish);
        if (size is not { Widths: > 0 } reading || !double.IsFinite(reading.Widths) ||
            !double.IsFinite(finish.CapWidthPx)) return null;
        resolved = reading.Resolved;
        return Calculate(reading.Widths, finish.CapWidthPx,
            finish.FillSpeedPxPerMs ?? finish.ApproachSpeedPxPerMs, timing is "late" or "slightlyLate");
    }

    internal const double Quantum = .125;
    internal static double RoundedMagnitude(double ms) => Math.Max(Quantum, Math.Round(ms / Quantum) * Quantum);

    // Prefer timed travel over a width-only estimate, in either order.
    internal static FillAdjustment? Combine(FillAdjustment? previous, FillAdjustment? current)
    {
        if (previous is not { } a) return current;
        if (current is not { } b) return previous;
        if (a.TravelMs.HasValue != b.TravelMs.HasValue) return a.TravelMs.HasValue ? a : b;
        return Math.Abs(a.CalculatedDeltaMs) < Math.Abs(b.CalculatedDeltaMs) ? a : b;
    }

    private static int FullDirection(string timing) => timing switch { "early" => 1, "late" => -1, _ => 0 };

    internal AdaptiveTimingStep Refine(AdaptiveTimingStep step, string timing, bool clamped, int confirmations,
        NbaMeterFinish? finish = null)
    {
        Calculation = null;
        double current = step.PreviousCorrectionMs;
        if (clamped || timing == "excellent")
        {
            Restart();
            if (!clamped) ExpectedCorrection = current;
            return step;
        }
        int full = FullDirection(timing);
        bool earlier = timing is "late" or "slightlyLate";
        // Conflicting grades narrow the step without overriding the selected count.
        bool disputed = _pending is "early" or "slightlyEarly" or "late" or "slightlyLate" &&
            (_pending is "late" or "slightlyLate") != earlier;
        if (disputed || (earlier ? _early : _late) == current)
            _mixed = true;
        FullMissRun = ShotFeedbackAnalysis.NextStreak(FullMissRun, full);
        if (confirmations == 1)
        {
            _pendingError = null;
            _pendingResolved = false;
        }

        Calculation = Measure(timing, finish, out bool resolved);
        var combined = Combine(_pendingError, Calculation);
        double? measured = combined is { } calculation ? Math.Abs(calculation.CalculatedDeltaMs) : null;
        ExpectedCorrection = step.NextCorrectionMs;
        if (step.DeltaMs == 0)
        {
            _pending = timing;
            _pendingError = combined;
            _pendingResolved |= resolved;
            return step;
        }

        // Retain the streak, but start the next measurement at the new timing.
        bool slight = timing is "slightlyEarly" or "slightlyLate" || _pending is "slightlyEarly" or "slightlyLate";
        bool confirmed = resolved || _pendingResolved;
        _pending = null;
        _pendingError = null;
        _pendingResolved = false;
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
        const double quantum = Quantum;
        bool reversal = _lastAdjustment == -direction;
        if (_mixed || reversal) _fineStep = _fineStep == 0 ? .5 : Math.Max(quantum, _fineStep / 2);
        else if (!minimalGreen || !opposite.HasValue) _fineStep = 0;
        _lastAdjustment = direction;
        double magnitude;
        if (confirmed && combined?.TravelMs is { } estimate)
            magnitude = estimate;
        else if (minimalGreen)
        {
            magnitude = _fineStep > 0 ? _fineStep : slight || opposite.HasValue ? 1 :
                Math.Abs(FullMissRun) switch { <= 2 => 1, 3 => 2, _ => 4 };
            if (_fineStep == 0 && !opposite.HasValue && confirmed && Calculation.HasValue && measured is { } delta)
                magnitude = delta;
            if (measured is { } limit) magnitude = Math.Min(magnitude, limit);
        }
        else
        {
            magnitude = (confirmed ? measured : null) ?? (finish is { Position: "unresolved", CapWidthPx: > 0 } f && f.StoppedPx < f.CapWidthPx * .85
                ? 2 : Math.Abs(step.DeltaMs));
            if (!measured.HasValue && slight) magnitude = Math.Min(2, magnitude);
            if (_fineStep > 0) magnitude = Math.Min(_fineStep, magnitude);
        }
        if (_mixed || slight) StopAcceleration();
        _mixed = false;
        // Round only at the controller's existing calibration resolution.
        if (measured.HasValue) magnitude = RoundedMagnitude(magnitude);
        if (opposite is { } bound)
        {
            double gap = Math.Abs(bound - current);
            double half = Math.Min(gap, Math.Max(quantum, Math.Round(gap / (2 * quantum)) * quantum));
            magnitude = Math.Min(half, magnitude);
        }
        double next = current + direction * magnitude;
        ExpectedCorrection = next;
        if (next == step.NextCorrectionMs) return step;
        return new(current, next, next - current,
            $"{(coverage ? "Coverage" : "Distance")} feedback moved the correction from {current:+0.###;-0.###;0} to {next:+0.###;-0.###;0} ms.");
    }
}
