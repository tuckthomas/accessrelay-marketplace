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
    internal const double ShortExcellentMaxStepMs = 4.0;
    // Consecutive corrections in one direction, total Excellents, and consecutive Excellents.
    private int _sameDirection, _excellent, _excellentRun;
    private int _shortExcellentCount;
    private double? _shortExcellentMinMs;
    private void ClearShortExcellents() { _shortExcellentCount = 0; _shortExcellentMinMs = null; }
    internal void StopAcceleration()
    {
        FullMissRun = 0;
    }

    // Switching layouts or a rejected host update breaks a run of misses.
    internal void Restart()
    {
        _excellent = _excellentRun = 0;
        ClearShortExcellents();
        ClearMisses();
    }

    private void ClearMisses(bool keepBounds = false)
    {
        if (!keepBounds) _early = _late = null;
        ExpectedCorrection = null;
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

    // Largest correction one press may make. A longer gap than this is a
    // different meter or a misread, not one shot's timing.
    private const double MaximumReviewMs = 100;

    internal static string FinishIssue(string timing, NbaMeterFinish? finish) => finish switch
    {
        null => "No stable meter finish was captured.",
        { InferredCap: true } => "The top of the meter was hidden.",
        { Conflicting: true } => "The meter and fill measurements disagree.",
        { Samples: < 6 } f => $"Only {f.Samples} of 6 required meter samples were captured.",
        { CapWidthPx: < 5 } => "The meter was too narrow to measure.",
        { VerifiedTop: true } => "The fill settled at the top.",
        { MeasuredPosition: "short" } when timing is "late" or "slightlyLate" =>
            "The fill stopped short despite the Late grade.",
        { MeasuredPosition: "reversed" } when timing is "early" or "slightlyEarly" =>
            "The fill reversed despite the Early grade.",
        { Fill: { VisibleSamples: 0, MaskedSamples: > 0 } } => "The tempo marker hid the fill.",
        _ when timing is "late" or "slightlyLate" => "The meter did not show a clear reversal at the top.",
        { Fill: { SettledGapPx: null } } => "The fill did not settle long enough to measure.",
        _ => "The meter did not show a clear stopping point."
    };

    internal static (double DeltaMs, string Description)? MeasureReview(string timing, NbaMeterFinish? finish, out string reason)
    {
        reason = FinishIssue(timing, finish) + " Timing held.";
        if (finish is not { Conflicting: false, CapWidthPx: >= 5, Samples: >= 6, ClosestPx: >= 0 } f ||
            f.StoppedPx < f.ClosestPx || !double.IsFinite(f.StoppedPx + f.CapWidthPx)) return null;
        // Without a colored cap, only use a fixed shell and two independent
        // measurements of the same peak on the same frame. A gray outline
        // or a hidden peak alone can never qualify for a manual correction.
        if (f.InferredCap && !(timing is "late" or "slightlyLate" && f is
            { Position: "unresolved", StrokeShell: not null, DiscontinuousRise: false, ClosestFromAnchorMs: { } at,
              Fill: { Reliable: true, Position: "reversed", VisibleSamples: >= 6, PeakFromAnchorMs: { } peakAt,
                  PeakGapPx: not null, SettledGapPx: not null, RetreatPx: not null } } &&
            Math.Abs(peakAt - at) < .001)) return null;
        if (f.VerifiedTop)
        {
            reason = "The fill settled at the top. Nothing to change.";
            return null;
        }

        double rim = .06 * f.CapWidthPx, retreat = f.StoppedPx - f.ClosestPx, settled = Math.Max(2.5, .14 * f.CapWidthPx);
        bool reversal = f.CapRetreat || f.Turn is { Reliable: true } || f.FillRetreatPx >= settled ||
            f.Fill is { Reliable: true, Position: "reversed" };
        bool isShort = !reversal && f.ClosestPx > rim && retreat <= settled && f.Position is "short" or "unresolved";
        bool past = f.Position == "reversed" && f.ClosestPx <= settled && retreat > settled;
        double gap = isShort ? f.ClosestPx : retreat;

        // A one-frame peak can be resolved by the strip before the cap has
        // enough split rows. Require agreement at both ends of the return.
        if (f.Position == "unresolved" && f.Fill is { Reliable: true, Position: "reversed",
            PeakGapPx: { } peak, SettledGapPx: { } stop, RetreatPx: { } drop })
        {
            double tolerance = NbaMeterFinish.EdgeTolerance(f.CapWidthPx);
            if (!double.IsFinite(peak + stop + drop) || peak < 0 || stop < peak ||
                Math.Abs(f.ClosestPx - peak) > tolerance || Math.Abs(f.StoppedPx - stop) > tolerance)
            {
                reason = "The two meter readings disagree on the reversal. Timing held.";
                return null;
            }
            gap = Math.Min(retreat, drop);
            past = f.ClosestPx <= settled && gap > settled;
        }

        // A passing marker can leave the peak unresolved even with a stable tail.
        // Only a manual review with an Early grade can use that tail for direction.
        // Both readers already require multiple settled frames. Reject contradictory
        // turns and take the smaller gap to avoid amplifying alignment error.
        if (!isShort && !past && !reversal && timing is ("early" or "slightlyEarly") &&
            f.Position == "unresolved" && !f.DiscontinuousRise &&
            f.Fill is { VisibleSamples: >= 6, SettledGapPx: { } end, Position: "short" or "unresolved" } &&
            Math.Abs(f.StoppedPx - end) <= NbaMeterFinish.EdgeTolerance(f.CapWidthPx) &&
            Math.Min(f.StoppedPx, end) > settled)
        {
            gap = Math.Min(f.StoppedPx, end);
            isShort = true;
        }
        if (!isShort && !past) return null;
        if (isShort ? timing is "late" or "slightlyLate" : timing is "early" or "slightlyEarly")
        {
            reason = "The measured finish and the game’s grade disagree. Timing held.";
            return null;
        }
        double? riseSpeed = f.FillSpeedPxPerMs ?? f.ApproachSpeedPxPerMs;
        double? retSpeed = f.RetractionSpeedPxPerMs;
        bool useRetraction = !isShort && retSpeed is > 0 && (riseSpeed is not > 0 || retSpeed.Value >= 0.6 * riseSpeed.Value);
        double? speed = f.DiscontinuousRise ? null : useRetraction ? retSpeed : riseSpeed;
        var reading = Calculate(gap / f.CapWidthPx, f.CapWidthPx, speed, !isShort, null);
        double delta = RoundedMagnitude(Math.Min(MaximumReviewMs, Math.Abs(reading.CalculatedDeltaMs)));
        reason = "";
        return isShort ? (delta, $"stopped {gap:0.#} px short") : (-delta, $"went past the top and dropped {gap:0.#} px");
    }

    internal void SkipMiss()
    {
        _pending = null;
        _pendingEvidence = Observations = default;
        Calculation = null;
        ConfirmedMagnitudeMs = null;
        BracketDecision = null;
        _sameDirection = FullMissRun = 0;
        ClearShortExcellents();
    }

    private static int FullDirection(string timing) => timing switch { "early" => 1, "late" => -1, _ => 0 };

    internal AdaptiveTimingStep Refine(AdaptiveTimingStep step, string timing, bool clamped, int streak,
        int required, NbaMeterFinish? finish = null, NbaReleaseEstimate? response = null, int sessionMissStreak = 0, double shiftMs = 0,
        bool uncontested = true, bool allowApexTrim = false)
    {
        Calculation = null;
        ConfirmedMagnitudeMs = null;
        BracketDecision = null;
        double current = step.PreviousCorrectionMs;
        if (clamped)
        {
            _excellentRun = 0;
            ClearShortExcellents();
            ClearMisses();
            return step;
        }
        if (timing == "excellent")
        {
            double? knownLate = _late;
            _excellentRun++;
            // A single Excellent ends a miss run without discarding an active
            // oscillation bracket. Two consecutive Excellents prove this baseline
            // and retire stale search bounds so later drift is not trapped.
            ClearMisses(keepBounds: _excellentRun < 2);
            ExpectedCorrection = current;
            _excellent++;
            bool eligibleShort = allowApexTrim && !minimalGreen && uncontested &&
                finish is { InferredCap: false, Conflicting: false, DiscontinuousRise: false, CapRetreat: false, Samples: >= 6, CapWidthPx: >= 5, ClosestPx: >= 0 } f &&
                f.Position == "short" && f.MeasuredPosition == "short" && f.Turn is not { Reliable: true } &&
                !f.VerifiedTop && !f.SettledNearRim &&
                response is not { WithinUncertainty: true } &&
                double.IsFinite(f.ClosestPx + f.StoppedPx + f.CapWidthPx) && f.StoppedPx >= f.ClosestPx &&
                f.StoppedPx - f.ClosestPx <= Math.Max(2.5, 0.14 * f.CapWidthPx) &&
                f.ClosestPx >= Math.Max(3.5, 0.20 * f.CapWidthPx);
            if (!eligibleShort || finish is not { } sf)
            {
                ClearShortExcellents();
                return step;
            }
            double targetGapPx = Math.Max(0.75, 0.05 * sf.CapWidthPx);
            double excessPx = sf.ClosestPx - targetGapPx;
            double? speed = sf.FillSpeedPxPerMs ?? sf.ApproachSpeedPxPerMs;
            bool hasSpeed = speed is > 0 && double.IsFinite(speed.Value) && double.IsFinite(excessPx / speed.Value);
            double rawMs = hasSpeed
                ? (excessPx / speed!.Value) * (response?.TravelGain ?? 1.0)
                : (excessPx / sf.CapWidthPx) * (response?.MsPerWidth ?? FallbackMsPerWidth);
            if (!double.IsFinite(rawMs) || rawMs < Quantum)
            {
                ClearShortExcellents();
                return step;
            }
            _shortExcellentCount++;
            _shortExcellentMinMs = _shortExcellentMinMs is { } prev ? Math.Min(prev, rawMs) : rawMs;
            if (_shortExcellentCount < 2)
                return step;
            double minExcess = _shortExcellentMinMs.Value;
            double nudge = RoundedMagnitude(Math.Min(ShortExcellentMaxStepMs, minExcess * 0.35));
            if (knownLate is { } lateBound)
            {
                double room = lateBound - current;
                if (room <= 2.0)
                {
                    ClearShortExcellents();
                    return step;
                }
                double halfRoom = Math.Floor((room * 0.5) / Quantum) * Quantum;
                if (halfRoom < Quantum)
                {
                    ClearShortExcellents();
                    return step;
                }
                nudge = Math.Min(nudge, halfRoom);
            }
            double nextTrim = current + nudge;
            ClearShortExcellents();
            Method = "apexTrim";
            ConfirmedMagnitudeMs = minExcess;
            ExpectedCorrection = nextTrim;
            return new(current, nextTrim, nudge,
                $"Repeated short Excellent finishes ({sf.ClosestPx:0.#} px short): nudged timing {current:+0.###;-0.###;0} → {nextTrim:+0.###;-0.###;0} ms toward the rim.");
        }
        _excellentRun = 0;
        ClearShortExcellents();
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
            if (resolved && shiftMs != 0 && Calculation.Value.TravelMs.HasValue)
            {
                // Positive delta requests a later release. A release already
                // displaced later by jitter needs that shift added back.
                var scaled = Calculation.Value;
                double adjustedDelta = scaled.CalculatedDeltaMs + shiftMs;
                if ((earlier ? -1 : 1) * adjustedDelta <= 0) adjustedDelta = 0;
                Calculation = scaled with
                {
                    CalculatedDeltaMs = adjustedDelta,
                    WidthMagnitudeMs = Math.Max(0, scaled.WidthMagnitudeMs + (earlier ? -shiftMs : shiftMs))
                };
            }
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
        // A single travel estimate cannot disprove an opposing grade.
        // Retire the bound only after independent misses keep pointing
        // through a bracket too small to divide at controller resolution.
        if (opposite is { } edge && Math.Abs(edge - current) <= Quantum && !minimalGreen)
        {
            if (Math.Abs(FullMissRun) < 2)
            {
                ExpectedCorrection = current;
                BracketDecision = "resolutionLimit";
                return new(current, current, 0, "Timing held between opposite grades at controller resolution.");
            }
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
        _sameDirection = _lastAdjustment == direction ? _sameDirection + 1 : 1;
        _lastAdjustment = direction;
        // Nothing has worked here yet, so repeated full misses in one direction
        // mean the base timing is far off. Delay differs by up to 120 ms
        // between game modes, too far for steps of half a frame.
        double magnitude;
        if (response?.RecoveryMs is { } target && direction * (target - current) > 0 &&
            (!opposite.HasValue || direction * (opposite.Value - target) >= 0) &&
            (!measured.HasValue || measured.Value >= Math.Abs(target - current) * 0.75))
        {
            // A confirmed miss after leaving a successful setting can return
            // directly to that setting. Never jump across an opposing grade.
            Method = "recovery";
            magnitude = Math.Abs(target - current);
            ConfirmedMagnitudeMs = magnitude;
        }
        else if (measured is { } estimate)
            magnitude = estimate;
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
        // Round only at the controller's existing calibration resolution.
        if (Method != "recovery" && measured.HasValue) magnitude = RoundedMagnitude(magnitude);
        // If 3+ consecutive misses in the same direction still show a large shortfall (>= 8 ms)
        // after the bracket has already narrowed to <= 2 ms, the old opposite grade is stale.
        if (!minimalGreen && _sameDirection >= 3 && opposite is { } staleBound &&
            Math.Abs(staleBound - current) <= 2.0 && magnitude >= 8.0)
        {
            if (direction > 0) _late = null;
            else _early = null;
            opposite = null;
            _fineStep = 0;
        }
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
        const double baseMaxStep = 2 * ShotFeedbackAnalysis.RepeatedMissMs;
        bool hasMeasuredTravel = Method is "travel" or "learnedTravel";
        bool hasMeasuredScale = hasMeasuredTravel || Method == "learned";
        bool largeCrossGroupTravel = hasMeasuredTravel && !earlier && magnitude >= 4 * ShotFeedbackAnalysis.RepeatedMissMs;
        int effectiveSameDir = largeCrossGroupTravel && sessionMissStreak >= 3 ? Math.Max(_sameDirection, sessionMissStreak) : _sameDirection;
        bool unproven = _excellent < 2 && response?.IsProvenNear(current) != true;
        bool canScaleMeasured = !minimalGreen && !slight && !_mixed && uncontested && !opposite.HasValue;
        bool searching = !minimalGreen && !slight && !_mixed && !opposite.HasValue
            && ((unproven && effectiveSameDir > 1)
                || (!unproven && _sameDirection >= 4 && hasMeasuredTravel));
        double maxStep = baseMaxStep;
        _mixed = false;
        if (canScaleMeasured && unproven && (hasMeasuredScale || Method == "recovery"))
        {
            if (effectiveSameDir == 1)
            {
                bool priorSuccessNear = _excellent >= 1 || response?.HasNearbyCurrentEpochSuccess == true;
                double damping = Method == "recovery" ? 1.0 : earlier ? (priorSuccessNear ? 0.50 : 0.60) : 0.75;
                double firstCap = Method == "recovery" ? 32 : earlier && priorSuccessNear ? 2 * baseMaxStep : hasMeasuredTravel ? (earlier ? 48 : 40) : (earlier ? 32 : 24);
                if (magnitude > baseMaxStep && damping < 1.0)
                    magnitude = Math.Max(baseMaxStep, RoundedMagnitude(magnitude * damping));
                maxStep = firstCap;
            }
            else
            {
                if (earlier) magnitude = Math.Max(magnitude, baseMaxStep * (effectiveSameDir == 2 ? 1 : 2));
                maxStep = hasMeasuredTravel ? baseMaxStep * 6 : 32;
            }
        }
        else if (!minimalGreen && !slight && !_mixed && !opposite.HasValue && unproven &&
            effectiveSameDir >= 2 && hasMeasuredTravel && magnitude >= 24)
        {
            magnitude = Math.Max(baseMaxStep, RoundedMagnitude(magnitude * 0.50));
            maxStep = 32;
        }
        else if (searching)
        {
            double limit = baseMaxStep * (effectiveSameDir == 2 ? 2 : 4);
            if (earlier || Method is "grade" or "proportional") magnitude = Math.Max(magnitude, limit / 2);
            maxStep = !earlier && hasMeasuredTravel && effectiveSameDir >= 3 ? baseMaxStep * 6 : limit;
        }
        else if (opposite.HasValue && !minimalGreen && !slight && uncontested && hasMeasuredTravel)
        {
            maxStep = 24;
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
