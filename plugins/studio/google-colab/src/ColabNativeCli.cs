using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AccessRelay.GoogleColab;

internal sealed record ColabAssignment(string Name, string Endpoint, string Hardware);
internal sealed record ColabDevice(ColabAccelerator Accelerator, int FreeMiB);
internal sealed record ColabCliCheckResult(bool Installed, string ExecutablePath, string VersionOutput, string? Error = null);
internal sealed record ColabSignInStartResult(bool AlreadySignedIn, string? Email = null, bool WaitingForCode = false);

internal interface IColabSignInFlow : IDisposable
{
    bool WaitingForCode { get; }
    Task<ColabSignInStartResult> StartAsync(CancellationToken token);
    Task<string> SubmitCodeAsync(string code, CancellationToken token);
    void ReopenBrowser();
}

/// <summary>
/// Manages google-colab-cli's official remote OAuth2 flow without PowerShell.
/// Stores no authorization code or token; colab.exe persists credentials in Windows Credential Manager.
/// </summary>
internal sealed class ColabSignInSession : IColabSignInFlow
{
    private static readonly Regex GoogleAuthUrl = new(@"https://accounts\.google\.com/\S+", RegexOptions.Compiled);
    private readonly string _executable;
    private readonly string _configFile;
    private readonly string _workDir;
    private readonly Action<string> _openBrowser;
    private Process? _process;
    private Task<string>? _stdoutTask;
    private readonly StringBuilder _stderr = new();
    private string? _authUrl;
    private bool _disposed;

    public bool WaitingForCode => _authUrl is not null && _process is { HasExited: false };

    internal ColabSignInSession(string venvDirectory, string privateDataDir, Action<string>? openBrowser = null)
    {
        _workDir = Path.GetFullPath(privateDataDir);
        Directory.CreateDirectory(_workDir);
        _executable = ColabNativeCli.ResolveExecutable(venvDirectory);
        _configFile = Path.Combine(_workDir, "sessions.json");
        _openBrowser = openBrowser ?? OpenUrlInDefaultBrowser;
    }

    private static void OpenUrlInDefaultBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "accounts.google.com", StringComparison.OrdinalIgnoreCase))
            throw new ColabException(ColabFailure.SignInRequired, "Unexpected sign-in URL returned by CLI.");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public async Task<ColabSignInStartResult> StartAsync(CancellationToken token)
    {
        if (!File.Exists(_executable))
            throw new ColabException(ColabFailure.Unavailable, "Pinned Colab CLI is not installed.");

        var info = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["NO_COLOR"] = "1";
        info.Environment["PYTHONNOUSERSITE"] = "1";
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["PYTHONUNBUFFERED"] = "1";
        info.Environment["COLAB_CLI_ASSIGN_RETRIES"] = "0";
        info.Environment["COLAB_CLI_REQUEST_TIMEOUT"] = "10";
        info.ArgumentList.Add("--config");
        info.ArgumentList.Add(_configFile);
        info.ArgumentList.Add("--auth");
        info.ArgumentList.Add("oauth2");
        info.ArgumentList.Add("whoami");

        var proc = Process.Start(info) ?? throw new ColabException(ColabFailure.Unavailable, "Could not start Colab CLI.");
        _process = proc;
        _stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);

        var urlFound = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                while (await proc.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    lock (_stderr)
                    {
                        if (_stderr.Length < 8192) _stderr.AppendLine(line);
                    }
                    var match = GoogleAuthUrl.Match(line);
                    if (match.Success) urlFound.TrySetResult(match.Value);
                }
            }
            catch (Exception) { }
        }, CancellationToken.None);

        var exitTask = proc.WaitForExitAsync(token);
        using var waitTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        waitTimeout.CancelAfter(TimeSpan.FromSeconds(25));
        var delayTask = Task.Delay(Timeout.Infinite, waitTimeout.Token);

        var winner = await Task.WhenAny(urlFound.Task, exitTask, delayTask).ConfigureAwait(false);
        if (winner == urlFound.Task)
        {
            string url = await urlFound.Task.ConfigureAwait(false);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Host, "accounts.google.com", StringComparison.OrdinalIgnoreCase))
            {
                Dispose();
                throw new ColabException(ColabFailure.SignInRequired, "Unexpected sign-in URL returned by CLI.");
            }
            _authUrl = uri.AbsoluteUri;
            _openBrowser(_authUrl);
            return new ColabSignInStartResult(AlreadySignedIn: false, WaitingForCode: true);
        }

        if (winner == exitTask)
        {
            string stdout = await _stdoutTask.ConfigureAwait(false);
            if (proc.ExitCode == 0 && ColabNativeCli.ExtractIdentityEmail(stdout) is { } email)
            {
                Dispose();
                return new ColabSignInStartResult(AlreadySignedIn: true, Email: email);
            }
            Dispose();
            throw new ColabException(ColabFailure.SignInRequired, "Sign-in did not return a verified OAuth2 account.");
        }

        Dispose();
        throw new ColabException(ColabFailure.TimedOut, "Timed out waiting for Google sign-in prompt from CLI.");
    }

    public async Task<string> SubmitCodeAsync(string code, CancellationToken token)
    {
        if (_disposed || _process is not { HasExited: false } proc || _stdoutTask is null)
            throw new ColabException(ColabFailure.SignInRequired, "No active Google sign-in is waiting for a code.");
        string trimmed = (code ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Contains('\n') || trimmed.Contains('\r'))
            throw new ColabException(ColabFailure.InvalidRequest, "Paste the single-line authorization code shown by Google.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await proc.StandardInput.WriteLineAsync(trimmed.AsMemory(), deadline.Token).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(deadline.Token).ConfigureAwait(false);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            string stdout = await _stdoutTask.ConfigureAwait(false);
            if (proc.ExitCode != 0)
                throw new ColabException(ColabFailure.SignInRequired, "Google rejected the authorization code or sign-in expired. Try again.");
            string? email = ColabNativeCli.ExtractIdentityEmail(stdout);
            if (email is null)
                throw new ColabException(ColabFailure.SignInRequired, "Could not confirm your Google account email after sign-in.");
            return email;
        }
        finally
        {
            _authUrl = null;
            Dispose();
        }
    }

    public void ReopenBrowser()
    {
        if (_authUrl is { Length: > 0 } url) _openBrowser(url);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _authUrl = null;
        try
        {
            if (_process is { HasExited: false } proc) proc.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        try { _process?.Dispose(); } catch (Exception) { }
        _process = null;
    }
}

internal interface IColabRuntime
{
    Task<Guid> IdentityAsync(CancellationToken token);
    Task<ColabAccountUsage> UsageAsync(CancellationToken token);
    Task<ColabAssignment[]> SessionsAsync(CancellationToken token);
    Task AllocateAsync(Guid id, ColabAccelerator accelerator, CancellationToken token);
    Task<ColabDevice> ProbeAsync(Guid id, CancellationToken token);
    Task StopAsync(Guid id, CancellationToken token);
}

internal interface IColabTransferRuntime
{
    Task UploadAsync(Guid id, string localPath, string remotePath, CancellationToken token);
    Task DownloadAsync(Guid id, string remotePath, string localPath, CancellationToken token);
    Task ExecuteFileAsync(Guid id, string localScriptPath, TimeSpan timeout, Action<string>? onProgressLine, CancellationToken token);
    Task RemoveRemoteAsync(Guid id, string remotePath, CancellationToken token);
}

/// <summary>
/// Native Windows adapter for official google-colab-cli==0.8.1 inside a private Python 3.12 venv.
/// No WSL, Linux, Docker, Cloud billing, purchase commands, SSH, Drive mounts, or --all stops.
/// </summary>
internal sealed class ColabNativeCli : IColabRuntime, IColabTransferRuntime, IDisposable
{
    internal const string Pin = "0.8.1";
    private const string ProbeScript = """
        import subprocess
        print("STUDIO_GPU=" + subprocess.check_output(["nvidia-smi", "--query-gpu=name,memory.free", "--format=csv,noheader,nounits"], text=True).strip())
        """;

    private static readonly Regex SafeRemotePath = new(
        @"\A/content/ar-[a-f0-9]{32}(?:-(?:job|chat|rvc|tts)-[a-f0-9]{32}-[a-zA-Z0-9._-]+|/job-[a-f0-9]{32}(?:/[a-zA-Z0-9._-]+)?)\z",
        RegexOptions.Compiled);

    internal static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex AnsiEscape = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    internal enum Command { Version, Identity, Usage, Sessions, New, Device, Stop, Upload, Download, ExecFile, Remove, Logout }

    private readonly string _executable;
    private readonly string _configFile;
    private readonly string _workDir;
    private readonly string _subscriber;
    private readonly Guid _account;
    private readonly TimeProvider _clock;
    private volatile bool _versionVerified;
    // Large transfers must never queue a budget or ownership check behind an upload.
    private readonly ColabCliWorker _checks = new();
    private readonly ColabCliWorker _files = new();

    public void Dispose()
    {
        _checks.Dispose();
        _files.Dispose();
    }

    internal string ExecutablePath => _executable;
    internal string ConfigFile => _configFile;

    internal ColabNativeCli(string venvDirectory, string privateDataDir, string subscriber, Guid account, TimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(venvDirectory) || string.IsNullOrWhiteSpace(privateDataDir)
            || account == Guid.Empty || !subscriber.Contains('@') || subscriber.Any(char.IsWhiteSpace))
            throw new ColabException(ColabFailure.InvalidRequest);
        _workDir = Path.GetFullPath(privateDataDir);
        Directory.CreateDirectory(_workDir);
        _executable = ResolveExecutable(venvDirectory);
        _configFile = Path.Combine(_workDir, "sessions.json");
        _subscriber = subscriber;
        _account = account;
        _clock = clock;
    }

    internal static string ResolveExecutable(string venvDirectory) =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Path.GetFullPath(venvDirectory), "Scripts", "colab.exe")
            : Path.Combine(Path.GetFullPath(venvDirectory), "bin", "colab");

    internal static string Name(Guid id) => "ar-" + id.ToString("N");

    internal static bool ValidLocalPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && !path.Contains('\0');

    internal static bool ValidRemotePath(Guid id, string? path) =>
        id != Guid.Empty && !string.IsNullOrWhiteSpace(path) && SafeRemotePath.IsMatch(path) &&
        (path.StartsWith("/content/" + Name(id) + "-job-", StringComparison.Ordinal) ||
         path.StartsWith("/content/" + Name(id) + "-chat-", StringComparison.Ordinal) ||
         path.StartsWith("/content/" + Name(id) + "-rvc-", StringComparison.Ordinal) ||
         path.StartsWith("/content/" + Name(id) + "-tts-", StringComparison.Ordinal) ||
         path.StartsWith("/content/" + Name(id) + "/", StringComparison.Ordinal));

    internal static string[] Arguments(
        Command command,
        Guid id = default,
        ColabAccelerator gpu = default,
        string? localPath = null,
        string? remotePath = null,
        int timeoutSeconds = 15) =>
        command switch
        {
            Command.Version => ["version"],
            Command.Identity => ["whoami"],
            Command.Usage => ["usage"],
            Command.Sessions => ["sessions"],
            Command.New when id != Guid.Empty && gpu != ColabAccelerator.Unspecified && Enum.IsDefined(gpu)
                => ["new", "--session", Name(id), "--gpu", gpu.ToString()],
            Command.Device when id != Guid.Empty => ["exec", "--session", Name(id), "--timeout", "15"],
            Command.Stop when id != Guid.Empty => ["stop", "--session", Name(id)],
            Command.Upload when id != Guid.Empty && ValidLocalPath(localPath) && ValidRemotePath(id, remotePath)
                => ["upload", "--session", Name(id), localPath!, remotePath!],
            Command.Download when id != Guid.Empty && ValidLocalPath(localPath) && ValidRemotePath(id, remotePath)
                => ["download", "--session", Name(id), remotePath!, localPath!],
            Command.ExecFile when id != Guid.Empty && ValidLocalPath(localPath) && timeoutSeconds is >= 1 and <= 86400
                => ["exec", "--session", Name(id), "--timeout", timeoutSeconds.ToString(CultureInfo.InvariantCulture), "--file", localPath!],
            Command.Remove when id != Guid.Empty && ValidRemotePath(id, remotePath)
                => ["rm", "--session", Name(id), remotePath!],
            Command.Logout => ["logout"],
            _ => throw new ColabException(ColabFailure.InvalidRequest)
        };

    internal static string? FindUvExecutable()
    {
        string exeName = OperatingSystem.IsWindows() ? "uv.exe" : "uv";
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    internal static async Task<ColabCliCheckResult> CheckInstalledAsync(string venvDirectory, CancellationToken token)
    {
        string exe = ResolveExecutable(venvDirectory);
        if (!File.Exists(exe))
            return new(false, exe, "", $"Pinned CLI {Pin} is not installed in {venvDirectory}. Click 'Install pinned CLI (0.8.1)' to set it up natively on Windows.");
        try
        {
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            info.Environment["NO_COLOR"] = "1";
            info.Environment["PYTHONNOUSERSITE"] = "1";
            info.ArgumentList.Add("version");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            using var proc = Process.Start(info) ?? throw new IOException("Could not start colab CLI.");
            proc.StandardInput.Close();
            string stdout = (await proc.StandardOutput.ReadToEndAsync(deadline.Token).ConfigureAwait(false)).Trim();
            string stderr = (await proc.StandardError.ReadToEndAsync(deadline.Token).ConfigureAwait(false)).Trim();
            await proc.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            if (proc.ExitCode != 0)
                return new(false, exe, stdout, string.IsNullOrWhiteSpace(stderr) ? "CLI version check failed." : stderr);
            bool ok = stdout == "Version: " + Pin;
            return new(ok, exe, stdout, ok ? null : $"Expected 'Version: {Pin}', found '{stdout}'.");
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return new(false, exe, "", ex.Message);
        }
    }

    /// <summary>Provisions a private Python 3.12 venv and installs pinned google-colab-cli==0.8.1 natively via uv.</summary>
    internal static async Task<ColabCliCheckResult> ProvisionVenvAsync(string venvDirectory, CancellationToken token)
    {
        string? uv = FindUvExecutable();
        if (uv is null)
            return new(false, ResolveExecutable(venvDirectory), "", "uv was not found on PATH. Install uv from https://docs.astral.sh/uv/ and retry.");

        string fullVenv = Path.GetFullPath(venvDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(fullVenv) ?? fullVenv);

        async Task<(int Code, string Stdout, string Stderr)> RunUv(string[] args, TimeSpan timeout)
        {
            var info = new ProcessStartInfo(uv)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
            using var proc = Process.Start(info) ?? throw new IOException("Could not start uv.");
            proc.StandardInput.Close();
            var o = proc.StandardOutput.ReadToEndAsync(deadline.Token);
            var e = proc.StandardError.ReadToEndAsync(deadline.Token);
            await proc.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return (proc.ExitCode, (await o).Trim(), (await e).Trim());
        }

        try
        {
            var python = Path.Combine(fullVenv, OperatingSystem.IsWindows() ? "Scripts\\python.exe" : "bin/python");
            if (!File.Exists(python))
            {
                var created = await RunUv(["venv", "--python", "3.12", fullVenv], TimeSpan.FromMinutes(2)).ConfigureAwait(false);
                if (created.Code != 0)
                    return new(false, ResolveExecutable(fullVenv), "", $"Failed creating Python 3.12 venv: {created.Stderr}");
            }
            var installed = await RunUv(["pip", "install", "--python", python, $"google-colab-cli=={Pin}"], TimeSpan.FromMinutes(5)).ConfigureAwait(false);
            if (installed.Code != 0)
                return new(false, ResolveExecutable(fullVenv), "", $"Failed installing google-colab-cli=={Pin}: {installed.Stderr}");
            return await CheckInstalledAsync(fullVenv, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return new(false, ResolveExecutable(fullVenv), "", ex.Message);
        }
    }

    internal ProcessStartInfo BuildInvocation(
        Command command,
        Guid id = default,
        ColabAccelerator gpu = default,
        string? localPath = null,
        string? remotePath = null,
        int timeoutSeconds = 15)
    {
        var info = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        // Keep inherited Windows Credential Manager/system environment intact while pinning CLI safety flags.
        info.Environment["NO_COLOR"] = "1";
        info.Environment["PYTHONNOUSERSITE"] = "1";
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["COLAB_CLI_ASSIGN_RETRIES"] = "0";
        info.Environment["COLAB_CLI_REQUEST_TIMEOUT"] = "10";
        info.ArgumentList.Add("--config");
        info.ArgumentList.Add(_configFile);
        info.ArgumentList.Add("--auth");
        info.ArgumentList.Add("oauth2");
        foreach (var arg in Arguments(command, id, gpu, localPath, remotePath, timeoutSeconds))
            info.ArgumentList.Add(arg);
        return info;
    }

    private async Task<string> RunAsync(
        Command command,
        CancellationToken token,
        Guid id = default,
        ColabAccelerator gpu = default,
        string? localPath = null,
        string? remotePath = null,
        int timeoutSeconds = 15,
        Action<string>? onLine = null)
    {
        if (!File.Exists(_executable)) throw new ColabException(ColabFailure.Unavailable, "Pinned Colab CLI is not installed.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        var maxWait = command switch
        {
            Command.New => TimeSpan.FromSeconds(90),
            Command.ExecFile => TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds + 30, 30, 86400)),
            Command.Upload or Command.Download => TimeSpan.FromMinutes(10),
            _ => TimeSpan.FromSeconds(45)
        };
        deadline.CancelAfter(maxWait);
        var ct = deadline.Token;
        ct.ThrowIfCancellationRequested();
        var invocation = BuildInvocation(command, id, gpu, localPath, remotePath, timeoutSeconds);
        var worker = command switch
        {
            Command.Version or Command.Identity or Command.Usage or Command.Sessions => _checks,
            Command.Upload or Command.Download or Command.Remove => _files,
            _ => null
        };
        if (worker is not null)
        {
            var reply = await worker.InvokeAsync(invocation, ct).ConfigureAwait(false);
            if (reply.Code != 0)
            {
                var failure = ExitFailure(command, reply.Error);
                string? detail = SanitizeFailureDetail(reply.Error);
                throw detail is null ? new ColabException(failure) : new ColabException(failure, detail);
            }
            return reply.Output.Trim();
        }
        using var process = Process.Start(invocation)
            ?? throw new ColabException(ColabFailure.Unavailable);
        using var registration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var output = DrainAsync(process.StandardOutput, ct, onLine);
        var errors = DrainAsync(process.StandardError, ct, null, allowTruncation: command == Command.ExecFile);
        try
        {
            if (command == Command.Device) await process.StandardInput.WriteLineAsync(ProbeScript.AsMemory(), ct).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var stdout = await output.ConfigureAwait(false);
            var stderr = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                var failure = ExitFailure(command, stderr);
                string? detail = SanitizeFailureDetail(stderr);
                throw detail is null ? new ColabException(failure) : new ColabException(failure, detail);
            }
            return stdout.Trim();
        }
        finally { deadline.Cancel(); }
    }

    internal static string? SanitizeFailureDetail(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return null;
        string cleaned = AnsiEscape.Replace(stderr, "");
        var lines = cleaned.ReplaceLineEndings("\n").Split('\n');
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;
            string collapsed = Regex.Replace(trimmed, @"\s+", " ");
            return collapsed.Length > 240 ? collapsed[..240] : collapsed;
        }
        return null;
    }

    internal static ColabFailure ExitFailure(Command command, string stderr) =>
        command == Command.Identity || stderr.Contains("Authentication expired", StringComparison.OrdinalIgnoreCase)
            ? ColabFailure.SignInRequired
            : command == Command.New && stderr.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
                ? ColabFailure.AcceleratorUnavailable
                : ColabFailure.Unavailable;

    private static async Task<string> DrainAsync(StreamReader stream, CancellationToken token, Action<string>? onLine, bool allowTruncation = false)
    {
        var buffer = new char[2048];
        var text = new StringBuilder();
        var line = new StringBuilder();
        int n;
        while ((n = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (allowTruncation)
            {
                if (text.Length + n > 65536)
                {
                    int keep = Math.Min(text.Length, 32768);
                    text.Remove(0, text.Length - keep);
                }
                text.Append(buffer, 0, n);
            }
            else if (text.Length <= 65536)
            {
                text.Append(buffer, 0, n);
            }
            if (onLine is null) continue;
            for (int i = 0; i < n; i++)
            {
                char ch = buffer[i];
                if (ch == '\n')
                {
                    if (line.Length > 0) { onLine(line.ToString().TrimEnd('\r')); line.Clear(); }
                }
                else if (line.Length < 1024) line.Append(ch);
            }
        }
        if (onLine is not null && line.Length > 0) onLine(line.ToString().TrimEnd('\r'));
        if (text.Length > 65536 && onLine is null && !allowTruncation) throw new ColabException(ColabFailure.Unavailable);
        return text.ToString();
    }

    public async Task<Guid> IdentityAsync(CancellationToken token)
    {
        if (!_versionVerified)
        {
            if (await RunAsync(Command.Version, token).ConfigureAwait(false) != "Version: " + Pin)
                throw new ColabException(ColabFailure.Unavailable);
            _versionVerified = true;
        }
        return MatchesIdentity(await RunAsync(Command.Identity, token).ConfigureAwait(false), _subscriber)
            ? _account : Guid.Empty;
    }

    internal static string? ExtractIdentityEmail(string output)
    {
        const string promptPrefix = "Enter the authorization code:";
        var lines = output.ReplaceLineEndings("\n").Split('\n')
            .Select(line => line.StartsWith(promptPrefix, StringComparison.Ordinal)
                ? line[promptPrefix.Length..].TrimStart()
                : line)
            .ToArray();
        string[] Values(string key) => lines.Where(s => s.StartsWith(key, StringComparison.Ordinal))
            .Select(s => s[key.Length..].Trim()).ToArray();
        return Values("Auth provider:") is ["oauth2"] && Values("Email:") is [var email] &&
               email.Contains('@') && !email.Any(char.IsWhiteSpace)
            ? email
            : null;
    }

    internal static string[] FilterAdvisoryLines(string text)
    {
        var kept = new List<string>();
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (Regex.IsMatch(line, @"\A\[colab\] Pruned [0-9]+ stale local session\(s\)\.\z") ||
                line.StartsWith("[colab] A new version of Colab CLI is available:", StringComparison.Ordinal) ||
                line == "[colab] You can run 'colab update --install' to upgrade in place." ||
                Regex.IsMatch(line, @"\A\[colab\] Run '.+' to update\.\z") ||
                line.StartsWith("[colab] Notice:", StringComparison.Ordinal) ||
                line.StartsWith("[colab] To silence this check,", StringComparison.Ordinal))
                continue;
            kept.Add(line);
        }
        return kept.ToArray();
    }

    internal static bool IsAllocationReady(string output) =>
        FilterAdvisoryLines(output).Any(line => line == "[colab] Session READY.");

    internal static bool MatchesIdentity(string output, string subscriber) =>
        ExtractIdentityEmail(output) is { } email &&
        string.Equals(email, subscriber, StringComparison.OrdinalIgnoreCase);

    internal static async Task LogoutAsync(string venvDirectory, string privateDataDir, CancellationToken token)
    {
        string exe = ResolveExecutable(venvDirectory);
        if (!File.Exists(exe)) return;
        string workDir = Path.GetFullPath(privateDataDir);
        Directory.CreateDirectory(workDir);
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["NO_COLOR"] = "1";
        info.Environment["PYTHONNOUSERSITE"] = "1";
        info.Environment["PYTHONUTF8"] = "1";
        info.ArgumentList.Add("--config");
        info.ArgumentList.Add(Path.Combine(workDir, "sessions.json"));
        info.ArgumentList.Add("--auth");
        info.ArgumentList.Add("oauth2");
        info.ArgumentList.Add("logout");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var proc = Process.Start(info) ?? throw new ColabException(ColabFailure.Unavailable);
        proc.StandardInput.Close();
        _ = proc.StandardOutput.ReadToEndAsync(deadline.Token);
        _ = proc.StandardError.ReadToEndAsync(deadline.Token);
        await proc.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        if (proc.ExitCode != 0)
            throw new ColabException(ColabFailure.Unavailable, "Failed to clear Google sign-in from Windows Credential Manager.");
    }

    public async Task<ColabAccountUsage> UsageAsync(CancellationToken token) =>
        ParseUsage(await RunAsync(Command.Usage, token).ConfigureAwait(false), _clock.GetUtcNow());

    internal static ColabAccountUsage ParseUsage(string text, DateTimeOffset now)
    {
        string filtered = string.Join('\n', FilterAdvisoryLines(text));
        var match = Regex.Match(filtered,
            @"\ACurrent balance: ([0-9]{1,12}(?:\.[0-9]{1,8})?) compute units\nUsage rate: ([0-9]{1,12}(?:\.[0-9]{1,8})?)/hr\nActive assignments: ([0-9]{1,7})\z");
        if (!match.Success) throw new ColabException(ColabFailure.UsageUnknown);
        return new(decimal.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            decimal.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture), now);
    }

    public async Task<ColabAssignment[]> SessionsAsync(CancellationToken token) =>
        ParseSessions(await RunAsync(Command.Sessions, token).ConfigureAwait(false));

    internal static ColabAssignment[] ParseSessions(string text)
    {
        var lines = FilterAdvisoryLines(text);
        // Observed verbatim strings in google-colab-cli 0.8.1 session.py.
        if (lines is ["[colab] No active sessions found on server."] or ["[colab] No active sessions."])
            return [];
        var sessions = new List<ColabAssignment>();
        foreach (var line in lines)
        {
            var match = Regex.Match(line,
                @"\A\[([^\]\r\n]+)\] ([^|\s]+) \| Hardware: ([^|\r\n]+) \| Shape: [^|\r\n]+ \| Variant: (GPU|TPU|DEFAULT)\z");
            if (!match.Success || match.Groups[4].Value != "GPU" &&
                Enum.IsDefined(typeof(ColabAccelerator), match.Groups[3].Value))
                throw new ColabException(ColabFailure.UsageUnknown);
            sessions.Add(new(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value));
        }
        if (sessions.Count == 0 || sessions.DistinctBy(a => a.Endpoint).Count() != sessions.Count)
            throw new ColabException(ColabFailure.UsageUnknown);
        return sessions.ToArray();
    }

    public async Task AllocateAsync(Guid id, ColabAccelerator accelerator, CancellationToken token)
    {
        string output = await RunAsync(Command.New, token, id, accelerator).ConfigureAwait(false);
        if (!IsAllocationReady(output))
            throw new ColabException(ColabFailure.Unavailable);
    }

    public async Task<ColabDevice> ProbeAsync(Guid id, CancellationToken token) =>
        ParseDevice(await RunAsync(Command.Device, token, id).ConfigureAwait(false));

    internal static ColabDevice ParseDevice(string output)
    {
        var match = Regex.Match(output,
            @"\ASTUDIO_GPU=(?:NVIDIA |Tesla )?(T4|L4|A100|H100|G4)(?:[- ][^,\r\n]+)?,\s*([0-9]{1,7})\z");
        if (!match.Success || match.Groups[2].Value.All(c => c == '0'))
            throw new ColabException(ColabFailure.AcceleratorUnavailable);
        return new(Enum.Parse<ColabAccelerator>(match.Groups[1].Value),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    public Task StopAsync(Guid id, CancellationToken token) => RunAsync(Command.Stop, token, id);

    public async Task UploadAsync(Guid id, string localPath, string remotePath, CancellationToken token)
        => _ = await RunAsync(Command.Upload, token, id, localPath: localPath, remotePath: remotePath).ConfigureAwait(false);

    public async Task DownloadAsync(Guid id, string remotePath, string localPath, CancellationToken token)
        => _ = await RunAsync(Command.Download, token, id, localPath: localPath, remotePath: remotePath).ConfigureAwait(false);

    public async Task ExecuteFileAsync(Guid id, string localScriptPath, TimeSpan timeout,
        Action<string>? onProgressLine, CancellationToken token)
    {
        int seconds = Math.Clamp((int)Math.Ceiling(timeout.TotalSeconds), 1, 86400);
        _ = await RunAsync(Command.ExecFile, token, id, localPath: localScriptPath, timeoutSeconds: seconds, onLine: onProgressLine).ConfigureAwait(false);
    }

    public async Task RemoveRemoteAsync(Guid id, string remotePath, CancellationToken token)
        => _ = await RunAsync(Command.Remove, token, id, remotePath: remotePath).ConfigureAwait(false);
}
