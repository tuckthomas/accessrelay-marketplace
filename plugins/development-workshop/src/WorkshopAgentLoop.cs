using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.DevelopmentWorkshop;

public sealed record ChatEntry(string Role, string Content, string? ToolName = null, string? ToolCallId = null);

public sealed record PendingApproval(string Id, string Kind, string Title, string Preview, string? Repo, string? Path);

internal sealed class WorkshopAgentLoop
{
    private const int MaxToolTurns = 12;
    private readonly WorkshopWorkspace _workspace;
    private readonly WorkshopCommandRunner _runner;
    private readonly IStudioLlmService _llm;
    private readonly IPluginNotifications _notifications;
    private readonly Action<WorkspacePluginEvent> _publish;
    private readonly object _gate = new();
    private readonly List<LlmMessage> _history = [];
    private CancellationTokenSource? _activeTurn;
    private TaskCompletionSource<bool>? _pendingApprovalTcs;
    private PendingApproval? _pendingApproval;

    internal WorkshopAgentLoop(
        WorkshopWorkspace workspace,
        WorkshopCommandRunner runner,
        IStudioLlmService llm,
        IPluginNotifications notifications,
        Action<WorkspacePluginEvent> publish)
    {
        _workspace = workspace;
        _runner = runner;
        _llm = llm;
        _notifications = notifications;
        _publish = publish;
    }

    internal PendingApproval? CurrentApproval
    {
        get { lock (_gate) return _pendingApproval; }
    }

    internal IReadOnlyList<ChatEntry> GetTranscript()
    {
        lock (_gate)
        {
            return _history
                .Where(m => m.Role is "user" or "assistant" or "tool")
                .Select(m => new ChatEntry(m.Role, m.Content, m.Name, m.ToolCallId))
                .ToArray();
        }
    }

    internal void Clear()
    {
        Cancel();
        lock (_gate) _history.Clear();
        _publish(new WorkspacePluginEvent("chat.cleared", null));
    }

    internal void Cancel()
    {
        TaskCompletionSource<bool>? approval;
        CancellationTokenSource? turn;
        lock (_gate)
        {
            approval = _pendingApprovalTcs;
            _pendingApprovalTcs = null;
            _pendingApproval = null;
            turn = _activeTurn;
            _activeTurn = null;
        }
        approval?.TrySetResult(false);
        turn?.Cancel();
    }

    internal bool RespondApproval(string id, bool approved)
    {
        TaskCompletionSource<bool>? tcs;
        lock (_gate)
        {
            if (_pendingApproval is null || _pendingApproval.Id != id || _pendingApprovalTcs is null)
                return false;
            tcs = _pendingApprovalTcs;
            _pendingApprovalTcs = null;
            _pendingApproval = null;
        }
        tcs.TrySetResult(approved);
        return true;
    }

    internal void StartTurn(string userMessage, string? providerId, string? modelOverride, CancellationToken hostToken)
    {
        Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        lock (_gate)
        {
            _activeTurn = cts;
            _history.Add(new LlmMessage("user", userMessage));
        }
        _ = RunTurnAsync(providerId, modelOverride, cts);
    }

    private async Task RunTurnAsync(string? providerId, string? modelOverride, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var tools = BuildTools();
        try
        {
            for (int step = 0; step < MaxToolTurns; step++)
            {
                ct.ThrowIfCancellationRequested();
                List<LlmMessage> messages;
                lock (_gate)
                {
                    messages = [new LlmMessage("system", _workspace.BuildSystemPrompt()), .. _history];
                }

                var request = new LlmChatRequest(messages, tools, providerId, modelOverride);
                var assistantText = new StringBuilder();
                var calls = new List<LlmToolCall>();
                LlmUsage? usage = null;

                await foreach (var chunk in _llm.StreamChatAsync(request, ct).ConfigureAwait(false))
                {
                    switch (chunk.Kind)
                    {
                        case "warning" when chunk.Text is { Length: > 0 } warn:
                            _publish(new WorkspacePluginEvent("chat.warning", new { message = warn }));
                            _notifications.Post(new PluginNotification(warn)
                            {
                                Title = "GPU memory warning",
                                Tone = NotificationTone.Warning,
                                Key = "llm-vram-warning"
                            });
                            break;
                        case "text" when chunk.Text is { Length: > 0 } delta:
                            assistantText.Append(delta);
                            _publish(new WorkspacePluginEvent("chat.delta", new { text = delta }));
                            break;
                        case "tool_call" when chunk.ToolCall is { } call:
                            calls.Add(call);
                            break;
                        case "usage" when chunk.Usage is { } u:
                            usage = u;
                            break;
                    }
                }

                lock (_gate)
                {
                    _history.Add(new LlmMessage("assistant", assistantText.ToString(), ToolCalls: calls.Count > 0 ? calls : null));
                }

                if (calls.Count == 0)
                {
                    _publish(new WorkspacePluginEvent("chat.done", new { usage }));
                    return;
                }

                foreach (var call in calls)
                {
                    ct.ThrowIfCancellationRequested();
                    _publish(new WorkspacePluginEvent("chat.toolCall", new { id = call.Id, name = call.Name, arguments = call.ArgumentsJson }));
                    string result = await ExecuteToolAsync(call, ct).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _history.Add(new LlmMessage("tool", result, Name: call.Name, ToolCallId: call.Id));
                    }
                    _publish(new WorkspacePluginEvent("chat.toolResult", new { id = call.Id, name = call.Name, result }));
                }
            }

            _publish(new WorkspacePluginEvent("chat.done", new { note = "Reached maximum tool steps for this turn." }));
        }
        catch (OperationCanceledException)
        {
            _publish(new WorkspacePluginEvent("chat.cancelled", null));
        }
        catch (Exception error)
        {
            _publish(new WorkspacePluginEvent("chat.error", new { message = error.Message }));
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeTurn, cts)) _activeTurn = null;
            }
            cts.Dispose();
        }
    }

    private async Task<bool> WaitForApprovalAsync(string kind, string title, string preview, string? repo, string? path, CancellationToken ct)
    {
        if (_workspace.Settings.ApprovalMode == "auto") return true;
        var id = Guid.NewGuid().ToString("N")[..10];
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingApproval(id, kind, title, preview, repo, path);
        lock (_gate)
        {
            _pendingApproval = pending;
            _pendingApprovalTcs = tcs;
        }
        _publish(new WorkspacePluginEvent("chat.approval", pending));
        using var reg = ct.Register(() => tcs.TrySetResult(false));
        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task<string> ExecuteToolAsync(LlmToolCall call, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson);
            var args = doc.RootElement;
            string Str(string name, string fallback = "") =>
                args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;

            switch (call.Name)
            {
                case "read_file":
                {
                    string repo = Str("repo", "marketplace");
                    string path = Str("path");
                    string full = _workspace.ResolveWorkspacePath(repo, path, forWrite: false);
                    if (!File.Exists(full)) return JsonSerializer.Serialize(new { error = "File not found: " + path });
                    string text = await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);
                    if (text.Length > 24000) text = text[..24000] + "\n... (truncated)";
                    return JsonSerializer.Serialize(new { repo, path, content = text });
                }
                case "search_text":
                {
                    string repo = Str("repo", "marketplace");
                    string query = Str("query");
                    if (query.Length < 2) return JsonSerializer.Serialize(new { error = "Query must be at least 2 characters." });
                    string root = _workspace.ResolveWorkspaceRoot(repo);
                    var hits = SearchWorkspace(root, query, 40);
                    return JsonSerializer.Serialize(new { repo, query, hits });
                }
                case "write_file":
                {
                    string repo = Str("repo", "marketplace");
                    string path = Str("path");
                    string content = Str("content");
                    string full = _workspace.ResolveWorkspacePath(repo, path, forWrite: true);
                    string existing = File.Exists(full) ? await File.ReadAllTextAsync(full, ct).ConfigureAwait(false) : "";
                    string diff = WorkshopWorkspace.CreateUnifiedDiff($"{repo}/{path}", existing, content);
                    bool approved = await WaitForApprovalAsync("write_file", $"Write {repo}/{path}", diff, repo, path, ct).ConfigureAwait(false);
                    if (!approved) return JsonSerializer.Serialize(new { rejected = true, message = "User rejected file write." });
                    string? dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(full, content, Encoding.UTF8, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(new { applied = true, repo, path, bytes = content.Length });
                }
                case "git_status":
                {
                    string repo = Str("repo", "marketplace");
                    string root = _workspace.ResolveWorkspaceRoot(repo);
                    var res = await _runner.RunAsync("git", ["status", "--short", "--branch"], root, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(res);
                }
                case "git_diff":
                {
                    string repo = Str("repo", "marketplace");
                    string root = _workspace.ResolveWorkspaceRoot(repo);
                    var res = await _runner.RunAsync("git", ["diff"], root, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(res);
                }
                case "run_check":
                {
                    string check = Str("check");
                    string studio = _workspace.ResolveWorkspaceRoot("studio");
                    string marketplace = _workspace.ResolveWorkspaceRoot("marketplace");
                    string py = _workspace.ResolvePython();
                    var (exe, cmdArgs, cwd) = check switch
                    {
                        "ownership" => (py, new[] { "tools/architecture/check_game_ownership.py" }, studio),
                        "validate_marketplace" => (py, new[] { "tools/validate.py" }, marketplace),
                        "studio_verify" => ("dotnet", new[] { "run", "--project", "src/AccessRelayStudio/Verification/Verification.csproj", "-c", "Release" }, studio),
                        _ => throw new InvalidDataException("Unknown check: " + check)
                    };
                    string preview = $"{exe} {string.Join(' ', cmdArgs)} (in {cwd})";
                    bool approved = await WaitForApprovalAsync("command", $"Run {check}", preview, null, null, ct).ConfigureAwait(false);
                    if (!approved) return JsonSerializer.Serialize(new { rejected = true, message = "User rejected command." });
                    var res = await _runner.RunAsync(exe, cmdArgs, cwd, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(res);
                }
                default:
                    return JsonSerializer.Serialize(new { error = "Unknown tool: " + call.Name });
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            return JsonSerializer.Serialize(new { error = error.Message });
        }
    }

    internal static List<object> SearchWorkspace(string root, string query, int maxHits)
    {
        var results = new List<object>();
        string[] skipDirs = [".git", "node_modules", "bin", "obj", "dist", "artifacts", "__pycache__", "packages"];
        string[] exts = [".cs", ".ts", ".tsx", ".js", ".mjs", ".py", ".json", ".md", ".css", ".csproj", ".ps1"];
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0 && results.Count < maxHits)
        {
            string dir = stack.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(dir); }
            catch (Exception) { continue; }
            foreach (string entry in entries)
            {
                if (results.Count >= maxHits) break;
                string name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!skipDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) stack.Push(entry);
                    continue;
                }
                if (!exts.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)) continue;
                try
                {
                    var info = new FileInfo(entry);
                    if (info.Length > 512 * 1024) continue;
                    string[] lines = File.ReadAllLines(entry);
                    for (int i = 0; i < lines.Length && results.Count < maxHits; i++)
                    {
                        if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            string rel = Path.GetRelativePath(root, entry).Replace('\\', '/');
                            string snippet = lines[i].Trim();
                            if (snippet.Length > 200) snippet = snippet[..200];
                            results.Add(new { path = rel, line = i + 1, text = snippet });
                        }
                    }
                }
                catch (Exception) { }
            }
        }
        return results;
    }

    private static IReadOnlyList<LlmToolDefinition> BuildTools()
    {
        static LlmToolDefinition Tool(string name, string desc, string schema)
        {
            using var doc = JsonDocument.Parse(schema);
            return new LlmToolDefinition(name, desc, doc.RootElement.Clone());
        }

        return
        [
            Tool("read_file", "Read a file inside AccessRelayStudio-Source ('studio') or AccessRelayMarketplace-Source ('marketplace').",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]},"path":{"type":"string"}},"required":["repo","path"]}"""),
            Tool("search_text", "Search source files inside 'studio' or 'marketplace' for a text snippet.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]},"query":{"type":"string"}},"required":["repo","query"]}"""),
            Tool("write_file", "Create or overwrite a file inside 'studio' or 'marketplace'. Gated by approval mode.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]},"path":{"type":"string"},"content":{"type":"string"}},"required":["repo","path","content"]}"""),
            Tool("git_status", "Show git status for 'studio' or 'marketplace'.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]}},"required":["repo"]}"""),
            Tool("git_diff", "Show uncommitted git diff for 'studio' or 'marketplace'.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]}},"required":["repo"]}"""),
            Tool("run_check", "Run a standard verification check ('ownership', 'validate_marketplace', or 'studio_verify').",
                """{"type":"object","properties":{"check":{"type":"string","enum":["ownership","validate_marketplace","studio_verify"]}},"required":["check"]}""")
        ];
    }
}
