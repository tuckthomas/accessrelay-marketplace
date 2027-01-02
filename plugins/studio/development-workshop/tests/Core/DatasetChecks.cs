using System.Text.Json;
using AccessRelay.DevelopmentWorkshop;
using AccessRelayStudio.Core;

internal static class DatasetChecks
{
    private const string Library = "ar_dataset.dll";

    internal static async Task RunAsync(string temp)
    {
        string package = Path.Combine(temp, "package"), marketplace = Path.Combine(temp, "dataset-marketplace"), data = Path.Combine(temp, "dataset-data");
        string session = Path.Combine(temp, "pages", "batch-1"), schema = Path.Combine(marketplace, "plugins", "acme-invoices");
        foreach (string folder in new[] { Path.Combine(package, "runtime"), Path.Combine(marketplace, "tools"), session, schema }) Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(marketplace, "tools", "validate.py"), "");
        File.WriteAllText(Path.Combine(marketplace, "tools", "pack_builder.py"), "");
        File.WriteAllText(Path.Combine(schema, "dataset-schema.json"), """
            {"schemaVersion":1,"id":"acme-invoice-ocr","pluginId":"acme-invoices","title":"Invoices","storage":{"format":"accessrelay-frames-v1"},
             "classes":[{"id":"urgent","label":"Urgent","primitive":"frame-tag"}]}
            """);
        File.WriteAllText(Path.Combine(session, "labels.json"), """{"split":"train","items":[{"id":"page1","image":"page1.jpg","review":"none","annotations":[]}]}""");
        // Larger than the text the command runner keeps, like most real pictures.
        byte[] picture = new byte[200_000];
        new Random(5).NextBytes(picture);
        File.WriteAllBytes(Path.Combine(session, "page1.jpg"), picture);

        var context = new GamePluginContext(package, data) { DataDirectory = data, AppDirectory = temp, Llm = new MockLlmService(), PublishEvent = _ => { } };
        var plugin = new DevelopmentWorkshopFactory().Create(context);
        await plugin.InvokeAsync("saveSettings", JsonSerializer.SerializeToElement(new { studioRoot = "", marketplaceRoot = marketplace, approvalMode = "review" }), default);
        async Task<JsonElement> Call(string op, object? payload = null) =>
            (JsonElement)(await plugin.InvokeAsync("datasetAction", JsonSerializer.SerializeToElement(new { op, payload = payload ?? new { } }), default))!;
        object Item(string id) => new { schemaId = "acme-invoice-ocr", datasetDir = Path.Combine(temp, "pages"), sessionId = "batch-1", itemId = id };

        string missing = await Message(() => Call("schemas"));
        Check(missing.Contains("Reinstall"), $"A missing library should say what to do: {missing}");

        string built = Path.Combine(AppContext.BaseDirectory, Library), installed = Path.Combine(package, "runtime", Library);
        Check(File.Exists(built), "Build native first: cargo build --release --lib");
        File.Copy(built, installed);
        Check((await Call("schemas")).GetProperty("schemas")[0].GetProperty("id").GetString() == "acme-invoice-ocr", "The schema was not found.");
        string url = (await Call("image", Item("page1"))).GetProperty("dataUrl").GetString()!;
        Check(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]).AsSpan().SequenceEqual(picture), "The picture did not arrive whole.");

        string unknown = await Message(() => Call("item", Item("page9")));
        Check(unknown == "Item 'page9' not found in session 'batch-1'.", $"The error should be one plain sentence: {unknown}");

        plugin.Dispose();
        File.Delete(installed); // Windows refuses this while the library is loaded, and so would removing the add-on.
    }

    private static async Task<string> Message(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) { return error.Message; }
        throw new InvalidDataException("Expected an error.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
}
