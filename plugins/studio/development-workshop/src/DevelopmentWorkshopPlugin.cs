using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.DevelopmentWorkshop;

public sealed class DevelopmentWorkshopPlugin : IWorkspacePlugin
{
    public const string PluginId = "development-workshop";

    private readonly GamePluginContext _context;
    private readonly WorkshopWorkspace _workspace;
    private readonly WorkshopCommandRunner _runner;
    private readonly WorkshopAgentLoop _agent;
    private readonly DatasetLibrary _datasets;
    private readonly CancellationTokenSource _dispose = new();

    public string Id => PluginId;

    public DevelopmentWorkshopPlugin(GamePluginContext context)
    {
        _context = context;
        string dataDir = string.IsNullOrWhiteSpace(context.DataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AccessRelayStudio", "Plugins", PluginId)
            : context.DataDirectory;
        _workspace = new WorkshopWorkspace(dataDir, context.AppDirectory, context.PackageDirectory);
        _runner = new WorkshopCommandRunner(context.PublishEvent);
        _datasets = new DatasetLibrary(context.PackageDirectory);
        _agent = new WorkshopAgentLoop(_workspace, _runner, context.Llm, context.Notifications, context.PublishEvent);
    }

    public async Task<object?> InvokeAsync(string action, JsonElement args, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _dispose.Token);
        var ct = linked.Token;
        string Str(string key, string fallback = "") =>
            args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;
        bool Flag(string key, bool fallback = false) =>
            args.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

        switch (action)
        {
            case "getState":
            {
                var llm = await _context.Llm.GetStateAsync(ct).ConfigureAwait(false);
                var studioInfo = _context.GetStudioInfo();
                return new
                {
                    settings = _workspace.Settings,
                    paths = _workspace.Inspect(),
                    llm,
                    transcript = _agent.GetTranscript(),
                    pendingApproval = _agent.CurrentApproval,
                    installedPlugins = studioInfo.InstalledPlugins,
                    plugins = ListMarketplacePlugins()
                };
            }
            case "saveSettings":
            {
                var updated = _workspace.Save(new WorkshopSettings(
                    Str("studioRoot"),
                    Str("marketplaceRoot"),
                    Str("pythonExecutable"),
                    Str("approvalMode", "review")));
                return new { settings = updated, paths = _workspace.Inspect() };
            }
            case "chatSend":
            {
                string message = Str("message").Trim();
                if (message.Length == 0) throw new InvalidDataException("Enter a message first.");
                string? providerId = Str("providerId") is { Length: > 0 } p ? p : null;
                string? model = Str("model") is { Length: > 0 } m ? m : null;
                _agent.StartTurn(message, providerId, model, _dispose.Token);
                return new { started = true };
            }
            case "chatCancel":
                _agent.Cancel();
                return new { cancelled = true };
            case "chatClear":
                _agent.Clear();
                return new { cleared = true };
            case "approvalRespond":
                return new { handled = _agent.RespondApproval(Str("id"), Flag("approved")) };
            case "jobCancel":
                return new { cancelled = _runner.CancelActiveJob() };

            // Vision Model Training
            case "visionDiscover":
                return DiscoverVisionWorkflows();
            case "visionRun":
            {
                string scriptPath = _workspace.ResolveAnyWorkspacePath(Str("scriptPath"), forWrite: false);
                if (!File.Exists(scriptPath) || Path.GetExtension(scriptPath) != ".py")
                    throw new InvalidDataException("Choose an existing Python vision workflow script inside the workspace.");
                string extra = Str("args");
                var cmdArgs = new List<string> { scriptPath };
                if (!string.IsNullOrWhiteSpace(extra)) cmdArgs.AddRange(SplitArgs(extra));
                string jobId = "vision-" + Guid.NewGuid().ToString("N")[..8];
                var res = await _runner.RunAsync(_workspace.ResolvePython(), cmdArgs, Path.GetDirectoryName(scriptPath)!, ct, jobId).ConfigureAwait(false);
                return new { jobId, result = res };
            }

            // Plugin Builder
            case "pluginList":
                return new { plugins = ListMarketplacePlugins() };
            case "pluginScaffold":
            {
                string id = Str("id").Trim();
                string name = Str("name").Trim();
                string gameTag = Str("gameTag").Trim();
                if (id.Length == 0 || name.Length == 0 || gameTag.Length == 0)
                    throw new InvalidDataException("Enter plugin ID, display name, and game tag.");
                string marketplace = _workspace.ResolveWorkspaceRoot("marketplace");
                string jobId = "scaffold-" + Guid.NewGuid().ToString("N")[..8];
                var res = await _runner.RunAsync(_workspace.ResolvePython(),
                    ["tools/new_plugin.py", id, "--name", name, "--game-tag", gameTag],
                    marketplace, ct, jobId).ConfigureAwait(false);
                return new { jobId, result = res, plugins = ListMarketplacePlugins() };
            }
            case "pluginBuildVerify":
            {
                string id = Str("id").Trim();
                if (id.Length == 0) throw new InvalidDataException("Choose a plugin.");
                string marketplace = _workspace.ResolveWorkspaceRoot("marketplace");
                string studio = _workspace.ResolveWorkspaceRoot("studio");
                string pluginDir = ResolvePluginDirectory(id)
                    ?? _workspace.ResolveWorkspacePath("marketplace", $"plugins/{id}", forWrite: false);
                string jobId = "build-" + Guid.NewGuid().ToString("N")[..8];
                var uiRes = File.Exists(Path.Combine(pluginDir, "build-ui.mjs"))
                    ? await _runner.RunAsync("node", ["build-ui.mjs"], pluginDir, ct, jobId).ConfigureAwait(false)
                    : new CommandResult(0, "No UI bundle configured.", "", false, false, "");
                CommandResult? coreRes = null, vitestRes = null;
                if (uiRes.ExitCode == 0 && File.Exists(Path.Combine(pluginDir, "tests", "Core", "PluginVerification.csproj")))
                    coreRes = await _runner.RunAsync("dotnet", ["run", "--project", "tests/Core/PluginVerification.csproj", "-c", "Release", $"-p:HostSdkRoot={studio}"], pluginDir, ct, jobId).ConfigureAwait(false);
                if (uiRes.ExitCode == 0 && (coreRes?.ExitCode ?? 0) == 0 && File.Exists(Path.Combine(pluginDir, "vitest.config.ts")))
                    vitestRes = await _runner.RunAsync("pnpm", ["exec", "vitest", "run", "--testTimeout=15000"], pluginDir, ct, jobId).ConfigureAwait(false);
                return new { jobId, ui = uiRes, core = coreRes, vitest = vitestRes };
            }
            case "pluginPackage":
            {
                string id = Str("id").Trim();
                if (id.Length == 0) throw new InvalidDataException("Choose a plugin.");
                string marketplace = _workspace.ResolveWorkspaceRoot("marketplace");
                string studio = _workspace.ResolveWorkspaceRoot("studio");
                string jobId = "pkg-" + Guid.NewGuid().ToString("N")[..8];
                var cmdArgs = new List<string> { "tools/package_plugin.py", id, "--sdk", studio };
                if (Flag("artifactsOnly")) cmdArgs.Add("--artifacts-only");
                var res = await _runner.RunAsync(_workspace.ResolvePython(), cmdArgs, marketplace, ct, jobId).ConfigureAwait(false);
                return new { jobId, result = res };
            }
            case "pluginValidate":
            {
                string marketplace = _workspace.ResolveWorkspaceRoot("marketplace");
                string jobId = "val-" + Guid.NewGuid().ToString("N")[..8];
                var res = await _runner.RunAsync(_workspace.ResolvePython(), ["tools/validate.py"], marketplace, ct, jobId).ConfigureAwait(false);
                return new { jobId, result = res };
            }
            case "pluginInstallLocal":
            {
                string id = Str("id").Trim();
                if (id.Length == 0) throw new InvalidDataException("Choose a plugin.");
                string marketplace = _workspace.ResolveWorkspaceRoot("marketplace");
                string workspaceRoot = Path.GetDirectoryName(marketplace) ?? marketplace;
                string script = Path.Combine(workspaceRoot, "scripts", "update-local-plugins.py");
                if (!File.Exists(script)) throw new FileNotFoundException("Local install script not found: " + script);
                string jobId = "inst-" + Guid.NewGuid().ToString("N")[..8];
                var res = await _runner.RunAsync(_workspace.ResolvePython(), [script, "--plugin", id], workspaceRoot, ct, jobId).ConfigureAwait(false);
                return new { jobId, result = res };
            }

            // Code & Build Workbench
            case "workbenchSearch":
            {
                string repo = Str("repo", "marketplace");
                string query = Str("query").Trim();
                if (query.Length < 2) throw new InvalidDataException("Enter at least 2 characters to search.");
                string root = _workspace.ResolveWorkspaceRoot(repo);
                return new { repo, query, hits = WorkshopAgentLoop.SearchWorkspace(root, query, 60) };
            }
            case "workbenchRead":
            {
                string repo = Str("repo", "marketplace");
                string path = Str("path");
                string full = _workspace.ResolveWorkspacePath(repo, path, forWrite: false);
                if (!File.Exists(full)) throw new FileNotFoundException("File not found: " + path);
                string text = await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);
                if (text.Length > 64000) text = text[..64000] + "\n... (truncated)";
                return new { repo, path, content = text };
            }
            case "workbenchGitStatus":
            {
                string repo = Str("repo", "studio");
                string root = _workspace.ResolveWorkspaceRoot(repo);
                return new { repo, result = await _runner.RunAsync("git", ["status", "--short", "--branch"], root, ct).ConfigureAwait(false) };
            }
            case "workbenchGitDiff":
            {
                string repo = Str("repo", "studio");
                string root = _workspace.ResolveWorkspaceRoot(repo);
                return new { repo, result = await _runner.RunAsync("git", ["diff"], root, ct).ConfigureAwait(false) };
            }
            case "workbenchRevert":
            {
                string repo = Str("repo", "studio");
                string path = Str("path").Trim();
                string root = _workspace.ResolveWorkspaceRoot(repo);
                var cmdArgs = path.Length == 0
                    ? new[] { "checkout", "--", "." }
                    : new[] { "checkout", "--", Path.GetRelativePath(root, _workspace.ResolveWorkspacePath(repo, path, forWrite: true)).Replace('\\', '/') };
                return new { repo, result = await _runner.RunAsync("git", cmdArgs, root, ct).ConfigureAwait(false) };
            }
            case "workbenchVerify":
            {
                string target = Str("target", "ownership");
                string studio = _workspace.ResolveWorkspaceRoot("studio");
                string jobId = "verify-" + Guid.NewGuid().ToString("N")[..8];
                var (exe, cmdArgs, cwd) = target switch
                {
                    "ownership" => (_workspace.ResolvePython(), new[] { "tools/architecture/check_game_ownership.py" }, studio),
                    "core" => ("dotnet", new[] { "run", "--project", "src/AccessRelayStudio/Verification/Verification.csproj", "-c", "Release" }, studio),
                    "ui" => ("pnpm", new[] { "--dir", "src/AccessRelayStudio/DesktopUi", "test" }, studio),
                    _ => throw new InvalidDataException("Choose a supported verification target.")
                };
                var res = await _runner.RunAsync(exe, cmdArgs, cwd, ct, jobId).ConfigureAwait(false);
                return new { jobId, result = res };
            }
            case "workbenchPublishLocal":
            {
                string studio = _workspace.ResolveWorkspaceRoot("studio");
                string jobId = "publish-" + Guid.NewGuid().ToString("N")[..8];
                var res = await _runner.RunAsync("pwsh", ["-NoProfile", "-File", "scripts/Publish-Beta.ps1", "-Local"], studio, ct, jobId, TimeSpan.FromMinutes(25)).ConfigureAwait(false);
                return new { jobId, result = res };
            }
            case "datasetAction":
            {
                string op = Str("op").Trim();
                if (op.Length == 0) throw new InvalidDataException("Missing dataset operation.");
                var payload = args.TryGetProperty("payload", out var given) && given.ValueKind == JsonValueKind.Object
                    ? given.Clone() : JsonSerializer.SerializeToElement(new { });
                string marketplace = _workspace.Settings.MarketplaceRoot;
                return await Task.Run(() => _datasets.Call(marketplace, op, payload), ct).ConfigureAwait(false);
            }
            default:
                throw new InvalidDataException($"Unknown Development Workshop action: {action}");
        }
    }

    private IEnumerable<string> EnumerateMarketplacePluginDirs()
    {
        var s = _workspace.Settings;
        if (!WorkshopWorkspace.IsMarketplaceRoot(s.MarketplaceRoot)) yield break;
        string pluginsDir = Path.Combine(s.MarketplaceRoot, "plugins");
        if (!Directory.Exists(pluginsDir)) yield break;
        foreach (string entry in Directory.EnumerateDirectories(pluginsDir).Order(StringComparer.Ordinal))
        {
            if (File.Exists(Path.Combine(entry, "pack-spec.json")))
            {
                yield return entry;
            }
            else
            {
                foreach (string nested in Directory.EnumerateDirectories(entry).Order(StringComparer.Ordinal))
                {
                    if (File.Exists(Path.Combine(nested, "pack-spec.json")))
                        yield return nested;
                }
            }
        }
    }

    private string? ResolvePluginDirectory(string id) =>
        EnumerateMarketplacePluginDirs().FirstOrDefault(d => string.Equals(Path.GetFileName(d), id, StringComparison.OrdinalIgnoreCase));

    private object DiscoverVisionWorkflows()
    {
        var workflows = new List<object>();
        string[] names = ["Audit-VisionDataset.py", "Train-VisionModel.py", "Evaluate-VisionModel.py", "Run-VisionExperiments.py"];
        foreach (string plugin in EnumerateMarketplacePluginDirs())
        {
            string trainingDir = Path.Combine(plugin, "training");
            if (!Directory.Exists(trainingDir)) continue;
            foreach (string name in names)
            {
                string path = Path.Combine(trainingDir, name);
                if (File.Exists(path))
                    workflows.Add(new { plugin = Path.GetFileName(plugin), name, path });
            }
        }
        return new { workflows };
    }

    private IReadOnlyList<object> ListMarketplacePlugins()
    {
        var list = new List<object>();
        foreach (string dir in EnumerateMarketplacePluginDirs())
        {
            string specFile = Path.Combine(dir, "pack-spec.json");
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(specFile));
                var r = doc.RootElement;
                string id = r.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Path.GetFileName(dir) : Path.GetFileName(dir);
                string name = r.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? id : id;
                string kind = r.TryGetProperty("kind", out var kEl) ? kEl.GetString() ?? "plugin" : "plugin";
                list.Add(new { id, name, kind, hasUi = Directory.Exists(Path.Combine(dir, "ui")) });
            }
            catch (Exception) { }
        }
        return list;
    }

    private static IEnumerable<string> SplitArgs(string raw)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        bool inQuotes = false;
        foreach (char c in raw)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    public void Dispose()
    {
        _agent.Cancel();
        _runner.CancelActiveJob();
        _dispose.Cancel();
        _datasets.Dispose();
        _dispose.Dispose();
    }
}
