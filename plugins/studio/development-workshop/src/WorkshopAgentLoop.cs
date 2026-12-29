using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AccessRelayStudio.Core;

namespace AccessRelay.DevelopmentWorkshop;

public sealed record ChatEntry(string Role, string Content, string? ToolName = null, string? ToolCallId = null);

public sealed record PendingApproval(string Id, string Kind, string Title, string Preview, string? Repo, string? Path);

internal sealed class WorkshopAgentLoop
{
    private const int MaxToolTurns = 12;
    private const int MaxReadChars = 16000;
    private const int MaxListEntries = 150;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly HashSet<string> ReadOnlyTools = new(StringComparer.Ordinal)
    {
        "read_file", "search_text", "list_files", "git_status", "git_diff"
    };
    private static readonly HashSet<string> MutatingTools = new(StringComparer.Ordinal)
    {
        "write_file", "edit_file", "run_check"
    };
    private static readonly Regex ToolTagRegex = new(
        @"<(?:tool_call|function_call)>\s*(.*?)\s*</(?:tool_call|function_call)>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FencedBlockRegex = new(
        @"```(?:json|tool_call|tool)?\s*(.*?)\s*```",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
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
        var knownTools = tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        double? temperature = await ResolveTemperatureAsync(providerId, ct).ConfigureAwait(false);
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

                var request = new LlmChatRequest(messages, tools, providerId, modelOverride, Temperature: temperature);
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

                string rawText = assistantText.ToString();
                bool tagMatched = false;
                if (calls.Count == 0 && !string.IsNullOrWhiteSpace(rawText))
                {
                    calls = TryExtractFallbackToolCalls(rawText, knownTools, step, out tagMatched);
                }

                string historyText = tagMatched ? StripToolCallTags(rawText) : rawText;
                lock (_gate)
                {
                    _history.Add(new LlmMessage("assistant", historyText, ToolCalls: calls.Count > 0 ? calls : null));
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

            int? Int(string name) =>
                args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int num) ? num : null;

            switch (call.Name)
            {
                case "read_file":
                {
                    string repo = Str("repo", "marketplace");
                    string path = Str("path");
                    string full = _workspace.ResolveWorkspacePath(repo, path, forWrite: false);
                    if (!File.Exists(full)) return JsonSerializer.Serialize(new { error = "File not found: " + path });
                    string text = await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);
                    int? startArg = Int("start_line");
                    int? endArg = Int("end_line");
                    if (startArg is not null || endArg is not null)
                    {
                        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
                        int total = lines.Length;
                        int start = Math.Clamp(startArg ?? 1, 1, Math.Max(1, total));
                        int end = Math.Clamp(endArg ?? total, start, Math.Max(start, total));
                        string slice = string.Join('\n', lines[(start - 1)..end]);
                        bool sliceTruncated = slice.Length > MaxReadChars;
                        if (sliceTruncated) slice = slice[..MaxReadChars] + "\n... (truncated; pass a smaller start_line/end_line range)";
                        return JsonSerializer.Serialize(new { repo, path, total_lines = total, start_line = start, end_line = end, truncated = sliceTruncated, content = slice });
                    }
                    bool truncated = text.Length > MaxReadChars;
                    if (truncated) text = text[..MaxReadChars] + "\n... (truncated; pass start_line and end_line to read a specific section)";
                    return JsonSerializer.Serialize(new { repo, path, truncated, content = text });
                }
                case "list_files":
                {
                    string repo = Str("repo", "marketplace");
                    string path = Str("path").Trim();
                    string dir = string.IsNullOrEmpty(path)
                        ? _workspace.ResolveWorkspaceRoot(repo)
                        : _workspace.ResolveWorkspacePath(repo, path, forWrite: false);
                    if (!Directory.Exists(dir)) return JsonSerializer.Serialize(new { error = "Directory not found: " + path });
                    string[] skipDirs = [".git", "node_modules", "bin", "obj", "dist", "artifacts", "__pycache__"];
                    var dirs = new List<string>();
                    var files = new List<string>();
                    foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
                    {
                        string name = Path.GetFileName(entry);
                        if (Directory.Exists(entry))
                        {
                            if (!skipDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) dirs.Add(name + "/");
                        }
                        else
                        {
                            files.Add(name);
                        }
                    }
                    dirs.Sort(StringComparer.OrdinalIgnoreCase);
                    files.Sort(StringComparer.OrdinalIgnoreCase);
                    var combined = dirs.Concat(files).ToList();
                    bool truncated = combined.Count > MaxListEntries;
                    var entries = truncated ? combined.Take(MaxListEntries).ToList() : combined;
                    return JsonSerializer.Serialize(new { repo, path, entries, truncated });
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
                case "edit_file":
                {
                    string repo = Str("repo", "marketplace");
                    string path = Str("path");
                    string oldText = Str("old_text");
                    string newText = Str("new_text");
                    if (oldText.Length == 0)
                        return JsonSerializer.Serialize(new { error = "old_text must not be empty." });
                    string full = _workspace.ResolveWorkspacePath(repo, path, forWrite: true);
                    if (!File.Exists(full)) return JsonSerializer.Serialize(new { error = "File not found: " + path });
                    string existing = await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);
                    bool useCrlf = existing.Contains("\r\n", StringComparison.Ordinal);
                    string normExisting = NormalizeNewlines(existing);
                    string normOld = NormalizeNewlines(oldText);
                    string normNew = NormalizeNewlines(newText);
                    int matches = CountOccurrences(normExisting, normOld);
                    if (matches == 0)
                        return JsonSerializer.Serialize(new { error = "old_text was not found in the file. Call read_file first to inspect the exact lines." });
                    if (matches > 1)
                        return JsonSerializer.Serialize(new { error = $"old_text matched {matches} locations. Include more surrounding lines so it matches uniquely." });
                    int pos = normExisting.IndexOf(normOld, StringComparison.Ordinal);
                    string normUpdated = string.Concat(normExisting.AsSpan(0, pos), normNew, normExisting.AsSpan(pos + normOld.Length));
                    string updated = useCrlf ? normUpdated.Replace("\n", "\r\n", StringComparison.Ordinal) : normUpdated;
                    string diff = WorkshopWorkspace.CreateUnifiedDiff($"{repo}/{path}", existing, updated);
                    bool approved = await WaitForApprovalAsync("edit_file", $"Edit {repo}/{path}", diff, repo, path, ct).ConfigureAwait(false);
                    if (!approved) return JsonSerializer.Serialize(new { rejected = true, message = "User rejected file edit." });
                    await File.WriteAllTextAsync(full, updated, Utf8NoBom, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(new { applied = true, repo, path, bytes = updated.Length });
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
                    await File.WriteAllTextAsync(full, content, Utf8NoBom, ct).ConfigureAwait(false);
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

    private async Task<double?> ResolveTemperatureAsync(string? providerId, CancellationToken ct)
    {
        try
        {
            var state = await _llm.GetStateAsync(ct).ConfigureAwait(false);
            string targetId = !string.IsNullOrWhiteSpace(providerId) ? providerId : state.ActiveProviderId;
            var provider = state.Providers.FirstOrDefault(p => p.Id == targetId);
            if (provider?.Kind is AiProviderKind.LocalGguf or AiProviderKind.OpenAiCompatible)
                return 0.2;
        }
        catch (Exception) { }
        return null;
    }

    internal static string StripToolCallTags(string text) =>
        ToolTagRegex.Replace(text, "").Trim();

    internal static List<LlmToolCall> TryExtractFallbackToolCalls(
        string text,
        IReadOnlySet<string> knownTools,
        int step,
        out bool tagMatched)
    {
        tagMatched = false;
        var results = new List<LlmToolCall>();

        // Pass 1: explicit <tool_call> or <function_call> XML tags.
        var tagMatches = ToolTagRegex.Matches(text);
        if (tagMatches.Count > 0)
        {
            foreach (Match m in tagMatches)
            {
                string body = m.Groups[1].Value.Trim();
                TryParseToolJsonPayload(body, knownTools, step, applyPlaceholderGuard: false, results);
            }
            if (results.Count > 0)
            {
                tagMatched = true;
                return results;
            }
        }

        // Pass 2: fenced JSON/tool code blocks, or a standalone JSON object response.
        var fencedMatches = FencedBlockRegex.Matches(text);
        if (fencedMatches.Count > 0)
        {
            foreach (Match m in fencedMatches)
            {
                string body = m.Groups[1].Value.Trim();
                TryParseToolJsonPayload(body, knownTools, step, applyPlaceholderGuard: true, results);
            }
        }
        else
        {
            string trimmed = text.Trim();
            if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
                TryParseToolJsonPayload(trimmed, knownTools, step, applyPlaceholderGuard: true, results);
        }

        // Read-first guard for Pass 2: when a prose response mixes read-only and mutating calls,
        // execute only the read-only calls first so the model sees real file contents before editing.
        bool hasRead = results.Any(c => ReadOnlyTools.Contains(c.Name));
        bool hasMutating = results.Any(c => MutatingTools.Contains(c.Name));
        if (hasRead && hasMutating)
            return results.Where(c => ReadOnlyTools.Contains(c.Name)).ToList();

        return results;
    }

    private static void TryParseToolJsonPayload(
        string payload,
        IReadOnlySet<string> knownTools,
        int step,
        bool applyPlaceholderGuard,
        List<LlmToolCall> results)
    {
        if (payload.Length == 0 || (payload[0] != '{' && payload[0] != '[')) return;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                    TryExtractSingleToolObject(item, knownTools, step, applyPlaceholderGuard, results);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                TryExtractSingleToolObject(root, knownTools, step, applyPlaceholderGuard, results);
            }
        }
        catch (JsonException) { }
    }

    private static void TryExtractSingleToolObject(
        JsonElement obj,
        IReadOnlySet<string> knownTools,
        int step,
        bool applyPlaceholderGuard,
        List<LlmToolCall> results)
    {
        if (obj.ValueKind != JsonValueKind.Object) return;
        if (!obj.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String) return;
        string name = nameEl.GetString()!;
        if (!knownTools.Contains(name)) return;

        JsonElement argsEl;
        if (obj.TryGetProperty("arguments", out var aEl)) argsEl = aEl;
        else if (obj.TryGetProperty("parameters", out var pEl)) argsEl = pEl;
        else return;

        JsonDocument? parsedStringArgs = null;
        try
        {
            if (argsEl.ValueKind == JsonValueKind.String)
            {
                string raw = argsEl.GetString() ?? "";
                parsedStringArgs = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
                argsEl = parsedStringArgs.RootElement;
            }
            if (argsEl.ValueKind != JsonValueKind.Object) return;
            if (!ValidateRequiredArgs(name, argsEl, applyPlaceholderGuard)) return;

            string id = $"fallback_{step}_{results.Count}";
            results.Add(new LlmToolCall(id, name, argsEl.GetRawText()));
        }
        catch (JsonException) { }
        finally
        {
            parsedStringArgs?.Dispose();
        }
    }

    private static bool ValidateRequiredArgs(string name, JsonElement args, bool applyPlaceholderGuard)
    {
        static bool NonEmpty(JsonElement obj, string key) =>
            obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString());
        static bool IsPlaceholder(string value)
        {
            string t = value.Trim();
            return t == "..." || (t.StartsWith('<') && t.EndsWith('>') && t.Length < 80 && !t.Contains('\n'));
        }

        switch (name)
        {
            case "read_file":
                return NonEmpty(args, "path");
            case "search_text":
                return NonEmpty(args, "query");
            case "run_check":
                return NonEmpty(args, "check");
            case "write_file":
                if (!NonEmpty(args, "path")) return false;
                if (!args.TryGetProperty("content", out var contentEl) || contentEl.ValueKind != JsonValueKind.String) return false;
                if (applyPlaceholderGuard && IsPlaceholder(contentEl.GetString()!)) return false;
                return true;
            case "edit_file":
                if (!NonEmpty(args, "path") || !NonEmpty(args, "old_text")) return false;
                if (!args.TryGetProperty("new_text", out var newEl) || newEl.ValueKind != JsonValueKind.String) return false;
                if (applyPlaceholderGuard && (IsPlaceholder(args.GetProperty("old_text").GetString()!) || IsPlaceholder(newEl.GetString()!)))
                    return false;
                return true;
            case "list_files":
            case "git_status":
            case "git_diff":
                return NonEmpty(args, "repo");
            default:
                return true;
        }
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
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
            Tool("read_file", "Read a file inside AccessRelayStudio-Source ('studio') or AccessRelayMarketplace-Source ('marketplace'). Optionally specify 1-based inclusive start_line and end_line.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]},"path":{"type":"string"},"start_line":{"type":"integer"},"end_line":{"type":"integer"}},"required":["repo","path"]}"""),
            Tool("list_files", "List files and directories inside 'studio' or 'marketplace'. Omit path to list the repository root.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]},"path":{"type":"string"}},"required":["repo"]}"""),
            Tool("search_text", "Search source files inside 'studio' or 'marketplace' for a text snippet.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]},"query":{"type":"string"}},"required":["repo","query"]}"""),
            Tool("edit_file", "Replace a unique exact text snippet inside an existing file in 'studio' or 'marketplace'. Gated by approval mode.",
                """{"type":"object","properties":{"repo":{"type":"string","enum":["studio","marketplace"]},"path":{"type":"string"},"old_text":{"type":"string"},"new_text":{"type":"string"}},"required":["repo","path","old_text","new_text"]}"""),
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
