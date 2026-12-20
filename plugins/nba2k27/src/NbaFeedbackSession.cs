using System.Diagnostics;
using System.Text.Json;
using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

/// <summary>Each run has its own HUD search, duplicate detection and adaptive timing history.</summary>
internal sealed class NbaFeedbackSession(VisionSettings settings, NbaMeterEvidence? evidence = null) : IVisionFeedbackSession
{
    private readonly ShotFeedbackBannerSequence _sequence = new();
    private readonly ShotFeedbackLearningGate _feedbackLearning = new();
    private readonly History _standing = new(), _moving = new(), _minimalGreen = new(true);
    private int _misses;
    private sealed class History(bool minimalGreen = false)
    {
        internal readonly NbaLiveTiming Distance = new(false, minimalGreen), Coverage = new(true, minimalGreen);
        internal NbaLiveTiming? Track;
        internal int Direction, TempoDirection, Excellent;
        internal void Reset(NbaLiveTiming? track, bool resetBaseline = false)
        {
            Direction = TempoDirection = Excellent = 0;
            Track = track;
            track?.Restart(resetBaseline);
        }
    }
    private VisionCrop _primary = ShotFeedbackAnalysis.BuildBannerSearchCrop(settings.TrainingCapture.FeedbackRegion);

    public bool Enabled { get; } = AutoRead(settings);
    public TimeSpan ReadWindow => TimeSpan.FromSeconds(3);
    internal static string CancellationMessage(string? reason)
    {
        string detail = reason?.Trim() ?? "";
        if (detail.Length == 0) return "Attempt cancelled. Feedback is diagnostic only.";
        string end = detail[^1] is '.' or '!' or '?' ? "" : ".";
        return $"Attempt cancelled: {detail}{end} Feedback is diagnostic only.";
    }

    private static bool AutoRead(VisionSettings value) => value.PluginAssistance is { } config
        && (!config.TryGetProperty("autoOcrTiming", out var enabled) || enabled.ValueKind != JsonValueKind.False);

    public VisionCrop SearchRegion(TimeSpan? elapsed)
    {
        if (elapsed is null || elapsed == TimeSpan.Zero) _misses = 0;
        return elapsed?.TotalMilliseconds > 1200 && _misses >= 5 && _misses % 2 == 1
            ? ShotFeedbackAnalysis.SelectSearchCrop(2 + (_misses / 2) % 4, _primary) : _primary;
    }

    public FeedbackObservation Observe(VisionCrop crop, VisionTextRegion[] regions, long captureTicks, long lastClearTicks)
    {
        var banner = ShotFeedbackAnalysis.ParseFeedback(regions);
        if (lastClearTicks < captureTicks) _sequence.ConfirmClear(lastClearTicks);
        var fresh = _sequence.Observe(captureTicks, banner, ShotFeedbackAnalysis.HasHeading(regions), crop == _primary);
        var heading = banner is null ? null : regions.FirstOrDefault(r => r.Confidence >= .8 && ShotFeedbackAnalysis.HasHeading([r]));
        if (banner is null) _misses++; else _misses = 0;
        if (banner?.BannerBounds is { } box && crop != _primary)
            _primary = ShotFeedbackAnalysis.BuildBannerSearchCrop(ShotFeedbackAnalysis.ProjectCrop(crop, box));
        return new(fresh?.StartedAt ?? 0, fresh?.Banner, heading);
    }

    public FeedbackDecision Evaluate(FeedbackContext context)
    {
        var latestReceipt = context.Receipt;
        var result = context.Result as ShotFeedbackAnalysis.ParsedBanner;
        var read = new OcrFeedbackRead(latestReceipt.Id, latestReceipt.RunId, result?.ShotType ?? "unrecognized",
            result?.Timing ?? "none", result?.Tempo ?? "none", result?.RawText ?? "", context.CaptureTicks,
            context.ProcessingMs, result?.Distance, result?.Coverage, context.Disposition);
        var currentTiming = context.CurrentCorrectionMs;
        var active = context.Settings;
        bool rhythmMode = active.PluginAssistance is { } modeJson
            && (!modeJson.TryGetProperty("inputMode", out var modeProp) || modeProp.GetString() == "rhythm");
        bool moving = rhythmMode && NbaShotTiming.Moving(latestReceipt.TriggerSample);
        var opening = evidence?.Timing.Find(latestReceipt.SessionGeneration, latestReceipt.ShotToken);
        bool minimalGreen = opening?.MinimalGreen == true;
        var history = minimalGreen ? _minimalGreen : moving ? _moving : _standing;
        double offset = opening?.Offset ?? (moving ? evidence?.Timing.MovingOffset(
            latestReceipt.SessionGeneration, latestReceipt.ConfigurationKey) ?? 0 : 0);
        double shotTiming = currentTiming + offset;
        double? movingNext = null, minimalGreenNext = null;
        var finish = evidence?.Match(latestReceipt);
        var effectiveTiming = read.Timing;
        var current = context.Current;
        var assignedTrigger = context.AssignedTrigger;
        bool autoAdjust = AutoRead(active);
        double? expectedPreAnchorMs = latestReceipt.AnchorTimestamp >= latestReceipt.StartedTimestamp && latestReceipt.AnchorTimestamp > 0
            ? Stopwatch.GetElapsedTime(latestReceipt.StartedTimestamp, latestReceipt.AnchorTimestamp).TotalMilliseconds : null;
        double? actualPreAnchorMs = latestReceipt.ActualStartedTimestamp > 0 && latestReceipt.ActualAnchorTimestamp >= latestReceipt.ActualStartedTimestamp
            ? Stopwatch.GetElapsedTime(latestReceipt.ActualStartedTimestamp, latestReceipt.ActualAnchorTimestamp).TotalMilliseconds
            : null;
        bool strokeClamped = expectedPreAnchorMs > 0 && actualPreAnchorMs + 2.5 < expectedPreAnchorMs;
        int backupDelta = 0;
        string? learningBlocked = read.Disposition ?? (!current ? "A newer attempt or session superseded this grade."
            : rhythmMode && read.ShotType == "timing" ? "Plain TIMING feedback cannot tune a rhythm shot."
            : _feedbackLearning.Check(latestReceipt, read, active.MaximumLatenessMs));
        if (learningBlocked is null && (latestReceipt.CorrectionMs != currentTiming || latestReceipt.TempoCorrectionMs != active.TempoCorrectionMs))
            learningBlocked = "This shot used an earlier correction. Waiting for feedback from the current setting.";
        if (learningBlocked is null && opening?.AwaitingGreen == true)
            learningBlocked = "The opening color measurement was incomplete. Timing held.";
        if (learningBlocked is null && evidence is not null && (minimalGreen || moving))
        {
            double expectedOffset = minimalGreen
                ? evidence.Timing.MinimalGreenOffset(latestReceipt.SessionGeneration, latestReceipt.ConfigurationKey)
                : evidence.Timing.MovingOffset(latestReceipt.SessionGeneration, latestReceipt.ConfigurationKey);
            if (offset != expectedOffset)
                learningBlocked = "This shot used the previous timing. Waiting for the next result.";
        }
        if (autoAdjust && learningBlocked is null && assignedTrigger && read.ShotType == "rhythm")
            evidence?.Timing.Confirm(latestReceipt);
        if (latestReceipt.UsedTimingBackup)
        {
            if (autoAdjust && learningBlocked is null && assignedTrigger && !strokeClamped && read.ShotType == "rhythm" &&
                evidence is not null)
                backupDelta = evidence.RefineBackup(latestReceipt, finish, read.Timing);
            return Plan(null, learningBlocked ?? (backupDelta != 0
                ? $"Backup timing adjusted by {backupDelta:+0;-0} ms. Live timing unchanged."
                : "Backup timing was used. Live timing unchanged."));
        }
        if (autoAdjust && learningBlocked is null && assignedTrigger)
        {
            // Fix the seed at the correction actually used on this shot, even
            // when an ambiguous finish prevents the first grade from tuning it.
            if (minimalGreen && context.CanAdjust(shotTiming)) minimalGreenNext = shotTiming;
            // Only the result banner identifies the layout. A distance grade and a
            // coverage grade must never form a pair, even on the same controller profile.
            var track = read.ShotType != "rhythm" ? null :
                read.Coverage is not null || read.RawText.Contains("COVERAGE", StringComparison.Ordinal) ? history.Coverage :
                read.Distance is not null || read.RawText.Contains("DISTANCE", StringComparison.Ordinal) ? history.Distance : null;
            if (minimalGreen && track is null)
            {
                history.Reset(null);
                return Plan(null, "Minimal-green shot recorded without a recognized feedback layout. Timing held.");
            }
            bool changed = track?.ExpectedCorrection is { } expected && expected != shotTiming;
            if (history.Track != track || changed)
            {
                if (history.Track is not null) evidence?.Forget(moving, minimalGreen);
                history.Reset(track, changed);
            }
            if ((finish?.Position, read.Timing) is ("short", "late" or "slightlyLate") or ("reversed", "early" or "slightlyEarly"))
            {
                history.Reset(track);
                effectiveTiming = "unresolved";
                return Plan(null, "The measured finish and timing grade disagree. Timing held.");
            }
            if (read is { ShotType: "rhythm", Timing: "excellent" } && evidence is not null)
            {
                if (finish is { Position: "top", InferredCap: false } && !strokeClamped) evidence.Remember(latestReceipt, finish);
                else if (finish is { Position: "short", InferredCap: false }) effectiveTiming = "slightlyEarly";
                else if (finish is { Position: "reversed", InferredCap: false }) effectiveTiming = "slightlyLate";
                else
                {
                    history.Reset(track);
                    effectiveTiming = "unresolved";
                    return Plan(null, "2K reported Excellent. The final fill position was unclear, so timing was held.");
                }
            }
            var step = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(shotTiming, active.TempoCorrectionMs,
                read with { Timing = effectiveTiming }, strokeClamped, ref history.Direction, ref history.TempoDirection, ref history.Excellent,
                liveAssistance: true, liveTiming: track);
            string note = effectiveTiming == read.Timing ? "" : finish?.Position == "short"
                ? "2K reported Excellent. The fill stopped short. " : "2K reported Excellent. The fill backed away from the top. ";
            if (moving || minimalGreen)
            {
                string group = minimalGreen ? "Minimal-green" : "Moving";
                if (evidence is null || !context.CanAdjust(step.Timing.NextCorrectionMs))
                    return Plan(null, group + " shot recorded. Timing held.");
                if (minimalGreen) minimalGreenNext = step.Timing.NextCorrectionMs;
                else movingNext = step.Timing.NextCorrectionMs;
                return Plan(null, group + " shot. " + note + step.Message, step.SuggestedPracticeTempoMs);
            }
            return Plan(step.Changed ? step.Timing.NextCorrectionMs : null, note + step.Message, step.SuggestedPracticeTempoMs);
        }
        string passiveMessage = read.Disposition ?? (latestReceipt.Outcome == VisionActionOutcome.Cancelled
            ? CancellationMessage(latestReceipt.CancellationReason)
            : learningBlocked is not null ? learningBlocked
            : read.ShotType == "unrecognized"
            ? $"Shot #{read.ReceiptId} completed, but OCR did not find a RHYTHM/TIMING banner{(string.IsNullOrWhiteSpace(read.RawText) ? "." : $" (saw: {read.RawText}).")}"
            : rhythmMode && read.ShotType == "timing"
            ? $"OCR ignored non-rhythm TIMING result ({read.Timing}); correction unchanged."
            : $"OCR read: {read.ShotType.ToUpperInvariant()} · {read.Timing}{(read.Tempo is not ("none" or "") ? $" · {read.Tempo}" : "")}");
        return Plan(null, passiveMessage);

        FeedbackDecision Plan(double? proposed, string message, double? suggestedTempo = null)
        {
            if (movingNext.HasValue || minimalGreenNext.HasValue)
                evidence!.Timing.Applied(latestReceipt, currentTiming, movingNext, minimalGreenNext);
            return new(proposed, message, (applied, status) =>
            {
                if (proposed.HasValue && applied == proposed.Value)
                    evidence?.Timing.Applied(latestReceipt, applied, null);
                return BuildOcrEntry(context, read, latestReceipt,
                    expectedPreAnchorMs, actualPreAnchorMs, strokeClamped, currentTiming, applied,
                    active.TempoCorrectionMs, active.TempoCorrectionMs, status, finish, effectiveTiming,
                    evidence?.Adjustment(moving, minimalGreen) ?? 0, backupDelta, moving, opening, offset, movingNext, minimalGreenNext,
                    learningBlocked is null, suggestedTempo);
            });
        }
    }

    private static object BuildOcrEntry(FeedbackContext context, OcrFeedbackRead read, VisionActionReceipt receipt,
        double? expectedPreAnchorMs, double? actualPreAnchorMs, bool strokeClamped,
        double prevCorr, double nextCorr, double prevTempo, double nextTempo, string message,
        NbaMeterFinish? finish, string effectiveTiming, int backupAdjustmentMs, int backupDeltaMs,
        bool moving, NbaShotTiming.Attempt? opening, double offset, double? movingNext, double? minimalGreenNext,
        bool qualified, double? suggestedPracticeTempoMs = null) => new
    {
        timestampUtc = DateTimeOffset.UtcNow,
        profileId = context.ProfileId?.ToString() ?? "",
        profileName = context.ProfileName ?? "",
        read.ReceiptId, read.RunId, receipt.ShotToken, read.CaptureTicks, read.ShotType, read.Timing, read.Tempo, read.Distance, read.Coverage, read.RawText,
        effectiveTiming, meterFinish = finish?.Position, closestToTopPx = finish?.ClosestPx,
        stoppedFromTopPx = finish?.StoppedPx, meterCapWidthPx = finish?.CapWidthPx, meterSamples = finish?.Samples,
        inferredMeterCap = finish?.InferredCap, fillRetreatPx = finish?.FillRetreatPx, backupAdjustmentMs, backupDeltaMs,
        whiteLineSamples = finish?.WhiteLineSamples, firstWhiteLinePx = finish?.FirstWhiteLinePx,
        lastWhiteLinePx = finish?.LastWhiteLinePx, closestWhiteLinePx = finish?.ClosestWhiteLinePx,
        whiteLineClosestMs = finish?.WhiteLineClosestMs,
        strokeRimY = finish?.StrokeShell?.Rim, strokeFootY = finish?.StrokeShell?.Foot,
        strokeRailWidthPx = finish?.StrokeShell?.Width, strokeCurvature = finish?.StrokeShell?.Curvature,
        strokeFillY = finish?.StrokeShell?.LeadingEdge, strokeParkedLineY = finish?.StrokeShell?.ParkedLine,
        receipt.UsedCaptureGapTiming, receipt.UsedTimingBackup,
        backupOutputValidated = receipt.UsedTimingBackup
            ? ShotFeedbackLearningGate.ValidBackupOutput(receipt, read.CaptureTicks, context.Settings.MaximumLatenessMs) : (bool?)null,
        receipt.Outcome, receipt.CancellationReason, receipt.ActualStartedTimestamp, receipt.ActualAnchorTimestamp,
        receipt.AnchorLatenessMs, receipt.EligibleForFeedback, receipt.StreamTelemetry,
        actionCorrectionMs = receipt.CorrectionMs, actionTempoCorrectionMs = receipt.TempoCorrectionMs,
        timingGroup = opening?.MinimalGreen == true ? "minimalGreen" : moving ? "moving" : "stationary",
        movingAtPress = moving,
        forecastGroup = opening?.MinimalGreen == true ? "minimalGreen" : moving ? "moving" : "stationary",
        greenRatio = opening?.GreenRatio, greenRatioSamples = opening?.Ratios ?? [],
        greenRatioThreshold = NbaShotTiming.GreenThreshold,
        movementOffsetMs = moving && opening?.MinimalGreen != true ? offset : 0,
        minimalGreenOffsetMs = opening?.MinimalGreen == true ? offset : 0,
        effectiveCorrectionMs = receipt.CorrectionMs + offset, nextMovingCorrectionMs = movingNext,
        nextMinimalGreenCorrectionMs = minimalGreenNext, minimalGreenDeltaMs = minimalGreenNext - (receipt.CorrectionMs + offset),
        feedbackEligible = qualified && read.Disposition is null && read.ShotType != "unrecognized" && effectiveTiming != "unresolved"
            && !receipt.UsedTimingBackup && !receipt.UsedCaptureGapTiming && receipt.EligibleForFeedback
            && receipt.Outcome == VisionActionOutcome.Completed && receipt.StreamTelemetry?.CanAdapt == true,
        feedbackContext = string.Join(" / ", new[] { read.ShotType, read.Distance, read.Coverage }.OfType<string>()),
        read.Disposition,
        receipt.TriggerSample,
        triggerToStrokeStartMs = receipt.TriggerSample is { } press && receipt.ActualStartedTimestamp >= press.Timestamp
            ? Stopwatch.GetElapsedTime(press.Timestamp, receipt.ActualStartedTimestamp).TotalMilliseconds : (double?)null,
        read.ProcessingMs, strokeDurationMs = receipt.StrokeDurationMs,
        expectedPreAnchorMs, actualPreAnchorMs, strokeClamped,
        adjusted = nextCorr != prevCorr || nextTempo != prevTempo,
        adjustedTiming = nextCorr != prevCorr,
        adjustedTempo = nextTempo != prevTempo,
        previousCorrectionMs = prevCorr, nextCorrectionMs = nextCorr, deltaMs = nextCorr - prevCorr,
        previousTempoCorrectionMs = prevTempo, nextTempoCorrectionMs = nextTempo, tempoDeltaMs = nextTempo - prevTempo,
        suggestedPracticeTempoMs, message
    };
}
