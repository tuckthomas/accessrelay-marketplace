using System.Diagnostics;
using System.Text.Json;
using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

/// <summary>Each run has its own HUD search, duplicate detection and adaptive timing history.</summary>
internal sealed class NbaFeedbackSession(VisionSettings settings, NbaMeterEvidence? evidence = null) : IVisionFeedbackSession
{
    private readonly ShotFeedbackBannerSequence _sequence = new();
    private readonly ShotFeedbackLearningGate _feedbackLearning = new();
    private readonly NbaLiveTiming _distance = new(false), _coverage = new(true);
    private NbaLiveTiming? _timing;
    private int _consecutiveOcrDir, _consecutiveOcrTempoDir, _excellentOcrStreak, _misses;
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
        var finish = evidence?.Match(latestReceipt);
        var effectiveTiming = read.Timing;
        var current = context.Current;
        var assignedTrigger = context.AssignedTrigger;
        var active = context.Settings;
        bool autoAdjust = AutoRead(active);
        bool rhythmMode = active.PluginAssistance is { } modeJson
            && (!modeJson.TryGetProperty("inputMode", out var modeProp) || modeProp.GetString() == "rhythm");
        double? expectedPreAnchorMs = latestReceipt.AnchorTimestamp >= latestReceipt.StartedTimestamp && latestReceipt.AnchorTimestamp > 0
            ? Stopwatch.GetElapsedTime(latestReceipt.StartedTimestamp, latestReceipt.AnchorTimestamp).TotalMilliseconds : null;
        double? actualPreAnchorMs = latestReceipt.ActualStartedTimestamp > 0 && latestReceipt.ActualAnchorTimestamp >= latestReceipt.ActualStartedTimestamp
            ? Stopwatch.GetElapsedTime(latestReceipt.ActualStartedTimestamp, latestReceipt.ActualAnchorTimestamp).TotalMilliseconds
            : null;
        bool strokeClamped = expectedPreAnchorMs > 0 && actualPreAnchorMs + 2.5 < expectedPreAnchorMs;
        string? learningBlocked = read.Disposition ?? (!current ? "A newer attempt or session superseded this grade."
            : rhythmMode && read.ShotType == "timing" ? "Plain TIMING feedback cannot tune a rhythm shot."
            : _feedbackLearning.Check(latestReceipt, read));
        if (learningBlocked is null && (latestReceipt.CorrectionMs != currentTiming || latestReceipt.TempoCorrectionMs != active.TempoCorrectionMs))
            learningBlocked = "This shot used an earlier correction. Waiting for feedback from the current setting.";
        if (autoAdjust && learningBlocked is null && assignedTrigger)
        {
            // Only the result banner identifies the layout. A distance grade and a
            // coverage grade must never form a pair, even on the same controller profile.
            var track = read.ShotType != "rhythm" ? null :
                read.Coverage is not null || read.RawText.Contains("COVERAGE", StringComparison.Ordinal) ? _coverage :
                read.Distance is not null || read.RawText.Contains("DISTANCE", StringComparison.Ordinal) ? _distance : null;
            if (_timing != track || track?.ExpectedCorrection is { } expected && expected != currentTiming)
            {
                if (_timing is not null && _timing != track) evidence?.Forget();
                _consecutiveOcrDir = _consecutiveOcrTempoDir = _excellentOcrStreak = 0;
                _timing = track;
                track?.Restart();
            }
            if (read is { ShotType: "rhythm", Timing: "excellent" } && evidence is not null)
            {
                if (finish?.Position == "top" && !strokeClamped) evidence.Remember(latestReceipt, finish);
                else if (finish?.Position == "short") effectiveTiming = "slightlyEarly";
                else if (finish?.Position == "reversed") effectiveTiming = "slightlyLate";
                else
                {
                    _consecutiveOcrDir = _consecutiveOcrTempoDir = _excellentOcrStreak = 0;
                    track?.Restart();
                    effectiveTiming = "unresolved";
                    return Plan(null, "2K reported Excellent. The final fill position was unclear, so timing was held.");
                }
            }
            var step = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(currentTiming, active.TempoCorrectionMs,
                read with { Timing = effectiveTiming }, strokeClamped, ref _consecutiveOcrDir, ref _consecutiveOcrTempoDir, ref _excellentOcrStreak,
                liveAssistance: true, liveTiming: track);
            string note = effectiveTiming == read.Timing ? "" : finish?.Position == "short"
                ? "2K reported Excellent. The fill stopped short. " : "2K reported Excellent. The fill backed away from the top. ";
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

        FeedbackDecision Plan(double? proposed, string message, double? suggestedTempo = null) =>
            new(proposed, message, (applied, status) => BuildOcrEntry(context, read, latestReceipt,
                expectedPreAnchorMs, actualPreAnchorMs, strokeClamped, currentTiming, applied,
                active.TempoCorrectionMs, active.TempoCorrectionMs, status, finish, effectiveTiming, suggestedTempo));
    }

    private static object BuildOcrEntry(FeedbackContext context, OcrFeedbackRead read, VisionActionReceipt receipt,
        double? expectedPreAnchorMs, double? actualPreAnchorMs, bool strokeClamped,
        double prevCorr, double nextCorr, double prevTempo, double nextTempo, string message,
        NbaMeterFinish? finish, string effectiveTiming, double? suggestedPracticeTempoMs = null) => new
    {
        timestampUtc = DateTimeOffset.UtcNow,
        profileId = context.ProfileId?.ToString() ?? "",
        profileName = context.ProfileName ?? "",
        read.ReceiptId, read.RunId, receipt.ShotToken, read.CaptureTicks, read.ShotType, read.Timing, read.Tempo, read.Distance, read.Coverage, read.RawText,
        effectiveTiming, meterFinish = finish?.Position, closestToTopPx = finish?.ClosestPx,
        stoppedFromTopPx = finish?.StoppedPx, meterCapWidthPx = finish?.CapWidthPx, meterSamples = finish?.Samples,
        receipt.UsedCaptureGapTiming, receipt.UsedTimingBackup,
        receipt.Outcome, receipt.CancellationReason, receipt.ActualStartedTimestamp, receipt.ActualAnchorTimestamp,
        receipt.AnchorLatenessMs, receipt.EligibleForFeedback, receipt.StreamTelemetry,
        actionCorrectionMs = receipt.CorrectionMs, actionTempoCorrectionMs = receipt.TempoCorrectionMs,
        feedbackEligible = read.Disposition is null && read.ShotType != "unrecognized" && effectiveTiming != "unresolved"
            && receipt.EligibleForFeedback && receipt.Outcome == VisionActionOutcome.Completed && receipt.StreamTelemetry?.CanAdapt == true,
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
