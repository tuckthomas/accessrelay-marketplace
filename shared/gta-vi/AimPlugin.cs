using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.GtaVi;

internal abstract class AimPlugin(string id, string name) : IVisionGamePlugin, IVisionMovementPlugin
{
    public string Id => id;
    public string Name => name;
    public string OutputContract => "temporal-release-v1";
    public bool UsesRightStick => true;
    public virtual bool UsesRightTriggerPulses => false;
    public VisionCrop? MovementRegion => new(.20, .15, .60, .70);
    public VisionCaptureModelSet MovementModels => VisionSharedModels.BodyPose;
    public abstract IVisionMovementTracker CreateMovementTracker(JsonElement settings);
    public abstract JsonElement? EnablePlayerAssistance(VisionSettings settings);
    public VisionPlayerMenu DescribePlayerMenu(VisionSettings settings, bool outputArmed = false) =>
        new(Name, "M12,2 V7 M12,17 V22 M2,12 H7 M17,12 H22 M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4", []);
    public string TrainingWorkflowFile => "Check-Plugin.py";
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;
    private NotSupportedException NoProfiles() => new($"Open {Name} to adjust tracking.");
    public void SelectProfile(Guid id) => throw NoProfiles();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw NoProfiles();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw NoProfiles();
    public void DeleteProfile(Guid id) => throw NoProfiles();
}

internal static class AimSettings
{
    internal const int DefaultStrength = 65, DefaultRadius = 16;

    internal static (int Strength, int Radius) Read(JsonElement settings, bool requireAll)
    {
        if (settings.ValueKind != JsonValueKind.Object ||
            (settings.TryGetProperty("control", out var control)
                ? control.ValueKind != JsonValueKind.String || control.GetString() != nameof(ControlId.LeftTrigger)
                : requireAll))
            throw new InvalidDataException("Use LT for aiming.");
        return (Number(settings, "strength", 10, 100, requireAll ? null : DefaultStrength),
                Number(settings, "radius", 5, 25, requireAll ? null : DefaultRadius));
    }

    internal static int Number(JsonElement settings, string key, int min, int max, int? fallback = null)
    {
        if (!settings.TryGetProperty(key, out var value))
            return fallback ?? throw new InvalidDataException($"Missing {key}.");
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n) || n < min || n > max)
            throw new InvalidDataException($"Invalid {key}.");
        return n;
    }
}
