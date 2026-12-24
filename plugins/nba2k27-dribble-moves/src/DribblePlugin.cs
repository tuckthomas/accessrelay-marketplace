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
    public string Name => "NBA 2K27 Dribble Moves";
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
