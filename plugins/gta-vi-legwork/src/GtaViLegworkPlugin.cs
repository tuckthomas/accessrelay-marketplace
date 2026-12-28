using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.GtaViLegwork;

internal sealed class GtaViLegworkPlugin : IVisionGamePlugin, IVisionMovementPlugin
{
    public string Id => "gta-vi-legwork";
    public string Name => "Legwork";
    public string OutputContract => "temporal-release-v1";
    public bool UsesRightStick => true;
    public bool UsesRightTriggerPulses => true;
    public VisionCrop? MovementRegion => new(.20, .15, .60, .70);
    public VisionCaptureModelSet MovementModels { get; } = new("shared-pose",
        "20aad6e2e42359cac1c5b4a0b2da00e29bfe91a72a782fdcf287d273a04c1b24", "", "");
    public IVisionMovementTracker CreateMovementTracker(JsonElement settings) => new LegTracker(LegSettings.Parse(settings));
    public VisionPlayerMenu DescribePlayerMenu(VisionSettings settings, bool outputArmed = false) =>
        new(Name, "M12,2 V7 M12,17 V22 M2,12 H7 M17,12 H22 M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4", []);
    public JsonElement? EnablePlayerAssistance(VisionSettings settings) =>
        JsonSerializer.SerializeToElement(new { control = nameof(ControlId.LeftTrigger), shotsPerTarget = 2, strength = 65, radius = 16 });
    public string TrainingWorkflowFile => "Check-Plugin.py";
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;
    private static NotSupportedException NoProfiles() => new("Open Legwork to adjust tracking.");
    public void SelectProfile(Guid id) => throw NoProfiles();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw NoProfiles();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw NoProfiles();
    public void DeleteProfile(Guid id) => throw NoProfiles();
}
