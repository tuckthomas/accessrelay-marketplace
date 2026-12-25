using AccessRelayStudio.Core;

internal static class PackageChecks
{
    // Exercise the real marketplace client offline against the candidate catalog.
    private sealed class CatalogFiles(string root) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.AbsoluteUri;
            string path = url == MarketplaceClient.CatalogUrl ? "catalog.json" : url[MarketplaceClient.ContentUrl.Length..];
            return new HttpResponseMessage { Content = new ByteArrayContent(await File.ReadAllBytesAsync(Path.Combine(root, path), token)) };
        }
    }

    internal static async Task Run(string root)
    {
        using var http = new HttpClient(new CatalogFiles(root));
        var client = new MarketplaceClient(http);
        var catalog = await client.ReadAsync(default);
        string temp = Directory.CreateTempSubdirectory("quick-stop-pack-").FullName;
        try
        {
            var installed = Path.Combine(temp, "InstalledPacks");
            var library = new GamePackLibrary(installed);
            var host = new InstalledGamePlugins(installed, path => Path.Combine(temp, path));
            var expected = new List<string>();
            foreach (string id in new[] { "nba2k27-quick-stop", "nba2k27-auto-green" })
            {
                var entry = catalog.Entries.Single(e => e.Id == id);
                var manifest = await client.DownloadPackAsync(entry, Path.Combine(temp, id), default);
                var pack = library.Import(manifest, default);
                host.Verify(pack);
                host.Activate(library.ScanPreferred());
                expected.Add(id);
                if (host.Errors.Length != 0 || !host.Plugins.Select(p => p.Id).Order().SequenceEqual(expected.Order()))
                    throw new Exception("Unexpected active plugins. " + string.Join(" ", host.Errors));
                Console.WriteLine("Active: " + string.Join(", ", host.Plugins.Select(p => p.Name)));
            }
        }
        finally { Directory.Delete(temp, recursive: true); }
    }
}
