using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.GoogleColab;

public sealed partial class GoogleColabPlugin
{
    public async Task<object> GetComputeStatusAsync(bool refreshBalance, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (refreshBalance && !Settings.LocalOnly)
        {
            var mgrToRefresh = EnsureManager();
            await mgrToRefresh.RefreshAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate) _lastRefreshedAt = _clock.GetUtcNow();
        }

        ColabPluginSettings s;
        IColabController? mgr;
        ColabTransferPhase phase;
        string phaseMsg;
        string? err;
        DateTimeOffset? refreshed;
        lock (_gate)
        {
            s = _settings;
            mgr = _manager;
            phase = _lastPhase;
            phaseMsg = _lastPhaseMessage;
            err = _lastError;
            refreshed = _lastRefreshedAt;
        }

        var snapshot = (mgr as ColabOwnerClient)?.Read();
        var status = snapshot?.Status ?? mgr?.GetStatus() ?? new ColabStatus(
            ColabSessionState.Disconnected, null, null, null, ColabCleanup.None,
            s.LocalOnly ? ColabFailure.NotEnabled : ColabFailure.Unavailable);

        return new
        {
            providerId = PluginId,
            providerName = Name,
            signedIn = !string.IsNullOrWhiteSpace(s.SubscriberEmailLabel),
            localOnly = s.LocalOnly,
            accelerator = s.Accelerator,
            includedAllowanceConfirmed = s.IncludedAllowanceConfirmed,
            includedUnitsAllowance = s.IncludedUnitsAllowance,
            sessionUnitCeiling = s.SessionUnitCeiling,
            reserveUnits = s.ReserveUnits,
            maxDurationMinutes = s.MaxDurationMinutes,
            state = status.State.ToString(),
            sessionId = status.SessionId,
            activeJobId = status.ActiveJobId,
            cleanup = status.Cleanup.ToString(),
            failure = status.Failure.ToString(),
            accountUsage = status.AccountUsage is { } u ? new
            {
                balance = u.Balance,
                unitsPerHour = u.UnitsPerHour,
                activeAssignments = u.ActiveAssignments,
                observedAt = u.ObservedAt
            } : null,
            estimatedAccountHours = mgr?.EstimatedAccountHours,
            cleanupInstructions = mgr?.CleanupInstructions,
            lastRefreshedAt = refreshed,
            backgroundTraining = mgr is ColabOwnerClient,
            jobSessionId = snapshot?.JobSessionId,
            jobRecipeId = snapshot?.JobRecipeId,
            jobId = snapshot?.Job?.JobId,
            jobState = snapshot?.Job?.State.ToString(),
            jobFailure = snapshot?.Job?.Failure.ToString(),
            percent = snapshot?.Job?.Percent ?? 0,
            checkpointEpoch = snapshot?.CheckpointEpoch,
            phase = (snapshot?.Phase?.Phase ?? phase).ToString(),
            phaseMessage = snapshot?.Phase?.Message ?? phaseMsg,
            lastError = err,
            usesExistingUnitsOnly = true,
            noAutomaticPurchases = true
        };
    }

    public IReadOnlyList<object> ListTrainingRecipes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ListRecipes();
    }

    public async Task<object> StartComputeSessionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            var s = Settings;
            if (s.LocalOnly) throw new InvalidOperationException("Google Colab is in local-only mode. Enable remote use in Development first.");
            var mgr = EnsureManager();
            var accel = Enum.Parse<ColabAccelerator>(s.Accelerator, ignoreCase: true);
            var req = new ColabStartRequest(accel, new(s.SessionUnitCeiling, TimeSpan.FromMinutes(s.MaxDurationMinutes)), s.ReserveUnits);
            await mgr.StartAsync(req, cancellationToken).ConfigureAwait(false);
            return await GetComputeStatusAsync(refreshBalance: false, cancellationToken).ConfigureAwait(false);
        }
        catch (ColabException ex) { throw new InvalidOperationException(ex.Message, ex); }
    }

    public async Task<object> StopComputeSessionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_manager is not null)
        {
            var st = _manager.GetStatus();
            if (st.SessionId is Guid sid) await _manager.StopAsync(sid).ConfigureAwait(false);
        }
        return await GetComputeStatusAsync(refreshBalance: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<object> PreviewTrainingJobAsync(JsonElement args, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            EnforceConfiguredCeilings(args);
            var raw = await PreviewUploadAsync(args, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(raw, Json));
            var r = doc.RootElement;
            return new
            {
                recipeId = r.GetProperty("recipeId").GetString(),
                workload = r.GetProperty("workload").GetString(),
                auditPassed = r.GetProperty("auditPassed").GetBoolean(),
                auditSummary = r.GetProperty("auditSummary").GetString(),
                fileCount = r.GetProperty("fileCount").GetInt32(),
                totalBytes = r.GetProperty("totalBytes").GetInt64(),
                categories = r.GetProperty("categories").Clone(),
                signedIn = !string.IsNullOrWhiteSpace(Settings.SubscriberEmailLabel),
                manifestSha256 = r.GetProperty("manifestSha256").GetString(),
                resumeEpoch = r.GetProperty("resumeEpoch").Clone(),
                checkpointBytes = r.GetProperty("checkpointBytes").Clone(),
                epochs = r.GetProperty("epochs").GetInt32(),
                maxDurationMinutes = r.GetProperty("maxDurationMinutes").GetInt32(),
                maxComputeUnits = r.GetProperty("maxComputeUnits").GetDecimal(),
                candidateOnly = true,
                note = "Candidates download to a separate folder and never replace active models automatically."
            };
        }
        catch (ColabException ex) { throw new InvalidOperationException(ex.Message, ex); }
    }

    public async Task<object> SubmitTrainingJobAsync(JsonElement args, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            if (!Bool(args, "uploadConsent", false))
                throw new InvalidDataException("Set uploadConsent=true after reviewing the preview before submitting a training job.");
            EnforceConfiguredCeilings(args);
            var raw = await SubmitJobAsync(args, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(raw, Json));
            var r = doc.RootElement;
            return new
            {
                jobId = r.GetProperty("jobId").GetString(),
                sessionId = r.GetProperty("sessionId").GetString(),
                recipeId = r.GetProperty("recipeId").GetString(),
                state = r.GetProperty("state").GetString(),
                failure = r.GetProperty("failure").GetString(),
                percent = r.GetProperty("percent").GetInt32(),
                localOffer = r.GetProperty("localOffer").GetString(),
                candidateOnly = true
            };
        }
        catch (ColabException ex) { throw new InvalidOperationException(ex.Message, ex); }
    }

    public Task<object> ObserveTrainingJobAsync(JsonElement args, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var (sid, jid) = ReadIds(args);
        if (_manager is null)
            return Task.FromResult<object>(new { jobId = jid, sessionId = sid, state = "UnknownJob", failure = "UnknownJob", percent = 0, candidateReady = false });
        var u = _manager.Observe(sid, jid);
        bool candidateReady = u.State == ColabJobState.Completed && ResolveCandidateDirectoryForJob(jid) is not null;
        return Task.FromResult<object>(new
        {
            jobId = u.JobId,
            sessionId = sid,
            state = u.State.ToString(),
            failure = u.Failure.ToString(),
            percent = u.Percent,
            estimatedJobUnits = u.EstimatedJobUnits,
            localOffer = u.LocalOffer.ToString(),
            resultsCount = u.Results.Length,
            candidateReady,
            candidateId = candidateReady ? jid.ToString("N") : null
        });
    }

    public async Task<object> CancelTrainingJobAsync(JsonElement args, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var (sid, jid) = ReadIds(args);
        if (_manager is null) return new { jobId = jid, sessionId = sid, state = "UnknownJob", failure = "UnknownJob" };
        var u = await _manager.CancelAsync(sid, jid).ConfigureAwait(false);
        return new { jobId = u.JobId, sessionId = sid, state = u.State.ToString(), failure = u.Failure.ToString() };
    }

    public async Task<object> EvaluateTrainingCandidateAsync(JsonElement args, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string rawJobId = Str(args, "jobId");
        if (!Guid.TryParse(rawJobId, out var jobId) || jobId == Guid.Empty)
            throw new InvalidDataException("Provide a valid candidate jobId.");
        string candidateDir = ResolveCandidateDirectoryForJob(jobId)
            ?? throw new InvalidDataException("No downloaded candidate directory was found for the supplied jobId.");

        var dict = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["candidateDirectory"] = candidateDir,
            ["datasetPath"] = Str(args, "datasetPath"),
            ["split"] = Str(args, "split", "test")
        };
        var raw = await EvaluateCandidateAsync(JsonSerializer.SerializeToElement(dict), cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(raw, Json));
        var r = doc.RootElement;
        return new
        {
            jobId,
            passed = r.GetProperty("passed").GetBoolean(),
            backend = r.GetProperty("backend").GetString(),
            split = r.GetProperty("split").GetString(),
            top1Accuracy = r.TryGetProperty("top1Accuracy", out var t1) && t1.ValueKind == JsonValueKind.Number ? t1.GetDouble() : (double?)null,
            baselineTop1Accuracy = r.TryGetProperty("baselineTop1Accuracy", out var b1) && b1.ValueKind == JsonValueKind.Number ? b1.GetDouble() : (double?)null,
            top1AccuracyDelta = r.TryGetProperty("top1AccuracyDelta", out var d1) && d1.ValueKind == JsonValueKind.Number ? d1.GetDouble() : (double?)null,
            outOfZoneRequests = r.TryGetProperty("outOfZoneRequests", out var oz) && oz.ValueKind == JsonValueKind.Number ? oz.GetInt32() : (int?)null,
            illegalMaskedRequests = r.TryGetProperty("illegalMaskedRequests", out var il) && il.ValueKind == JsonValueKind.Number ? il.GetInt32() : (int?)null,
            promotionApproved = false,
            error = r.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? er.GetString() : null
        };
    }

    private void EnforceConfiguredCeilings(JsonElement args)
    {
        var s = Settings;
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("maxComputeUnits", out var cuProp) && cuProp.TryGetDecimal(out var reqUnits))
        {
            if (reqUnits > s.SessionUnitCeiling)
                throw new InvalidDataException($"Requested maxComputeUnits ({reqUnits}) exceeds configured Studio ceiling ({s.SessionUnitCeiling}).");
        }
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("maxDurationMinutes", out var durProp) && durProp.TryGetInt32(out var reqMinutes))
        {
            if (reqMinutes > s.MaxDurationMinutes)
                throw new InvalidDataException($"Requested maxDurationMinutes ({reqMinutes}) exceeds configured Studio limit ({s.MaxDurationMinutes}).");
        }
    }

    private string? ResolveCandidateDirectoryForJob(Guid jobId)
    {
        string? fromWorker = _worker?.GetPublishedOutput(jobId)?.PublishedDirectory;
        if (!string.IsNullOrWhiteSpace(fromWorker) && Directory.Exists(fromWorker))
            return fromWorker;

        if (!Directory.Exists(_outputDir)) return null;
        string outputRoot = Path.GetFullPath(_outputDir);
        string prefix = outputRoot.EndsWith(Path.DirectorySeparatorChar) ? outputRoot : outputRoot + Path.DirectorySeparatorChar;
        string needle = jobId.ToString("N");
        foreach (string dir in Directory.EnumerateDirectories(outputRoot))
        {
            string full = Path.GetFullPath(dir);
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileName(full);
            if (name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, jobId.ToString(), StringComparison.OrdinalIgnoreCase))
                return full;
        }
        return null;
    }
}
