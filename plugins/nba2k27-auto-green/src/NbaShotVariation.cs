using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Per-shot displacement from the unvaried controller schedule.
/// Positive is later for release and slower for tempo. Neither is game latency.</summary>
internal readonly record struct NbaShotVariation(double TimingMs, double? TempoMs,
    double HandoffMs, double MotionUncertaintyMs, bool Outlier)
{
    internal double ShiftMs => TimingMs + HandoffMs;
    internal bool Noisy => TimingMs != 0 || HandoffMs != 0 || MotionUncertaintyMs > 0;
    internal bool CleanReference => !Outlier && Math.Abs(ShiftMs) < NbaLiveTiming.Quantum;

    internal static NbaShotVariation From(FeedbackContext context, NbaMeterSettings meter, NbaMeterEvidence? evidence)
    {
        var r = context.Receipt;
        if (r.UsedTimingBackup || r.UsedCaptureGapTiming || r.Outcome != VisionActionOutcome.Completed)
            return new(0, 0, 0, 0, false);
        double timing = r.AppliedTimingJitterMs;
        if (r.ForecastTargetTimestamp is { } forecast && r.AnchorTimestamp > 0)
        {
            // The forecast includes the group trim. Studio subtracts both
            // delays, adds the shared correction and may enforce minimum lead.
            var settings = context.Settings;
            double video = Math.Max(0, settings.EstimatedVideoDelayMs - r.DecoderRecoveryMs + r.StreamDelayAdjustmentMs);
            timing = Stopwatch.GetElapsedTime(forecast, r.AnchorTimestamp).TotalMilliseconds
                + video + settings.EstimatedInputDelayMs - r.CorrectionMs;
            if (Math.Abs(timing) < 2_000d / Stopwatch.Frequency) timing = 0;
        }
        double? tempo = r.AppliedTempoJitterMs;
        if (r.StrokeDurationMs is 8 or 500 && tempo != 0)
        {
            double? nominal = !meter.DynamicTempoScaling ? meter.StrokeDurationMs : evidence?.StrokeFor(r);
            // An unmatched saturated duration cannot establish the applied jitter.
            tempo = nominal.HasValue
                ? r.StrokeDurationMs - Math.Clamp(nominal.Value + r.TempoCorrectionMs, 8, 500) : null;
        }
        double lateness = r.AnchorLatenessMs ?? 0;
        // Ignore scheduler noise below the calibration resolution.
        if (Math.Abs(lateness) < NbaLiveTiming.Quantum) lateness = 0;
        double uncertainty = 0;
        if (meter.VariedStroke)
        {
            // The host pins the crossing, not every point of the trajectory.
            // Treat deviations as uncertainty, never a signed timing correction.
            double nominalLead = VisionControllerAction.InvertCurve(meter.EffectiveStrokeCurve, r.AnchorFraction) * r.StrokeDurationMs;
            double lead = Stopwatch.GetElapsedTime(r.StartedTimestamp, r.AnchorTimestamp).TotalMilliseconds;
            double spread = r.AppliedTemplateId is null ? meter.MicroTremorPercent / 100 : 0;
            uncertainty = Math.Abs(lead - nominalLead) + r.StrokeDurationMs * (spread + Math.Abs(r.AppliedAxisDrift));
        }
        return new(timing, tempo, lateness, uncertainty, r.IsJitterOutlier);
    }

    internal string? HoldTiming(string timing, NbaLiveTiming.FillAdjustment? measurement, NbaReleaseEstimate? response,
        NbaMeterFinish? finish = null)
    {
        if (!Noisy || timing == "excellent") return null;
        int direction = timing is "early" or "slightlyEarly" ? 1 : -1;
        bool explainsGrade = direction * ShiftMs < 0;
        if (Outlier && explainsGrade) return "Timing jitter outlier in the direction of the miss. Timing held.";
        if (measurement is not { TravelMs: > 0, GapPx: > 0 } gap || response is not { ReliableFinish: true })
        {
            // A shift smaller than one timing step cannot justify discarding
            // a grade. The normal repeat-grade rule still applies to noisy shots.
            if (!explainsGrade || Math.Abs(ShiftMs) < NbaLiveTiming.Quantum) return null;
            if (timing is "early" or "late" && finish is { CapWidthPx: >= 5, Samples: >= 6, ClosestPx: >= 0 } f &&
                f.StoppedPx >= f.ClosestPx)
            {
                double rawGapPx = direction > 0 ? f.ClosestPx : f.StoppedPx - f.ClosestPx;
                double estMs = rawGapPx / f.CapWidthPx * NbaLiveTiming.FallbackMsPerWidth;
                if (rawGapPx > 0.5 * f.CapWidthPx && estMs > Math.Abs(ShiftMs) + MotionUncertaintyMs + 4)
                    return null;
            }
            string issue = response is { ReliableFinish: true }
                ? "The fill speed was unclear." : NbaLiveTiming.FinishIssue(timing, finish);
            return $"{issue} Release variation could explain the grade. Timing held.";
        }
        double residual = direction * (gap.CalculatedDeltaMs + ShiftMs);
        double errorMs = response.UncertaintyPx * Math.Abs(gap.CalculatedDeltaMs) / gap.GapPx;
        return residual <= Math.Max(NbaLiveTiming.Quantum, errorMs + MotionUncertaintyMs)
            ? "The miss is within release variation and meter uncertainty. Timing held." : null;
    }

    internal bool HoldTempo(string grade) => grade switch
    {
        "fast" or "slightlyFast" => TempoMs is null or < 0,
        "slow" or "slightlySlow" => TempoMs is null or > 0,
        _ => false
    };
}
