using System.Text.Json;
using AccessRelay.GtaVi;
using AccessRelayStudio.Core;

namespace AccessRelay.GtaViLegwork;

internal sealed class GtaViLegworkPlugin() : AimPlugin("gta-vi-legwork", "Legwork")
{
    public override bool UsesRightTriggerPulses => true;
    public override IVisionMovementTracker CreateMovementTracker(JsonElement settings) =>
        new LegTracker(LegSettings.Parse(settings));

    public override JsonElement? EnablePlayerAssistance(VisionSettings settings) =>
        JsonSerializer.SerializeToElement(new { control = nameof(ControlId.LeftTrigger), shotsPerTarget = LegSettings.DefaultShots,
            strength = AimSettings.DefaultStrength, radius = AimSettings.DefaultRadius });
}
