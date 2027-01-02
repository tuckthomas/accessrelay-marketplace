using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AccessRelay.GoogleColab.Mcp;

internal static class ColabMcpHost
{
    private static ColabMcpService? _service;

    internal static ColabMcpService Service =>
        _service ?? throw new InvalidOperationException("ColabMcpService has not been initialized.");

    internal static void Initialize(ColabMcpService service) => _service = service;

    internal static CallToolResult Ok(JsonElement data) => new()
    {
        IsError = false,
        StructuredContent = data,
        Content = [new TextContentBlock { Text = data.GetRawText() }]
    };

    internal static CallToolResult Error(Exception ex)
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            error = ex.GetType().Name,
            message = ex.Message
        }, ColabMcpService.JsonOptions);
        return new()
        {
            IsError = true,
            StructuredContent = data,
            Content = [new TextContentBlock { Text = data.GetRawText() }]
        };
    }

    internal static async Task<CallToolResult> RunAsync(Func<Task<JsonElement>> action)
    {
        try { return Ok(await action().ConfigureAwait(false)); }
        catch (Exception ex) { return Error(ex); }
    }

    internal static CallToolResult Run(Func<JsonElement> action)
    {
        try { return Ok(action()); }
        catch (Exception ex) { return Error(ex); }
    }
}

[McpServerToolType]
public sealed class ColabMcpTools
{
    [McpServerTool(Name = "colab_status", ReadOnly = true, OpenWorld = false),
     Description("Read Google Colab account status, active/last job state, cleanup state, and background owner lock status without closing Studio or allocating a GPU. Set refreshBalance=true to query live CU balance (zero GPU spend).")]
    public static Task<CallToolResult> Status(
        CancellationToken cancellation,
        [Description("Query live Colab compute unit balance and active assignments (zero GPU spend).")] bool refreshBalance = false)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.GetStatusAsync(refreshBalance, cancellation));

    [McpServerTool(Name = "colab_list_recipes", ReadOnly = true, OpenWorld = false),
     Description("List all approved Google Colab training recipes from ColabRecipeCatalog.Default and whether local training scripts are available.")]
    public static CallToolResult ListRecipes()
        => ColabMcpHost.Run(() => ColabMcpHost.Service.ListRecipes());

    [McpServerTool(Name = "colab_preview_job", ReadOnly = true, OpenWorld = false),
     Description("Run the local dataset audit and staging validation for a recipe and dataset path without uploading or spending GPU units. Returns file count, total bytes, and the manifestSha256 approval digest required by colab_submit_job.")]
    public static Task<CallToolResult> PreviewJob(
        [Description("Approved recipe ID from colab_list_recipes.")] string recipeId,
        [Description("Path to dataset folder or manifest.")] string datasetPath,
        CancellationToken cancellation,
        [Description("Training epochs.")] int epochs = 10,
        [Description("Maximum session duration in minutes.")] int maxDurationMinutes = 30,
        [Description("Maximum compute units for this job.")] decimal maxComputeUnits = 2,
        [Description("Whether to cache staged dataset in Drive.")] bool cacheInDrive = false)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.PreviewJobAsync(
            recipeId, datasetPath, epochs, maxDurationMinutes, maxComputeUnits, cacheInDrive, cancellation));

    [McpServerTool(Name = "colab_start_session", OpenWorld = false),
     Description("Start an owned Google Colab GPU session using the limits configured in Studio's colab-settings.json. Spends compute units once started; never changes settings or triggers purchases.")]
    public static Task<CallToolResult> StartSession(CancellationToken cancellation)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.StartSessionAsync(cancellation));

    [McpServerTool(Name = "colab_submit_job", OpenWorld = false),
     Description("Submit an approved previewed training job to the running Colab session. Requires uploadConsent=true and the exact manifestSha256 from colab_preview_job. Runs in the detached ColabOwner background worker.")]
    public static Task<CallToolResult> SubmitJob(
        [Description("Approved recipe ID from colab_list_recipes.")] string recipeId,
        [Description("Path to dataset folder or manifest.")] string datasetPath,
        [Description("Exact approval digest returned by colab_preview_job.")] string manifestSha256,
        CancellationToken cancellation,
        [Description("Training epochs.")] int epochs = 10,
        [Description("Maximum session duration in minutes.")] int maxDurationMinutes = 30,
        [Description("Maximum compute units for this job.")] decimal maxComputeUnits = 2,
        [Description("Explicit user approval to upload the staged dataset and run training.")] bool uploadConsent = false,
        [Description("Whether to cache staged dataset in Drive.")] bool cacheInDrive = false)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.SubmitJobAsync(
            recipeId, datasetPath, manifestSha256, epochs, maxDurationMinutes, maxComputeUnits, uploadConsent, cacheInDrive, cancellation));

    [McpServerTool(Name = "colab_observe_job", ReadOnly = true, OpenWorld = false),
     Description("Read current progress, phase, checkpoint epoch, failure reason, and published candidate path for a Colab training job. Defaults to the latest tracked job when sessionId/jobId are omitted.")]
    public static Task<CallToolResult> ObserveJob(
        CancellationToken cancellation,
        [Description("Optional Colab session GUID.")] string? sessionId = null,
        [Description("Optional Colab job GUID.")] string? jobId = null)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.ObserveJobAsync(sessionId, jobId, cancellation));

    [McpServerTool(Name = "colab_cancel_job", OpenWorld = false, Idempotent = true),
     Description("Cancel a running Colab training job. Defaults to the active/latest job when sessionId/jobId are omitted.")]
    public static Task<CallToolResult> CancelJob(
        CancellationToken cancellation,
        [Description("Optional Colab session GUID.")] string? sessionId = null,
        [Description("Optional Colab job GUID.")] string? jobId = null)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.CancelJobAsync(sessionId, jobId, cancellation));

    [McpServerTool(Name = "colab_stop_session", OpenWorld = false, Idempotent = true),
     Description("Stop the owned Google Colab GPU session and verify cleanup.")]
    public static Task<CallToolResult> StopSession(CancellationToken cancellation)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.StopSessionAsync(cancellation));

    [McpServerTool(Name = "colab_reconcile", OpenWorld = false),
     Description("Reconcile unconfirmed Colab session cleanup state.")]
    public static Task<CallToolResult> Reconcile(
        CancellationToken cancellation,
        [Description("Set true only after manually confirming no active runtime remains on Colab.")] bool manualCleanupConfirmed = false)
        => ColabMcpHost.RunAsync(() => ColabMcpHost.Service.ReconcileAsync(manualCleanupConfirmed, cancellation));

    [McpServerTool(Name = "colab_list_candidates", ReadOnly = true, OpenWorld = false),
     Description("List downloaded candidate model folders under candidates/ along with validation summaries from training-run.json when present.")]
    public static CallToolResult ListCandidates()
        => ColabMcpHost.Run(() => ColabMcpHost.Service.ListCandidates());
}

[McpServerResourceType]
public sealed class ColabMcpResources
{
    [McpServerResource(UriTemplate = "colab://status", Name = "colab_status", MimeType = "application/json"),
     Description("Current redacted Google Colab status snapshot.")]
    public static async Task<string> Status(CancellationToken cancellation)
        => (await ColabMcpHost.Service.GetStatusAsync(refreshBalance: false, cancellation).ConfigureAwait(false)).GetRawText();

    [McpServerResource(UriTemplate = "colab://recipes", Name = "colab_recipes", MimeType = "application/json"),
     Description("Available approved Google Colab training recipes.")]
    public static string Recipes()
        => ColabMcpHost.Service.ListRecipes().GetRawText();

    [McpServerResource(UriTemplate = "colab://candidates", Name = "colab_candidates", MimeType = "application/json"),
     Description("Downloaded candidate model outputs and validation summaries.")]
    public static string Candidates()
        => ColabMcpHost.Service.ListCandidates().GetRawText();
}
