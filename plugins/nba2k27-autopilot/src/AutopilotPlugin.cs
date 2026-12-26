using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

public sealed class Nba2k27AutopilotFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new AutopilotWorkspace(context);
}

internal sealed class AutopilotWorkspace : IVisionGamePlugin, IVisionAutopilotPlugin
{
    private readonly NbaAutopilotProgressStore _store;
    private readonly Func<string, IVisionMovementPlugin?> _movement;

    internal AutopilotWorkspace(GamePluginContext context)
    {
        _movement = context.ResolveMovement;
        string dir = string.IsNullOrWhiteSpace(context.DataDirectory)
            ? Path.Combine(context.PackageDirectory, "data")
            : context.DataDirectory;
        _store = new NbaAutopilotProgressStore(dir);
    }

    public string Id => "nba2k27-autopilot";
    public string Name => "Autopilot";
    public string OutputContract => "none";
    public string TrainingWorkflowFile => "Check-Plugin.py";
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;

    public VisionCaptureModelSet AutopilotModels => NbaCaptureModels.Models;

    private static NotSupportedException AutopilotOnly() =>
        new("Open Autopilot in Add-ons to manage shooting goals and offline settings.");

    public void SelectProfile(Guid id) => throw AutopilotOnly();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw AutopilotOnly();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw AutopilotOnly();
    public void DeleteProfile(Guid id) => throw AutopilotOnly();

    private static JsonElement SerializeState(NbaAutopilotState state) => JsonSerializer.SerializeToElement(new
    {
        midRangeDone = state.MidRangeDone,
        threePointDone = state.ThreePointDone,
        midRangeTarget = state.MidRangeTarget,
        threePointTarget = state.ThreePointTarget,
        defenseMode = state.DefenseMode == NbaAutopilotDefenseMode.BallHandler ? "ballHandler" : "sagZone",
        autoRematch = state.AutoRematch,
    }, JsonSerializerOptions.Web);

    private static NbaAutopilotState MergeSettings(NbaAutopilotState current, JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object) return current;
        int midTarget = ReadInt(settings, "midRangeTarget", current.MidRangeTarget, 1, 10000);
        int threeTarget = ReadInt(settings, "threePointTarget", current.ThreePointTarget, 1, 10000);
        int midDone = ReadInt(settings, "midRangeDone", current.MidRangeDone, 0, 100000);
        int threeDone = ReadInt(settings, "threePointDone", current.ThreePointDone, 0, 100000);
        var mode = current.DefenseMode;
        if (settings.TryGetProperty("defenseMode", out var modeProp) && modeProp.ValueKind == JsonValueKind.String)
        {
            mode = string.Equals(modeProp.GetString(), "ballHandler", StringComparison.OrdinalIgnoreCase)
                ? NbaAutopilotDefenseMode.BallHandler
                : NbaAutopilotDefenseMode.SagZone;
        }
        bool rematch = settings.TryGetProperty("autoRematch", out var rematchProp) && rematchProp.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? rematchProp.GetBoolean()
            : current.AutoRematch;
        return new(midDone, threeDone, midTarget, threeTarget, mode, rematch);
    }

    private static int ReadInt(JsonElement obj, string name, int fallback, int min, int max)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int value))
            return fallback;
        return Math.Clamp(value, min, max);
    }

    public JsonElement ExportAutopilotState() => SerializeState(_store.Load());

    public JsonElement UpdateAutopilotSettings(JsonElement settings)
    {
        var updated = MergeSettings(_store.Load(), settings);
        _store.Save(updated);
        return SerializeState(updated);
    }

    public JsonElement ResetAutopilotProgress(JsonElement request)
    {
        var current = _store.Load();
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
        return SerializeState(updated);
    }

    public IVisionAutopilotSession CreateAutopilotSession(JsonElement settings)
    {
        var state = MergeSettings(_store.Load(), settings);
        _store.Save(state);
        var provider = _movement("nba2k27-lockdown-defender")
            ?? throw new InvalidOperationException("Install Lockdown Defender before starting Autopilot.");
        return new NbaLiveAutopilotSession(state, _store.Save, provider);
    }
}
