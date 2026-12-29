using AccessRelayStudio.Core;

namespace AccessRelay.GoogleColab;

public sealed class GoogleColabFactory : IWorkspacePluginFactory
{
    public IWorkspacePlugin Create(GamePluginContext context) => new GoogleColabPlugin(context);
}
