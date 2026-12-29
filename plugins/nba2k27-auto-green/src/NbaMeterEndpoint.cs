using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record NbaMeterFinish(long Generation, long Token, long Anchor, long Landmark,
    string Position, double ClosestPx, double StoppedPx, double CapWidthPx, int Samples,
    long EarlyLandmark = 0, bool InferredCap = false, double? FillRetreatPx = null,
    int WhiteLineSamples = 0, double? FirstWhiteLinePx = null, double? LastWhiteLinePx = null,
    double? WhiteLineClosestMs = null, double? ClosestWhiteLinePx = null,
    NbaMeterDetector.Shell? StrokeShell = null,
    int PeakSplitRows = 0, int SettledSolidRows = 0, bool CapRetreat = false, double? ClosestFromAnchorMs = null,
    NbaFillTrajectory? Fill = null, double? FillSpeedPxPerMs = null, double? ApproachSpeedPxPerMs = null,
    double? RetractionSpeedPxPerMs = null, bool DiscontinuousRise = false)
{
    internal int SourceWidth { get; init; }
    internal int SourceHeight { get; init; }
    internal double? AnchorFromHalfMs { get; init; }
    internal NbaFillTurn? Turn { get; init; }
    internal int? CapContactSamples { get; init; }
    internal int? SettledCapContacts { get; init; }
    internal bool Conflicting => !InferredCap && Position != "unresolved" &&
        Fill is { Reliable: true } strip && strip.Position != Position;
    internal string MeasuredPosition => Conflicting ? "unresolved" :
        Fill is { Reliable: true } strip ? strip.Position : InferredCap ? "unresolved" : Position;
    internal static double EdgeTolerance(double width) => Math.Max(1.5, .09 * width);

    // The moving marker can obscure the peak even when both scans see the
    // same resting fill for several frames. This establishes distance only.
    internal double? SettledShortfallPx
    {
        get
        {
            if (InferredCap || Samples < 6 || CapWidthPx < 5 || Position != "unresolved" ||
                DiscontinuousRise || CapRetreat || Turn is { Reliable: true } || CapContactSamples > 0 ||
                Fill is not { VisibleSamples: >= 6, SettledGapPx: { } end, Position: "short" or "unresolved" } ||
                !double.IsFinite(ClosestPx + StoppedPx + end + CapWidthPx) || ClosestPx < 0 || StoppedPx < ClosestPx ||
                Math.Abs(StoppedPx - end) > EdgeTolerance(CapWidthPx)) return null;
            double threshold = Math.Max(2.5, .14 * CapWidthPx);
            double gap = Math.Min(StoppedPx, end);
            return gap > threshold && (FillRetreatPx ?? 0) < threshold ? gap : null;
        }
    }

    // A peak can touch the cap for one frame while the final fill is visibly short.
    // The connected strip measures whole rows, so allow half a row for rounding.
    internal bool VerifiedTop => !InferredCap && Position == "top" && !Conflicting &&
        Samples >= 6 && CapWidthPx >= 5 && StoppedPx >= 0 && StoppedPx <= EdgeTolerance(CapWidthPx) &&
        !CapRetreat && Turn is not { Reliable: true } && SettledCapContacts is (null or >= 3) &&
        (Fill?.SettledGapPx is not { } end || end >= 0 && end <= EdgeTolerance(CapWidthPx) + .5);

    internal bool SettledWithin(double uncertaintyPx) =>
        SettledNearRim && Fill?.SettledGapPx is { } end && Math.Min(StoppedPx, end) <= uncertaintyPx;

    // Judge a settled finish independently of continuity during the rise.
    // The strip measures whole rows while the outer edge is subpixel. They
    // can agree geometrically even when they straddle the top/short cutoff.
    // This is deliberately weaker than VerifiedTop and never creates a backup.
    internal bool SettledNearRim
    {
        get
        {
            if (InferredCap || Samples < 6 || CapWidthPx < 5 || Position == "reversed" ||
                CapRetreat || Turn is { Reliable: true } ||
                Fill is not { VisibleSamples: >= 6, PeakGapPx: { } peak, SettledGapPx: { } end } strip ||
                strip.Position == "reversed" || !double.IsFinite(ClosestPx + StoppedPx + peak + end + CapWidthPx))
                return false;
            double edge = EdgeTolerance(CapWidthPx);
            double retreat = Math.Max(2.5, .14 * CapWidthPx);
            return ClosestPx >= 0 && StoppedPx >= ClosestPx && peak >= 0 && end >= peak &&
                Math.Min(ClosestPx, peak) <= edge + .5 && Math.Abs(ClosestPx - peak) <= edge + .5 &&
                StoppedPx <= 2 * edge && end <= 2 * edge + .5 && Math.Abs(StoppedPx - end) <= edge &&
                StoppedPx - ClosestPx < retreat && end - peak < retreat &&
                (FillRetreatPx ?? 0) < retreat;
        }
    }

    // Far enough from the tip that small shifts of the apparent cap cannot
    // account for the gap. Use the same test for detection and calibration.
    internal static bool Distant(double closest, double stop, double width) =>
        closest >= width && stop >= closest && stop - closest <= .65 * width;
}

internal sealed record NbaBackupReason(string Description, double? UncertaintyMs = null, double? LimitMs = null)
{
    internal static readonly NbaBackupReason CaptureGap = new("Video paused before the live release.");
    internal static readonly NbaBackupReason Unavailable = new("No live forecast was accepted before stroke start.");
}

// Shared by the capture and feedback workers for just the selected shot profile.
// A banner can arrive more than a second after the stick returned to neutral.
internal sealed class NbaMeterEvidence
{
    private volatile NbaMeterFinish? _finish;
    // Feedback can arrive after the next press. Keep the last observation
    // for each reservation and match only the anchor actually used by Studio.
    private sealed record Reservation(long Generation, long Token, long Anchor, NbaBackupReason Reason);
    private readonly Reservation?[] _reservations = new Reservation?[8];
    internal void NoteBackup(VisionSignalContext context, long anchor, NbaBackupReason reason)
        => Volatile.Write(ref _reservations[context.ShotToken % _reservations.Length],
            new(context.SessionGeneration, context.ShotToken, anchor, reason));

    internal NbaBackupReason? BackupReason(VisionActionReceipt receipt)
    {
        if (!receipt.UsedTimingBackup || receipt.UsedCaptureGapTiming) return null;
        if (receipt.ShotToken > 0 && Volatile.Read(ref _reservations[receipt.ShotToken % _reservations.Length]) is { } item &&
            item.Generation == receipt.SessionGeneration && item.Token == receipt.ShotToken && item.Anchor == receipt.AnchorTimestamp)
            return item.Reason;
        return null;
    }
    private volatile Reference? _reference;
    internal NbaShotTiming Timing { get; } = new();
    internal NbaNameTracking Names { get; } = new();
    internal NbaFillPace Pace { get; } = new();
    private sealed record Reference(long Generation, string Key, long PressToAnchor, long LandmarkToAnchor,
        long EarlyToAnchor, double RemainingScale, double StreamDelayMs, double CorrectionMs,
        double AdjustmentMs = 0, int PendingDirection = 0,
        NbaLiveTiming.Evidence PendingMeasurement = default)
    {
        // Feedback-only data, scoped to this verified reference. The capture
        // worker reads only the immutable timing fields on the reference.
        internal NbaReleaseResponse Response { get; } = new();
    }

    // Several forecasts can be sent before the host commits a stroke. Only
    // the forecast selected by the controller describes its unvaried duration.
    private sealed record StrokeForecast(long Generation, long Token, long Target, double Duration);
    private readonly StrokeForecast?[] _forecasts = new StrokeForecast?[32];
    private int _forecastIndex;
    internal void NoteStroke(long generation, long token, long target, double duration)
    {
        Volatile.Write(ref _forecasts[_forecastIndex], new(generation, token, target, duration));
        _forecastIndex = (_forecastIndex + 1) % _forecasts.Length;
    }

    internal double? StrokeFor(VisionActionReceipt receipt)
    {
        for (int i = 0; i < _forecasts.Length; ++i)
            if (Volatile.Read(ref _forecasts[i]) is { } item && item.Generation == receipt.SessionGeneration &&
                item.Token == receipt.ShotToken && item.Target == receipt.ForecastTargetTimestamp)
                return item.Duration;
        return null;
    }

    // Same reference tempo, expressed in full-rim power-curve units per ms.
    internal const double DefaultReferenceRate = 0.0018687675431223922;
    private double _referenceRate;
    private sealed record ForecastRateRecord(long Generation, long Token, double Rate);
    private volatile ForecastRateRecord? _lastForecastRate;
    internal double ReferenceRate => Volatile.Read(ref _referenceRate) is > 0 and var r ? r : DefaultReferenceRate;
    internal void NoteForecastRate(long generation, long token, double rate)
    {
        if (double.IsFinite(rate) && rate is >= 0.0005 and <= 0.01)
            _lastForecastRate = new(generation, token, rate);
    }
    internal double? MatchForecastRate(long generation, long token) =>
        _lastForecastRate is { } f && f.Generation == generation && f.Token == token ? f.Rate : null;
    internal void ObserveReferenceRate(double rate)
    {
        if (!double.IsFinite(rate) || rate is < 0.0005 or > 0.01) return;
        double prev = Volatile.Read(ref _referenceRate);
        Volatile.Write(ref _referenceRate, prev > 0 ? 0.25 * rate + 0.75 * prev : rate);
    }

    internal void Publish(NbaMeterFinish finish) => _finish = finish;
    internal NbaMeterFinish? Match(VisionActionReceipt receipt) =>
        _finish is { } result && result.Generation == receipt.SessionGeneration &&
        result.Token == receipt.ShotToken && result.Anchor == receipt.AnchorTimestamp ? result : null;

    internal void Forget() => _reference = null;
    // A verified reference already includes the correction at the time of
    // capture. Apply only the change accepted by Studio, once, to each anchor.
    internal void CorrectionAccepted(VisionActionReceipt receipt, double correction)
    {
        if (_reference is not { } prior || prior.Generation != receipt.SessionGeneration ||
            prior.Key != receipt.ConfigurationKey || prior.CorrectionMs == correction) return;
        double ticks = Math.Round((correction - prior.CorrectionMs) * Stopwatch.Frequency / 1000d);
        if (!double.IsFinite(ticks) || ticks >= long.MaxValue - prior.PressToAnchor || ticks <= -prior.PressToAnchor)
        {
            Forget();
            return;
        }
        long Shift(long duration) => duration > 0 ? Math.Max(0, duration + (long)ticks) : 0;
        _reference = new(prior.Generation, prior.Key, Shift(prior.PressToAnchor), Shift(prior.LandmarkToAnchor),
            Shift(prior.EarlyToAnchor), prior.RemainingScale, prior.StreamDelayMs, correction);
    }
    internal double BackupAdjustmentMs => _reference?.AdjustmentMs ?? 0;
    internal void ClearPendingGrades()
    {
        if (_reference is { } prior)
            _reference = prior with { PendingDirection = 0, PendingMeasurement = default };
    }

    // Only the feedback worker writes this immutable reference. A backup can
    // refine its own offset, never become the new reference or move a live shot.
    internal double RefineBackup(VisionActionReceipt receipt, NbaMeterFinish? finish, string timing, int required,
        out NbaLiveTiming.FillAdjustment? calculation, out NbaLiveTiming.Evidence observations, out string? method)
        => RefineBackup(receipt, finish, timing, required, out calculation, out observations, out method, out _);

    internal double RefineBackup(VisionActionReceipt receipt, NbaMeterFinish? finish, string timing, int required,
        out NbaLiveTiming.FillAdjustment? calculation, out NbaLiveTiming.Evidence observations, out string? method,
        out NbaReleaseEstimate? response)
    {
        response = null;
        calculation = null;
        observations = default;
        method = null;
        var prior = _reference;
        if (prior is null || prior.Generation != receipt.SessionGeneration || prior.Key != receipt.ConfigurationKey ||
            !receipt.UsedTimingBackup || receipt.UsedCaptureGapTiming || prior.LandmarkToAnchor <= 0) return 0;
        int direction = 0;
        if (finish is { Landmark: > 0, Conflicting: false } && finish == Match(receipt) &&
            AlignedAnchor(prior, finish.Landmark, finish.EarlyLandmark, receipt.StreamDelayAdjustmentMs) == receipt.AnchorTimestamp)
        {
            string position = finish.MeasuredPosition;
            if (position == "unresolved" && timing != "excellent" &&
                NbaLiveTiming.Measure(timing, finish, out bool resolved) is not null && resolved)
                position = timing is "early" or "slightlyEarly" ? "short" : "reversed";
            direction = (position, timing) switch
            {
                ("short", "early" or "slightlyEarly" or "excellent") => 1,
                ("reversed", "late" or "slightlyLate" or "excellent") => -1,
                _ => 0
            };
            if (finish.CapWidthPx >= 5 && double.IsFinite(finish.CapWidthPx + finish.ClosestPx + finish.StoppedPx) &&
                (direction != 0 || timing == "excellent" && finish.VerifiedTop))
            {
                response = prior.Response.Observe(prior.AdjustmentMs, receipt.AnchorLatenessMs,
                    timing, position, finish);
                if (response.WithinUncertainty || !response.ReliableFinish) direction = 0;
            }
        }
        if (direction != 0) calculation = NbaLiveTiming.Measure(direction > 0 ? "early" : "late", finish, out _);
        if (calculation is { } raw && response is not null)
            calculation = response.Scale(raw);
        int streak = ShotFeedbackAnalysis.NextStreak(prior.PendingDirection, calculation.HasValue ? direction : 0);
        NbaLiveTiming.Evidence pending = default;
        double next = prior.AdjustmentMs;
        if (calculation is { } measured)
        {
            int count = Math.Abs(streak);
            observations = (count > 1 ? prior.PendingMeasurement : default).Add(measured, true);
            if (count < required)
            {
                pending = observations;
                method = "pending";
            }
            else
            {
                var decision = observations.Select(required > 1 && count == required ? 2 : 1);
                method = decision.Method;
                if (decision.Magnitude is { } amount)
                    next += direction * NbaLiveTiming.RoundedMagnitude(amount);
                else if (response?.RecoveryMs is { } successful)
                {
                    method = "recovery";
                    next = successful;
                }
            }
        }
        _reference = prior with { AdjustmentMs = next, PendingDirection = streak, PendingMeasurement = pending };
        return next - prior.AdjustmentMs;
    }

    // The picture shows a landmark later, and the release lands later, by any
    // stream delay added since the reference was measured.
    private static double DelayShiftMs(Reference reference, double streamDelayMs) => reference.StreamDelayMs - streamDelayMs;

    private static long? AlignedAnchor(Reference reference, long landmark, long early, double streamDelayMs)
    {
        // Compare travel from 20% to 40% of the target on the two rises.
        // Stretch only the remaining fill time. The verified controller and
        // stream delays are already in the reference and must not be scaled.
        long original = reference.EarlyToAnchor - reference.LandmarkToAnchor;
        double paceShift = early > 0 && early < landmark && original > 0
            ? (landmark - early - original) * reference.RemainingScale : 0;
        double ticks = Math.Round(paceShift +
            (reference.AdjustmentMs + DelayShiftMs(reference, streamDelayMs)) * Stopwatch.Frequency / 1000d);
        if (!double.IsFinite(ticks) || ticks >= long.MaxValue || ticks <= long.MinValue ||
            landmark > long.MaxValue - reference.LandmarkToAnchor) return null;
        long anchor = landmark + reference.LandmarkToAnchor;
        long shift = (long)ticks;
        if (shift <= -anchor || shift > long.MaxValue - anchor) return null;
        return anchor + shift;
    }
    internal void Remember(VisionActionReceipt receipt, NbaMeterFinish finish, double target = 1, bool curved = true)
    {
        if (receipt.TriggerSample is not { } press || receipt.Outcome != VisionActionOutcome.Completed ||
            !receipt.EligibleForFeedback || receipt.UsedCaptureGapTiming || receipt.UsedTimingBackup || !finish.VerifiedTop ||
            finish.Generation != receipt.SessionGeneration || finish.Token != receipt.ShotToken ||
            finish.Anchor != receipt.AnchorTimestamp ||
            finish.Anchor <= press.Timestamp || press.Timestamp <= 0) return;
        long fromMeter = finish.Landmark > press.Timestamp && finish.Landmark < finish.Anchor
            ? finish.Anchor - finish.Landmark : 0;
        long fromEarly = finish.EarlyLandmark > press.Timestamp && finish.EarlyLandmark < finish.Anchor
            ? finish.Anchor - finish.EarlyLandmark : 0;
        // The verified anchor already includes Studio's mode correction.
        _reference = new(receipt.SessionGeneration, receipt.ConfigurationKey, finish.Anchor - press.Timestamp,
            fromMeter, fromEarly, NbaMeterForecast.RemainingScale(target, curved), receipt.StreamDelayAdjustmentMs,
            receipt.CorrectionMs);
    }

    internal long? Backup(VisionSignalContext context, string key, long landmark, long earlyLandmark, out bool aligned)
    {
        aligned = false;
        var prior = _reference;
        if (prior is null || !context.Armed || context.ShotToken <= 0 || prior.Key != key ||
            context.ShotStartedTimestamp <= 0 || prior.Generation != context.SessionGeneration) return null;
        aligned = landmark >= context.ShotStartedTimestamp && prior.LandmarkToAnchor > 0;
        if (aligned) return AlignedAnchor(prior, landmark, earlyLandmark, context.StreamDelayAdjustmentMs);
        // With no matching landmark these deadlines are for a real capture gap only.
        if (earlyLandmark >= context.ShotStartedTimestamp && prior.EarlyToAnchor > 0)
            return earlyLandmark + prior.EarlyToAnchor +
                (long)Math.Round(DelayShiftMs(prior, context.StreamDelayAdjustmentMs) * Stopwatch.Frequency / 1000);
        // The press and the release reach the console equally late.
        return context.ShotStartedTimestamp + prior.PressToAnchor;
    }
}

// Passive observation continues past the controller anchor. The timing model's
// target is a prediction landmark, not the outside edge of the meter.
internal sealed class NbaMeterEndpoint(NbaMeterEvidence evidence)
{
    private readonly double[] _recent = new double[5];
    private readonly double?[] _extents = new double?[5];
    private readonly bool[] _masked = new bool[5];
    private readonly int[] _solid = new int[5];
    private readonly bool[] _contact = new bool[5];
    private int _contactSamples;
    private readonly NbaFillTrace _fill = new();
    private readonly NbaFillTurnTrace _turn = new();
    private readonly NbaFillSpeed _speed = new();
    private readonly NbaRetractionSpeed _stripRetraction = new(), _ribbonRetraction = new();
    private double? _approachSpeed;
    private int _split;
    private long _splitAt;
    private double? _firstLine, _lastLine, _closestLine, _lineAt;
    private int _lineSamples;
    private double? _priorExtent, _peakExtent;
    private NbaMeterDetector.Shell? _strokeShell;
    private long _peakAt;
    private long _generation, _token, _anchor, _landmark, _earlyLandmark, _halfLandmark, _lastRead, _closestAt;
    private double _x, _y, _bar, _height, _closest, _side;
    private int _samples, _consecutive;
    private bool _approached, _continuous, _inferredCap;
    internal bool Active => _anchor > 0;

    internal void Reset() => _anchor = 0;

    internal void ObserveHalf(VisionSignalContext context, long crossing)
    {
        if (Active && _generation == context.SessionGeneration && _token == context.ShotToken)
            _halfLandmark = crossing;
    }

    internal void Begin(VisionSignalContext context, NbaMeterDetector.Measurement meter, long landmark, long earlyLandmark,
        ReadOnlySpan<(double Time, double Progress)> approach = default, long halfLandmark = 0)
    {
        if (!meter.MeasuredFill || meter.Thickness < 5 ||
            context.StrokeAnchorTimestamp <= 0 || context.ShotToken == 0) return;
        _generation = context.SessionGeneration;
        _token = context.ShotToken;
        _anchor = context.StrokeAnchorTimestamp;
        _landmark = landmark;
        _earlyLandmark = earlyLandmark;
        _halfLandmark = halfLandmark;
        _inferredCap = meter.InferredCap;
        _strokeShell = meter.Geometry;
        _height = meter.Height;
        _x = meter.TargetX; _y = meter.TargetY;
        _bar = meter.Thickness;
        _side = meter.Bow == 0 ? 0 : Math.Sign(meter.Bow);
        _samples = _consecutive = _contactSamples = 0;
        _lastRead = _closestAt = 0;
        _priorExtent = _peakExtent = null;
        _firstLine = _lastLine = _closestLine = _lineAt = null;
        _lineSamples = 0;
        _peakAt = 0;
        _splitAt = 0; _split = 0;
        _closest = double.PositiveInfinity;
        _fill.Reset();
        _turn.Reset();
        // The tip can be obscured after release. Keep a separate estimate
        // from this shot's earlier rising fill, scaled to its current shell.
        double travelPx = meter.ArrowTravelPx ??
            (meter.Geometry.HasValue || meter.Bow != 0 && meter.FillTopFromCap.HasValue ? meter.TravelPx : 0);
        _approachSpeed = travelPx > 0 ? _speed.FromApproach(approach, travelPx, _bar) : null;
        _speed.Reset();
        _stripRetraction.Reset();
        _ribbonRetraction.Reset();
        _approached = meter.Progress < .75;
        _continuous = true;
    }

    internal void Observe(INbaMeterDetector detector, MeterPixels pixels, int width, int height,
        int stride, long ticks, VisionSignalContext context)
    {
        if (!Active) return;
        double elapsed = (ticks - _anchor) * 1000d / Stopwatch.Frequency;
        if (!context.Armed || _generation != context.SessionGeneration ||
            context.ShotToken != 0 && context.ShotToken != _token || elapsed > 680)
        { Reset(); return; }
        var measured = detector.ReadEndpoint(pixels, width, height, stride, ref _x, ref _y, _side, _bar, _height, _inferredCap, out var extent);
        if (elapsed >= 0)
        {
            _fill.Observe(detector.FillEdge, elapsed, _bar);
            if (!_inferredCap)
                _turn.Observe(elapsed, measured, detector.FillEdge, detector.WhiteLineGapPx, _bar);
            if (detector.FillEdge is { Masked: false, GapPx: { } tip })
                _stripRetraction.Observe(elapsed, tip, _bar);
        }
        if (detector.WhiteLineGapPx is { } line)
        {
            _lineSamples++;
            _firstLine ??= line;
            _lastLine = line;
            if (_closestLine is null || Math.Abs(line) < Math.Abs(_closestLine.Value))
            {
                _closestLine = line;
                _lineAt = elapsed;
            }
        }
        if (measured is not { } gap) return;
        if (elapsed < 0) return;
        bool masked = detector.WhiteLineGapPx is { } mark && Math.Abs(mark - gap) <= .35 * _bar;
        double tolerance = NbaMeterFinish.EdgeTolerance(_bar);
        bool stripAgrees = detector.FillEdge is { Masked: false, GapPx: { } visible } &&
            Math.Abs(visible - gap) <= tolerance;
        if (!masked || stripAgrees)
        {
            _speed.Observe(elapsed, gap, _bar);
            if (!detector.FillEdge.Masked) _ribbonRetraction.Observe(elapsed, gap, _bar);
        }
        if (gap >= .70 * _bar && _closest > .55 * _bar) _approached = true;
        if (_lastRead > 0 && (ticks - _lastRead) * 1000d / Stopwatch.Frequency > 42)
        {
            _consecutive = 0;
            _priorExtent = null;
            if (_closest > .25 * _bar) _continuous = false;
        }
        if (_lastRead == 0 && gap < .70 * _bar) _continuous = false;
        if (gap < _closest) { _closest = gap; _closestAt = ticks; }
        // A real contact splits the colored cap with a narrow white center.
        // Count it separately from a finish that stays there across frames.
        bool coloredCurve = !_inferredCap && _side != 0;
        bool contact = coloredCurve && _approached && gap <= tolerance && stripAgrees &&
            detector.FillEdge.GapPx <= tolerance + .5 &&
            detector.CapRows.Split >= Math.Max(1, (int)Math.Round(.10 * _bar));
        _contact[_samples % _contact.Length] = contact;
        if (contact) _contactSamples++;
        // Retraction uses the cap's own change of color, even when the
        // independent center scan has no subpixel reading.
        if (coloredCurve && _approached && gap <= tolerance && !detector.FillEdge.Masked &&
            detector.CapRows.Split > _split)
        {
            _split = detector.CapRows.Split;
            _splitAt = ticks;
        }
        _solid[_samples % _solid.Length] = detector.CapRows.Solid;
        // The apparent cap can shift by several pixels when the tick clears.
        // Require a repeatable near-top fill length before inferring any retreat.
        if (gap <= tolerance && _priorExtent is { } previous && extent is { } current && Math.Abs(previous - current) <= tolerance &&
            Math.Min(previous, current) > (_peakExtent ?? 0))
        {
            _peakExtent = Math.Min(previous, current);
            _peakAt = ticks;
        }
        _priorExtent = gap <= tolerance ? extent : null;
        _lastRead = ticks;
        _masked[_samples % _recent.Length] = masked;
        _extents[_samples % _recent.Length] = extent;
        _recent[_samples++ % _recent.Length] = gap;
        _consecutive++;
        // Wait for the transverse tempo marker to move away and the fill to
        // settle. A single bright pixel or one top frame is insufficient.
        if (elapsed < 390 || _samples < 6 || _consecutive < _recent.Length || !_approached) return;
        Span<double> settled = stackalloc double[5];
        _recent.CopyTo(settled);
        settled.Sort();
        if (settled[3] - settled[1] > tolerance) return;
        double stop = settled[2];
        double retreatThreshold = Math.Max(2.5, .14 * _bar);
        Span<int> solid = stackalloc int[5];
        _solid.CopyTo(solid);
        solid.Sort();
        bool capRetreat = _splitAt > 0 && (ticks - _splitAt) * 1000d / Stopwatch.Frequency >= 50 &&
            _split >= Math.Max(3, .20 * _bar) && solid[2] >= Math.Max(4, .32 * _bar) &&
            stop - _closest >= retreatThreshold;
        double? retreat = null;
        if (_peakExtent is { } peak && (ticks - _peakAt) * 1000d / Stopwatch.Frequency >= 50)
        {
            int count = 0;
            foreach (var value in _extents)
                if (value is { } length) settled[count++] = length;
            if (count >= 3)
            {
                settled[..count].Sort();
                // At least three settled observations must corroborate the retreat.
                retreat = Math.Max(0, peak - settled[2]);
            }
        }
        // A partially masked cap can move the apparent tip by part of its
        // width. A fill that stayed a full bar away never reached the top.
        bool distant = NbaMeterFinish.Distant(_closest, stop, _bar);
        int settledContacts = _contact.AsSpan().Count(true);
        bool confirmedCap = !coloredCurve || settledContacts >= 3;
        string position = stop <= tolerance ? (confirmedCap ? "top" : "unresolved")
            : stop - _closest >= retreatThreshold && _closest < .40 * _bar &&
                (_side == 0 || retreat >= retreatThreshold || capRetreat) &&
                (ticks - _closestAt) * 1000d / Stopwatch.Frequency >= 50 ? "reversed"
            : _continuous && stop >= tolerance + 1 && (distant || stop - _closest <= tolerance) &&
                _masked.AsSpan().Count(true) < 3 ? "short"
            : "unresolved";
        double peakMs = Stopwatch.GetElapsedTime(_anchor, _closestAt).TotalMilliseconds;
        var fill = _fill.Measure(elapsed, _bar, _closest, peakMs, stop);
        if (fill is { Position: "top" } && (!confirmedCap || stop > tolerance))
            fill = fill with { Position = "unresolved", Reliable = false };
        var (startGap, endGap) = fill is { Reliable: true, PeakGapPx: { } tipPeak, SettledGapPx: { } tipStop }
            ? (tipPeak, tipStop) : (_closest, stop);
        double? fall = _stripRetraction.Measure(startGap, endGap, _bar)
            ?? _ribbonRetraction.Measure(startGap, endGap, _bar);
        var turn = _inferredCap ? null : _turn.Measure(_closest, stop, _bar, position, fill, _speed.Discontinuous);
        if (position == "unresolved" && turn is { Reliable: true } &&
            evidence.Timing.Find(_generation, _token) is { VisibleGreen: true })
            position = "reversed";
        evidence.Publish(new(_generation, _token, _anchor, _landmark, position, _closest, stop, _bar, _samples,
            _earlyLandmark, _inferredCap, retreat, _lineSamples, _firstLine, _lastLine, _lineAt, _closestLine, _strokeShell,
            _split, solid[2], capRetreat, peakMs, fill,
            _speed.PixelsPerMs, _approachSpeed, fall, _speed.Discontinuous)
        {
            SourceWidth = width,
            SourceHeight = height,
            AnchorFromHalfMs = _halfLandmark > 0 ? (_anchor - _halfLandmark) * 1000d / Stopwatch.Frequency : null,
            Turn = turn,
            CapContactSamples = coloredCurve ? _contactSamples : null,
            SettledCapContacts = coloredCurve ? settledContacts : null
        });
        // The gray ribbon alone cannot settle a near-tip result. Keep reading
        // through a passing marker, then retain the first supported finish.
        if (_inferredCap ? fill?.Reliable == true || distant && position == "short" : position != "unresolved")
            Reset();
    }
}
