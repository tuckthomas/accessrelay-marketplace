using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

public sealed class Nba2k27AutopilotFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new AutopilotWorkspace();
}

internal sealed class AutopilotWorkspace : IVisionGamePlugin
{
    public string Id => "nba2k27-autopilot";
    public string Name => "Autopilot";
    public string OutputContract => "none";
    public string TrainingWorkflowFile => "Check-Plugin.py";
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;

    private static NotSupportedException AutopilotOnly() =>
        new("Open Autopilot in Add-ons to manage shooting goals and offline settings.");

    public void SelectProfile(Guid id) => throw AutopilotOnly();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw AutopilotOnly();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw AutopilotOnly();
    public void DeleteProfile(Guid id) => throw AutopilotOnly();
}
