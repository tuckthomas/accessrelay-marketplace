using AccessRelayStudio.Core;

namespace AccessRelay.GtaViDeadeye;

public sealed class GtaViDeadeyeFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new GtaViDeadeyePlugin();
}
