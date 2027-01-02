using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.GoogleColab;

internal sealed record ColabPluginSettings(
    bool LocalOnly = true,
    string SubscriberEmailLabel = "",
    string VenvDirectory = "",
    string MarketplaceRoot = "",
    string PythonExecutable = "",
    bool IncludedAllowanceConfirmed = true,
    decimal IncludedUnitsAllowance = 0,
    decimal SessionUnitCeiling = 5,
    decimal ReserveUnits = 10,
    int MaxDurationMinutes = 30,
    int ReuseIdleMinutes = 0,
    string Accelerator = "T4",
    string[]? EnabledWorkloads = null,
    string ChatModel = GoogleColabPlugin.DefaultChatModel);

internal sealed record ColabHostOverrides(
    string? MarketplaceRoot = null,
    string? PythonExecutable = null,
    bool DetachOnDispose = true);

public sealed partial class GoogleColabPlugin : IAiProviderPlugin, IAiProviderVoiceOffload, IAiProviderTrainingOrchestrator
{
    public const string PluginId = "google-colab";
    internal const string DefaultChatModel = "Qwen/Qwen2.5-3B-Instruct";
    internal static readonly string[] AllowlistedChatModels =
    [
        "Qwen/Qwen2.5-3B-Instruct",
        "Qwen/Qwen2.5-7B-Instruct",
        "Qwen/Qwen2.5-Coder-7B-Instruct",
        "Qwen/Qwen2.5-1.5B-Instruct"
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly GamePluginContext _context;
    private readonly string _dataDir;
    private readonly string _settingsPath;
    private readonly string _ledgerDir;
    private readonly string _stagingDir;
    private readonly string _quarantineDir;
    private readonly string _outputDir;
    private readonly TimeProvider _clock;
    private readonly ColabRecipeCatalog _catalog;
    private readonly Func<ColabPluginSettings, Guid, (IColabRuntime Runtime, IColabTransferRuntime Transfer)>? _runtimeFactory;
    private readonly Func<ColabPluginSettings, CancellationToken, Task<ColabCliCheckResult>>? _ensureCli;
    private readonly Func<ColabPluginSettings, CancellationToken, Task<IColabSignInFlow>>? _startSignIn;
    private readonly Func<ColabPluginSettings, CancellationToken, Task>? _logoutAction;
    private readonly ColabHostOverrides _overrides;
    private readonly object _gate = new();
    private readonly ColabConsentRegistry _consent = new();
    private ColabPluginSettings _settings;
    private IColabController? _manager;
    private IColabTransferRuntime? _activeTransfer;
    private ColabLedger? _ledger;
    private ColabWorker? _worker;
    private IColabSignInFlow? _signInFlow;
    private string? _signInMessage;
    private ColabCliCheckResult? _lastCliCheck;
    private ColabTransferPhase _lastPhase = ColabTransferPhase.Idle;
    private string _lastPhaseMessage = "";
    private string? _lastError;
    private DateTimeOffset? _lastRefreshedAt;
    private bool _disposed;

    public string Id => PluginId;
    public string Name => "Google Colab";
    public string DefaultModel => DefaultChatModel;
    public int DefaultContextLength => 8192;

    public GoogleColabPlugin(GamePluginContext context)
        : this(context, TimeProvider.System, ColabRecipeCatalog.Default, null, null, null, null) { }

    internal GoogleColabPlugin(
        GamePluginContext context,
        TimeProvider clock,
        ColabRecipeCatalog catalog,
        Func<ColabPluginSettings, Guid, (IColabRuntime Runtime, IColabTransferRuntime Transfer)>? runtimeFactory,
        Func<ColabPluginSettings, CancellationToken, Task<ColabCliCheckResult>>? ensureCli = null,
        Func<ColabPluginSettings, CancellationToken, Task<IColabSignInFlow>>? startSignIn = null,
        Func<ColabPluginSettings, CancellationToken, Task>? logoutAction = null,
        ColabHostOverrides? overrides = null)
    {
        _context = context;
        _clock = clock;
        _catalog = catalog;
        _runtimeFactory = runtimeFactory;
        _ensureCli = ensureCli;
        _startSignIn = startSignIn;
        _logoutAction = logoutAction;
        _overrides = overrides ?? new ColabHostOverrides();
        _dataDir = string.IsNullOrWhiteSpace(context.DataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AccessRelayStudio", "Plugins", PluginId)
            : Path.GetFullPath(context.DataDirectory);
        Directory.CreateDirectory(_dataDir);
        _settingsPath = Path.Combine(_dataDir, "colab-settings.json");
        _ledgerDir = Path.Combine(_dataDir, "ledger");
        _stagingDir = Path.Combine(_dataDir, "staging");
        _quarantineDir = Path.Combine(_dataDir, "quarantine");
        _outputDir = Path.Combine(_dataDir, "candidates");
        _settings = LoadSettings();
        // Reattach read-only. No CLI, GPU allocation or network activity on Studio startup.
        if (_runtimeFactory is null && !_settings.LocalOnly && _settings.SubscriberEmailLabel.Length > 0 &&
            File.Exists(Path.Combine(_dataDir, "training-status.json")))
            EnsureManager();
    }

    internal ColabPluginSettings Settings { get { lock (_gate) return _settings; } }
    internal bool IsOwnerRunning => (_manager as ColabOwnerClient)?.IsOwnerRunning ?? false;
    internal string OutputDirectory => _outputDir;
    internal string DataDirectory => _dataDir;

    private string EffectivePythonExecutable() =>
        !string.IsNullOrWhiteSpace(_overrides.PythonExecutable)
            ? _overrides.PythonExecutable
            : string.IsNullOrWhiteSpace(Settings.PythonExecutable) ? "python" : Settings.PythonExecutable;

    private string DefaultVenvDir => Path.Combine(_dataDir, "venv");

    private string DetectMarketplaceRoot()
    {
        if (!string.IsNullOrWhiteSpace(_context.PackageDirectory))
        {
            var dir = new DirectoryInfo(_context.PackageDirectory);
            for (int i = 0; i < 4 && dir is not null; i++, dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "plugins")) &&
                    File.Exists(Path.Combine(dir.FullName, "catalog.json")))
                    return dir.FullName;
            }
        }
        return "";
    }

    private ColabPluginSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return Sanitize(new ColabPluginSettings(VenvDirectory: DefaultVenvDir, MarketplaceRoot: DetectMarketplaceRoot()));
            var loaded = JsonSerializer.Deserialize<ColabPluginSettings>(File.ReadAllBytes(_settingsPath), Json);
            return Sanitize(loaded ?? new ColabPluginSettings());
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return Sanitize(new ColabPluginSettings());
        }
    }

    private ColabPluginSettings Sanitize(ColabPluginSettings raw)
    {
        var workloads = (raw.EnabledWorkloads ?? [])
            .Select(name => Enum.TryParse<ColabWorkload>(name, ignoreCase: true, out var w) ? w : ColabWorkload.Unknown)
            .Where(ColabPolicy.IsEligibleMlWorkload)
            .Select(w => w.ToString())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string accel = Enum.TryParse<ColabAccelerator>(raw.Accelerator, ignoreCase: true, out var a) && a != ColabAccelerator.Unspecified
            ? a.ToString() : "T4";
        string venv = string.IsNullOrWhiteSpace(raw.VenvDirectory) ? DefaultVenvDir : raw.VenvDirectory.Trim();
        string mp = string.IsNullOrWhiteSpace(raw.MarketplaceRoot) ? DetectMarketplaceRoot() : raw.MarketplaceRoot.Trim();
        string chatModel = AllowlistedChatModels.Contains(raw.ChatModel ?? "", StringComparer.Ordinal)
            ? raw.ChatModel! : DefaultChatModel;
        return raw with
        {
            SubscriberEmailLabel = (raw.SubscriberEmailLabel ?? "").Trim(),
            VenvDirectory = venv,
            MarketplaceRoot = mp,
            PythonExecutable = (raw.PythonExecutable ?? "").Trim(),
            IncludedUnitsAllowance = Math.Max(0, raw.IncludedUnitsAllowance),
            SessionUnitCeiling = Math.Max(0.1m, raw.SessionUnitCeiling),
            ReserveUnits = Math.Max(0, raw.ReserveUnits),
            MaxDurationMinutes = Math.Clamp(raw.MaxDurationMinutes, 1, 1440),
            ReuseIdleMinutes = Math.Clamp(raw.ReuseIdleMinutes, 0, 10),
            Accelerator = accel,
            EnabledWorkloads = workloads,
            ChatModel = chatModel
        };
    }

    private void SaveSettings(ColabPluginSettings next)
    {
        var clean = Sanitize(next);
        string temp = _settingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(clean, Json));
        File.Move(temp, _settingsPath, overwrite: true);
        lock (_gate) _settings = clean;
    }

    private static Guid AccountIdFor(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return Guid.Empty;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("accessrelay-colab-account:" + email.Trim().ToLowerInvariant()));
        return new Guid(hash.AsSpan(0, 16));
    }

    private ColabPolicy CurrentPolicy(ColabPluginSettings s)
    {
        if (s.LocalOnly) return ColabPolicy.LocalOnly;
        var workloads = (s.EnabledWorkloads ?? [])
            .Select(name => Enum.TryParse<ColabWorkload>(name, out var w) ? w : ColabWorkload.Unknown)
            .Where(ColabPolicy.IsEligibleMlWorkload);
        return _catalog.ToPolicy(workloads);
    }

    private IColabController EnsureManager()
    {
        lock (_gate)
        {
            if (_manager is not null) return _manager;
            var s = _settings;
            var account = AccountIdFor(s.SubscriberEmailLabel);
            if (account == Guid.Empty) throw new ColabException(ColabFailure.SignInRequired, "Enter your subscriber email label in Settings first.");

            var sub = new ColabSubscription(account, s.IncludedUnitsAllowance, s.IncludedAllowanceConfirmed,
                MinimumFreeMiB: 2048, ReuseIdleLimit: TimeSpan.FromMinutes(s.ReuseIdleMinutes));
            if (_runtimeFactory is null)
            {
                var limits = new ColabStartRequest(Enum.Parse<ColabAccelerator>(s.Accelerator),
                    new(s.SessionUnitCeiling, TimeSpan.FromMinutes(s.MaxDurationMinutes)), s.ReserveUnits);
                _activeTransfer = new ColabNativeCli(s.VenvDirectory, _dataDir, s.SubscriberEmailLabel, account, _clock);
                var settings = new ColabOwnerOptions(_dataDir, account, s.SubscriberEmailLabel, s.VenvDirectory,
                    sub, CurrentPolicy(s).EnabledRecipes.Keys.Order().ToArray(), limits);
                return _manager = new ColabOwnerClient(settings, _context.PackageDirectory, detachOnDispose: _overrides.DetachOnDispose);
            }

            var (runtime, transfer) = _runtimeFactory(s, account);
            _activeTransfer = transfer;
            _ledger ??= new ColabLedger(_ledgerDir);
            _worker = new ColabWorker(transfer, _catalog, _consent, _clock, update =>
            {
                lock (_gate)
                {
                    _lastPhase = update.Phase;
                    _lastPhaseMessage = update.Message;
                }
                _context.PublishEvent(new WorkspacePluginEvent("colab.phase", new
                {
                    jobId = update.JobId,
                    phase = update.Phase.ToString(),
                    percent = update.Percent,
                    message = update.Message
                }));
            });
            _manager = new ColabSessionManager(runtime, _ledger, sub, CurrentPolicy(s), _worker, _clock);
            return _manager;
        }
    }

    private async Task ResetManagerAsync()
    {
        IColabController? old;
        ColabNativeCli? transfer;
        lock (_gate)
        {
            old = _manager;
            transfer = _activeTransfer as ColabNativeCli;
            _manager = null; _activeTransfer = null; _worker = null; _ledger = null;
        }
        if (old is not null) await old.DisposeAsync().ConfigureAwait(false);
        transfer?.Dispose();
    }

    private string ResolveTrainingDir(string pluginId)
    {
        string marketplaceRoot = !string.IsNullOrWhiteSpace(_overrides.MarketplaceRoot)
            ? _overrides.MarketplaceRoot
            : Settings.MarketplaceRoot;
        if (!string.IsNullOrWhiteSpace(marketplaceRoot))
        {
            string pluginsDir = Path.Combine(marketplaceRoot, "plugins");
            string direct = Path.Combine(pluginsDir, pluginId, "training");
            if (Directory.Exists(direct)) return direct;
            if (Directory.Exists(pluginsDir))
            {
                foreach (string groupDir in Directory.EnumerateDirectories(pluginsDir))
                {
                    string nested = Path.Combine(groupDir, pluginId, "training");
                    if (Directory.Exists(nested)) return nested;
                }
            }
        }
        var installed = _context.GetStudioInfo().InstalledPlugins
            .FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (installed is not null)
        {
            string fromInstalled = Path.Combine(installed.PackageDirectory, "training");
            if (Directory.Exists(fromInstalled)) return fromInstalled;
        }
        return "";
    }

    private IReadOnlyList<object> ListRecipes() =>
        _catalog.All.Select(r =>
        {
            string dir = ResolveTrainingDir(r.PluginId);
            bool available = dir.Length > 0 &&
                File.Exists(Path.Combine(dir, r.AuditScript)) &&
                File.Exists(Path.Combine(dir, r.EntryScript));
            return (object)new
            {
                recipeId = r.RecipeId,
                pluginId = r.PluginId,
                title = r.Title,
                workload = r.Workload.ToString(),
                description = r.Description,
                maxEpochs = r.MaxEpochs,
                minimumFreeMiB = r.MinimumFreeMiB,
                available
            };
        }).ToArray();

    private void DisposeSignInFlow()
    {
        IColabSignInFlow? flow;
        lock (_gate) { flow = _signInFlow; _signInFlow = null; _signInMessage = null; }
        flow?.Dispose();
    }

    private object BuildStateView()
    {
        ColabPluginSettings s;
        IColabController? mgr;
        ColabCliCheckResult? cli;
        ColabTransferPhase phase;
        string phaseMsg;
        string? err;
        string? signInMsg;
        bool signInPending;
        DateTimeOffset? refreshed;
        lock (_gate)
        {
            s = _settings;
            mgr = _manager;
            cli = _lastCliCheck;
            phase = _lastPhase;
            phaseMsg = _lastPhaseMessage;
            err = _lastError;
            signInMsg = _signInMessage;
            signInPending = _signInFlow is not null;
            refreshed = _lastRefreshedAt;
        }
        var snapshot = (mgr as ColabOwnerClient)?.Read();
        var status = snapshot?.Status ?? mgr?.GetStatus() ?? new ColabStatus(
            ColabSessionState.Disconnected, null, null, null, ColabCleanup.None,
            s.LocalOnly ? ColabFailure.NotEnabled : ColabFailure.Unavailable);

        return new
        {
            nativeWindows = true,
            requiresWsl = false,
            cliPin = ColabNativeCli.Pin,
            cli = cli is null ? null : new { cli.Installed, cli.ExecutablePath, cli.VersionOutput, cli.Error },
            signIn = new
            {
                signedIn = !string.IsNullOrWhiteSpace(s.SubscriberEmailLabel),
                pending = signInPending,
                message = signInMsg
            },
            settings = s,
            allowlistedChatModels = AllowlistedChatModels,
            status = new
            {
                state = status.State.ToString(),
                sessionId = status.SessionId,
                activeJobId = status.ActiveJobId,
                cleanup = status.Cleanup.ToString(),
                failure = status.Failure.ToString(),
                accountUsage = status.AccountUsage is { } u ? new
                {
                    balance = u.Balance,
                    unitsPerHour = u.UnitsPerHour,
                    activeAssignments = u.ActiveAssignments,
                    observedAt = u.ObservedAt
                } : null,
                estimatedAccountHours = mgr?.EstimatedAccountHours,
                cleanupInstructions = mgr?.CleanupInstructions,
                lastRefreshedAt = refreshed,
                backgroundTraining = mgr is ColabOwnerClient,
                jobSessionId = snapshot?.JobSessionId,
                jobRecipeId = snapshot?.JobRecipeId,
                jobId = snapshot?.Job?.JobId,
                jobState = snapshot?.Job?.State.ToString(),
                jobFailure = snapshot?.Job?.Failure.ToString(),
                percent = snapshot?.Job?.Percent ?? 0,
                checkpointEpoch = snapshot?.CheckpointEpoch,
                publishedDirectory = snapshot?.Job is { State: ColabJobState.Completed } completed
                    ? ResolveCandidateDirectoryForJob(completed.JobId) : null,
                phase = (snapshot?.Phase?.Phase ?? phase).ToString(),
                phaseMessage = snapshot?.Phase?.Message ?? phaseMsg,
                lastError = err
            },
            recipes = ListRecipes(),
            candidateDirectory = _outputDir,
            policies = new
            {
                usesExistingUnitsOnly = true,
                noAutomaticPurchases = true,
                voiceOffloadFollowsActiveProvider = true,
                liveAudioLocalOnly = true,
                liveGameplayLocalOnly = true
            }
        };
    }

    public async Task<object?> InvokeAsync(string action, JsonElement args, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate) _lastError = null;
        try
        {
            if (action is "saveConfig" or "localOnly" or "beginSignIn" or "completeSignIn" or "signOut" or "provisionCli"
                && _manager?.GetStatus().ActiveJobId is not null)
                throw new ColabException(ColabFailure.Busy, "Stop or finish training before changing the Colab account or configuration.");
            switch (action)
            {
                case "getState":
                    return BuildStateView();
                case "checkCli":
                {
                    var res = await ColabNativeCli.CheckInstalledAsync(Settings.VenvDirectory, cancellationToken).ConfigureAwait(false);
                    lock (_gate) _lastCliCheck = res;
                    return BuildStateView();
                }
                case "provisionCli":
                {
                    var res = await ColabNativeCli.ProvisionVenvAsync(Settings.VenvDirectory, cancellationToken).ConfigureAwait(false);
                    lock (_gate) _lastCliCheck = res;
                    return BuildStateView();
                }
                case "beginSignIn":
                {
                    DisposeSignInFlow();
                    var s = Settings;
                    ColabCliCheckResult cliCheck;
                    if (_ensureCli is not null)
                    {
                        cliCheck = await _ensureCli(s, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        cliCheck = await ColabNativeCli.CheckInstalledAsync(s.VenvDirectory, cancellationToken).ConfigureAwait(false);
                        if (!cliCheck.Installed)
                            cliCheck = await ColabNativeCli.ProvisionVenvAsync(s.VenvDirectory, cancellationToken).ConfigureAwait(false);
                    }
                    lock (_gate) _lastCliCheck = cliCheck;
                    if (!cliCheck.Installed)
                        throw new ColabException(ColabFailure.Unavailable, cliCheck.Error ?? "Could not install pinned Colab CLI.");

                    IColabSignInFlow flow = _startSignIn is not null
                        ? await _startSignIn(s, cancellationToken).ConfigureAwait(false)
                        : new ColabSignInSession(s.VenvDirectory, _dataDir);
                    ColabSignInStartResult start;
                    try
                    {
                        start = await flow.StartAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        flow.Dispose();
                        throw;
                    }
                    if (start.AlreadySignedIn && !string.IsNullOrWhiteSpace(start.Email))
                    {
                        flow.Dispose();
                        SaveSettings(Settings with { SubscriberEmailLabel = start.Email, LocalOnly = false });
                        await ResetManagerAsync().ConfigureAwait(false);
                        var mgr = EnsureManager();
                        await mgr.RefreshAsync(cancellationToken).ConfigureAwait(false);
                        lock (_gate) _lastRefreshedAt = _clock.GetUtcNow();
                        return BuildStateView();
                    }
                    lock (_gate)
                    {
                        _signInFlow = flow;
                        _signInMessage = "Google sign-in opened in your browser (check your taskbar if it opened behind Studio). Paste the one-time code below.";
                    }
                    return BuildStateView();
                }
                case "completeSignIn":
                {
                    string code = Str(args, "code");
                    IColabSignInFlow? flow;
                    lock (_gate) flow = _signInFlow;
                    if (flow is null)
                        throw new ColabException(ColabFailure.SignInRequired, "Click Sign in with Google first.");
                    string email;
                    try
                    {
                        email = await flow.SubmitCodeAsync(code, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        DisposeSignInFlow();
                    }
                    SaveSettings(Settings with { SubscriberEmailLabel = email, LocalOnly = false });
                    await ResetManagerAsync().ConfigureAwait(false);
                    var mgr = EnsureManager();
                    await mgr.RefreshAsync(cancellationToken).ConfigureAwait(false);
                    lock (_gate) _lastRefreshedAt = _clock.GetUtcNow();
                    return BuildStateView();
                }
                case "cancelSignIn":
                    DisposeSignInFlow();
                    return BuildStateView();
                case "openSignInBrowser":
                {
                    lock (_gate) _signInFlow?.ReopenBrowser();
                    return BuildStateView();
                }
                case "signOut":
                {
                    DisposeSignInFlow();
                    await ResetManagerAsync().ConfigureAwait(false);
                    var s = Settings;
                    if (_logoutAction is not null)
                        await _logoutAction(s, cancellationToken).ConfigureAwait(false);
                    else
                        await ColabNativeCli.LogoutAsync(s.VenvDirectory, _dataDir, cancellationToken).ConfigureAwait(false);
                    SaveSettings(s with { SubscriberEmailLabel = "", LocalOnly = true });
                    lock (_gate) { _lastPhase = ColabTransferPhase.Idle; _lastPhaseMessage = ""; _lastRefreshedAt = null; }
                    return BuildStateView();
                }
                case "saveConfig":
                {
                    var cur = Settings;
                    var next = new ColabPluginSettings(
                        LocalOnly: Bool(args, "localOnly", cur.LocalOnly),
                        SubscriberEmailLabel: Str(args, "subscriberEmailLabel", cur.SubscriberEmailLabel),
                        VenvDirectory: Str(args, "venvDirectory", cur.VenvDirectory),
                        MarketplaceRoot: Str(args, "marketplaceRoot", cur.MarketplaceRoot),
                        PythonExecutable: Str(args, "pythonExecutable", cur.PythonExecutable),
                        IncludedAllowanceConfirmed: Bool(args, "includedAllowanceConfirmed", cur.IncludedAllowanceConfirmed),
                        IncludedUnitsAllowance: Dec(args, "includedUnitsAllowance", cur.IncludedUnitsAllowance),
                        SessionUnitCeiling: Dec(args, "sessionUnitCeiling", cur.SessionUnitCeiling),
                        ReserveUnits: Dec(args, "reserveUnits", cur.ReserveUnits),
                        MaxDurationMinutes: Int(args, "maxDurationMinutes", cur.MaxDurationMinutes),
                        ReuseIdleMinutes: Int(args, "reuseIdleMinutes", cur.ReuseIdleMinutes),
                        Accelerator: Str(args, "accelerator", cur.Accelerator),
                        EnabledWorkloads: args.ValueKind == JsonValueKind.Object && args.TryGetProperty("enabledWorkloads", out var ew) && ew.ValueKind == JsonValueKind.Array
                            ? ew.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
                            : cur.EnabledWorkloads,
                        ChatModel: Str(args, "chatModel", cur.ChatModel));
                    SaveSettings(next);
                    await ResetManagerAsync().ConfigureAwait(false);
                    return BuildStateView();
                }
                case "localOnly":
                {
                    bool enabled = Bool(args, "enabled", true);
                    SaveSettings(Settings with { LocalOnly = enabled });
                    if (enabled && _manager is not null)
                    {
                        var st = _manager.GetStatus();
                        if (st.SessionId is Guid sid) await _manager.StopAsync(sid).ConfigureAwait(false);
                    }
                    await ResetManagerAsync().ConfigureAwait(false);
                    return BuildStateView();
                }
                case "connect":
                case "refresh":
                {
                    if (Settings.LocalOnly) throw new ColabException(ColabFailure.NotEnabled);
                    var mgr = EnsureManager();
                    await mgr.RefreshAsync(cancellationToken).ConfigureAwait(false);
                    lock (_gate) _lastRefreshedAt = _clock.GetUtcNow();
                    return BuildStateView();
                }
                case "disconnect":
                {
                    await ResetManagerAsync().ConfigureAwait(false);
                    lock (_gate) { _lastPhase = ColabTransferPhase.Idle; _lastPhaseMessage = ""; }
                    return BuildStateView();
                }
                case "start":
                {
                    var s = Settings;
                    if (s.LocalOnly) throw new ColabException(ColabFailure.NotEnabled);
                    var mgr = EnsureManager();
                    var accel = Enum.Parse<ColabAccelerator>(s.Accelerator, ignoreCase: true);
                    var req = new ColabStartRequest(accel, new(s.SessionUnitCeiling, TimeSpan.FromMinutes(s.MaxDurationMinutes)), s.ReserveUnits);
                    await mgr.StartAsync(req, cancellationToken).ConfigureAwait(false);
                    return BuildStateView();
                }
                case "stop":
                {
                    if (_manager is not null)
                    {
                        var st = _manager.GetStatus();
                        if (st.SessionId is Guid sid) await _manager.StopAsync(sid).ConfigureAwait(false);
                    }
                    return BuildStateView();
                }
                case "reconcile":
                {
                    var mgr = EnsureManager();
                    await mgr.ReconcileAsync(Bool(args, "manualCleanupConfirmed", false)).ConfigureAwait(false);
                    return BuildStateView();
                }
                case "previewUpload":
                    return await PreviewUploadAsync(args, cancellationToken).ConfigureAwait(false);
                case "submitJob":
                    return await SubmitJobAsync(args, cancellationToken).ConfigureAwait(false);
                case "observeJob":
                {
                    var (sid, jid) = ReadIds(args);
                    if (_manager is null) return new { jobId = jid, state = "UnknownJob", failure = "UnknownJob", percent = 0 };
                    var u = _manager.Observe(sid, jid);
                    return new
                    {
                        jobId = u.JobId,
                        sessionId = sid,
                        state = u.State.ToString(),
                        failure = u.Failure.ToString(),
                        percent = u.Percent,
                        estimatedJobUnits = u.EstimatedJobUnits,
                        localOffer = u.LocalOffer.ToString(),
                        resultsCount = u.Results.Length,
                        publishedDirectory = u.State == ColabJobState.Completed ? ResolveCandidateDirectoryForJob(jid) : null
                    };
                }
                case "cancelJob":
                {
                    var (sid, jid) = ReadIds(args);
                    if (_manager is null) return new { jobId = jid, state = "UnknownJob", failure = "UnknownJob" };
                    var u = await _manager.CancelAsync(sid, jid).ConfigureAwait(false);
                    return new { jobId = u.JobId, sessionId = sid, state = u.State.ToString(), failure = u.Failure.ToString() };
                }
                case "evaluateCandidate":
                    return await EvaluateCandidateAsync(args, cancellationToken).ConfigureAwait(false);
                default:
                    throw new InvalidDataException($"Unknown Google Colab action: {action}");
            }
        }
        catch (ColabException ex)
        {
            lock (_gate) _lastError = ex.Message;
            return BuildStateView();
        }
    }

    private (ColabRecipeDefinition Recipe, string DatasetPath, int Epochs, int MaxMinutes, decimal MaxUnits) ParseJobArgs(JsonElement args)
    {
        foreach (var forbidden in new[] { "scriptPath", "rawScript", "extraArgs", "args", "outputPath", "command" })
        {
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(forbidden, out var f) &&
                f.ValueKind != JsonValueKind.Null && !(f.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(f.GetString())))
                throw new InvalidDataException($"Remote Colab recipes reject raw/unrestricted parameter '{forbidden}'.");
        }

        string recipeId = Str(args, "recipeId");
        var recipe = _catalog.Find(recipeId) ?? throw new InvalidDataException("Choose a supported ML training recipe.");
        string rawDataset = Str(args, "datasetPath");
        if (rawDataset.Length == 0) throw new InvalidDataException("Select a reviewed dataset manifest or folder.");
        string resolved = Path.IsPathFullyQualified(rawDataset)
            ? Path.GetFullPath(rawDataset)
            : !string.IsNullOrWhiteSpace(Settings.MarketplaceRoot)
                ? Path.GetFullPath(Path.Combine(Settings.MarketplaceRoot, rawDataset))
                : throw new InvalidDataException("Provide a full dataset path or configure Marketplace root.");
        if (!File.Exists(resolved) && !Directory.Exists(resolved))
            throw new InvalidDataException("The selected dataset path does not exist.");

        int epochs = Int(args, "epochs", 10);
        if (epochs < 1 || epochs > recipe.MaxEpochs)
            throw new InvalidDataException($"Epochs must be between 1 and {recipe.MaxEpochs}.");
        int maxMinutes = Int(args, "maxDurationMinutes", 30);
        if (maxMinutes < 1 || maxMinutes > 120)
            throw new InvalidDataException("Max duration must be between 1 and 120 minutes.");
        decimal maxUnits = Dec(args, "maxComputeUnits", 2m);
        if (maxUnits <= 0 || maxUnits > 50)
            throw new InvalidDataException("Max compute units must be positive and at most 50.");
        return (recipe, resolved, epochs, maxMinutes, maxUnits);
    }

    private async Task<(bool Passed, string Message)> RunLocalAuditAsync(ColabRecipeDefinition recipe, string datasetPath, CancellationToken ct)
    {
        string trainingDir = ResolveTrainingDir(recipe.PluginId);
        if (trainingDir.Length == 0)
            return (false, $"Could not locate training scripts for '{recipe.PluginId}'. Set Marketplace root in Settings.");
        string auditScript = Path.Combine(trainingDir, recipe.AuditScript);
        if (!File.Exists(auditScript))
            return (false, $"Missing local audit script: {recipe.AuditScript}");

        if (recipe.Workload is ColabWorkload.PolicyTraining or ColabWorkload.PolicyExperiment)
        {
            string manifest = Directory.Exists(datasetPath) ? Path.Combine(datasetPath, "dataset-manifest.json") : datasetPath;
            if (!File.Exists(manifest)) return (false, "Policy ML datasets require dataset-manifest.json.");
            string python = EffectivePythonExecutable();
            string report = Path.Combine(Path.GetTempPath(), $"ar-colab-audit-{Guid.NewGuid():N}.json");
            try
            {
                var info = new ProcessStartInfo(python)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = trainingDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                info.ArgumentList.Add(auditScript);
                info.ArgumentList.Add("--dataset-manifest");
                info.ArgumentList.Add(manifest);
                info.ArgumentList.Add("--out");
                info.ArgumentList.Add(report);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromMinutes(2));
                using var proc = Process.Start(info) ?? throw new IOException("Could not run local dataset audit.");
                var stderr = proc.StandardError.ReadToEndAsync(deadline.Token);
                _ = proc.StandardOutput.ReadToEndAsync(deadline.Token);
                await proc.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                if (proc.ExitCode != 0)
                    return (false, string.IsNullOrWhiteSpace(await stderr.ConfigureAwait(false))
                        ? "Local dataset audit failed (overlapping splits or invalid provenance)."
                        : (await stderr.ConfigureAwait(false)).Trim());
                return (true, "Policy dataset passed local split-isolation and provenance audit.");
            }
            finally { try { if (File.Exists(report)) File.Delete(report); } catch (IOException) { } }
        }

        if (recipe.Workload is ColabWorkload.VisionTraining or ColabWorkload.VisionExperiment)
        {
            var sessionDirs = FindVisionSessionDirs(datasetPath);
            if (sessionDirs.Count == 0)
                return (false, "Vision datasets require at least one train and one validation session folder containing session.json and labels.json.");

            int trainCount = 0, valCount = 0;
            foreach (string dir in sessionDirs)
            {
                try
                {
                    using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(dir, "labels.json"), ct).ConfigureAwait(false));
                    if (doc.RootElement.TryGetProperty("split", out var sp) && sp.ValueKind == JsonValueKind.String)
                    {
                        if (sp.GetString() == "train") trainCount++;
                        else if (sp.GetString() == "validation") valCount++;
                    }
                }
                catch (Exception e) when (e is IOException or JsonException)
                {
                    return (false, $"Failed reading labels.json in {Path.GetFileName(dir)}: {e.Message}");
                }
            }
            if (trainCount == 0 || valCount == 0)
                return (false, "Vision datasets require both 'train' and 'validation' session folders.");

            if (recipe.Workload == ColabWorkload.VisionExperiment)
            {
                bool hasThresholds = Directory.Exists(datasetPath) &&
                    Directory.EnumerateFiles(datasetPath, "locked-thresholds.json", SearchOption.AllDirectories).Any();
                if (!hasThresholds)
                    return (false, "Vision experiments require a locked-thresholds.json file inside the dataset folder.");
            }

            string python = EffectivePythonExecutable();
            string reportDir = Path.Combine(Path.GetTempPath(), $"ar-colab-vision-audit-{Guid.NewGuid():N}");
            try
            {
                var info = new ProcessStartInfo(python)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = trainingDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                info.ArgumentList.Add(auditScript);
                info.ArgumentList.Add("--sessions");
                foreach (string dir in sessionDirs) info.ArgumentList.Add(dir);
                info.ArgumentList.Add("--out");
                info.ArgumentList.Add(reportDir);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromMinutes(2));
                using var proc = Process.Start(info) ?? throw new IOException("Could not run local vision dataset audit.");
                var stdoutTask = proc.StandardOutput.ReadToEndAsync(deadline.Token);
                var stderrTask = proc.StandardError.ReadToEndAsync(deadline.Token);
                await proc.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                if (proc.ExitCode != 0)
                {
                    string stderr = (await stderrTask.ConfigureAwait(false)).Trim();
                    string stdout = (await stdoutTask.ConfigureAwait(false)).Trim();
                    string detail = !string.IsNullOrWhiteSpace(stderr) ? stderr : stdout;
                    return (false, string.IsNullOrWhiteSpace(detail)
                        ? "Local vision dataset audit failed (overlapping splits or invalid provenance)."
                        : detail);
                }
                return (true, $"Vision dataset passed local audit ({trainCount} train, {valCount} validation).");
            }
            finally { ColabStaging.TryDeleteDirectory(reportDir); }
        }

        return (false, $"Unsupported workload for local audit: {recipe.Workload}");
    }

    private static List<string> FindVisionSessionDirs(string datasetPath)
    {
        var dirs = new List<string>();
        if (!Directory.Exists(datasetPath)) return dirs;
        if (File.Exists(Path.Combine(datasetPath, "session.json")) && File.Exists(Path.Combine(datasetPath, "labels.json")))
            dirs.Add(Path.GetFullPath(datasetPath));
        foreach (var labelsFile in Directory.EnumerateFiles(datasetPath, "labels.json", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            string? parent = Path.GetDirectoryName(labelsFile);
            if (parent is not null && File.Exists(Path.Combine(parent, "session.json")))
            {
                string full = Path.GetFullPath(parent);
                if (!dirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(full);
            }
        }
        return dirs;
    }

    internal Dictionary<string, string> CollectStageMap(ColabRecipeDefinition recipe, string datasetPath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string trainingDir = ResolveTrainingDir(recipe.PluginId);
        if (trainingDir.Length > 0)
        {
            foreach (var py in Directory.EnumerateFiles(trainingDir, "*.py", SearchOption.TopDirectoryOnly))
                map[Path.GetFileName(py)] = py;
        }
        if (File.Exists(datasetPath))
        {
            string fullManifest = Path.GetFullPath(datasetPath);
            map["dataset/" + Path.GetFileName(fullManifest)] = fullManifest;
            if (fullManifest.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                string parentDir = Path.GetDirectoryName(fullManifest)!;
                string parentPrefix = parentDir.EndsWith(Path.DirectorySeparatorChar)
                    ? parentDir : parentDir + Path.DirectorySeparatorChar;
                using var doc = JsonDocument.Parse(File.ReadAllBytes(fullManifest));
                if (doc.RootElement.TryGetProperty("splits", out var splits) && splits.ValueKind == JsonValueKind.Object)
                {
                    foreach (var splitProp in splits.EnumerateObject())
                    {
                        if (splitProp.Value.ValueKind == JsonValueKind.Object &&
                            splitProp.Value.TryGetProperty("file", out var fileProp) &&
                            fileProp.ValueKind == JsonValueKind.String)
                        {
                            string rel = ColabStaging.NormalizeSafeRelativePath(fileProp.GetString()!);
                            string resolvedSplit = Path.GetFullPath(Path.Combine(parentDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                            if (!resolvedSplit.StartsWith(parentPrefix, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException($"Dataset split file '{rel}' escapes the manifest directory.");
                            if (!File.Exists(resolvedSplit))
                                throw new InvalidDataException($"Dataset split file '{rel}' referenced by manifest was not found.");
                            map["dataset/" + rel] = resolvedSplit;
                        }
                    }
                }
            }
        }
        else if (Directory.Exists(datasetPath))
        {
            foreach (var f in Directory.EnumerateFiles(datasetPath, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(datasetPath, f).Replace('\\', '/');
                map["dataset/" + rel] = f;
            }
        }
        return map;
    }

    private async Task<object> EvaluateCandidateAsync(JsonElement args, CancellationToken ct)
    {
        string rawCandidate = Str(args, "candidateDirectory");
        if (string.IsNullOrWhiteSpace(rawCandidate))
            throw new InvalidDataException("Provide the candidate output directory to evaluate.");
        string outputRootFull = Path.GetFullPath(_outputDir);
        string outputRootPrefix = outputRootFull.EndsWith(Path.DirectorySeparatorChar)
            ? outputRootFull : outputRootFull + Path.DirectorySeparatorChar;
        string candidateFull = Path.GetFullPath(rawCandidate);
        if (!candidateFull.StartsWith(outputRootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Candidate directory must be inside the Colab candidate output folder.");
        if (!Directory.Exists(candidateFull))
            throw new InvalidDataException("The selected candidate directory does not exist.");

        string modelManifest = Path.Combine(candidateFull, "manifest.json");
        if (!File.Exists(modelManifest))
            throw new InvalidDataException("Candidate directory is missing manifest.json.");

        string split = Str(args, "split", "test");
        if (split is not ("test" or "validation"))
            throw new InvalidDataException("Evaluation split must be 'test' or 'validation'.");

        string rawDataset = Str(args, "datasetPath");
        if (string.IsNullOrWhiteSpace(rawDataset))
            throw new InvalidDataException("Provide the reviewed dataset path for local evaluation.");
        string resolvedDataset = Path.IsPathFullyQualified(rawDataset)
            ? Path.GetFullPath(rawDataset)
            : !string.IsNullOrWhiteSpace(Settings.MarketplaceRoot)
                ? Path.GetFullPath(Path.Combine(Settings.MarketplaceRoot, rawDataset))
                : throw new InvalidDataException("Provide a full dataset path or configure Marketplace root.");
        string dsManifest = Directory.Exists(resolvedDataset)
            ? Path.Combine(resolvedDataset, "dataset-manifest.json")
            : resolvedDataset;
        if (!File.Exists(dsManifest))
            throw new InvalidDataException("Policy evaluation requires dataset-manifest.json.");

        string trainingDir = ResolveTrainingDir("nba2k27-autopilot");
        if (trainingDir.Length == 0)
            throw new InvalidDataException("Could not locate nba2k27-autopilot training scripts. Set Marketplace root in Settings.");
        string evalScript = Path.Combine(trainingDir, "Evaluate-AutopilotPolicy.py");
        if (!File.Exists(evalScript))
            throw new InvalidDataException("Missing local evaluation script: Evaluate-AutopilotPolicy.py");

        string evalOutDir = Path.Combine(candidateFull, $"eval-{split}-{Guid.NewGuid():N}");
        string python = EffectivePythonExecutable();
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = trainingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add(evalScript);
        info.ArgumentList.Add("--manifest");
        info.ArgumentList.Add(modelManifest);
        info.ArgumentList.Add("--dataset-manifest");
        info.ArgumentList.Add(dsManifest);
        info.ArgumentList.Add("--split");
        info.ArgumentList.Add(split);
        info.ArgumentList.Add("--out");
        info.ArgumentList.Add(evalOutDir);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using var proc = Process.Start(info) ?? throw new IOException("Could not run local candidate evaluation.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(deadline.Token);
        await proc.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        string stderr = (await stderrTask.ConfigureAwait(false)).Trim();
        _ = await stdoutTask.ConfigureAwait(false);

        string reportPath = Path.Combine(evalOutDir, "evaluation-report.json");
        if (File.Exists(reportPath))
        {
            using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(reportPath, ct).ConfigureAwait(false));
            var root = doc.RootElement;
            double? top1 = root.TryGetProperty("top1Accuracy", out var t1) && t1.TryGetDouble(out var t1v) ? t1v : null;
            double? baseTop1 = root.TryGetProperty("baseline", out var bl) && bl.ValueKind == JsonValueKind.Object &&
                bl.TryGetProperty("top1Accuracy", out var bt1) && bt1.TryGetDouble(out var bt1v) ? bt1v : null;
            double? deltaTop1 = root.TryGetProperty("deltaVsBaseline", out var dv) && dv.ValueKind == JsonValueKind.Object &&
                dv.TryGetProperty("top1AccuracyDelta", out var dt1) && dt1.TryGetDouble(out var dt1v) ? dt1v : null;
            int? ooz = root.TryGetProperty("outOfZoneRequests", out var oz) && oz.TryGetInt32(out var ozv) ? ozv : null;
            int? illegal = root.TryGetProperty("illegalMaskedRequests", out var im) && im.TryGetInt32(out var imv) ? imv : null;
            string backend = root.TryGetProperty("backend", out var bk) && bk.ValueKind == JsonValueKind.String ? bk.GetString()! : "";
            return new
            {
                passed = proc.ExitCode == 0 && (ooz ?? 0) == 0 && (illegal ?? 0) == 0,
                backend,
                split,
                top1Accuracy = top1,
                baselineTop1Accuracy = baseTop1,
                top1AccuracyDelta = deltaTop1,
                outOfZoneRequests = ooz,
                illegalMaskedRequests = illegal,
                promotionApproved = false,
                reportPath,
                error = proc.ExitCode == 0 ? null : (string.IsNullOrWhiteSpace(stderr) ? "Local evaluation failed safety checks." : stderr)
            };
        }

        return new
        {
            passed = false,
            backend = "",
            split,
            top1Accuracy = (double?)null,
            baselineTop1Accuracy = (double?)null,
            top1AccuracyDelta = (double?)null,
            outOfZoneRequests = (int?)null,
            illegalMaskedRequests = (int?)null,
            promotionApproved = false,
            reportPath = (string?)null,
            error = string.IsNullOrWhiteSpace(stderr) ? "Local candidate evaluation did not produce evaluation-report.json." : stderr
        };
    }

    private string[] TrustedStagingRoots(ColabRecipeDefinition recipe, string datasetPath)
    {
        var roots = new List<string>(2);
        string trainingDir = ResolveTrainingDir(recipe.PluginId);
        if (trainingDir.Length > 0) roots.Add(trainingDir);
        string fullDataset = Path.GetFullPath(datasetPath);
        string? datasetRoot = File.Exists(fullDataset) ? Path.GetDirectoryName(fullDataset) : fullDataset;
        if (!string.IsNullOrWhiteSpace(datasetRoot)) roots.Add(datasetRoot);
        return [.. roots];
    }

    private async Task<object> PreviewUploadAsync(JsonElement args, CancellationToken ct)
    {
        var (recipe, datasetPath, epochs, maxMinutes, maxUnits) = ParseJobArgs(args);
        var audit = await RunLocalAuditAsync(recipe, datasetPath, ct).ConfigureAwait(false);
        if (!audit.Passed) throw new InvalidDataException($"Local dataset audit failed: {audit.Message}");
        var staged = ColabStaging.Stage(recipe, CollectStageMap(recipe, datasetPath), _stagingDir,
            Settings.SubscriberEmailLabel, TrustedStagingRoots(recipe, datasetPath));
        ColabStaging.TryDeleteDirectory(staged.StagingDirectory);
        var p = staged.Preview;
        var checkpoint = ResumePoint(recipe, p, epochs);
        return new
        {
            recipeId = p.RecipeId,
            workload = p.Workload.ToString(),
            auditPassed = true,
            auditSummary = audit.Message,
            fileCount = p.FileCount,
            totalBytes = p.TotalBytes,
            categories = p.Categories,
            destinationAccount = p.DestinationAccountLabel,
            manifestSha256 = ApprovalDigest(p, epochs, checkpoint, Bool(args, "cacheInDrive", false)),
            resumeEpoch = checkpoint?.Epoch,
            checkpointBytes = checkpoint?.Bytes,
            epochs,
            maxDurationMinutes = maxMinutes,
            maxComputeUnits = maxUnits,
            candidateOnly = true,
            note = "Candidates download to a separate folder and never replace active models automatically."
        };
    }

    private ColabCheckpoint? ResumePoint(ColabRecipeDefinition recipe, ColabUploadPreview preview, int epochs) =>
        recipe.EntryScript == "Train-BallDetector.py" ? new ColabCheckpointStore(_dataDir, preview, epochs).Latest() : null;

    internal static string ApprovalDigest(ColabUploadPreview preview, int epochs, ColabCheckpoint? resume, bool cacheInDrive) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            preview.ManifestSha256, preview.DestinationAccountLabel, epochs, resume, cacheInDrive
        })));

    private async Task<object> SubmitJobAsync(JsonElement args, CancellationToken ct)
    {
        if (!Bool(args, "uploadConsent", false))
            throw new InvalidDataException("Approve the upload preview before submitting a remote Colab training job.");
        var (recipe, datasetPath, epochs, maxMinutes, maxUnits) = ParseJobArgs(args);
        var mgr = EnsureManager();
        var status = mgr.GetStatus();
        if (status.SessionId is not Guid sessionId || status.State != ColabSessionState.Running)
            throw new ColabException(ColabFailure.Unavailable, $"Colab session is not running ({status.State}: {status.Failure}).");
        var audit = await RunLocalAuditAsync(recipe, datasetPath, ct).ConfigureAwait(false);
        if (!audit.Passed) throw new InvalidDataException($"Local dataset audit blocked submission: {audit.Message}");

        var bundle = ColabStaging.Stage(recipe, CollectStageMap(recipe, datasetPath), _stagingDir,
            Settings.SubscriberEmailLabel, TrustedStagingRoots(recipe, datasetPath));
        var checkpoint = ResumePoint(recipe, bundle.Preview, epochs);
        string approved = Str(args, "manifestSha256");
        bool cacheInDrive = Bool(args, "cacheInDrive", false);
        if (!string.Equals(approved, ApprovalDigest(bundle.Preview, epochs, checkpoint, cacheInDrive), StringComparison.OrdinalIgnoreCase))
        {
            ColabStaging.TryDeleteDirectory(bundle.StagingDirectory);
            throw new InvalidDataException("Preview the current dataset, account, epochs and checkpoint before submitting.");
        }
        var jobId = Guid.NewGuid();
        var outputs = recipe.Workload is ColabWorkload.VisionExperiment or ColabWorkload.PolicyExperiment
            ? ImmutableArray.Create(ColabArtifactKind.Metrics)
            : ImmutableArray.Create(ColabArtifactKind.ModelBundle, ColabArtifactKind.Metrics);
        var job = new ColabJob(ColabJob.CurrentVersion, jobId, sessionId, recipe.Workload, recipe.RecipeId,
            [bundle.Artifact], new(maxUnits, TimeSpan.FromMinutes(maxMinutes)), outputs, ColabFallback.OfferLocal);
        var parameters = ImmutableDictionary<string, string>.Empty
            .Add("epochs", epochs.ToString())
            .Add("dataset-manifest", File.Exists(datasetPath) ? "dataset/" + Path.GetFileName(datasetPath) : "dataset/dataset-manifest.json");
        var request = new ColabWorkerRequest(job, bundle, parameters, _outputDir, _quarantineDir,
            Resume: checkpoint, ReuseInputs: Settings.ReuseIdleMinutes > 0, CacheInDrive: cacheInDrive);
        var update = await mgr.SubmitTrainingAsync(request, ct).ConfigureAwait(false);
        if (update.State != ColabJobState.Running)
        {
            ColabStaging.TryDeleteDirectory(bundle.StagingDirectory);
        }
        return new
        {
            jobId = update.JobId,
            sessionId,
            recipeId = recipe.RecipeId,
            state = update.State.ToString(),
            failure = update.Failure.ToString(),
            percent = update.Percent,
            localOffer = update.LocalOffer.ToString()
        };
    }

    private static string Str(JsonElement args, string key, string fallback = "") =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()! : fallback;
    private static bool Bool(JsonElement args, string key, bool fallback = false) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean() : fallback;
    private static int Int(JsonElement args, string key, int fallback = 0) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.TryGetInt32(out var val) ? val : fallback;
    private static decimal Dec(JsonElement args, string key, decimal fallback = 0) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.TryGetDecimal(out var val) ? val : fallback;
    private static (Guid SessionId, Guid JobId) ReadIds(JsonElement args)
    {
        if (!Guid.TryParse(Str(args, "sessionId"), out var sid) || sid == Guid.Empty)
            throw new InvalidDataException("A valid sessionId is required.");
        if (!Guid.TryParse(Str(args, "jobId"), out var jid) || jid == Guid.Empty)
            throw new InvalidDataException("A valid jobId is required.");
        return (sid, jid);
    }

    public Task<AiProviderPluginStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        ColabPluginSettings s;
        IColabController? mgr;
        lock (_gate) { s = _settings; mgr = _manager; }
        var st = mgr?.GetStatus();
        bool signedIn = !string.IsNullOrWhiteSpace(s.SubscriberEmailLabel);
        bool running = st?.State == ColabSessionState.Running;
        string msg;
        if (!signedIn)
            msg = "Sign in with Google in Development to connect.";
        else if (s.LocalOnly)
            msg = "Local-only mode — unlock remote in Development.";
        else if (running && st is not null)
            msg = $"Running ({s.Accelerator})" + (st.AccountUsage is { } u ? $" · {u.Balance} CU" : "");
        else if (st?.State == ColabSessionState.CleanupUnconfirmed || st?.Cleanup == ColabCleanup.Unconfirmed)
            msg = "Cleanup unconfirmed — reconcile in Development.";
        else
            msg = "Signed in — start a Colab GPU session in Development.";
        return Task.FromResult(new AiProviderPluginStatus(s.ChatModel, DefaultContextLength, running, msg));
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(AllowlistedChatModels);

    public async Task<LlmConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var s = Settings;
            ColabCliCheckResult cliCheck = _ensureCli is not null
                ? await _ensureCli(s, cancellationToken).ConfigureAwait(false)
                : await ColabNativeCli.CheckInstalledAsync(s.VenvDirectory, cancellationToken).ConfigureAwait(false);
            lock (_gate) _lastCliCheck = cliCheck;
            if (!cliCheck.Installed)
                return new LlmConnectionTestResult(false, cliCheck.Error ?? "Pinned Colab CLI is not installed.", sw.ElapsedMilliseconds, AllowlistedChatModels);
            if (string.IsNullOrWhiteSpace(s.SubscriberEmailLabel))
                return new LlmConnectionTestResult(false, "Sign in with Google in Development first.", sw.ElapsedMilliseconds, AllowlistedChatModels);
            if (s.LocalOnly)
                return new LlmConnectionTestResult(true, $"Signed in as {s.SubscriberEmailLabel} (local-only mode active; no GPU started).", sw.ElapsedMilliseconds, AllowlistedChatModels);
            var mgr = EnsureManager();
            var st = await mgr.RefreshAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate) _lastRefreshedAt = _clock.GetUtcNow();
            if (st.AccountUsage is { } u)
                return new LlmConnectionTestResult(true, $"Connected as {s.SubscriberEmailLabel} · {u.Balance} CU balance (no GPU allocated).", sw.ElapsedMilliseconds, AllowlistedChatModels);
            return new LlmConnectionTestResult(false, $"Balance check returned {st.Failure}.", sw.ElapsedMilliseconds, AllowlistedChatModels);
        }
        catch (Exception ex)
        {
            return new LlmConnectionTestResult(false, ex.Message, sw.ElapsedMilliseconds, AllowlistedChatModels);
        }
    }

    public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        LlmChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IColabController? mgr;
        IColabTransferRuntime? transfer;
        ColabPluginSettings s;
        lock (_gate) { mgr = _manager; transfer = _activeTransfer; s = _settings; }
        var st = mgr?.GetStatus();
        if (st?.ActiveJobId is not null)
            throw new InvalidOperationException("Colab is training a model. Wait for training to complete before sending chat requests.");
        if (st?.State != ColabSessionState.Running || st.SessionId is not Guid sid || transfer is null)
            throw new InvalidOperationException("Start a Google Colab GPU session in Development before sending chat requests.");

        string model = !string.IsNullOrWhiteSpace(request.ModelOverride) ? request.ModelOverride.Trim() : s.ChatModel;
        if (!AllowlistedChatModels.Contains(model, StringComparer.Ordinal))
            throw new InvalidOperationException($"Model '{model}' is not in the approved free open-weight model allowlist.");

        string chatId = Guid.NewGuid().ToString("N");
        string remotePrefix = $"/content/{ColabNativeCli.Name(sid)}-chat-{chatId}";
        string remoteIn = remotePrefix + "-in.json";
        string remoteOut = remotePrefix + "-out.json";
        string localDir = Path.Combine(_stagingDir, "chat-" + chatId);
        string localIn = Path.Combine(localDir, "in.json");
        string localOut = Path.Combine(localDir, "out.json");
        string localRunner = Path.Combine(localDir, "colab_chat_runner.py");
        string reply;
        try
        {
            Directory.CreateDirectory(localDir);
            var payload = new
            {
                model,
                messages = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
                maxTokens = Math.Clamp(request.MaxTokens ?? 1024, 16, 4096),
                temperature = Math.Clamp(request.Temperature ?? 0.2, 0.0, 2.0)
            };
            await File.WriteAllTextAsync(localIn, JsonSerializer.Serialize(payload, Json), ColabNativeCli.Utf8NoBom, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(localRunner, BuildChatRunnerScript(remoteIn, remoteOut), ColabNativeCli.Utf8NoBom, cancellationToken).ConfigureAwait(false);

            await transfer.UploadAsync(sid, localIn, remoteIn, cancellationToken).ConfigureAwait(false);
            await transfer.ExecuteFileAsync(sid, localRunner, TimeSpan.FromMinutes(5), null, cancellationToken).ConfigureAwait(false);
            await transfer.DownloadAsync(sid, remoteOut, localOut, cancellationToken).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(localOut, cancellationToken).ConfigureAwait(false));
            reply = doc.RootElement.TryGetProperty("reply", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString()!
                : throw new InvalidDataException("Colab chat runner did not return a reply field.");
        }
        finally
        {
            try { await transfer.RemoveRemoteAsync(sid, remoteIn, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            try { await transfer.RemoveRemoteAsync(sid, remoteOut, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            ColabStaging.TryDeleteDirectory(localDir);
        }

        yield return new LlmStreamChunk("text", Text: reply);
        yield return new LlmStreamChunk("done", FinishReason: "stop");
    }

    private static string BuildChatRunnerScript(string remoteIn, string remoteOut) => $$"""
        import json
        import pathlib
        import torch

        IN_PATH = pathlib.Path("{{remoteIn}}")
        OUT_PATH = pathlib.Path("{{remoteOut}}")

        if "_AR_CHAT_MODELS" not in globals():
            _AR_CHAT_MODELS = {}

        def main():
            from transformers import AutoModelForCausalLM, AutoTokenizer
            req = json.loads(IN_PATH.read_text(encoding="utf-8-sig"))
            model_id = req["model"]
            if not torch.cuda.is_available():
                raise RuntimeError("CUDA_UNAVAILABLE")
            if model_id not in _AR_CHAT_MODELS:
                tok = AutoTokenizer.from_pretrained(model_id)
                mod = AutoModelForCausalLM.from_pretrained(model_id, torch_dtype=torch.float16, device_map="auto")
                mod.eval()
                _AR_CHAT_MODELS[model_id] = (tok, mod)
            tok, mod = _AR_CHAT_MODELS[model_id]
            prompt = tok.apply_chat_template(req["messages"], tokenize=False, add_generation_prompt=True)
            inputs = tok(prompt, return_tensors="pt").to(mod.device)
            max_new = int(req.get("maxTokens", 1024))
            temp = float(req.get("temperature", 0.2))
            do_sample = temp > 0.0
            with torch.inference_mode():
                out = mod.generate(
                    **inputs,
                    max_new_tokens=max_new,
                    do_sample=do_sample,
                    temperature=temp if do_sample else None,
                    pad_token_id=tok.eos_token_id,
                )
            gen = out[0][inputs["input_ids"].shape[1]:]
            reply = tok.decode(gen, skip_special_tokens=True).strip()
            OUT_PATH.write_text(json.dumps({"reply": reply}), encoding="utf-8")

        if __name__ == "__main__":
            main()
        """;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeSignInFlow();
        try { ResetManagerAsync().GetAwaiter().GetResult(); }
        catch (Exception) { }
    }
}
