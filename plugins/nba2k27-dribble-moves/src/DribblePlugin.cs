using System.Collections.Immutable;
using AccessRelayStudio.Core;
using System.Text.Json;

namespace AccessRelay.Dribble;

// Studio hosts custom controller pages through its game workspace contract.
// All move data belongs to the active controller profile.
public sealed class DribbleFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new DribbleWorkspace();
}

internal sealed class DribbleWorkspace : IVisionGamePlugin
{
    public string Id => "nba2k27-dribble-moves";
    public string Name => "Dribble Moves";
    public IReadOnlyList<PluginControllerAction> ControllerActions { get; } = LoadActions();

    private static IReadOnlyList<PluginControllerAction> LoadActions()
    {
        static Stream Open(string file) => typeof(DribbleWorkspace).Assembly.GetManifestResourceStream("Dribble." + file)
            ?? throw new InvalidDataException($"Missing Dribble Moves resource {file}.");
        using var manifest = Open("moves.json");
        using var doc = JsonDocument.Parse(manifest);
        var defaults = doc.RootElement.GetProperty("settings").EnumerateArray().ToImmutableDictionary(
            item => item.GetProperty("id").GetString()!, item => item.GetProperty("default").GetDouble());
        var actions = new List<PluginControllerAction>();
        foreach (var move in doc.RootElement.GetProperty("moves").EnumerateArray())
        {
            var file = move.GetProperty("file").GetString()!;
            if (file == "combo") continue; // Custom sequences belong to the profile.
            var label = move.GetProperty("label").GetString()!;
            using var reader = new StreamReader(Open(file + ".lua"));
            var script = new LuaControllerScript(move.GetProperty("id").GetGuid(), label, reader.ReadToEnd())
                { Tuning = defaults };
            actions.Add(new(file, label, PluginControllerActionKind.LuaScript, script, move.GetProperty("hint").GetString()));
        }
        return actions;
    }

    public string OutputContract => "none";
    public string TrainingWorkflowFile => "Check-Moves.py";
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;
    private static NotSupportedException ControllerOnly() => new("Dribble Moves uses your controller profile. Open Controller to manage it.");
    public void SelectProfile(Guid id) => throw ControllerOnly();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw ControllerOnly();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw ControllerOnly();
    public void DeleteProfile(Guid id) => throw ControllerOnly();
}
