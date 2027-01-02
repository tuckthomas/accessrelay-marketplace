using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace AccessRelay.GoogleColab;

internal sealed class ColabOwnerClient : IColabController
{
    private readonly ColabOwnerOptions _options;
    private readonly string _packageDirectory;
    private readonly Func<CancellationToken, Task>? _start;
    private readonly bool _detachOnDispose;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    internal ColabOwnerClient(ColabOwnerOptions options, string packageDirectory, Func<CancellationToken, Task>? start = null, bool detachOnDispose = true)
    {
        _options = options;
        _packageDirectory = packageDirectory;
        _start = start;
        _detachOnDispose = detachOnDispose;
    }

    internal bool IsOwnerRunning => OwnerRunning();

    private bool OwnerRunning()
    {
        if (!File.Exists(_options.LockPath())) return false;
        try
        {
            using var file = File.Open(_options.LockPath(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        }
        catch (IOException) { return true; }
    }

    private static bool Exited(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; } // Fall back to the lease and heartbeat.
    }

    internal ColabOwnerSnapshot? Read()
    {
        try
        {
            using var input = new FileStream(_options.StatusPath(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length > 1024 * 1024) return null;
            var snapshot = JsonSerializer.Deserialize<ColabOwnerSnapshot>(input);
            if (snapshot is null || snapshot.Account != _options.Account) return null;
            if (snapshot.Status.State is ColabSessionState.Starting or ColabSessionState.Running or ColabSessionState.Stopping
                && (DateTimeOffset.UtcNow - snapshot.UpdatedAt > TimeSpan.FromSeconds(30) ||
                    Exited(snapshot.ProcessId) || !OwnerRunning()))
            {
                return snapshot with
                {
                    Status = new(ColabSessionState.CleanupUnconfirmed, null, null, null,
                        ColabCleanup.Unconfirmed, ColabFailure.CleanupRequired),
                    Job = snapshot.Job is { State: ColabJobState.Running } job
                        ? job with { State = ColabJobState.Failed, Failure = ColabFailure.CleanupRequired }
                        : snapshot.Job,
                    Phase = null,
                    CleanupInstructions = "The training worker stopped responding. Refresh and reconcile the owned runtime before starting another."
                };
            }
            return snapshot;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private async Task LaunchAsync(CancellationToken token)
    {
        if (_start is not null) { await _start(token); return; }
        // Studio loads an already-verified assembly from a stream. Use the matching module
        // from its installed package, never a same-named file on the working-directory search path.
        var assembly = typeof(ColabOwner).Assembly;
        string dll = !string.IsNullOrEmpty(_packageDirectory)
            ? Path.Combine(_packageDirectory, "runtime", assembly.GetName().Name + ".dll")
            : assembly.Location;
        using var stream = File.OpenRead(dll);
        using var reader = new PEReader(stream);
        var metadata = reader.GetMetadataReader();
        if (metadata.GetGuid(metadata.GetModuleDefinition().Mvid) != assembly.ManifestModule.ModuleVersionId)
            throw new ColabException(ColabFailure.Unavailable, "The installed Colab worker differs from the loaded provider. Refresh add-ons.");
        string runtime = Path.Combine(_options.Directory, "training.runtimeconfig.json");
        string tmp = runtime + "." + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(tmp,
            """{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""", token).ConfigureAwait(false);
        File.Move(tmp, runtime, true);
        string dotnet = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe")
            : "dotnet";
        if (OperatingSystem.IsWindows() && !File.Exists(dotnet))
            throw new ColabException(ColabFailure.Unavailable, "Install the 64-bit .NET 10 runtime for background training.");
        var start = new ProcessStartInfo(dotnet)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            WorkingDirectory = _options.Directory,
            ArgumentList = { "exec", "--runtimeconfig", runtime, dll, "--training-owner" }
        };
        using var process = Process.Start(start) ?? throw new ColabException(ColabFailure.Unavailable);
        await ColabWire.SendAsync(process.StandardInput.BaseStream, _options, token).ConfigureAwait(false);
        process.StandardInput.Close();
    }

    private string? Channel(bool requireOwner = true)
    {
        try
        {
            if (requireOwner && !OwnerRunning() || !File.Exists(_options.ChannelFile()) ||
                !Guid.TryParseExact(File.ReadAllText(_options.ChannelFile()), "N", out var generation)) return null;
            var dir = new DirectoryInfo(Path.Combine(_options.ControlPath(), generation.ToString("N")));
            return dir.Exists && dir.LinkTarget == null && dir.Parent!.LinkTarget == null ? dir.FullName : null;
        }
        catch (IOException) { return null; }
    }

    private async Task<ColabReply> CallAsync(ColabOperation operation, CancellationToken token = default,
        Guid session = default, Guid job = default, ColabWorkerRequest? request = null, bool manual = false)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            var ct = deadline.Token;
            string? abandoned = null;
            // After forced termination Windows may signal process exit before releasing
            // the exclusive lease. Never send a command to that generation's mailbox.
            long started = Stopwatch.GetTimestamp();
            while (OwnerRunning() && Read() is { } prior && Exited(prior.ProcessId))
            {
                abandoned = Channel(requireOwner: false);
                if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(5)) throw new TimeoutException();
                await Task.Delay(75, ct).ConfigureAwait(false);
            }
            if (!OwnerRunning())
            {
                if (operation == ColabOperation.Detach) return new(GetStatus());
                abandoned = Channel(requireOwner: false);
                await LaunchAsync(ct).ConfigureAwait(false);
            }
            started = Stopwatch.GetTimestamp();
            string? channel;
            while ((channel = Channel()) is null || abandoned == channel)
            {
                if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(15)) throw new TimeoutException();
                await Task.Delay(75, ct).ConfigureAwait(false);
            }
            string path = Path.Combine(channel, Guid.NewGuid().ToString("N") + ".request");
            string reply = Path.ChangeExtension(path, ".reply");
            var command = new ColabCommand(_options.Fingerprint(), operation, session, job, request, manual);
            await ColabWire.PublishAsync(path, command, ct).ConfigureAwait(false);
            // Never retry a command after a lost acknowledgement. The owner publishes
            // accepted work independently, so reopening Studio can observe it.
            try
            {
                while (!File.Exists(reply))
                {
                    if (!OwnerRunning() && !File.Exists(reply)) throw new IOException();
                    await Task.Delay(75, ct).ConfigureAwait(false);
                }
                var result = await ColabWire.ReadFileAsync<ColabReply>(reply, ct).ConfigureAwait(false);
                if (result.Error != ColabFailure.None) throw new ColabException(result.Error);
                return result;
            }
            finally
            {
                try { File.Delete(path); File.Delete(reply); } catch (IOException) { }
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            throw new ColabException(ColabFailure.Unavailable, $"Cannot connect to the Colab training worker ({e.GetType().Name}: {e.HResult}). Check the .NET 10 runtime and refresh status before retrying.");
        }
        finally { _gate.Release(); }
    }

    public string? CleanupInstructions => Read()?.CleanupInstructions;
    public decimal? EstimatedAccountHours => GetStatus().AccountUsage is { UnitsPerHour: > 0 } usage &&
        DateTimeOffset.UtcNow - usage.ObservedAt < TimeSpan.FromMinutes(1) ? usage.Balance / usage.UnitsPerHour : null;
    public ColabStatus GetStatus() => Read()?.Status ?? new(ColabSessionState.Disconnected, null, null, null, ColabCleanup.None);

    public ColabJobUpdate Observe(Guid sessionId, Guid jobId) =>
        Read() is { Job: { } job } snapshot && snapshot.JobSessionId == sessionId && job.JobId == jobId
            ? job : ColabJobUpdate.Reject(jobId, ColabFailure.UnknownJob);

    public async Task<ColabStatus> RefreshAsync(CancellationToken token = default) =>
        (await CallAsync(ColabOperation.Refresh, token).ConfigureAwait(false)).Status;

    public async Task<ColabStatus> StartAsync(ColabStartRequest request, CancellationToken cancellationToken = default)
    {
        if (request != _options.Start) throw new ColabException(ColabFailure.NotApproved);
        return (await CallAsync(ColabOperation.Start, cancellationToken).ConfigureAwait(false)).Status;
    }

    public async Task<ColabJobUpdate> SubmitTrainingAsync(ColabWorkerRequest request, CancellationToken cancellationToken) =>
        (await CallAsync(ColabOperation.Submit, cancellationToken, request: request).ConfigureAwait(false)).Job
            ?? throw new ColabException(ColabFailure.Unavailable);

    public async Task<ColabJobUpdate> CancelAsync(Guid sessionId, Guid jobId) =>
        (await CallAsync(ColabOperation.Cancel, session: sessionId, job: jobId).ConfigureAwait(false)).Job
            ?? throw new ColabException(ColabFailure.Unavailable);

    public async Task<ColabStatus> StopAsync(Guid sessionId) =>
        (await CallAsync(ColabOperation.Stop, session: sessionId).ConfigureAwait(false)).Status;

    public async Task<ColabStatus> ReconcileAsync(bool manualCleanupConfirmed = false) =>
        (await CallAsync(ColabOperation.Reconcile, manual: manualCleanupConfirmed).ConfigureAwait(false)).Status;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (!_detachOnDispose || GetStatus().ActiveJobId is not null || !OwnerRunning()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await CallAsync(ColabOperation.Detach, timeout.Token).ConfigureAwait(false);
            while (OwnerRunning()) await Task.Delay(30, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ColabException or OperationCanceledException) { }
    }
}
