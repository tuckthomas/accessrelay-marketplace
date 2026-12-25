using AccessRelayStudio.Core;

namespace AccessRelay.DevelopmentWorkshop;

public sealed class DevelopmentWorkshopFactory : IWorkspacePluginFactory
{
    public IWorkspacePlugin Create(GamePluginContext context) => new DevelopmentWorkshopPlugin(context);
}
