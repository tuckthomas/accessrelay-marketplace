using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace AccessRelay.GoogleColab;

// Only this process holds the allowance ledger and the cancellation tokens for an accepted job.
// Studio can disappear, be upgraded, or reconnect without opening a second runtime.
internal sealed record ColabOwnerOptions(
    string Directory, Guid Account, string Subscriber, string Venv, ColabSubscription Subscription,
    ColabWorkload[] Enabled, ColabStartRequest Start)
{
    public string ControlPath() => Path.Combine(Directory, "training-control");
    public string ChannelFile() => Path.Combine(ControlPath(), "active");
    public string StatusPath() => Path.Combine(Directory, "training-status.json");
    public string LockPath() => Path.Combine(Directory, "training-owner.lock");
    public string Fingerprint() => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
}

internal sealed record ColabOwnerSnapshot(
    Guid Account, int ProcessId, DateTimeOffset UpdatedAt, ColabStatus Status, string? CleanupInstructions,
    Guid? JobSessionId, string? JobRecipeId, ColabJobUpdate? Job, ColabPhaseUpdate? Phase, int? CheckpointEpoch);

internal enum ColabOperation { Refresh, Start, Submit, Stop, Cancel, Reconcile, Detach }
internal sealed record ColabCommand(
    string Owner, ColabOperation Operation, Guid SessionId = default, Guid JobId = default,
    ColabWorkerRequest? Request = null, bool Manual = false);
internal sealed record ColabReply(ColabStatus Status, ColabJobUpdate? Job = null, ColabFailure Error = ColabFailure.None);

// Bounded messages. The owner starts on an anonymous stdin pipe, and a short-lived mailbox
// in the existing private plugin directory lets a new Studio instance reconnect. Atomic renames
// guarantee no partial reads. A fresh random directory per generation prevents replay after exit.
internal static class ColabWire
{
    private const int MaximumBytes = 2 * 1024 * 1024;

    internal static async Task SendAsync<T>(Stream stream, T message, CancellationToken token)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(message);
        if (data.Length > MaximumBytes) throw new InvalidDataException();
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, data.Length);
        await stream.WriteAsync(size, token).ConfigureAwait(false);
        await stream.WriteAsync(data, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    internal static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is < 1 or > MaximumBytes) throw new InvalidDataException();
        byte[] data = new byte[size];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException();
    }

    internal static async Task PublishAsync<T>(string path, T message, CancellationToken token)
    {
        string temp = path + ".tmp";
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await SendAsync(stream, message, token).ConfigureAwait(false);
            await RenameAsync(temp, path, token).ConfigureAwait(false);
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    private static bool SharingViolation(IOException e) => (e.HResult & 65535) is 32 or 33;

    // A Windows directory scan can see a new name before the rename handle closes.
    // Retry only local handle contention, never an accepted command or a remote request.
    internal static async Task RenameAsync(string source, string target, CancellationToken token)
    {
        for (int i = 0; ; i++)
        {
            try { File.Move(source, target); return; }
            catch (IOException e) when (i < 40 && SharingViolation(e)) { await Task.Delay(50, token).ConfigureAwait(false); }
        }
    }

    internal static async Task<T> ReadFileAsync<T>(string path, CancellationToken token)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                return await ReadAsync<T>(input, token).ConfigureAwait(false);
            }
            catch (IOException e) when (i < 40 && SharingViolation(e)) { await Task.Delay(50, token).ConfigureAwait(false); }
        }
    }
}

internal sealed class ColabOwner
{
    private readonly ColabOwnerOptions _options;
    private readonly ColabSessionManager _sessions;
    private readonly ColabWorker _worker;
    private readonly object _gate = new();
    private Guid? _sessionId;
    private Guid? _jobId;
    private string? _recipeId;
    private ColabPhaseUpdate? _phase;
    private ColabJobUpdate? _terminal;
    private int? _epoch;
    private bool _exit;

    internal ColabOwner(ColabOwnerOptions options, IColabRuntime runtime, IColabTransferRuntime transfer)
    {
        _options = options;
        var catalog = ColabRecipeCatalog.Default;
        _worker = new ColabWorker(transfer, catalog, new(), TimeProvider.System, update =>
        {
            lock (_gate)
            {
                _phase = update;
                if (update.CheckpointEpoch is int epoch) _epoch = epoch;
            }
        });
        _sessions = new(runtime, new ColabLedger(Path.Combine(options.Directory, "ledger")),
            options.Subscription, catalog.ToPolicy(options.Enabled), _worker, TimeProvider.System);
        // Only a new, admitted job supersedes the last result. Balance refreshes and
        // a fresh owner must not hide a completed candidate, cancellation or failure.
        if (new ColabOwnerClient(options, "").Read() is { Job: { } prior } previous)
        {
            _sessionId = previous.JobSessionId;
            _recipeId = previous.JobRecipeId;
            _epoch = previous.CheckpointEpoch;
            _terminal = prior.State == ColabJobState.Running
                ? prior with { State = ColabJobState.Failed, Failure = ColabFailure.CleanupRequired }
                : prior;
        }
    }

    private ColabOwnerSnapshot Snapshot()
    {
        lock (_gate)
        {
            var st = _sessions.GetStatus();
            var update = _sessionId is Guid sid && _jobId is Guid jid ? _sessions.Observe(sid, jid) : _terminal;
            if (update?.Failure == ColabFailure.UnknownJob) update = _terminal;
            var phase = _phase;
            if (update is { State: ColabJobState.Completed or ColabJobState.Failed or ColabJobState.Cancelled })
            {
                _terminal = update;
                var stage = update.State switch
                {
                    ColabJobState.Completed => ColabTransferPhase.Completed,
                    ColabJobState.Cancelled => ColabTransferPhase.Cancelled,
                    _ => ColabTransferPhase.Failed
                };
                phase = new(update.JobId, stage, update.Percent, stage switch
                {
                    ColabTransferPhase.Completed => "Candidate downloaded and validated.",
                    ColabTransferPhase.Cancelled => "Training cancelled.",
                    _ => $"Training stopped ({update.Failure})."
                });
            }
            return new(_options.Account, Environment.ProcessId, DateTimeOffset.UtcNow, st, _sessions.CleanupInstructions,
                _sessionId, _recipeId, update, phase, _epoch);
        }
    }

    private void Publish()
    {
        lock (_gate)
        {
            string path = _options.StatusPath();
            // Only replace whole snapshots. UI readers explicitly allow replacement.
            var snapshot = Snapshot();
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(snapshot));
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }

    private async Task HeartbeatAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(token))
        {
            try { Publish(); }
            catch (IOException) { } // Reporting must never disable budget enforcement.
            catch (UnauthorizedAccessException) { }
        }
    }

    private bool Valid(ColabWorkerRequest request)
    {
        var job = request.Job;
        var bundle = request.Bundle;
        var recipe = ColabRecipeCatalog.Default.Find(job.RecipeId);
        var stage = new DirectoryInfo(bundle.StagingDirectory);
        var archive = new FileInfo(bundle.ArchivePath);
        string root = _options.Directory;
        return recipe is not null && ColabPolicy.ValidateEnvelope(job) == ColabFailure.None
            && job.Inputs.Length == 1 && job.Inputs[0] == bundle.Artifact
            && job.Limits.MaxComputeUnits <= _options.Start.Limits.MaxComputeUnits
            && job.Limits.MaxDuration <= _options.Start.Limits.MaxDuration
            && request.ReuseInputs == (_options.Subscription.ReuseIdleLimit > TimeSpan.Zero)
            && bundle.Preview.RecipeId == job.RecipeId && bundle.Preview.Workload == job.Workload
            && ColabPolicy.IsHash(bundle.Preview.ManifestSha256)
            && bundle.Preview.TotalBytes <= recipe.MaxTotalBytes && bundle.Preview.FileCount <= recipe.MaxFileCount
            && string.Equals(bundle.Preview.DestinationAccountLabel, _options.Subscriber, StringComparison.OrdinalIgnoreCase)
            && stage.Exists && stage.Name.StartsWith("stage-", StringComparison.Ordinal)
            && Guid.TryParseExact(stage.Name[6..], "N", out _)
            && stage.Parent?.FullName == Path.Combine(root, "staging")
            && !stage.Parent.Attributes.HasFlag(FileAttributes.ReparsePoint)
            && !stage.Attributes.HasFlag(FileAttributes.ReparsePoint)
            && archive.FullName == Path.Combine(stage.FullName, "inputs.zip")
            && archive.Exists && !archive.Attributes.HasFlag(FileAttributes.ReparsePoint)
            && archive.Length == bundle.Artifact.Bytes
            && request.OutputRoot == Path.Combine(root, "candidates")
            && request.QuarantineRoot == Path.Combine(root, "quarantine");
    }

    private async Task<ColabReply> ExecuteAsync(ColabCommand command)
    {
        if (command.Owner != _options.Fingerprint())
            throw new ColabException(ColabFailure.WrongSession);
        Snapshot(); // Capture terminal state before a refresh clears in-memory observations.
        switch (command.Operation)
        {
            case ColabOperation.Refresh:
                return new(await _sessions.RefreshAsync());
            case ColabOperation.Start:
                using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                {
                    return new(await _sessions.StartAsync(_options.Start, limit.Token));
                }
            case ColabOperation.Submit:
                if (command.Request is not { } request || !Valid(request))
                    throw new ColabException(ColabFailure.NotApproved);
                var accepted = await _sessions.SubmitTrainingAsync(request, CancellationToken.None);
                if (accepted.State == ColabJobState.Running)
                {
                    lock (_gate)
                    {
                        _sessionId = request.Job.SessionId;
                        _jobId = request.Job.JobId;
                        _recipeId = request.Job.RecipeId;
                        _terminal = null;
                        if (_phase?.JobId != _jobId) _phase = null;
                        _epoch = request.Resume?.Epoch;
                    }
                }
                return new(_sessions.GetStatus(), accepted);
            case ColabOperation.Cancel:
                var result = await _sessions.CancelAsync(command.SessionId, command.JobId);
                return new(_sessions.GetStatus(), result);
            case ColabOperation.Stop:
                return new(await _sessions.StopAsync(command.SessionId));
            case ColabOperation.Reconcile:
                return new(await _sessions.ReconcileAsync(command.Manual));
            case ColabOperation.Detach:
                var current = _sessions.GetStatus();
                if (current.ActiveJobId is not null) return new(current);
                _exit = true;
                return new(current.SessionId is Guid id && current.State == ColabSessionState.Running
                    ? await _sessions.StopAsync(id) : current);
            default:
                throw new ColabException(ColabFailure.InvalidRequest);
        }
    }

    private async Task ServeAsync(string path)
    {
        using (var receive = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            await ColabWire.RenameAsync(path, Path.ChangeExtension(path, ".claimed"), receive.Token);
        var claimed = Path.ChangeExtension(path, ".claimed");
        var command = await ColabWire.ReadFileAsync<ColabCommand>(claimed, CancellationToken.None);
        File.Delete(claimed);
        ColabReply reply;
        try { reply = await ExecuteAsync(command); }
        catch (ColabException e) { reply = new(_sessions.GetStatus(), Error: e.Reason); }
        catch (Exception) { reply = new(_sessions.GetStatus(), Error: ColabFailure.Unavailable); }
        Publish();
        using var send = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await ColabWire.PublishAsync(Path.ChangeExtension(path, ".reply"), reply, send.Token);
    }

    internal async Task RunAsync()
    {
        using var stop = new CancellationTokenSource();
        var heartbeat = HeartbeatAsync(stop.Token);
        string generation = Guid.NewGuid().ToString("N");
        string channel = Path.Combine(_options.ControlPath(), generation);
        try
        {
            Publish();
            Directory.CreateDirectory(channel);
            if (new DirectoryInfo(_options.ControlPath()).LinkTarget != null) throw new InvalidDataException();
            File.WriteAllText(_options.ChannelFile() + ".tmp", generation);
            File.Move(_options.ChannelFile() + ".tmp", _options.ChannelFile(), true);
            long lastRequest = Stopwatch.GetTimestamp();
            while (!_exit)
            {
                string? path = Directory.EnumerateFiles(channel, "*.request")
                    .FirstOrDefault(p => Guid.TryParseExact(Path.GetFileNameWithoutExtension(p), "N", out _));
                if (path == null)
                {
                    if (_sessions.GetStatus().State != ColabSessionState.Running &&
                        Stopwatch.GetElapsedTime(lastRequest) > TimeSpan.FromSeconds(30)) break;
                    await Task.Delay(150);
                    continue;
                }
                try { await ServeAsync(path); }
                catch (Exception e) when (e is IOException or InvalidDataException or JsonException or OperationCanceledException or UnauthorizedAccessException)
                {
                    // A caller leaving during admission never owns an accepted job.
                    try { File.Delete(path); } catch (IOException) { }
                }
                lastRequest = Stopwatch.GetTimestamp();
            }
        }
        finally
        {
            stop.Cancel();
            try { await heartbeat; } catch (OperationCanceledException) { }
            await _sessions.DisposeAsync();
            Publish();
            File.Delete(_options.ChannelFile());
            // The reply to detach may still be in transit.
            for (int i = 0; i < 10 && Directory.Exists(channel) && Directory.EnumerateFiles(channel, "*.reply").Any(); i++)
                await Task.Delay(100);
            ColabStaging.TryDeleteDirectory(channel);
        }
    }

    public static async Task<int> Main(string[] args)
    {
        if (args is not ["--training-owner"]) return 2;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var options = await ColabWire.ReadAsync<ColabOwnerOptions>(Console.OpenStandardInput(), timeout.Token);
            if (!Path.IsPathFullyQualified(options.Directory) || options.Account != options.Subscription.Account ||
                options.Account == Guid.Empty) return 2;
            using var lease = File.Open(options.LockPath(), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var cli = new ColabNativeCli(options.Venv, options.Directory, options.Subscriber,
                options.Account, TimeProvider.System);
            await new ColabOwner(options, cli, cli).RunAsync();
            return 0;
        }
        catch (Exception) { return 1; } // Never print account info, paths or CLI output to a parent console.
    }
}
