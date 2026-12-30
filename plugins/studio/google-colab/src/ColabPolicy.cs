using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace AccessRelay.GoogleColab;

internal sealed record ColabPolicy(ImmutableDictionary<ColabWorkload, ImmutableHashSet<string>> EnabledRecipes)
{
    private static readonly Regex IdPattern = new(@"\A[a-z0-9][a-z0-9_.-]{0,79}\z", RegexOptions.Compiled);
    private static readonly Regex HashPattern = new(@"\A[0-9a-fA-F]{64}\z", RegexOptions.Compiled);

    internal static readonly ColabPolicy LocalOnly =
        new(ImmutableDictionary<ColabWorkload, ImmutableHashSet<string>>.Empty);

    internal static bool IsIdentifier(string? value) => !string.IsNullOrEmpty(value) && IdPattern.IsMatch(value);
    internal static bool IsHash(string? value) => !string.IsNullOrEmpty(value) && HashPattern.IsMatch(value);

    internal static bool IsEligibleMlWorkload(ColabWorkload workload) => workload is
        ColabWorkload.VisionTraining or ColabWorkload.VisionExperiment or
        ColabWorkload.PolicyTraining or ColabWorkload.PolicyExperiment or
        ColabWorkload.VoiceTraining or ColabWorkload.VoiceCloning or ColabWorkload.ReferenceSpeech;

    internal static ColabJobUpdate Reject(ColabJob job, ColabFailure reason)
    {
        var offer = job.Fallback == ColabFallback.OfferLocal && IsEligibleMlWorkload(job.Workload) && reason is
            ColabFailure.Unavailable or ColabFailure.NotEnabled or ColabFailure.UsageUnknown or
            ColabFailure.SignInRequired or ColabFailure.AcceleratorUnavailable or ColabFailure.InsufficientUnits
            ? ColabLocalTarget.LocalWorkflow
            : ColabLocalTarget.None;
        return ColabJobUpdate.Reject(job.JobId, reason, offer);
    }

    internal ColabFailure Validate(ColabJob job, bool manifestApproved)
    {
        var failure = ValidateEnvelope(job);
        if (failure != ColabFailure.None) return failure;
        if (!EnabledRecipes.TryGetValue(job.Workload, out var recipes)) return ColabFailure.NotEnabled;
        return manifestApproved && recipes.Contains(job.RecipeId) ? ColabFailure.None : ColabFailure.NotApproved;
    }

    internal static ColabFailure ValidateEnvelope(ColabJob job)
    {
        if (job.SchemaVersion != ColabJob.CurrentVersion || job.JobId == Guid.Empty || job.SessionId == Guid.Empty
            || !Enum.IsDefined(job.Fallback) || !IsIdentifier(job.RecipeId)
            || job.Limits is not { MaxComputeUnits: > 0 } || job.Limits.MaxDuration <= TimeSpan.Zero)
            return ColabFailure.InvalidRequest;

        if (!IsEligibleMlWorkload(job.Workload)) return ColabFailure.LocalOnly;

        if (job.Inputs.IsDefaultOrEmpty || job.Outputs.IsDefaultOrEmpty
            || !ValidArtifacts(job.Inputs) || job.Inputs.Any(a => a.Kind != ColabArtifactKind.ReviewedDataset))
            return ColabFailure.InvalidRequest;

        bool supported = job.Workload switch
        {
            ColabWorkload.VisionTraining or ColabWorkload.PolicyTraining =>
                job.Outputs is [ColabArtifactKind.ModelBundle, ColabArtifactKind.Metrics],
            ColabWorkload.VisionExperiment or ColabWorkload.PolicyExperiment =>
                job.Outputs is [ColabArtifactKind.Metrics] or [ColabArtifactKind.ModelBundle, ColabArtifactKind.Metrics],
            ColabWorkload.VoiceTraining =>
                job.Outputs is [ColabArtifactKind.ModelBundle] or [ColabArtifactKind.ModelBundle, ColabArtifactKind.Metrics],
            ColabWorkload.VoiceCloning or ColabWorkload.ReferenceSpeech =>
                job.Outputs is [ColabArtifactKind.ModelBundle] or [ColabArtifactKind.Metrics],
            _ => false
        };
        return supported ? ColabFailure.None : ColabFailure.InvalidRequest;
    }

    internal static bool ValidArtifacts(ImmutableArray<ColabArtifact> artifacts) =>
        !artifacts.IsDefaultOrEmpty &&
        artifacts.All(a => a is not null && a.Id != Guid.Empty && a.Bytes > 0 && IsHash(a.Sha256)) &&
        artifacts.DistinctBy(a => a.Id).Count() == artifacts.Length;
}
