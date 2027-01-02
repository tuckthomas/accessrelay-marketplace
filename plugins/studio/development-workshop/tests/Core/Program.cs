using System.Runtime.CompilerServices;
using System.Text.Json;
using AccessRelay.DevelopmentWorkshop;
using AccessRelayStudio.Core;

string temp = Path.Combine(Path.GetTempPath(), "ar-devworkshop-test-" + Guid.NewGuid().ToString("N"));
try
{
    string studio = Path.Combine(temp, "AccessRelayStudio-Source");
    string marketplace = Path.Combine(temp, "AccessRelayMarketplace-Source");
    string data = Path.Combine(temp, "data");
    Directory.CreateDirectory(Path.Combine(studio, "tools", "architecture"));
    Directory.CreateDirectory(Path.Combine(marketplace, "tools"));
    Directory.CreateDirectory(Path.Combine(marketplace, "skills", "create-vision-plugin"));
    Directory.CreateDirectory(Path.Combine(marketplace, "plugins", "demo-plugin"));
    File.WriteAllText(Path.Combine(studio, "tools", "architecture", "check_game_ownership.py"), "");
    File.WriteAllText(Path.Combine(studio, "AGENTS.md"), "Studio Rule Marker");
    File.WriteAllText(Path.Combine(marketplace, "tools", "validate.py"), "");
    File.WriteAllText(Path.Combine(marketplace, "tools", "pack_builder.py"), "");
    File.WriteAllText(Path.Combine(marketplace, "AGENTS.md"), "Marketplace Rule Marker");
    File.WriteAllText(Path.Combine(marketplace, "skills", "create-vision-plugin", "SKILL.md"), "Skill Rule Marker");
    File.WriteAllText(Path.Combine(marketplace, "plugins", "demo-plugin", "pack-spec.json"), """{"id":"demo-plugin","name":"Demo","kind":"plugin"}""");

    // 1. Workspace path sandbox & grounding tests.
    var ws = new WorkshopWorkspace(data, studio, marketplace);
    ws.Save(new WorkshopSettings(studio, marketplace, "", "review"));
    var paths = ws.Inspect();
    Check(paths.StudioValid && paths.MarketplaceValid && paths.SkillLoaded && paths.StudioAgentsLoaded && paths.MarketplaceAgentsLoaded,
        "Workspace path inspection failed.");
    string prompt = ws.BuildSystemPrompt();
    Check(prompt.Length < 3000, $"System prompt is unexpectedly large ({prompt.Length} chars).");
    Check(prompt.Contains("studio/AGENTS.md") && prompt.Contains("marketplace/AGENTS.md") && prompt.Contains("marketplace/skills/create-vision-plugin/SKILL.md"),
        "System prompt should list on-demand AGENTS.md and SKILL.md paths.");
    Check(!prompt.Contains("Studio Rule Marker") && !prompt.Contains("Marketplace Rule Marker") && !prompt.Contains("Skill Rule Marker"),
        "System prompt should not inline full AGENTS.md or SKILL.md content.");
    Check(prompt.Contains("Do NOT reply with step-by-step tutorials"),
        "System prompt should instruct calling tools directly rather than printing JSON tutorials.");

    // 1b. Fallback tool-call extraction tests.
    var knownTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "read_file", "search_text", "list_files", "edit_file", "write_file", "git_status", "git_diff", "run_check"
    };
    var tagCalls = WorkshopAgentLoop.TryExtractFallbackToolCalls(
        "Let me check.\n<tool_call>{\"name\":\"read_file\",\"arguments\":{\"repo\":\"marketplace\",\"path\":\"AGENTS.md\"}}</tool_call>",
        knownTools, step: 0, out bool tagMatched);
    Check(tagMatched && tagCalls.Count == 1 && tagCalls[0].Name == "read_file" && tagCalls[0].Id == "fallback_0_0",
        "Fallback XML tag extraction failed.");
    Check(!WorkshopAgentLoop.StripToolCallTags("Before\n<tool_call>{}</tool_call>\nAfter").Contains("<tool_call>", StringComparison.OrdinalIgnoreCase),
        "StripToolCallTags did not remove tool_call tags.");

    string dolphinProse = """
        ### Steps to Update
        1. Read the file:
        ```json
        {"name": "read_file", "arguments": {"repo": "marketplace", "path": "AGENTS.md"}}
        ```
        2. Write the updated file:
        ```json
        {"name": "write_file", "arguments": {"repo": "marketplace", "path": "AGENTS.md", "content": "<Updated content here>"}}
        ```
        """;
    var proseCalls = WorkshopAgentLoop.TryExtractFallbackToolCalls(dolphinProse, knownTools, step: 1, out bool proseTagMatched);
    Check(!proseTagMatched && proseCalls.Count == 1 && proseCalls[0].Name == "read_file",
        "Fallback fenced JSON extraction should return only read_file and skip placeholder write_file.");

    string mixedNonPlaceholder = """
        ```json
        {"name": "read_file", "arguments": {"repo": "marketplace", "path": "AGENTS.md"}}
        ```
        ```json
        {"name": "edit_file", "arguments": {"repo": "marketplace", "path": "AGENTS.md", "old_text": "alpha", "new_text": "beta"}}
        ```
        """;
    var readFirstCalls = WorkshopAgentLoop.TryExtractFallbackToolCalls(mixedNonPlaceholder, knownTools, step: 2, out _);
    Check(readFirstCalls.Count == 1 && readFirstCalls[0].Name == "read_file",
        "Fallback read-first guard should return only read-only calls when mixed with mutating calls.");

    string editBlock = """
        ```json
        {"name": "edit_file", "arguments": {"repo": "marketplace", "path": "notes.txt", "old_text": "hello", "new_text": "goodbye"}}
        ```
        """;
    var editCalls = WorkshopAgentLoop.TryExtractFallbackToolCalls(editBlock, knownTools, step: 3, out _);
    Check(editCalls.Count == 1 && editCalls[0].Name == "edit_file",
        "Fallback fenced edit_file extraction failed.");

    Throws(() => ws.ResolveWorkspacePath("studio", "../escape.txt"), "Traversal escaped studio root.");
    Throws(() => ws.ResolveWorkspacePath("marketplace", ".git/config", forWrite: true), ".git write allowed.");
    Throws(() => ws.ResolveAnyWorkspacePath(Path.Combine(temp, "outside.txt")), "Absolute outside path allowed.");
    Check(ws.ResolveWorkspacePath("studio", "AGENTS.md") == Path.Combine(studio, "AGENTS.md"), "Valid studio path rejected.");

    // 2. Unified diff test.
    string diff = WorkshopWorkspace.CreateUnifiedDiff("studio/a.txt", "line1\nold\nline3", "line1\nnew\nline3");
    Check(diff.Contains("-old") && diff.Contains("+new"), "Unified diff missing expected lines.");

    // 3. Factory + plugin + mock LLM approval-gated tool loop test.
    var crlfFile = Path.Combine(marketplace, "crlf.txt");
    File.WriteAllText(crlfFile, "first line\r\nsecond line\r\nthird line\r\n");

    var events = new List<WorkspacePluginEvent>();
    var pendingApprovals = new Queue<TaskCompletionSource<PendingApproval>>();
    var writeApprovalTcs = new TaskCompletionSource<PendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
    var editApprovalTcs = new TaskCompletionSource<PendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
    pendingApprovals.Enqueue(writeApprovalTcs);
    pendingApprovals.Enqueue(editApprovalTcs);
    var donePosted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var mockLlm = new MockLlmService();
    var context = new GamePluginContext(marketplace, data)
    {
        DataDirectory = data,
        AppDirectory = studio,
        Llm = mockLlm,
        PublishEvent = evt =>
        {
            lock (events) events.Add(evt);
            if (evt.Type == "chat.approval" && evt.Payload is PendingApproval pa)
            {
                lock (pendingApprovals)
                {
                    if (pendingApprovals.Count > 0) pendingApprovals.Dequeue().TrySetResult(pa);
                }
            }
            if (evt.Type == "chat.done") donePosted.TrySetResult(true);
        }
    };

    var factory = new DevelopmentWorkshopFactory();
    using var plugin = factory.Create(context);
    Check(plugin.Id == DevelopmentWorkshopPlugin.PluginId, "Plugin ID mismatch.");

    await plugin.InvokeAsync("saveSettings", JsonSerializer.SerializeToElement(new
    {
        studioRoot = studio, marketplaceRoot = marketplace, approvalMode = "review"
    }), default);

    await plugin.InvokeAsync("chatSend", JsonSerializer.SerializeToElement(new { message = "Write hello.txt, list files, edit crlf.txt, and read AGENTS.md" }), default);
    var approval = await writeApprovalTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(approval.Kind == "write_file" && approval.Preview.Contains("+hello world"), "Approval diff preview missing.");
    Check(!File.Exists(Path.Combine(marketplace, "hello.txt")), "File was written before user approval!");

    await plugin.InvokeAsync("approvalRespond", JsonSerializer.SerializeToElement(new { id = approval.Id, approved = true }), default);
    var editApproval = await editApprovalTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(editApproval.Kind == "edit_file" && editApproval.Preview.Contains("-second line") && editApproval.Preview.Contains("+updated line"),
        "Edit approval diff preview missing.");
    await plugin.InvokeAsync("approvalRespond", JsonSerializer.SerializeToElement(new { id = editApproval.Id, approved = true }), default);

    await donePosted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(File.ReadAllText(Path.Combine(marketplace, "hello.txt")) == "hello world", "Approved file write was not applied.");
    string editedContent = File.ReadAllText(crlfFile);
    Check(editedContent == "first line\r\nupdated line\r\nthird line\r\n", "edit_file did not preserve CRLF line endings or apply edit.");
    Check(mockLlm.SawLocalTemperature, "Expected LocalGguf provider requests to use temperature 0.2.");
    Check(mockLlm.SawAgentsReadResult, "Expected fallback fenced JSON read_file result to be fed back on next turn.");
    Check(mockLlm.SawListFilesResult, "Expected list_files tool result to include AGENTS.md and plugins/.");
    Check(mockLlm.SawEditMissingError, "Expected edit_file with missing old_text to return an error.");
    lock (events) Check(events.Any(e => e.Type == "chat.warning"), "Expected chat.warning event when LLM emits a VRAM warning.");

    await DatasetChecks.RunAsync(temp);

    Console.WriteLine("SUCCESS Development Workshop Core verification passed.");
}
finally
{
    if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
static void Throws(Action action, string message)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception(message);
}

sealed class MockLlmService : IStudioLlmService
{
    private int _turn;
    internal bool SawLocalTemperature { get; private set; }
    internal bool SawAgentsReadResult { get; private set; }
    internal bool SawListFilesResult { get; private set; }
    internal bool SawEditMissingError { get; private set; }

    public Task<LlmServiceState> GetStateAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new LlmServiceState(
            "local-gguf",
            [new LlmProviderStatus("local-gguf", "Local GGUF", AiProviderKind.LocalGguf, "", "", "mock-gguf", 8192, -1, 10, false, "", true, true)],
            [],
            true,
            null,
            null,
            "ready",
            null));

    public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        LlmChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (request.Temperature is { } t && Math.Abs(t - 0.2) < 0.001) SawLocalTemperature = true;
        foreach (var msg in request.Messages.Where(m => m.Role == "tool"))
        {
            if (msg.Name == "read_file" && msg.Content.Contains("Marketplace Rule Marker")) SawAgentsReadResult = true;
            if (msg.Name == "list_files" && msg.Content.Contains("AGENTS.md") && msg.Content.Contains("plugins/")) SawListFilesResult = true;
            if (msg.Name == "edit_file" && msg.Content.Contains("old_text was not found")) SawEditMissingError = true;
        }

        int turn = Interlocked.Increment(ref _turn);
        if (turn == 1)
        {
            yield return new LlmStreamChunk("warning", Text: "Low free GPU VRAM: layers will spill to system RAM.");
            yield return new LlmStreamChunk("tool_call", ToolCall: new LlmToolCall(
                "call_1", "write_file", """{"repo":"marketplace","path":"hello.txt","content":"hello world"}"""));
            yield return new LlmStreamChunk("done", FinishReason: "tool_calls");
            yield break;
        }
        if (turn == 2)
        {
            yield return new LlmStreamChunk("tool_call", ToolCall: new LlmToolCall(
                "call_2", "list_files", """{"repo":"marketplace"}"""));
            yield return new LlmStreamChunk("done", FinishReason: "tool_calls");
            yield break;
        }
        if (turn == 3)
        {
            yield return new LlmStreamChunk("tool_call", ToolCall: new LlmToolCall(
                "call_3", "edit_file", """{"repo":"marketplace","path":"crlf.txt","old_text":"does not exist","new_text":"nope"}"""));
            yield return new LlmStreamChunk("done", FinishReason: "tool_calls");
            yield break;
        }
        if (turn == 4)
        {
            yield return new LlmStreamChunk("tool_call", ToolCall: new LlmToolCall(
                "call_4", "edit_file", """{"repo":"marketplace","path":"crlf.txt","old_text":"second line","new_text":"updated line"}"""));
            yield return new LlmStreamChunk("done", FinishReason: "tool_calls");
            yield break;
        }
        if (turn == 5)
        {
            // Plain text response with fenced JSON (no native tool_call chunks).
            yield return new LlmStreamChunk("text", Text: "Checking AGENTS.md:\n```json\n{\"name\":\"read_file\",\"arguments\":{\"repo\":\"marketplace\",\"path\":\"AGENTS.md\"}}\n```");
            yield return new LlmStreamChunk("done", FinishReason: "stop");
            yield break;
        }
        yield return new LlmStreamChunk("text", Text: "Done with all steps.");
        yield return new LlmStreamChunk("done", FinishReason: "stop");
    }

    public Task<LlmConnectionTestResult> TestConnectionAsync(string providerId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new LlmConnectionTestResult(true, "OK", 1));

    public Task<IReadOnlyList<string>> ListModelsAsync(string providerId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(["mock-model"]);

    public Task UnloadLocalModelAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
