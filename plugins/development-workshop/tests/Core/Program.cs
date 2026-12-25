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
    Check(prompt.Contains("Studio Rule Marker") && prompt.Contains("Marketplace Rule Marker") && prompt.Contains("Skill Rule Marker"),
        "System prompt grounding missed AGENTS.md or SKILL.md.");

    Throws(() => ws.ResolveWorkspacePath("studio", "../escape.txt"), "Traversal escaped studio root.");
    Throws(() => ws.ResolveWorkspacePath("marketplace", ".git/config", forWrite: true), ".git write allowed.");
    Throws(() => ws.ResolveAnyWorkspacePath(Path.Combine(temp, "outside.txt")), "Absolute outside path allowed.");
    Check(ws.ResolveWorkspacePath("studio", "AGENTS.md") == Path.Combine(studio, "AGENTS.md"), "Valid studio path rejected.");

    // 2. Unified diff test.
    string diff = WorkshopWorkspace.CreateUnifiedDiff("studio/a.txt", "line1\nold\nline3", "line1\nnew\nline3");
    Check(diff.Contains("-old") && diff.Contains("+new"), "Unified diff missing expected lines.");

    // 3. Factory + plugin + mock LLM approval-gated tool loop test.
    var events = new List<WorkspacePluginEvent>();
    var approvalPosted = new TaskCompletionSource<PendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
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
            if (evt.Type == "chat.approval" && evt.Payload is PendingApproval pa) approvalPosted.TrySetResult(pa);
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

    await plugin.InvokeAsync("chatSend", JsonSerializer.SerializeToElement(new { message = "Write hello.txt" }), default);
    var approval = await approvalPosted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(approval.Kind == "write_file" && approval.Preview.Contains("+hello world"), "Approval diff preview missing.");
    Check(!File.Exists(Path.Combine(marketplace, "hello.txt")), "File was written before user approval!");

    await plugin.InvokeAsync("approvalRespond", JsonSerializer.SerializeToElement(new { id = approval.Id, approved = true }), default);
    await donePosted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(File.ReadAllText(Path.Combine(marketplace, "hello.txt")) == "hello world", "Approved file write was not applied.");
    lock (events) Check(events.Any(e => e.Type == "chat.warning"), "Expected chat.warning event when LLM emits a VRAM warning.");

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

    public Task<LlmServiceState> GetStateAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new LlmServiceState("mock", [], [], false, null, null, "ready", null));

    public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        LlmChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (Interlocked.Increment(ref _turn) == 1)
        {
            yield return new LlmStreamChunk("warning", Text: "Low free GPU VRAM: layers will spill to system RAM.");
            yield return new LlmStreamChunk("tool_call", ToolCall: new LlmToolCall(
                "call_1", "write_file", """{"repo":"marketplace","path":"hello.txt","content":"hello world"}"""));
            yield return new LlmStreamChunk("done", FinishReason: "tool_calls");
            yield break;
        }
        yield return new LlmStreamChunk("text", Text: "Done writing hello.txt.");
        yield return new LlmStreamChunk("done", FinishReason: "stop");
    }

    public Task<LlmConnectionTestResult> TestConnectionAsync(string providerId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new LlmConnectionTestResult(true, "OK", 1));

    public Task<IReadOnlyList<string>> ListModelsAsync(string providerId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(["mock-model"]);

    public Task UnloadLocalModelAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
