using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

/// <summary>Qualify a HUD result against the controller action that produced it.</summary>
internal sealed class ShotFeedbackLearningGate
{
    private string _lastRun = "";
    private long _lastReceipt;
    internal void Reset() { _lastRun = ""; _lastReceipt = 0; }
    internal static bool ValidBackupOutput(VisionActionReceipt receipt, long captureTicks, double toleranceMs) =>
        receipt.UsedTimingBackup && !receipt.UsedCaptureGapTiming && receipt.Outcome == VisionActionOutcome.Completed &&
        receipt.ActualStartedTimestamp > 0 && receipt.ActualStartedTimestamp <= receipt.ActualAnchorTimestamp &&
        receipt.ActualAnchorTimestamp <= receipt.CompletedTimestamp && receipt.CompletedTimestamp <= captureTicks &&
        receipt.AnchorLatenessMs is { } delay && double.IsFinite(delay) && Math.Abs(delay) <= toleranceMs;

    internal string? Check(VisionActionReceipt receipt, OcrFeedbackRead read, double? backupToleranceMs = null)
    {
        if (read.ReceiptId != receipt.Id || read.RunId != receipt.RunId)
            return "The HUD result belongs to a different shot.";
        if (receipt.RunId == _lastRun && receipt.Id <= _lastReceipt)
            return "Duplicate or superseded feedback cannot change timing.";
        _lastRun = receipt.RunId; _lastReceipt = receipt.Id;
        if (read.Disposition is not null) return read.Disposition;
        if (receipt.Outcome != VisionActionOutcome.Completed) return "The action was cancelled. Feedback is diagnostic only.";
        if (receipt.UsedCaptureGapTiming) return "Video paused during this shot. Timing unchanged.";
        if (receipt.UsedTimingBackup)
        {
            if (backupToleranceMs is null) return "Backup timing was used. Live timing unchanged.";
            if (!ValidBackupOutput(receipt, read.CaptureTicks, backupToleranceMs.Value))
                return "Backup timing was used but local output timing was not validated. Timing unchanged.";
        }
        else if (!receipt.EligibleForFeedback) return "Local output timing was not validated. Timing unchanged.";
        if (read.ShotType == "unrecognized") return "Feedback was not recognized reliably; timing unchanged.";
        if (receipt.StreamDelayChanging) return "Stream delay is settling. Waiting for a stable shot before tuning.";
        if (receipt.StreamTelemetry?.CanAdapt != true)
            return receipt.StreamTelemetry?.Message ?? "No stream-health evidence for this shot; automatic tuning is paused.";
        return null;
    }
}
