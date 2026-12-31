using System.Diagnostics;
using System.Text.Json;

namespace AccessRelay.GoogleColab;

/// <summary>Keep imports warm for the pinned CLI. Each call still goes through its normal
/// entry point with a fresh account, client, session store and command context.</summary>
internal sealed class ColabCliWorker : IDisposable
{
    internal sealed record Reply(int Code, string Output, string Error);

    // The CLI may prompt on expired authentication. Never let it read another request as input.
    // No shell, listener, saved credentials or replay of interrupted operations.
    private const string Runner = """
        import contextlib, io, json, logging, sys
        from importlib.metadata import version
        if version("google-colab-cli") != sys.argv[1]:
            raise SystemExit(2)
        from colab_cli import cli, common
        requests, replies = sys.stdin, sys.stdout
        sys.stdin = io.StringIO("")
        for line in requests:
            args = json.loads(line)
            if args[0] != "--config" or args[2:4] != ["--auth", "oauth2"] or args[4] not in (
                    "version", "whoami", "usage", "sessions", "upload", "download", "rm"):
                raise SystemExit(2)
            stdout, stderr, code = io.StringIO(), io.StringIO(), 0
            common.state.__init__()
            sys.argv = ["colab", *args]
            log = logging.getLogger()
            previous = list(log.handlers)
            with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                try:
                    cli.main()
                except SystemExit as ex:
                    code = int(ex.code or 0)
                except Exception:
                    code = 1
                finally:
                    for handler in list(log.handlers):
                        if handler not in previous:
                            log.removeHandler(handler)
                            handler.close()
            out, err = stdout.getvalue(), stderr.getvalue()
            if len(out) > 65536 or len(err) > 65536:
                raise SystemExit(2)
            print(json.dumps(dict(Code=code, Output=out, Error=err)), file=replies, flush=True)
        """;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private bool _disposed;

    private static Process Start(ProcessStartInfo info)
    {
        info.FileName = Path.Combine(Path.GetDirectoryName(info.FileName)!,
            OperatingSystem.IsWindows() ? "python.exe" : "python");
        info.ArgumentList.Clear();
        foreach (var arg in new[] { "-I", "-u", "-X", "utf8", "-c", Runner, ColabNativeCli.Pin })
            info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new ColabException(ColabFailure.Unavailable);
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        return process;
    }

    internal async Task<Reply> InvokeAsync(ProcessStartInfo info, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var request = JsonSerializer.Serialize(info.ArgumentList);
            if (_process is { HasExited: true }) Close();
            var process = _process ??= Start(info);
            using var registration = ct.Register(() => Terminate(process));
            await process.StandardInput.WriteLineAsync(request.AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            var line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (line is null || line.Length > 1_048_576)
                throw new ColabException(ColabFailure.Unavailable, "The Colab CLI worker exited or returned an oversized response.");
            return JsonSerializer.Deserialize<Reply>(line) ?? throw new ColabException(ColabFailure.Unavailable);
        }
        catch
        {
            // A late reply must never be mistaken for the next command's result.
            Close();
            ct.ThrowIfCancellationRequested();
            throw;
        }
        finally { _gate.Release(); }
    }

    private void Close()
    {
        using var process = _process;
        _process = null;
        if (process is not null) Terminate(process);
    }

    private static void Terminate(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        _gate.Wait();
        try { _disposed = true; Close(); }
        finally { _gate.Release(); }
    }
}
