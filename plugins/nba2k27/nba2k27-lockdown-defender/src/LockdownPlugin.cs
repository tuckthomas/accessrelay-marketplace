using AccessRelayStudio.Core;
using System.Text.Json;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27LockdownDefender;

public sealed class Nba2k27LockdownDefenderFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new LockdownWorkspace();
}

internal sealed class LockdownWorkspace : IVisionGamePlugin, IVisionMovementPlugin, IVisionObjectConsumer
{
    private readonly BallComparison _comparison = new();
    public IReadOnlyList<string> ObjectClasses => NbaDetectedBall.Classes;
    public VisionObjectComparison? Comparison => _comparison.Result;
    public bool AllowManualSteering => true;
    public VisionCaptureModelSet MovementModels => NbaCaptureModels.Models;
    public IVisionMovementTracker CreateMovementTracker(JsonElement settings)
    {
        if (settings.TryGetProperty("strategy", out var strategy))
            return strategy.GetString() switch
            {
                "sagZone" => new CoordinatedDefense(false, DefenseOptions.Read(settings), _comparison),
                "ballHandler" => new CoordinatedDefense(true, DefenseOptions.Read(settings), _comparison),
                _ => throw new InvalidDataException("Unknown defense strategy.")
            };
        return new LiveDefense(DefenseOptions.Read(settings), _comparison);
    }
    public string Id => "nba2k27-lockdown-defender";
    public string Name => "Lockdown Defender";
    public VisionPlayerMenu DescribePlayerMenu(VisionSettings settings, bool outputArmed = false) =>
        new(Name, "M12,2 L21,5 V11 C21,16 17,20 12,22 C7,20 3,16 3,11 V5 Z M8,11 L11,14 L16,9", []);

    public JsonElement? EnablePlayerAssistance(VisionSettings settings)
    {
        var defaults = new DefenseOptions();
        return JsonSerializer.SerializeToElement(new
        {
            control = "SmallLeft", defaults.Distance, defaults.Aggression, defaults.Prediction, defaults.Smoothing,
            defaults.SmartLt, defaults.HandsUp, defaults.Rebound, defaults.AttemptSteals, defaults.DefenseMode, defaults.SitPaint
        }, JsonSerializerOptions.Web);
    }

    public string OutputContract => "none";
    public string TrainingWorkflowFile => "Check-Plugin.py";
    public IReadOnlyList<string> CameraViews => [];
    public IReadOnlyList<IVisionCaptureProfile> Profiles => [];
    public IVisionCaptureProfile? SelectedProfile => null;
    private static NotSupportedException ReplayOnly() => new("Open Lockdown Defender to adjust movement settings.");
    public void SelectProfile(Guid id) => throw ReplayOnly();
    public IVisionCaptureProfile SaveProfile(JsonElement profile, string expectedFingerprint) => throw ReplayOnly();
    public IVisionCaptureProfile DuplicateProfile(Guid id, string name) => throw ReplayOnly();
    public void DeleteProfile(Guid id) => throw ReplayOnly();
}
