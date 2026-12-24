namespace AccessRelayStudio.Packs.Nba2K27;

// One track per HUD layout for the current assistance session. The host still
// validates every change and is the only owner of the active correction.
internal sealed class NbaLiveTiming(bool coverage, bool minimalGreen = false)
{
    private readonly record struct MissSize(double Widths, bool Resolved);
    internal readonly record struct FillAdjustment(double GapPx, double? TravelMs, double CalculatedDeltaMs,
        double WidthMagnitudeMs, string? SpeedSource, double BarPx = 0,
        bool LearnedTravel = false, bool LearnedWidth = false);

    // Pool estimates in milliseconds, never one shot's pixels with another shot's speed.
    // Two grades can establish direction without establishing a measured magnitude.
    internal readonly record struct Evidence(int Gaps, int Timed, bool Resolved, bool ResolvedTravel,
        double? SmallestTravelMs, double? SmallestWidthMs, bool LearnedTravel = false, bool LearnedWidth = false)
    {
        internal Evidence Add(FillAdjustment? reading, bool resolved)
        {
            if (reading is not { } value) return this;
            // Keep raw travel in the shot log and compare the calibrated
            // estimates, each with its own speed, uncertainty and response.
            double? travel = value.TravelMs.HasValue ? Math.Abs(value.CalculatedDeltaMs) : null;
            return new(Gaps + 1, Timed + (travel.HasValue ? 1 : 0), Resolved || resolved,
                ResolvedTravel || resolved && travel.HasValue,
                travel.HasValue ? Math.Min(SmallestTravelMs ?? travel.Value, travel.Value) : SmallestTravelMs,
                Math.Min(SmallestWidthMs ?? value.WidthMagnitudeMs, value.WidthMagnitudeMs),
                travel.HasValue && (!SmallestTravelMs.HasValue || travel < SmallestTravelMs)
                    ? value.LearnedTravel : LearnedTravel,
                !SmallestWidthMs.HasValue || value.WidthMagnitudeMs < SmallestWidthMs
                    ? value.LearnedWidth : LearnedWidth);
        }

        internal (double? Magnitude, string Method) Select(int needed)
        {
            if (!Resolved || Gaps < needed) return (null, "grade");
            if (ResolvedTravel && Timed >= needed) return (SmallestTravelMs, LearnedTravel ? "learnedTravel" : "travel");
            // A second gap without a matching velocity supports distance only.
            return (SmallestWidthMs, LearnedWidth ? "learned" : "proportional");
        }
    }
    internal FillAdjustment? Calculation { get; private set; }
    internal Evidence Observations { get; private set; }
    internal string? Method { get; private set; }
    internal NbaReleaseResponse Response { get; } = new();
    internal double? ConfirmedMagnitudeMs { get; private set; }
    internal string? BracketDecision { get; private set; }
    private double? _early, _late;
    private string? _pending;
    private Evidence _pendingEvidence;
    internal double? ExpectedCorrection { get; private set; }
    internal void SetExpectedCorrection(double correction) => ExpectedCorrection = correction;
    // Full misses control the fallback only when a gap cannot be measured.
    private int FullMissRun { get; set; }
    private bool _mixed;
    private int _lastAdjustment;
    private double _fineStep;
    // Consecutive corrections in one direction, and Excellent grades so far.
    private int _sameDirection, _excellent;
    // Where the last move from a short Excellent started and ended, and the
    // timing that then proved Late. Only another layout or session clears them.
    private (double From, double To)? _shortMove;
    private double? _shortLimit;
    internal void StopAcceleration()
    {
        FullMissRun = 0;
    }

    // Switching layouts or a rejected host update breaks a run of misses.
    internal void Restart()
    {
        _shortMove = null;
        _shortLimit = null;
        ClearMisses();
    }

    private void ClearMisses()
    {
        _early = _late = ExpectedCorrection = null;
        _pending = null;
        _pendingEvidence = Observations = default;
        Method = null;
        ConfirmedMagnitudeMs = null;
        BracketDecision = null;
        Calculation = null;
        StopAcceleration();
        _lastAdjustment = 0;
        _sameDirection = 0;
        _fineStep = 0;
        _mixed = false;
    }

    // Normalize by meter width. A given pixel count does not represent a
    // fixed number of milliseconds across cameras, motion or shot types.
    private static double? Error(string timing, NbaMeterFinish? finish)
    {
        if (finish is not { CapWidthPx: >= 5, Samples: >= 6, ClosestPx: >= 0 } f ||
            f.StoppedPx < f.ClosestPx ||
            !double.IsFinite(f.StoppedPx + f.ClosestPx + f.CapWidthPx)) return null;
        double? endpoint = f.InferredCap ? null : (f.Position, timing) switch
        {
            ("short", "early" or "slightlyEarly") => Math.Min(f.ClosestPx, f.StoppedPx) / f.CapWidthPx,
            ("reversed", "late" or "slightlyLate") => (f.StoppedPx - f.ClosestPx) / f.CapWidthPx,
            _ => null
        };
        if (StripError(timing, f) is { } strip)
            return endpoint is { } ratio ? Math.Min(ratio, strip) : strip;
        if (endpoint is not null || (!f.InferredCap && f.Position != "unresolved") ||
            f.Fill is not { VisibleSamples: >= 6, PeakGapPx: { } peak, SettledGapPx: { } end } ||
            !double.IsFinite(peak + end) || peak < 0 || end < peak) return endpoint;

        // A moving marker can obscure the exact endpoint. Only use the smaller
        // error when the connected strip and the cap agree at peak and at rest.
        double tolerance = Math.Max(1.5, .09 * f.CapWidthPx);
        if (Math.Abs(f.ClosestPx - peak) > tolerance || Math.Abs(f.StoppedPx - end) > tolerance) return null;
        if (f.InferredCap && f.LastWhiteLinePx is { } line && Math.Abs(line - end) <= tolerance) return null;
        if (timing is "early" or "slightlyEarly")
        {
            if (f.InferredCap && (f.CapRetreat || f.Turn is { Reliable: true } || f.Position == "reversed")) return null;
            double gap = Math.Min(peak, f.ClosestPx);
            return gap > tolerance ? gap / f.CapWidthPx : null;
        }
        double retreat = Math.Min(end - peak, f.StoppedPx - f.ClosestPx);
        return Math.Max(peak, f.ClosestPx) <= tolerance && retreat > tolerance ? retreat / f.CapWidthPx : null;
    }

    // An independently resolved strip also works when the cap is hidden.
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

    internal const double FallbackMsPerWidth = 24;

    private static FillAdjustment Calculate(double widths, double bar, double? speed, bool late, string? source)
    {
        double gap = widths * bar;
        double? travel = speed is > 0 && double.IsFinite(speed.Value) && double.IsFinite(gap / speed.Value)
            ? gap / speed.Value : null;
        double scaled = FallbackMsPerWidth * widths;
        double magnitude = travel ?? scaled;
        return new(gap, travel, late ? -magnitude : magnitude, scaled, travel.HasValue ? source : null, bar);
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
        bool late = timing is "late" or "slightlyLate";
        // Retraction speed is rarely captured in 60 Hz live video because the
        // bounce settles in a frame or two, and rare 2-frame readings can be
        // abnormally slow (< 60% of rise speed). Guard and fall back to rise speed.
        double? riseSpeed = finish.FillSpeedPxPerMs ?? finish.ApproachSpeedPxPerMs;
        double? retSpeed = finish.RetractionSpeedPxPerMs;
        bool useRetraction = late && retSpeed is > 0 && (riseSpeed is not > 0 || retSpeed.Value >= 0.6 * riseSpeed.Value);
        double? speed = useRetraction ? retSpeed : riseSpeed;
        string source = useRetraction ? "retraction"
            : finish.FillSpeedPxPerMs.HasValue ? "endpoint" : "approach";
        return Calculate(reading.Widths, finish.CapWidthPx, finish.DiscontinuousRise ? null : speed, late, source);
    }

    internal const double Quantum = .125;
    internal static double RoundedMagnitude(double ms) => Math.Max(Quantum, Math.Round(ms / Quantum) * Quantum);

    // A wide green window grades a release Excellent several frames before the
    // top. Under pressure the window shrinks and that same timing misses. One
    // frame of fill is about .4 of the bar's width. Require a clean, settled
    // reading beyond that, since the grade itself reports nothing wrong.
    private const double ShortExcellentWidths = .4;
    internal static FillAdjustment? ShortExcellent(NbaMeterFinish? finish)
    {
        if (finish is not { InferredCap: false, Position: "short", Conflicting: false, CapRetreat: false,
                DiscontinuousRise: false, CapWidthPx: >= 5, Samples: >= 6 } f || f.Turn is { Reliable: true } ||
            f.ClosestPx < ShortExcellentWidths * f.CapWidthPx || f.StoppedPx < f.ClosestPx ||
            f.StoppedPx - f.ClosestPx > .25 * f.CapWidthPx || !double.IsFinite(f.StoppedPx) ||
            f.Fill?.PeakGapPx is { } peak && Math.Abs(peak - f.ClosestPx) > Math.Max(2.5, .14 * f.CapWidthPx)) return null;
        if ((f.FillSpeedPxPerMs ?? f.ApproachSpeedPxPerMs) is not (> 0 and var speed)) return null;
        return Calculate(f.ClosestPx / f.CapWidthPx, f.CapWidthPx, speed, false,
            f.FillSpeedPxPerMs.HasValue ? "endpoint" : "approach");
    }

    // Largest correction one press may make. A longer gap than this is a
    // different meter or a misread, not one shot's timing.
    private const double MaximumReviewMs = 100;

    internal static (double DeltaMs, string Description)? MeasureReview(string timing, NbaMeterFinish? finish, out string reason)
    {
        reason = "The meter could not be measured clearly. Timing held.";
        if (finish is not { InferredCap: false, Conflicting: false, CapWidthPx: >= 5, Samples: >= 6, ClosestPx: >= 0 } f ||
            f.StoppedPx < f.ClosestPx || !double.IsFinite(f.StoppedPx + f.CapWidthPx)) return null;
        // The meter's outer edge is within about a pixel of the top.
        double rim = .06 * f.CapWidthPx, retreat = f.StoppedPx - f.ClosestPx, settled = Math.Max(2.5, .14 * f.CapWidthPx);
        bool isShort = f.ClosestPx > rim && retreat <= settled && f.Position is "short" or "unresolved" && !f.CapRetreat && f.Turn is not { Reliable: true };
        bool past = f.Position == "reversed" && f.ClosestPx <= settled && retreat > settled;
        if (!isShort && !past)
        {
            if (f.Position == "top" || f.ClosestPx <= rim) reason = "The fill reached the top. Nothing to change.";
            return null;
        }
        if (isShort ? timing is "late" or "slightlyLate" : timing is "early" or "slightlyEarly")
        {
            reason = "The measured finish and the game’s grade disagree. Timing held.";
            return null;
        }
        double gap = isShort ? f.ClosestPx : retreat;
        double? riseSpeed = f.FillSpeedPxPerMs ?? f.ApproachSpeedPxPerMs;
        double? retSpeed = f.RetractionSpeedPxPerMs;
        bool useRetraction = !isShort && retSpeed is > 0 && (riseSpeed is not > 0 || retSpeed.Value >= 0.6 * riseSpeed.Value);
        double? speed = f.DiscontinuousRise ? null : useRetraction ? retSpeed : riseSpeed;
        var reading = Calculate(gap / f.CapWidthPx, f.CapWidthPx, speed, !isShort, null);
        double delta = RoundedMagnitude(Math.Min(MaximumReviewMs, Math.Abs(reading.CalculatedDeltaMs)));
        reason = "";
        return isShort ? (delta, $"stopped {gap:0.#} px short") : (-delta, $"went past the top and dropped {gap:0.#} px");
    }

    private AdaptiveTimingStep RefineExcellent(AdaptiveTimingStep step, NbaMeterFinish? finish)
    {
        double current = step.PreviousCorrectionMs;
        ClearMisses();
        ExpectedCorrection = current;
        if (ShortExcellent(finish) is not { } reading)
        {
            _excellent++;
            _shortMove = null;
            return step;
        }
        Calculation = reading;
        double next = current + Math.Min(2 * ShotFeedbackAnalysis.RepeatedMissMs, RoundedMagnitude(reading.CalculatedDeltaMs));
        if (_shortLimit is { } limit && next >= limit)
        {
            Method = "shortExcellentLimit";
            return step with { Reason = $"Excellent, but {reading.GapPx:0.#} px short of the top. " +
                "Timing held, because the next step was already Late." };
        }
        _shortMove = (current, next);
        ConfirmedMagnitudeMs = Math.Abs(reading.CalculatedDeltaMs);
        Method = "shortExcellent";
        ExpectedCorrection = next;
        return new(current, next, next - current, $"Excellent, but the fill stopped {reading.GapPx:0.#} px short of the top. " +
            $"Timing {current:+0.###;-0.###;0} → {next:+0.###;-0.###;0} ms.");
    }

    private static int FullDirection(string timing) => timing switch { "early" => 1, "late" => -1, _ => 0 };

    internal AdaptiveTimingStep Refine(AdaptiveTimingStep step, string timing, bool clamped, int streak,
        int required, NbaMeterFinish? finish = null, NbaReleaseEstimate? response = null, int sessionMissStreak = 0)
    {
        Calculation = null;
        ConfirmedMagnitudeMs = null;
        BracketDecision = null;
        double current = step.PreviousCorrectionMs;
        if (clamped)
        {
            ClearMisses();
            return step;
        }
        if (timing == "excellent") return RefineExcellent(step, finish);
        int full = FullDirection(timing);
        bool earlier = timing is "late" or "slightlyLate";
        // Conflicting grades invalidate the interval on measured shots.
        bool disputed = _pending is "early" or "slightlyEarly" or "late" or "slightlyLate" &&
            (_pending is "late" or "slightlyLate") != earlier;
        bool contradictory = disputed || (earlier ? _early : _late) == current;
        if (!minimalGreen && response is not null && contradictory)
        {
            // Opposite grades at the same release disprove this interval.
            // Keep the configured grade count and start fresh evidence in
            // the new direction, without also shrinking the next step.
            _early = _late = null;
            _lastAdjustment = 0;
            _fineStep = 0;
            _mixed = false;
            BracketDecision = "contradictoryGrades";
        }
        else if (contradictory)
            _mixed = true;
        FullMissRun = ShotFeedbackAnalysis.NextStreak(FullMissRun, full);
        if (streak == 1) _pendingEvidence = default;
        Calculation = Measure(timing, finish, out bool resolved);
        if (response is not null && Calculation is { } raw)
        {
            Calculation = response.Scale(raw);
            resolved &= response.ReliableFinish;
        }
        Observations = _pendingEvidence.Add(Calculation, resolved);
        ExpectedCorrection = step.NextCorrectionMs;
        if (step.DeltaMs == 0)
        {
            _pending = timing;
            _pendingEvidence = Observations;
            Method = "pending";
            return step;
        }

        if (step.DeltaMs < 0 && _shortMove is { } move && move.To == current)
        {
            // The move toward the top went too far. Go back to the Excellent
            // it came from, and do not try this timing again.
            ClearMisses();
            _shortMove = null;
            _shortLimit = current;
            ExpectedCorrection = move.From;
            Method = "recovery";
            return new(current, move.From, move.From - current,
                $"Returning to the last Excellent timing, {move.From:+0.###;-0.###;0} ms.");
        }
        // Retain the streak, but start the next measurement at the new timing.
        bool slight = timing is "slightlyEarly" or "slightlyLate" || _pending is "slightlyEarly" or "slightlyLate";
        // At one, or after a prior adjustment, use only this stroke's frame
        // evidence. Never reuse a measurement from a different correction.
        var (measured, method) = Observations.Select(required > 1 && streak == required ? 2 : 1);
        ConfirmedMagnitudeMs = measured;
        Method = method;
        _pending = null;
        _pendingEvidence = default;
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
        if (!minimalGreen && opposite is { } boundary && measured is { } estimateMs &&
            response is { ReliableFinish: true } &&
            (method is "learned" or "learnedTravel" ||
                (method == "travel" && Math.Abs(FullMissRun) >= 2)) &&
            (required == 1 || Observations.Gaps >= 2 || streak > required) &&
            estimateMs >= Math.Abs(boundary - current))
        {
            // A corroborated finish puts the target beyond the old opposite
            // grade. Reusing that grade would repeatedly halve a stale interval.
            if (direction > 0) _late = null;
            else _early = null;
            opposite = null;
            BracketDecision = "measuredBeyondBound";
        }
        // A confirmed change of direction halves the previous fine step.
        // Repeated misses in one direction can resume larger corrections.
        const double quantum = Quantum;
        bool reversal = _lastAdjustment == -direction;
        if (_mixed || reversal) _fineStep = _fineStep == 0 ? .5 : Math.Max(quantum, _fineStep / 2);
        else if (!minimalGreen || !opposite.HasValue) _fineStep = 0;
        _sameDirection = _lastAdjustment == direction ? _sameDirection + 1 : 1;
        _lastAdjustment = direction;
        // Nothing has worked here yet, so repeated full misses in one direction
        // mean the base timing is far off. Delay differs by up to 120 ms
        // between game modes, too far for steps of half a frame.
        double magnitude;
        if (measured is { } estimate)
            magnitude = estimate;
        else if (response?.RecoveryMs is { } target && direction * (target - current) > 0 &&
            (!opposite.HasValue || direction * (opposite.Value - target) > 0))
        {
            // A confirmed miss after leaving a successful setting can return
            // directly to that setting. Never jump across an opposing grade.
            Method = "recovery";
            magnitude = Math.Abs(target - current);
            ConfirmedMagnitudeMs = magnitude;
        }
        else if (minimalGreen)
        {
            magnitude = _fineStep > 0 ? _fineStep : slight || opposite.HasValue ? 1 :
                Math.Abs(FullMissRun) switch { <= 2 => 1, 3 => 2, _ => 4 };
        }
        else
        {
            magnitude = finish is { Position: "unresolved", CapWidthPx: > 0 } f && f.StoppedPx < f.CapWidthPx * .85
                ? 2 : Math.Abs(step.DeltaMs);
            if (slight) magnitude = Math.Min(2, magnitude);
            if (_fineStep > 0) magnitude = Math.Min(_fineStep, magnitude);
        }
        if (_mixed || slight) StopAcceleration();
        _mixed = false;
        // Round only at the controller's existing calibration resolution.
        if (Method != "recovery" && measured.HasValue) magnitude = RoundedMagnitude(magnitude);
        if (Method != "recovery" && opposite is { } bound)
        {
            double gap = Math.Abs(bound - current);
            double half = Math.Min(gap, Math.Max(quantum, Math.Round(gap / (2 * quantum)) * quantum));
            if (half < magnitude) BracketDecision = "narrowed";
            magnitude = Math.Min(half, magnitude);
        }
        // Limit a single streamed result to about half a 60 Hz frame. While
        // searching, double that for each further miss, up to the time a
        // shortfall measured. A reversal shows only a few milliseconds of its
        // error, and a gap without a speed has no time at all. For those,
        // repeated grades set a minimum step instead.
        bool hasMeasuredTravel = Method is "travel" or "learnedTravel";
        bool largeCrossGroupTravel = hasMeasuredTravel && !earlier && magnitude >= 4 * ShotFeedbackAnalysis.RepeatedMissMs;
        int effectiveSameDir = largeCrossGroupTravel && sessionMissStreak >= 3 ? Math.Max(_sameDirection, sessionMissStreak) : _sameDirection;
        bool unproven = _excellent < 2 && response is { SuccessfulLowMs: null };
        bool searching = !minimalGreen && !slight && !_mixed && !opposite.HasValue
            && ((unproven && effectiveSameDir > 1)
                || (!unproven && _sameDirection >= 4 && hasMeasuredTravel));
        double maxStep = 2 * ShotFeedbackAnalysis.RepeatedMissMs;
        if (searching)
        {
            double limit = maxStep * (effectiveSameDir == 2 ? 2 : 4);
            if (earlier || Method is "grade" or "proportional") magnitude = Math.Max(magnitude, limit / 2);
            maxStep = !earlier && hasMeasuredTravel && effectiveSameDir >= 3 ? maxStep * 6 : limit;
        }
        if (magnitude > maxStep)
        {
            magnitude = maxStep;
            BracketDecision = "stepLimited";
        }
        double next = current + direction * magnitude;
        ExpectedCorrection = next;
        if (next == step.NextCorrectionMs) return step;
        return new(current, next, next - current,
            $"{(coverage ? "Coverage" : "Distance")} feedback moved the correction from {current:+0.###;-0.###;0} to {next:+0.###;-0.###;0} ms.");
    }
}
