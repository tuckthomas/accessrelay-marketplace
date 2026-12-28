using AccessRelayStudio.Core;

namespace AccessRelay.GtaViLegwork;

public sealed class GtaViLegworkFactory : IGamePluginFactory
{
    public IVisionGamePlugin Create(GamePluginContext context) => new GtaViLegworkPlugin();
}
