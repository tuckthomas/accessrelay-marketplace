using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using AccessRelay.GoogleColab;
using AccessRelay.GoogleColab.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

string? dataDir = null;
string? marketplaceRoot = null;
string? pythonExe = null;
var remaining = new List<string>();

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--data-dir" when i + 1 < args.Length:
            dataDir = args[++i];
            break;
        case "--marketplace-root" when i + 1 < args.Length:
            marketplaceRoot = args[++i];
            break;
        case "--python" when i + 1 < args.Length:
            pythonExe = args[++i];
            break;
        default:
            remaining.Add(args[i]);
            break;
    }
}

if (remaining.Count > 0 && remaining[0] == "--self-test")
{
    return await SelfTest.RunAsync();
}

var config = ColabMcpConfig.Resolve(dataDir, marketplaceRoot, pythonExe);

if (remaining.Count > 0 && remaining[0] == "--cli")
{
    return await RunCliAsync(config, remaining.Skip(1).ToList());
}

if (remaining.Count > 0)
{
    Console.Error.WriteLine("Usage: AccessRelay.GoogleColab.Mcp [--data-dir <path>] [--marketplace-root <path>] [--python <path>] [--cli <command> ... | --self-test]");
    return 2;
}

using var service = new ColabMcpService(config);
ColabMcpHost.Initialize(service);

var builder = Host.CreateApplicationBuilder();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<ColabMcpTools>(ColabMcpService.JsonOptions)
    .WithResources<ColabMcpResources>();

await builder.Build().RunAsync();
return 0;

static async Task<int> RunCliAsync(ColabMcpConfig config, List<string> cliArgs)
{
    if (cliArgs.Count == 0 || cliArgs[0] is "--help" or "-h" or "help")
    {
        Console.WriteLine("Commands: status [--refresh] | recipes | candidates | preview --recipe <id> --dataset <path> [--epochs N] [--max-minutes N] [--max-units N] [--cache-in-drive] | start-session | submit --recipe <id> --dataset <path> --manifest-sha256 <hex> --upload-consent [--epochs N] [--max-minutes N] [--max-units N] [--cache-in-drive] | run-job --recipe <id> --dataset <path> --manifest-sha256 <hex> --upload-consent [--epochs N] [--max-minutes N] [--max-units N] [--cache-in-drive] | observe [--session <guid>] [--job <guid>] | cancel [--session <guid>] [--job <guid>] | stop-session | reconcile [--manual]");
        return 0;
    }

    string command = cliArgs[0];
    var flags = ParseFlags(cliArgs.Skip(1).ToList());
    using var service = new ColabMcpService(config);
    try
    {
        JsonElement result = command switch
        {
            "status" => await service.GetStatusAsync(flags.Has("refresh"), CancellationToken.None),
            "recipes" => service.ListRecipes(),
            "candidates" => service.ListCandidates(),
            "preview" => await service.PreviewJobAsync(
                flags.Require("recipe"),
                flags.Require("dataset"),
                flags.Int("epochs", 10),
                flags.Int("max-minutes", 30),
                flags.Decimal("max-units", 2m),
                flags.Has("cache-in-drive"),
                CancellationToken.None),
            "start-session" => await service.StartSessionAsync(CancellationToken.None),
            "submit" => await service.SubmitJobAsync(
                flags.Require("recipe"),
                flags.Require("dataset"),
                flags.Require("manifest-sha256"),
                flags.Int("epochs", 10),
                flags.Int("max-minutes", 30),
                flags.Decimal("max-units", 2m),
                flags.Has("upload-consent"),
                flags.Has("cache-in-drive"),
                CancellationToken.None),
            "run-job" => await RunJobEndToEndAsync(
                service,
                flags.Require("recipe"),
                flags.Require("dataset"),
                flags.Require("manifest-sha256"),
                flags.Int("epochs", 10),
                flags.Int("max-minutes", 30),
                flags.Decimal("max-units", 2m),
                flags.Has("upload-consent"),
                flags.Has("cache-in-drive")),
            "observe" => await service.ObserveJobAsync(flags.Get("session"), flags.Get("job"), CancellationToken.None),
            "cancel" => await service.CancelJobAsync(flags.Get("session"), flags.Get("job"), CancellationToken.None),
            "stop-session" => await service.StopSessionAsync(CancellationToken.None),
            "reconcile" => await service.ReconcileAsync(flags.Has("manual"), CancellationToken.None),
            _ => throw new InvalidDataException($"Unknown CLI command '{command}'.")
        };
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(ColabMcpService.JsonOptions) { WriteIndented = true }));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(JsonSerializer.Serialize(new { error = ex.GetType().Name, message = ex.Message }, ColabMcpService.JsonOptions));
        return 1;
    }
}

static async Task<JsonElement> RunJobEndToEndAsync(
    ColabMcpService service,
    string recipeId,
    string datasetPath,
    string manifestSha256,
    int epochs,
    int maxMinutes,
    decimal maxUnits,
    bool uploadConsent,
    bool cacheInDrive)
{
    if (!uploadConsent)
        throw new InvalidDataException("Pass --upload-consent after reviewing the preview before starting a GPU session.");

    var started = await service.StartSessionAsync(CancellationToken.None);
    string? startState = started.TryGetProperty("state", out var ss) && ss.ValueKind == JsonValueKind.String ? ss.GetString() : null;
    string? sessionId = started.TryGetProperty("sessionId", out var sid) && sid.ValueKind == JsonValueKind.String ? sid.GetString() : null;
    if (startState != "Running" || string.IsNullOrWhiteSpace(sessionId))
        throw new InvalidOperationException($"Failed to start Colab session (state={startState}): {started.GetRawText()}");

    Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] session started: {sessionId}");

    string? jobId = null;
    JsonElement lastObserve = default;
    bool hasObserve = false;
    try
    {
        var submitted = await service.SubmitJobAsync(
            recipeId, datasetPath, manifestSha256, epochs, maxMinutes, maxUnits,
            uploadConsent: true, cacheInDrive, CancellationToken.None);
        string? submitState = submitted.TryGetProperty("state", out var js) && js.ValueKind == JsonValueKind.String ? js.GetString() : null;
        jobId = submitted.TryGetProperty("jobId", out var jid) && jid.ValueKind == JsonValueKind.String ? jid.GetString() : null;
        if (submitState != "Running" || string.IsNullOrWhiteSpace(jobId))
            throw new InvalidOperationException($"Failed to submit training job (state={submitState}): {submitted.GetRawText()}");

        Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] job submitted: {jobId}");

        string? lastKey = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            lastObserve = await service.ObserveJobAsync(sessionId, jobId, CancellationToken.None);
            hasObserve = true;
            string obsState = lastObserve.TryGetProperty("state", out var os) && os.ValueKind == JsonValueKind.String ? os.GetString()! : "";
            string obsPhase = lastObserve.TryGetProperty("phase", out var op) && op.ValueKind == JsonValueKind.String ? op.GetString()! : "";
            int obsPct = lastObserve.TryGetProperty("percent", out var pct) && pct.TryGetInt32(out var pv) ? pv : 0;
            string obsEpoch = lastObserve.TryGetProperty("checkpointEpoch", out var ep) && ep.ValueKind == JsonValueKind.Number ? ep.GetInt32().ToString(CultureInfo.InvariantCulture) : "-";
            string obsMsg = lastObserve.TryGetProperty("phaseMessage", out var pm) && pm.ValueKind == JsonValueKind.String ? pm.GetString()! : "";

            string key = $"{obsState}|{obsPhase}|{obsPct}|{obsEpoch}|{obsMsg}";
            if (key != lastKey)
            {
                Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] phase={obsPhase} state={obsState} pct={obsPct}% epoch={obsEpoch} msg={obsMsg}");
                lastKey = key;
            }

            if (obsState is "Completed" or "Failed" or "Cancelled")
                break;
        }
        while (await timer.WaitForNextTickAsync(CancellationToken.None));
    }
    finally
    {
        try
        {
            var cur = await service.GetStatusAsync(refreshBalance: false, CancellationToken.None);
            string? curState = cur.TryGetProperty("state", out var cs) && cs.ValueKind == JsonValueKind.String ? cs.GetString() : null;
            bool hasSession = cur.TryGetProperty("sessionId", out var csid) && csid.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(csid.GetString());
            if (curState == "Running" || hasSession)
            {
                Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] stopping Colab session...");
                await service.StopSessionAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] stop-session warning: {ex.Message}");
        }
    }

    var finalStatus = await service.GetStatusAsync(refreshBalance: true, CancellationToken.None);
    return JsonSerializer.SerializeToElement(new
    {
        sessionId,
        jobId,
        job = hasObserve ? (JsonElement?)lastObserve : null,
        finalStatus
    }, ColabMcpService.JsonOptions);
}

static CliFlags ParseFlags(List<string> args)
{
    var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < args.Count; i++)
    {
        string token = args[i];
        if (!token.StartsWith("--", StringComparison.Ordinal))
            throw new InvalidDataException($"Unexpected argument '{token}'.");
        string key = token[2..];
        if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            map[key] = args[++i];
        else
            map[key] = null;
    }
    return new CliFlags(map);
}

sealed class CliFlags(Dictionary<string, string?> values)
{
    public bool Has(string key) => values.ContainsKey(key);
    public string? Get(string key) => values.TryGetValue(key, out var v) ? v : null;
    public string Require(string key)
    {
        if (!values.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v))
            throw new InvalidDataException($"Missing required option --{key}.");
        return v;
    }
    public int Int(string key, int fallback)
    {
        if (!values.TryGetValue(key, out var v) || v is null) return fallback;
        return int.Parse(v, CultureInfo.InvariantCulture);
    }
    public decimal Decimal(string key, decimal fallback)
    {
        if (!values.TryGetValue(key, out var v) || v is null) return fallback;
        return decimal.Parse(v, CultureInfo.InvariantCulture);
    }
}

static class SelfTest
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("SELF-TEST FAILED: " + message);
    }

    public static async Task<int> RunAsync()
    {
        string temp = Path.Combine(Path.GetTempPath(), "ar-colab-mcp-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string dataDir = Path.Combine(temp, "data");
            string mpRoot = Path.Combine(temp, "marketplace");
            string trainingDir = Path.Combine(mpRoot, "plugins", "nba2k27", "nba2k27-dribble-moves", "training");
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(trainingDir);

            // Seed minimal settings + dummy training scripts.
            string settingsPath = Path.Combine(dataDir, "colab-settings.json");
            var settingsJson = JsonSerializer.Serialize(new
            {
                localOnly = false,
                subscriberEmailLabel = "selftest@example.invalid",
                venvDirectory = Path.Combine(dataDir, "venv"),
                marketplaceRoot = "",
                pythonExecutable = "",
                includedAllowanceConfirmed = true,
                includedUnitsAllowance = 100,
                sessionUnitCeiling = 5,
                reserveUnits = 10,
                maxDurationMinutes = 30,
                reuseIdleMinutes = 0,
                accelerator = "T4",
                enabledWorkloads = new[] { "VisionTraining" }
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            await File.WriteAllTextAsync(settingsPath, settingsJson);
            byte[] originalSettingsBytes = await File.ReadAllBytesAsync(settingsPath);
            string originalHash = Convert.ToHexString(SHA256.HashData(originalSettingsBytes));

            await File.WriteAllTextAsync(Path.Combine(trainingDir, "Audit-BallDataset.py"), "import sys; sys.exit(0)\n");
            await File.WriteAllTextAsync(Path.Combine(trainingDir, "Train-BallDetector.py"), "print('ok')\n");

            // Seed a synthetic candidate directory.
            string candidateDir = Path.Combine(dataDir, "candidates", "ball-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(candidateDir);
            await File.WriteAllTextAsync(Path.Combine(candidateDir, "model.onnx"), "fake-onnx");
            await File.WriteAllTextAsync(Path.Combine(candidateDir, "manifest.json"), "{}");
            await File.WriteAllTextAsync(Path.Combine(candidateDir, "training-run.json"), JsonSerializer.Serialize(new
            {
                recipeId = "ball-detector-resnet18-3f-v1",
                backbone = "resnet18",
                frames = 3,
                best = new { epoch = 12, recall = 0.81, precision = 0.92, f1 = 0.86 }
            }));

            var fake = new SelfTestRuntime();
            var config = new ColabMcpConfig(dataDir, mpRoot, "");
            using (var svc = new ColabMcpService(
                config,
                TimeProvider.System,
                (_, acc) => { fake.Account = acc; return (fake, fake); },
                (_, _) => Task.FromResult(new ColabCliCheckResult(true, "colab.exe", "Version: 0.8.1"))))
            {
                var status = await svc.GetStatusAsync(refreshBalance: false, CancellationToken.None);
                Check(status.GetProperty("signedIn").GetBoolean(), "Expected signedIn=true");
                Check(!status.GetRawText().Contains("selftest@example.invalid", StringComparison.Ordinal), "Email must be redacted in status");
                Check(status.GetProperty("standaloneMcp").GetBoolean(), "Expected standaloneMcp=true");
                Check(status.GetProperty("marketplaceRootConfigured").GetBoolean(), "Expected marketplaceRootConfigured=true");

                var recipes = svc.ListRecipes();
                Check(recipes.GetProperty("count").GetInt32() >= 6, "Expected >= 6 recipes including ResNet-18");
                bool foundR18 = recipes.GetProperty("recipes").EnumerateArray()
                    .Any(r => r.GetProperty("recipeId").GetString() == "ball-detector-resnet18-3f-v1");
                Check(foundR18, "Expected ball-detector-resnet18-3f-v1 recipe");

                var candidates = svc.ListCandidates();
                Check(candidates.GetProperty("count").GetInt32() == 1, "Expected 1 seeded candidate");
                var cand = candidates.GetProperty("candidates")[0];
                Check(cand.GetProperty("hasOnnx").GetBoolean() && cand.GetProperty("hasManifest").GetBoolean(), "Expected candidate flags");
                Check(cand.GetProperty("summary").GetProperty("backbone").GetString() == "resnet18", "Expected summary backbone");
                Check(cand.GetProperty("summary").GetProperty("bestEpoch").GetInt64() == 12, "Expected summary bestEpoch");

                // Verify uploadConsent enforcement.
                bool rejectedNoConsent = false;
                try
                {
                    await svc.SubmitJobAsync("ball-detector-resnet18-3f-v1", temp, new string('a', 64), 5, 10, 1m,
                        uploadConsent: false, cacheInDrive: false, CancellationToken.None);
                }
                catch (InvalidDataException) { rejectedNoConsent = true; }
                Check(rejectedNoConsent, "Submit without uploadConsent must fail");

                // Verify ceiling enforcement.
                bool rejectedCeiling = false;
                try
                {
                    await svc.SubmitJobAsync("ball-detector-resnet18-3f-v1", temp, new string('a', 64), 5, 10, 99m,
                        uploadConsent: true, cacheInDrive: false, CancellationToken.None);
                }
                catch (InvalidDataException) { rejectedCeiling = true; }
                Check(rejectedCeiling, "Submit above unit ceiling must fail");

                // Start session via FakeRuntime.
                var started = await svc.StartSessionAsync(CancellationToken.None);
                Check(started.GetProperty("state").GetString() == "Running" && fake.Allocations == 1 && fake.Stops == 0,
                    $"Expected fake session started (got state={started.GetProperty("state")}, failure={started.GetProperty("failure")}, alloc={fake.Allocations})");
            }

            // Verify ColabOwnerClient with detachOnDispose=false never sends Detach even when an idle owner lock exists.
            var ownerAccount = Guid.NewGuid();
            var ownerOpts = new ColabOwnerOptions(
                dataDir,
                ownerAccount,
                "selftest@example.invalid",
                Path.Combine(dataDir, "venv"),
                new ColabSubscription(ownerAccount, 100m, true, 2048, TimeSpan.Zero),
                [ColabWorkload.VisionTraining],
                new ColabStartRequest(ColabAccelerator.T4, new(5m, TimeSpan.FromMinutes(30)), 10m));
            Directory.CreateDirectory(ownerOpts.ControlPath());
            string fakeGen = Guid.NewGuid().ToString("N");
            string fakeChannel = Path.Combine(ownerOpts.ControlPath(), fakeGen);
            Directory.CreateDirectory(fakeChannel);
            await File.WriteAllTextAsync(ownerOpts.ChannelFile(), fakeGen);
            var fakeSnapshot = new ColabOwnerSnapshot(
                ownerAccount, Environment.ProcessId, DateTimeOffset.UtcNow,
                new ColabStatus(ColabSessionState.Running, Guid.NewGuid(), null,
                    new ColabAccountUsage(198.70m, 1.1m, 1, DateTimeOffset.UtcNow), ColabCleanup.None),
                null, null, null, null, null, null);
            await File.WriteAllBytesAsync(ownerOpts.StatusPath(), JsonSerializer.SerializeToUtf8Bytes(fakeSnapshot));
            using (var fakeLock = File.Open(ownerOpts.LockPath(), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                await using (var ownerClient = new ColabOwnerClient(ownerOpts, "", detachOnDispose: false))
                {
                    Check(ownerClient.IsOwnerRunning, "Expected IsOwnerRunning=true while lock held");
                }
                Check(!Directory.EnumerateFiles(fakeChannel, "*.request").Any(),
                    "ColabOwnerClient(detachOnDispose: false) must not send Detach on dispose");
            }

            string afterHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(settingsPath)));
            Check(afterHash == originalHash, "colab-settings.json must never be modified");

            Console.WriteLine("PASS AccessRelay.GoogleColab.Mcp self-test");
            return 0;
        }
        finally
        {
            ColabStaging.TryDeleteDirectory(temp);
        }
    }

    private sealed class SelfTestRuntime : IColabRuntime, IColabTransferRuntime
    {
        public Guid Account { get; set; }
        public int Allocations { get; private set; }
        public int Stops { get; private set; }
        private readonly List<ColabAssignment> _sessions = [];

        public Task<Guid> IdentityAsync(CancellationToken token) => Task.FromResult(Account);
        public Task<ColabAccountUsage> UsageAsync(CancellationToken token) =>
            Task.FromResult(new ColabAccountUsage(198.70m, _sessions.Count > 0 ? 1.1m : 0m, _sessions.Count, DateTimeOffset.UtcNow));
        public Task<ColabAssignment[]> SessionsAsync(CancellationToken token) =>
            Task.FromResult(_sessions.ToArray());
        public Task AllocateAsync(Guid id, ColabAccelerator accelerator, CancellationToken token)
        {
            Allocations++;
            _sessions.Add(new ColabAssignment(ColabNativeCli.Name(id), "ep-test", accelerator.ToString()));
            return Task.CompletedTask;
        }
        public Task<ColabDevice> ProbeAsync(Guid id, CancellationToken token) =>
            Task.FromResult(new ColabDevice(ColabAccelerator.T4, 15000));
        public Task StopAsync(Guid id, CancellationToken token)
        {
            Stops++;
            _sessions.RemoveAll(s => s.Name == ColabNativeCli.Name(id));
            return Task.CompletedTask;
        }
        public Task UploadAsync(Guid id, string localPath, string remotePath, CancellationToken token) => Task.CompletedTask;
        public Task DownloadAsync(Guid id, string remotePath, string localPath, CancellationToken token) => Task.CompletedTask;
        public Task ExecuteFileAsync(Guid id, string localScriptPath, TimeSpan timeout, Action<string>? onProgressLine, CancellationToken token) => Task.CompletedTask;
        public Task RemoveRemoteAsync(Guid id, string remotePath, CancellationToken token) => Task.CompletedTask;
    }
}
