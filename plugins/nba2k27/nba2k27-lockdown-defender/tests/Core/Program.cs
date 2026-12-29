using AccessRelay.Nba2k27LockdownDefender;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

var plugin = new Nba2k27LockdownDefenderFactory().Create(new GamePluginContext(".", null));
var menu = plugin.DescribePlayerMenu(VisionSettings.Default);
if (menu?.Title != plugin.Name || string.IsNullOrWhiteSpace(menu.IconGeometry))
    throw new Exception("Missing player launcher.");
if (plugin.EnablePlayerAssistance(VisionSettings.Default) is not { } settings ||
    settings.GetProperty("control").GetString() != "SmallLeft" || DefenseOptions.Read(settings) != new DefenseOptions())
    throw new Exception("Unexpected player movement defaults.");
DefenseChecks.Run();
