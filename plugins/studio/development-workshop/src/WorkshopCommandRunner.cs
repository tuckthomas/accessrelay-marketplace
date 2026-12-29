using System.Diagnostics;
using System.Text;
using AccessRelayStudio.Core;

namespace AccessRelay.DevelopmentWorkshop;

public sealed record CommandResult(
    int ExitCode,
    string Stdout,
    string Stderr,
    bool Cancelled,
    bool TimedOut,
    string CommandLine);

internal sealed class WorkshopCommandRunner
{
    private const int MaxCapturedChars = 64 * 1024;
    private readonly Action<WorkspacePluginEvent> _publish;
    private readonly object _gate = new();
    private CancellationTokenSource? _activeJob;

    internal WorkshopCommandRunner(Action<WorkspacePluginEvent> publish)
    {
        _publish = publish;
    }

    internal bool CancelActiveJob()
    {
        lock (_gate)
        {
            if (_activeJob is null) return false;
            _activeJob.Cancel();
            return true;
        }
    }

    internal async Task<CommandResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken externalToken,
        string jobId = "",
        TimeSpan? timeout = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        linked.CancelAfter(timeout ?? TimeSpan.FromMinutes(15));
        if (jobId.Length > 0)
        {
            lock (_gate) _activeJob = linked;
        }

        string display = executable + " " + string.Join(' ', arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        start.Environment["PYTHONUNBUFFERED"] = "1";

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        bool cancelled = false, timedOut = false;

        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
            using var reg = linked.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            });

            var outTask = PumpAsync(process.StandardOutput, stdout, "stdout", jobId, linked.Token);
            var errTask = PumpAsync(process.StandardError, stderr, "stderr", jobId, linked.Token);

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (externalToken.IsCancellationRequested || (jobId.Length > 0 && linked.IsCancellationRequested))
                    cancelled = true;
                else
                    timedOut = true;
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }

            try { await Task.WhenAll(outTask, errTask).ConfigureAwait(false); }
            catch (OperationCanceledException) { }

            int code = cancelled || timedOut ? -1 : process.ExitCode;
            if (jobId.Length > 0)
                _publish(new WorkspacePluginEvent("job.done", new { jobId, exitCode = code, cancelled, timedOut }));
            return new CommandResult(code, stdout.ToString(), stderr.ToString(), cancelled, timedOut, display);
        }
        finally
        {
            if (jobId.Length > 0)
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_activeJob, linked)) _activeJob = null;
                }
            }
        }
    }

    private async Task PumpAsync(StreamReader reader, StringBuilder buffer, string stream, string jobId, CancellationToken ct)
    {
        try
        {
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (buffer.Length < MaxCapturedChars)
                {
                    int room = MaxCapturedChars - buffer.Length;
                    buffer.AppendLine(line.Length <= room ? line : line[..room]);
                }
                if (jobId.Length > 0)
                    _publish(new WorkspacePluginEvent("job.output", new { jobId, stream, line }));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }
}
