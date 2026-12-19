using System.Diagnostics;
using System.Text.Json;
using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

/// <summary>Each run has its own HUD search, duplicate detection and adaptive timing history.</summary>
internal sealed class NbaFeedbackSession(VisionSettings settings) : IVisionFeedbackSession
{
    private readonly ShotFeedbackBannerSequence _sequence = new();
    private readonly ShotFeedbackLearningGate _feedbackLearning = new();
    private int _consecutiveOcrDir, _consecutiveOcrTempoDir, _excellentOcrStreak, _misses;
    private VisionCrop _primary = ShotFeedbackAnalysis.BuildBannerSearchCrop(settings.TrainingCapture.FeedbackRegion);

    public bool Enabled { get; } = AutoRead(settings);
    public TimeSpan ReadWindow => TimeSpan.FromSeconds(3);
    private static bool AutoRead(VisionSettings value) => value.PluginAssistance is { } config
        && (!config.TryGetProperty("autoOcrTiming", out var enabled) || enabled.ValueKind != JsonValueKind.False);

    internal static bool IsTrial(VisionSettings value) => value.PluginAssistance is { } cfg &&
        (cfg.TryGetProperty("calibrationTrial", out var trial) ? trial.ValueKind == JsonValueKind.True
            : !cfg.TryGetProperty("confirmed", out var confirmed) || confirmed.ValueKind != JsonValueKind.True);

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
        var current = context.Current;
        var assignedTrigger = context.AssignedTrigger;
        var active = context.Settings;
        bool autoAdjust = !IsTrial(active) && AutoRead(active);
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
            var step = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(currentTiming, active.TempoCorrectionMs,
                read, strokeClamped, ref _consecutiveOcrDir, ref _consecutiveOcrTempoDir, ref _excellentOcrStreak,
                liveAssistance: true);
            return Plan(step.Changed ? step.Timing.NextCorrectionMs : null, step.Message, step.SuggestedPracticeTempoMs);
        }
        string passiveMessage = read.Disposition ?? (latestReceipt.Outcome == VisionActionOutcome.Cancelled
            ? $"Attempt cancelled: {latestReceipt.CancellationReason}. Feedback is diagnostic only."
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
                active.TempoCorrectionMs, active.TempoCorrectionMs, status, suggestedTempo));
    }

    private static object BuildOcrEntry(FeedbackContext context, OcrFeedbackRead read, VisionActionReceipt receipt,
        double? expectedPreAnchorMs, double? actualPreAnchorMs, bool strokeClamped,
        double prevCorr, double nextCorr, double prevTempo, double nextTempo, string message, double? suggestedPracticeTempoMs = null) => new
    {
        timestampUtc = DateTimeOffset.UtcNow,
        profileId = context.ProfileId?.ToString() ?? "",
        profileName = context.ProfileName ?? "",
        read.ReceiptId, read.RunId, receipt.ShotToken, read.CaptureTicks, read.ShotType, read.Timing, read.Tempo, read.Distance, read.Coverage, read.RawText,
        receipt.Outcome, receipt.CancellationReason, receipt.ActualStartedTimestamp, receipt.ActualAnchorTimestamp,
        receipt.AnchorLatenessMs, receipt.EligibleForFeedback, receipt.StreamTelemetry,
        actionCorrectionMs = receipt.CorrectionMs, actionTempoCorrectionMs = receipt.TempoCorrectionMs,
        feedbackEligible = read.Disposition is null && read.ShotType != "unrecognized" && receipt.EligibleForFeedback && receipt.Outcome == VisionActionOutcome.Completed && receipt.StreamTelemetry?.State != "unstable",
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
