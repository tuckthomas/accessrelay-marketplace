using System.Collections.Immutable;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.QuickStop;

// Studio hosts custom controller pages through its game workspace contract.
// Quick-stop scripts are exposed directly to Studio's Controller -> Button mapping page.
public sealed class QuickStopFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new QuickStopWorkspace();
}

internal sealed class QuickStopWorkspace : IVisionGamePlugin, IControllerPoseProvider
{
    public IControllerPoseSignal? CreateSignal(string actionId) =>
        actionId == "auto-quick-stop" ? new BallHandSignal() : null;

    private const string Prefix = "Quick Stop · ";
    public string Id => "nba2k27-quick-stop";
    public string Name => "Quick Stop";
    public string OutputContract => "none";
    public string TrainingWorkflowFile => "Check-QuickStop.py";
    public IReadOnlyList<PluginControllerAction> ControllerActions { get; } = LoadActions();
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;
    private static NotSupportedException ControllerOnly() => new("Quick Stop uses your controller profile. Open Controller to manage it.");
    public void SelectProfile(Guid id) => throw ControllerOnly();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw ControllerOnly();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw ControllerOnly();
    public void DeleteProfile(Guid id) => throw ControllerOnly();

    private static IReadOnlyList<PluginControllerAction> LoadActions()
    {
        var assembly = typeof(QuickStopWorkspace).Assembly;
        using var movesStream = assembly.GetManifestResourceStream("QuickStop.moves.json")
            ?? throw new InvalidDataException("Missing embedded QuickStop.moves.json resource.");
        using var doc = JsonDocument.Parse(movesStream);
        var root = doc.RootElement;
        var defaults = root.GetProperty("settings").EnumerateArray()
            .ToImmutableDictionary(s => s.GetProperty("id").GetString()!, s => s.GetProperty("default").GetDouble());

        var actions = new List<PluginControllerAction>();
        foreach (var move in root.GetProperty("moves").EnumerateArray())
        {
            string file = move.GetProperty("file").GetString()!;
            Guid id = move.GetProperty("id").GetGuid();
            string label = move.GetProperty("label").GetString()!;
            string hint = move.GetProperty("hint").GetString()!;
            using var scriptStream = assembly.GetManifestResourceStream($"QuickStop.{file}.lua")
                ?? throw new InvalidDataException($"Missing embedded QuickStop.{file}.lua resource.");
            using var reader = new StreamReader(scriptStream);
            string source = reader.ReadToEnd().Replace("\r\n", "\n");
            var script = new LuaControllerScript(id, Prefix + label, source) { Tuning = defaults };
            actions.Add(new(file, label, PluginControllerActionKind.LuaScript, script, hint));
        }
        return actions;
    }
}
