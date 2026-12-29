using System.Text.Json;
using AccessRelay.GtaVi;
using AccessRelayStudio.Core;

namespace AccessRelay.GtaViDeadeye;

internal sealed class GtaViDeadeyePlugin() : AimPlugin("gta-vi-deadeye", "Deadeye")
{
    public override IVisionMovementTracker CreateMovementTracker(JsonElement settings) =>
        new HeadTracker(AimOptions.Parse(settings));

    public override JsonElement? EnablePlayerAssistance(VisionSettings settings) =>
        JsonSerializer.SerializeToElement(new { control = nameof(ControlId.LeftTrigger),
            strength = AimSettings.DefaultStrength, radius = AimSettings.DefaultRadius });
}
