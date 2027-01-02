using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

public sealed class Nba2k27AutopilotFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new AutopilotWorkspace(context);
}

internal sealed class AutopilotWorkspace : IVisionGamePlugin, IVisionAutopilotPlugin, IProfiledAutopilot, IVisionGuideProvider, IHistoryPlugin,
    IVisionObjectConsumer
{
    private readonly BallComparison _hands = new();
    public IReadOnlyList<string> ObjectClasses => NbaDetectedBall.Classes;
    public VisionObjectComparison? Comparison => _hands.Result;
    private readonly IPluginHistory _history;
    public HistorySchema History => AutopilotHistory.Schema;
    private readonly NbaCourtOverlay _overlay;
    private readonly NbaLineTracker _manual = new();
    private readonly NbaAutopilotProgressStore _store;
    private readonly string _directory;
    private Guid _controllerProfile;
    private readonly object _stateGate = new();
    private long _revision;
    public void SelectControllerProfile(Guid profileId)
    {
        lock (_stateGate)
        {
            if (_controllerProfile != profileId) ++_revision;
            _controllerProfile = profileId;
        }
    }
    private string CreationPath(string mode) => Path.Combine(_directory, $"shot-creation-{_controllerProfile:N}-{mode}.json");

    private NbaAutopilotState Load(string? mode = null)
    {
        var state = _store.Load();
        if (mode != null) state = state.Select(mode);
        string path = CreationPath(state.GameMode);
        // Until a mode is edited it uses the profile's shot creation from before the modes were separate.
        if (!File.Exists(path)) path = Path.Combine(_directory, $"shot-creation-{_controllerProfile:N}.json");
        if (!File.Exists(path)) return state;
        try
        {
            return state with { Creation = state.Creation.Merge(JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path))) };
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            // A corrupt preference file must not erase goal progress.
            return state;
        }
    }
    private readonly Func<string, IVisionMovementPlugin?> _movement;

    internal AutopilotWorkspace(GamePluginContext context)
    {
        _movement = context.ResolveMovement;
        _history = context.History;
        string dir = string.IsNullOrWhiteSpace(context.DataDirectory)
            ? Path.Combine(context.PackageDirectory, "data")
            : context.DataDirectory;
        _directory = dir;
        _overlay = new(dir);
        _store = new NbaAutopilotProgressStore(dir);
    }

    public string Id => "nba2k27-autopilot";
    public string Name => "Autopilot";
    public string OutputContract => "none";
    public string TrainingWorkflowFile => "Check-Plugin.py";
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;

    // Top view: swept wings, twin tail fins and a narrow canopy.
    private const string Jet = "M12,1 L14,6 L14,9 L22,15 L22,17 L14,15 L14,19 L17,21 L17,23 L12,21 L7,23 L7,21 L10,19 L10,15 L2,17 L2,15 L10,9 L10,6 Z M12,7 L12,11";

    public VisionPlayerMenu DescribePlayerMenu(VisionSettings settings, bool outputArmed = false) =>
        new(Name, Jet, GuideControls);

    public IReadOnlyList<VisionPlayerControl> GuideControls => _overlay.Current.Controls;
    public VisionGuideFrame? MeasureGuides(ReadOnlySpan<byte> pixels, int width, int height, int stride, long captureTicks) =>
        // Studio keeps this picture up until the next one, about 80 ms later.
        _overlay.Measure(_manual, pixels, width, height, stride, captureTicks)
            ?.Draw(_overlay.Current, Stopwatch.GetTimestamp() + Stopwatch.Frequency / 25);

    public VisionCaptureModelSet AutopilotModels => NbaCaptureModels.Models;

    private static NotSupportedException AutopilotOnly() =>
        new("Open Autopilot in Add-ons to manage shooting goals and offline settings.");

    public void SelectProfile(Guid id) => throw AutopilotOnly();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw AutopilotOnly();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw AutopilotOnly();
    public void DeleteProfile(Guid id) => throw AutopilotOnly();

    private JsonElement SerializeState(NbaAutopilotState state) => JsonSerializer.SerializeToElement(new
    {
        _overlay.Current.ShowPaint, _overlay.Current.ShowThreePoint, _overlay.Current.ShowMidRange,
        gameMode = state.GameMode,
        creation = state.Creation,
        shotSelection = state.ShotSelection,
        midRangeDone = state.MidRangeDone,
        threePointDone = state.ThreePointDone,
        midRangeTarget = state.MidRangeTarget,
        threePointTarget = state.ThreePointTarget,
        autoRematch = state.AutoRematch,
        autoStartKingOfCourt = state.AutoStartKingOfCourt,
        autoStartOpenRun = state.AutoStartOpenRun,
        ignoreControllerInput = state.IgnoreControllerInput,
        dontPass = state.DontPass,
        callForPassIntervalSeconds = state.CallForPassIntervalSeconds,
    }, JsonSerializerOptions.Web);

    private static NbaAutopilotState MergeSettings(NbaAutopilotState current, JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object) return current;
        int midTarget = ReadInt(settings, "midRangeTarget", current.MidRangeTarget, 1, 10000);
        int threeTarget = ReadInt(settings, "threePointTarget", current.ThreePointTarget, 1, 10000);
        int midDone = ReadInt(settings, "midRangeDone", current.MidRangeDone, 0, 100000);
        int threeDone = ReadInt(settings, "threePointDone", current.ThreePointDone, 0, 100000);
        bool Flag(string name, bool fallback) => settings.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
        return new(midDone, threeDone, midTarget, threeTarget, current.DefenseMode,
            Flag("autoRematch", current.AutoRematch), Flag("dontPass", current.DontPass),
            current.Rebound, current.AttemptSteals)
        {
            GameMode = current.GameMode, OtherModes = current.OtherModes,
            AutoStartKingOfCourt = Flag("autoStartKingOfCourt", current.AutoStartKingOfCourt),
            AutoStartOpenRun = Flag("autoStartOpenRun", current.AutoStartOpenRun),
            IgnoreControllerInput = Flag("ignoreControllerInput", current.IgnoreControllerInput),
            CallForPassIntervalSeconds = settings.TryGetProperty("callForPassIntervalSeconds", out var interval)
                && interval.ValueKind == JsonValueKind.Number && interval.TryGetDouble(out var seconds) && double.IsFinite(seconds)
                ? Math.Clamp(seconds, .5, 10) : current.CallForPassIntervalSeconds,
            Creation = settings.TryGetProperty("creation", out var creation) ? current.Creation.Merge(creation) : current.Creation,
            ShotSelection = settings.TryGetProperty("shotSelection", out var selection)
                ? ShotSelection.Validate(selection.GetString()) : current.ShotSelection
        };
    }

    // Selecting a mode brings in its own settings before the rest of a change applies.
    private static string? SelectedMode(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("gameMode", out var mode)
            ? AutopilotGameMode.Validate(mode.ValueKind == JsonValueKind.String ? mode.GetString() : null) : null;

    private static int ReadInt(JsonElement obj, string name, int fallback, int min, int max)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int value))
            return fallback;
        return Math.Clamp(value, min, max);
    }

    public JsonElement ExportAutopilotState()
    {
        lock (_stateGate) return SerializeState(Load());
    }

    public JsonElement UpdateAutopilotSettings(JsonElement settings)
    {
        lock (_stateGate) return UpdateSettings(settings);
    }

    private JsonElement UpdateSettings(JsonElement settings)
    {
        if (_overlay.Configure(settings)) return SerializeState(Load());
        var updated = MergeSettings(Load(SelectedMode(settings)), settings);
        if (settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("creation", out _))
        {
            Directory.CreateDirectory(_directory);
            string path = CreationPath(updated.GameMode);
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(updated.Creation, JsonSerializerOptions.Web));
            File.Move(path + ".tmp", path, true);
        }
        _store.Save(updated);
        ++_revision;
        return SerializeState(updated);
    }

    public JsonElement ResetAutopilotProgress(JsonElement request)
    {
        lock (_stateGate) return ResetProgress(request);
    }

    private JsonElement ResetProgress(JsonElement request)
    {
        var current = Load();
        string scope = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("scope", out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? "all"
            : "all";
        var updated = scope switch
        {
            "midRange" => current with { MidRangeDone = 0 },
            "threePoint" => current with { ThreePointDone = 0 },
            _ => current with { MidRangeDone = 0, ThreePointDone = 0 },
        };
        _store.Save(updated);
        ++_revision;
        return SerializeState(updated);
    }

    public IVisionAutopilotSession CreateAutopilotSession(JsonElement settings)
    {
        lock (_stateGate) return CreateSession(settings);
    }

    private IVisionAutopilotSession CreateSession(JsonElement settings)
    {
        var state = MergeSettings(Load(SelectedMode(settings)), settings);
        _store.Save(state);
        var provider = _movement("nba2k27-lockdown-defender")
            ?? throw new InvalidOperationException("Install Lockdown Defender before starting Autopilot.");
        if (settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("movementSettings", out var prefs) && prefs.ValueKind == JsonValueKind.Object)
        {
            state = state with
            {
                MovementSettings = prefs.Clone(),
                DefenseMode = prefs.TryGetProperty("defenseMode", out var mode) && mode.GetString() == "ballHandler"
                    ? NbaAutopilotDefenseMode.BallHandler : NbaAutopilotDefenseMode.SagZone,
                Rebound = !prefs.TryGetProperty("rebound", out var rebound) || rebound.GetBoolean(),
                AttemptSteals = prefs.TryGetProperty("attemptSteals", out var steal) && steal.GetBoolean()
            };
        }
        var identity = ++_revision;
        var profile = _controllerProfile;
        void PersistNative(Action accept)
        {
            lock (_stateGate)
            {
                if (_revision != identity || _controllerProfile != profile) return;
                accept();
            }
        }
        return new NbaLiveAutopilotSession(state, _store.Save, provider,
            new MovePerformance(Path.Combine(_directory, $"move-performance-{_controllerProfile:N}.json")))
            { Overlay = _overlay, Observations = new(_history, profile, state.GameMode), Shadow = new() { Hands = _hands },
                PersistNative = PersistNative };
    }
}
