using System.Collections.Immutable;

namespace AccessRelay.GoogleColab;

internal enum ColabWorkload
{
    Unknown,
    VisionTraining,
    VisionExperiment,
    PolicyTraining,
    PolicyExperiment,
    // Strictly local-only workloads (never offloaded to Colab).
    VoiceCloning,
    ReferenceSpeech,
    VoiceTraining,
    LiveConversion,
    VoiceCommands,
    GameplayInference,
    XboxAudio
}

internal enum ColabTransferPhase
{
    Idle, Staging, Uploading, Executing, Downloading, Validating, CleaningUp, Completed, Failed, Cancelled
}

internal enum ColabSessionState { Disconnected, Ready, Starting, Running, Stopping, Stopped, CleanupUnconfirmed }
internal enum ColabCleanup { None, Pending, Confirmed, Unconfirmed }
internal enum ColabJobState { Rejected, Running, Completed, Cancelled, Failed }
internal enum ColabFallback { Stop, OfferLocal }
internal enum ColabLocalTarget { None, LocalWorkflow }
internal enum ColabArtifactKind { Unknown, ReviewedDataset, ModelBundle, Metrics }

internal enum ColabFailure
{
    None, Unavailable, LocalOnly, NotEnabled, InvalidRequest, NotApproved, WrongSession,
    UsageUnknown, InsufficientUnits, Busy, Duplicate, Cancelled, UnknownJob, CleanupRequired,
    SignInRequired, AcceleratorUnavailable, TimedOut, TransferFailed, ExecutionFailed
}

internal enum ColabAccelerator { Unspecified, T4, L4, A100, H100, G4 }

internal sealed record ColabArtifact(Guid Id, ColabArtifactKind Kind, long Bytes, string Sha256);
internal sealed record ColabLimits(decimal MaxComputeUnits, TimeSpan MaxDuration);
internal sealed record ColabStagedFile(string RelativePath, long Bytes, string Sha256, string Category);

internal sealed record ColabUploadPreview(
    Guid ManifestId,
    string ManifestSha256,
    ColabWorkload Workload,
    string RecipeId,
    int FileCount,
    long TotalBytes,
    ImmutableArray<string> Categories,
    string DestinationAccountLabel,
    ImmutableArray<ColabStagedFile> Files);

internal sealed record ColabJob(
    int SchemaVersion,
    Guid JobId,
    Guid SessionId,
    ColabWorkload Workload,
    string RecipeId,
    ImmutableArray<ColabArtifact> Inputs,
    ColabLimits Limits,
    ImmutableArray<ColabArtifactKind> Outputs,
    ColabFallback Fallback = ColabFallback.Stop)
{
    internal const int CurrentVersion = 1;
}

internal sealed record ColabAccountUsage(decimal Balance, decimal UnitsPerHour, int ActiveAssignments, DateTimeOffset ObservedAt);

internal sealed record ColabStatus(
    ColabSessionState State,
    Guid? SessionId,
    Guid? ActiveJobId,
    ColabAccountUsage? AccountUsage,
    ColabCleanup Cleanup,
    ColabFailure Failure = ColabFailure.None);

internal sealed record ColabJobUpdate(
    Guid JobId,
    ColabJobState State,
    ColabFailure Failure,
    int Percent,
    decimal? EstimatedJobUnits,
    ImmutableArray<ColabArtifact> Results,
    ColabLocalTarget LocalOffer = ColabLocalTarget.None)
{
    internal static ColabJobUpdate Reject(Guid id, ColabFailure failure, ColabLocalTarget offer = ColabLocalTarget.None) =>
        new(id, ColabJobState.Rejected, failure, 0, null, [], offer);
}

internal sealed record ColabStartRequest(ColabAccelerator Accelerator, ColabLimits Limits, decimal ReserveUnits);

internal sealed class ColabException(ColabFailure reason, string? detail = null) : Exception(detail ?? reason.ToString())
{
    internal ColabFailure Reason { get; } = reason;
}
