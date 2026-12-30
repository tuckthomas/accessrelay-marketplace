// The checks for both script libraries. Pass --profile and a profile file to resolve a saved controller profile without changing it.
if (args is ["--profile", var path]) { QuickStopChecks.Profile(path); return; }
if (args is [])
{
    QuickStopChecks.Run();
    BallHandChecks.Run();
}
await DribbleMoveChecks.Run(args);

internal static class Marketplace
{
    // Build output can be outside the repository, so also look above the folder the checks start in.
    internal static DirectoryInfo Root { get; } = Find(AppContext.BaseDirectory) ?? Find(Environment.CurrentDirectory)
        ?? throw new Exception("Cannot locate the Marketplace folder.");

    private static DirectoryInfo? Find(string start)
    {
        var at = new DirectoryInfo(start);
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "catalog.json"))) at = at.Parent;
        return at;
    }
}
