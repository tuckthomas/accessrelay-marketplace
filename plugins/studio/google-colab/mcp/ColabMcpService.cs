using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using AccessRelay.GoogleColab;
using AccessRelayStudio.Core;

namespace AccessRelay.GoogleColab.Mcp;

internal sealed record ColabMcpConfig(string DataDir, string MarketplaceRoot, string PythonExecutable)
{
    internal static ColabMcpConfig Resolve(string? dataDir, string? marketplaceRoot, string? pythonExecutable)
    {
        string resolvedData = FirstNonEmpty(
            dataDir,
            Environment.GetEnvironmentVariable("AR_COLAB_DATA_DIR"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AccessRelayStudio", "Plugins", GoogleColabPlugin.PluginId));

        string resolvedMarketplace = FirstNonEmpty(
            marketplaceRoot,
            Environment.GetEnvironmentVariable("AR_COLAB_MARKETPLACE_ROOT"),
            DetectMarketplaceRoot());

        string resolvedPython = FirstNonEmpty(
            pythonExecutable,
            Environment.GetEnvironmentVariable("AR_COLAB_PYTHON"),
            "");

        return new ColabMcpConfig(
            Path.GetFullPath(resolvedData),
            string.IsNullOrWhiteSpace(resolvedMarketplace) ? "" : Path.GetFullPath(resolvedMarketplace),
            resolvedPython);
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }

    private static string DetectMarketplaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "plugins")) &&
                File.Exists(Path.Combine(dir.FullName, "catalog.json")))
                return dir.FullName;
        }
        return "";
    }
}

internal sealed class ColabMcpService : IDisposable
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private readonly ColabMcpConfig _config;
    private readonly GoogleColabPlugin _plugin;

    internal ColabMcpConfig Config => _config;
    internal GoogleColabPlugin Plugin => _plugin;

    internal ColabMcpService(
        ColabMcpConfig config,
        TimeProvider? clock = null,
        Func<ColabPluginSettings, Guid, (IColabRuntime Runtime, IColabTransferRuntime Transfer)>? runtimeFactory = null,
        Func<ColabPluginSettings, CancellationToken, Task<ColabCliCheckResult>>? ensureCli = null)
    {
        _config = config;
        var context = new GamePluginContext("", config.DataDir) { DataDirectory = config.DataDir };
        var overrides = new ColabHostOverrides(
            MarketplaceRoot: config.MarketplaceRoot,
            PythonExecutable: config.PythonExecutable,
            DetachOnDispose: false);
        _plugin = new GoogleColabPlugin(
            context,
            clock ?? TimeProvider.System,
            ColabRecipeCatalog.Default,
            runtimeFactory,
            ensureCli,
            overrides: overrides);
    }

    public async Task<JsonElement> GetStatusAsync(bool refreshBalance, CancellationToken ct)
    {
        var raw = await _plugin.GetComputeStatusAsync(refreshBalance, ct).ConfigureAwait(false);
        var node = JsonSerializer.SerializeToNode(raw, JsonOptions) as JsonObject ?? new JsonObject();
        node["ownerRunning"] = _plugin.IsOwnerRunning;
        node["standaloneMcp"] = true;
        node["studioUnaffected"] = true;
        node["marketplaceRootConfigured"] = !string.IsNullOrWhiteSpace(_config.MarketplaceRoot);
        return JsonSerializer.SerializeToElement(node, JsonOptions);
    }

    public JsonElement ListRecipes()
    {
        var recipes = _plugin.ListTrainingRecipes();
        return JsonSerializer.SerializeToElement(new
        {
            count = recipes.Count,
            marketplaceRootConfigured = !string.IsNullOrWhiteSpace(_config.MarketplaceRoot),
            recipes
        }, JsonOptions);
    }

    public async Task<JsonElement> PreviewJobAsync(
        string recipeId,
        string datasetPath,
        int epochs,
        int maxDurationMinutes,
        decimal maxComputeUnits,
        bool cacheInDrive,
        CancellationToken ct)
    {
        var args = JsonSerializer.SerializeToElement(new
        {
            recipeId,
            datasetPath,
            epochs,
            maxDurationMinutes,
            maxComputeUnits,
            cacheInDrive
        }, JsonOptions);
        var raw = await _plugin.PreviewTrainingJobAsync(args, ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(raw, JsonOptions);
    }

    public async Task<JsonElement> StartSessionAsync(CancellationToken ct)
    {
        var raw = await _plugin.StartComputeSessionAsync(ct).ConfigureAwait(false);
        var node = JsonSerializer.SerializeToNode(raw, JsonOptions) as JsonObject ?? new JsonObject();
        node["ownerRunning"] = _plugin.IsOwnerRunning;
        node["standaloneMcp"] = true;
        node["studioUnaffected"] = true;
        return JsonSerializer.SerializeToElement(node, JsonOptions);
    }

    public async Task<JsonElement> SubmitJobAsync(
        string recipeId,
        string datasetPath,
        string manifestSha256,
        int epochs,
        int maxDurationMinutes,
        decimal maxComputeUnits,
        bool uploadConsent,
        bool cacheInDrive,
        CancellationToken ct)
    {
        try
        {
            var args = JsonSerializer.SerializeToElement(new
            {
                recipeId,
                datasetPath,
                manifestSha256,
                epochs,
                maxDurationMinutes,
                maxComputeUnits,
                uploadConsent,
                cacheInDrive
            }, JsonOptions);
            var raw = await _plugin.SubmitTrainingJobAsync(args, ct).ConfigureAwait(false);
            return JsonSerializer.SerializeToElement(raw, JsonOptions);
        }
        catch (InvalidOperationException ex) when (
            ex.InnerException is ColabException { Reason: ColabFailure.NotApproved } && _plugin.IsOwnerRunning)
        {
            throw new InvalidOperationException(
                "The existing background Colab owner rejected this submission (NotApproved). " +
                "If Studio launched an older owner without this recipe, wait ~30s for the idle owner to exit " +
                "after stopping any active session, then retry.", ex);
        }
    }

    public async Task<JsonElement> ObserveJobAsync(string? sessionId, string? jobId, CancellationToken ct)
    {
        var status = await GetStatusAsync(refreshBalance: false, ct).ConfigureAwait(false);
        string? resolvedSession = !string.IsNullOrWhiteSpace(sessionId) ? sessionId.Trim() : ReadString(status, "jobSessionId");
        string? resolvedJob = !string.IsNullOrWhiteSpace(jobId) ? jobId.Trim() : ReadString(status, "jobId");

        if (string.IsNullOrWhiteSpace(resolvedSession) || string.IsNullOrWhiteSpace(resolvedJob))
        {
            return JsonSerializer.SerializeToElement(new
            {
                hasJob = false,
                state = "UnknownJob",
                failure = "UnknownJob",
                phase = ReadString(status, "phase"),
                phaseMessage = ReadString(status, "phaseMessage"),
                ownerRunning = _plugin.IsOwnerRunning
            }, JsonOptions);
        }

        var args = JsonSerializer.SerializeToElement(new
        {
            sessionId = resolvedSession,
            jobId = resolvedJob
        }, JsonOptions);
        var raw = await _plugin.ObserveTrainingJobAsync(args, ct).ConfigureAwait(false);
        var node = JsonSerializer.SerializeToNode(raw, JsonOptions) as JsonObject ?? new JsonObject();
        node["hasJob"] = true;
        node["ownerRunning"] = _plugin.IsOwnerRunning;
        node["recipeId"] = ReadString(status, "jobRecipeId");
        node["phase"] = ReadString(status, "phase");
        node["phaseMessage"] = ReadString(status, "phaseMessage");
        if (status.TryGetProperty("checkpointEpoch", out var cp) && cp.ValueKind == JsonValueKind.Number)
            node["checkpointEpoch"] = cp.GetInt32();
        if (Guid.TryParse(resolvedJob, out var parsedJobId))
        {
            string? published = FindCandidateDirectory(parsedJobId);
            if (published is not null) node["publishedDirectory"] = published;
        }
        return JsonSerializer.SerializeToElement(node, JsonOptions);
    }

    public async Task<JsonElement> CancelJobAsync(string? sessionId, string? jobId, CancellationToken ct)
    {
        var status = await GetStatusAsync(refreshBalance: false, ct).ConfigureAwait(false);
        string? resolvedSession = !string.IsNullOrWhiteSpace(sessionId)
            ? sessionId.Trim()
            : FirstNonEmpty(ReadString(status, "jobSessionId"), ReadString(status, "sessionId"));
        string? resolvedJob = !string.IsNullOrWhiteSpace(jobId)
            ? jobId.Trim()
            : FirstNonEmpty(ReadString(status, "activeJobId"), ReadString(status, "jobId"));

        if (string.IsNullOrWhiteSpace(resolvedSession) || string.IsNullOrWhiteSpace(resolvedJob))
            throw new InvalidDataException("No active or recent job was found. Provide sessionId and jobId explicitly.");

        var args = JsonSerializer.SerializeToElement(new
        {
            sessionId = resolvedSession,
            jobId = resolvedJob
        }, JsonOptions);
        var raw = await _plugin.CancelTrainingJobAsync(args, ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(raw, JsonOptions);
    }

    public async Task<JsonElement> StopSessionAsync(CancellationToken ct)
    {
        var raw = await _plugin.StopComputeSessionAsync(ct).ConfigureAwait(false);
        var node = JsonSerializer.SerializeToNode(raw, JsonOptions) as JsonObject ?? new JsonObject();
        node["ownerRunning"] = _plugin.IsOwnerRunning;
        node["standaloneMcp"] = true;
        node["studioUnaffected"] = true;
        return JsonSerializer.SerializeToElement(node, JsonOptions);
    }

    public async Task<JsonElement> ReconcileAsync(bool manualCleanupConfirmed, CancellationToken ct)
    {
        var args = JsonSerializer.SerializeToElement(new { manualCleanupConfirmed }, JsonOptions);
        await _plugin.InvokeAsync("reconcile", args, ct).ConfigureAwait(false);
        return await GetStatusAsync(refreshBalance: false, ct).ConfigureAwait(false);
    }

    public JsonElement ListCandidates()
    {
        string outputRoot = _plugin.OutputDirectory;
        var items = new List<object>();
        if (Directory.Exists(outputRoot))
        {
            var dirs = new DirectoryInfo(outputRoot)
                .EnumerateDirectories()
                .OrderByDescending(d => d.LastWriteTimeUtc);
            foreach (var dir in dirs)
            {
                bool hasOnnx = dir.EnumerateFiles("*.onnx", SearchOption.TopDirectoryOnly).Any();
                bool hasManifest = File.Exists(Path.Combine(dir.FullName, "manifest.json"));
                string runPath = Path.Combine(dir.FullName, "training-run.json");
                bool hasTrainingRun = File.Exists(runPath);
                Dictionary<string, object?>? summary = hasTrainingRun ? ReadTrainingRunSummary(runPath) : null;
                items.Add(new
                {
                    name = dir.Name,
                    path = dir.FullName,
                    lastWriteUtc = dir.LastWriteTimeUtc,
                    hasOnnx,
                    hasManifest,
                    hasTrainingRun,
                    summary
                });
            }
        }
        return JsonSerializer.SerializeToElement(new
        {
            candidateDirectory = outputRoot,
            count = items.Count,
            candidates = items
        }, JsonOptions);
    }

    private string? FindCandidateDirectory(Guid jobId)
    {
        string outputRoot = _plugin.OutputDirectory;
        if (!Directory.Exists(outputRoot)) return null;
        string fullRoot = Path.GetFullPath(outputRoot);
        string prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        string needle = jobId.ToString("N");
        foreach (string dir in Directory.EnumerateDirectories(fullRoot))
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

    private static Dictionary<string, object?> ReadTrainingRunSummary(string path)
    {
        var summary = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return summary;

            foreach (var key in new[] { "recipeId", "backbone", "frames", "epochs", "bestEpoch", "bestRecall", "bestPrecision", "bestF1", "visibleRecall", "visiblePrecision" })
                TryCopyScalar(root, key, summary);

            if (root.TryGetProperty("config", out var cfg) && cfg.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { "backbone", "frames", "epochs", "width" })
                    if (!summary.ContainsKey(key)) TryCopyScalar(cfg, key, summary);
            }

            if (root.TryGetProperty("best", out var best) && best.ValueKind == JsonValueKind.Object)
            {
                TryCopyScalar(best, "epoch", summary, "bestEpoch");
                TryCopyScalar(best, "recall", summary, "bestRecall");
                TryCopyScalar(best, "precision", summary, "bestPrecision");
                TryCopyScalar(best, "f1", summary, "bestF1");
                TryCopyScalar(best, "visibleRecall", summary, "visibleRecall");
                TryCopyScalar(best, "visiblePrecision", summary, "visiblePrecision");
            }

            if (root.TryGetProperty("validation", out var val) && val.ValueKind == JsonValueKind.Object)
            {
                TryCopyScalar(val, "recall", summary, "bestRecall");
                TryCopyScalar(val, "precision", summary, "bestPrecision");
                TryCopyScalar(val, "f1", summary, "bestF1");
                TryCopyScalar(val, "visibleRecall", summary, "visibleRecall");
                TryCopyScalar(val, "visiblePrecision", summary, "visiblePrecision");
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            summary["parseError"] = ex.GetType().Name;
        }
        return summary;
    }

    private static void TryCopyScalar(JsonElement obj, string prop, Dictionary<string, object?> target, string? alias = null)
    {
        if (!obj.TryGetProperty(prop, out var v)) return;
        string dest = alias ?? prop;
        if (target.ContainsKey(dest)) return;
        target[dest] = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.TryGetInt64(out var l) ? l : v.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
        if (target[dest] is null) target.Remove(dest);
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static string? FirstNonEmpty(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) ? a : !string.IsNullOrWhiteSpace(b) ? b : null;

    public void Dispose() => _plugin.Dispose();
}
