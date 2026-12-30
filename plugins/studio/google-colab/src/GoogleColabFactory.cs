using AccessRelayStudio.Core;

namespace AccessRelay.GoogleColab;

public sealed class GoogleColabFactory : IAiProviderPluginFactory
{
    public IAiProviderPlugin Create(GamePluginContext context) => new GoogleColabPlugin(context);
}
