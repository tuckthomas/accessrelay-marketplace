using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessRelay.YouTubeAudio;
using AccessRelayStudio.Core;

if (args is ["--ignore-config", ..]) YouTubeAudioVerification.ActAsTool(args);
else if (args is ["--live", var liveRoot]) await YouTubeAudioVerification.RunLiveAsync(liveRoot);
else await YouTubeAudioVerification.RunAsync();

/// <summary>Checks YouTube links, downloads and updates. This program stands in for yt-dlp, so nothing contacts YouTube.</summary>
internal static class YouTubeAudioVerification
{
    private const string Good = "goodVideo_1", Long = "longVideo_1", Live = "liveVideo_1", Private = "privVideo_1", Broken = "brokenVid_1", Slow = "slowVideo_1";
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    internal static async Task RunAsync()
    {
        Links();
        Reasons();
        string root = Path.Combine(Path.GetTempPath(), "AccessRelay-youtube-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            await InstallAsync(Path.Combine(root, "install"));
            await FetchAsync(Path.Combine(root, "fetch"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
        Console.WriteLine("SUCCESS YouTube links, tool downloads and updates, limits and cancellation.");
    }

    private static void Links()
    {
        const string id = "dQw4w9WgXcQ";
        using var http = new HttpClient();
        var audio = new YouTubeAudio(http, Path.GetTempPath());
        Check(audio is { Id: "youtube-audio", Setup: not null }, "The add-on was ready before its tools were downloaded.");
        foreach (string link in (string[])[$"https://www.youtube.com/watch?v={id}", $"  youtube.com/watch?v={id}&t=42s ", $"https://youtu.be/{id}?si=abc",
            $"https://m.youtube.com/watch?app=desktop&v={id}", $"https://music.youtube.com/watch?v={id}&list=RDAMVM", $"https://www.youtube.com/shorts/{id}?feature=share",
            $"https://www.youtube.com/live/{id}", $"https://www.youtube-nocookie.com/embed/{id}", $"http://www.youtube.com/watch?v={id}&list=PL123#t=5"])
            Check(audio.Key(link) == id, "A YouTube link was not understood: " + link);
        foreach (string link in (string[])["", "hello", "file:///C:/clip.mp4", "https://vimeo.com/123", $"https://youtube.com.example.com/watch?v={id}", $"https://notyoutube.com/watch?v={id}",
            "https://www.youtube.com/@someone", "https://www.youtube.com/watch?v=short", $"https://youtu.be/{id}extra", "https://www.youtube.com/watch?v=--exec%20bad"])
            Check(Throws<InvalidDataException>(() => audio.Key(link)) is not null, "A link that is not a video was accepted: " + link);
        Check(Throws<InvalidDataException>(() => audio.Key("https://www.youtube.com/playlist?list=PL123"))!.Message.Contains("playlist"), "A playlist was not explained.");
    }

    private static void Reasons()
    {
        foreach (var (error, expected) in new[]
        {
            ("ERROR: [youtube] x: Sign in to confirm you’re not a bot. Use --cookies", "refusing downloads"),
            ("ERROR: [youtube] x: Sign in to confirm your age. This video may be inappropriate for some users.", "age-restricted"),
            ("ERROR: [youtube] x: Private video. Sign in if you've been granted access to this video", "private"),
            ("ERROR: [youtube] x: Join this channel to get access to members-only content", "paying members"),
            ("ERROR: [youtube] x: Premieres in 3 hours", "isn't ready yet"),
            ("ERROR: [youtube] x: The uploader has not made this video available in your country", "your country"),
            ("ERROR: [youtube] x: Video unavailable. This video has been removed by the uploader", "may have been removed"),
            ("ERROR: [youtube] x: This video is unavailable", "may have been removed"),
            ("ERROR: [youtube] x: Unable to download API page: [Errno 11001] getaddrinfo failed", "internet connection")
        })
            Check(YouTubeAudio.Explain(error) is InvalidDataException reason && reason.Message.Contains(expected), "The wrong reason was given for: " + error);
        foreach (string error in (string[])["", "ERROR: [youtube] x: Signature extraction failed", "ERROR: [youtube] x: Requested format is not available. Use --list-formats"])
            Check(YouTubeAudio.Explain(error) is not InvalidDataException, "An unknown failure would not look for an update: " + error);
    }

    private static async Task InstallAsync(string root)
    {
        var site = new ToolSite();
        using var http = new HttpClient(site);
        var audio = new YouTubeAudio(http, root);
        // Deno's hash is pinned, so a substituted file has to be refused.
        Check(await ThrowsAsync<InvalidDataException>(() => audio.SetUpAsync(_ => { }, default)) is not null, "An unverified Deno was installed.");
        Check(!audio.IsInstalled && !Directory.EnumerateFileSystemEntries(root).Any(), "A refused download was left on disk.");

        AddDeno(root);
        site.WrongTool = true;
        Check(await ThrowsAsync<InvalidDataException>(() => audio.SetUpAsync(_ => { }, default)) is not null && !audio.IsInstalled, "An unverified yt-dlp was installed.");
        site.WrongTool = false;
        string last = "";
        await audio.SetUpAsync(message => last = message, default);
        Check(audio.IsInstalled && audio.Setup is null && last.EndsWith("100%") && File.ReadAllText(Path.Combine(root, "yt-dlp.exe")) == site.Tool, "yt-dlp was not installed.");
        Check(!Directory.EnumerateFiles(root, ".download-*").Any(), "A partial download was left on disk.");
    }

    private static async Task FetchAsync(string root)
    {
        string tools = Path.Combine(root, "tools"), downloads = Path.Combine(root, "downloads");
        Directory.CreateDirectory(downloads);
        var site = new ToolSite();
        using var http = new HttpClient(site);
        var audio = new YouTubeAudio(http, tools, Environment.ProcessPath);
        AddDeno(tools);
        await audio.SetUpAsync(_ => { }, default);

        var messages = new List<string>();
        var clip = await Fetch(Good, messages.Add);
        Check(clip.Title == "My “café”\n talk" && clip.Duration == TimeSpan.FromSeconds(90) && Path.GetFileName(clip.Path) == Good + ".m4a" && File.ReadAllText(clip.Path) == "audio", "The audio was not returned.");
        Check(messages.Contains("Getting the audio from YouTube… 50%"), "Progress was not reported.");
        Check(Directory.GetFiles(Path.GetDirectoryName(clip.Path)!).Length == 1, "Working files were kept beside the audio.");

        foreach (var (id, expected) in new[] { (Long, "90 minutes long. There is room for 60"), (Live, "live stream"), (Private, "private") })
            Check((await ThrowsAsync<InvalidDataException>(() => Fetch(id, _ => { })))?.Message.Contains(expected) == true, "The wrong reason was given for " + id);

        // A failure nobody recognizes looks for a newer yt-dlp once, then reports.
        int checks = site.SumRequests;
        Check(await ThrowsAsync<InvalidOperationException>(() => Fetch(Broken, _ => { })) is not null && site.SumRequests == checks + 1, "A failure did not check for an update.");
        site.Tool = "newer";
        messages.Clear();
        await ThrowsAsync<InvalidOperationException>(() => Fetch(Broken, messages.Add));
        Check(File.ReadAllText(Path.Combine(tools, "yt-dlp.exe")) == "newer" && messages.Count(message => message.StartsWith("Finding")) == 2, "An updated yt-dlp was not tried.");

        // Weekly check, which must not stop a download when GitHub is unreachable.
        checks = site.SumRequests; site.Offline = true;
        File.SetLastWriteTimeUtc(Path.Combine(tools, "last-update-check"), DateTime.UtcNow.AddDays(-8));
        await Fetch(Good, _ => { });
        Check(site.SumRequests == checks + 1, "An old yt-dlp was not checked, or the failed check stopped the download.");
        site.Offline = false;

        using var stop = new CancellationTokenSource(1500);
        var timer = Stopwatch.StartNew();
        Check(await ThrowsAsync<OperationCanceledException>(() => Fetch(Slow, _ => { }, stop.Token)) is not null && timer.Elapsed.TotalSeconds < 15, "Cancel did not stop the download.");

        // Studio passes a new folder every time and deletes it.
        Task<AudioSourceClip> Fetch(string id, Action<string> status, CancellationToken cancellation = default) =>
            audio.FetchAsync(id, Directory.CreateDirectory(Path.Combine(downloads, Guid.NewGuid().ToString("N"))).FullName, Hour, status, cancellation);
    }

    /// <summary>Installs the real tools and asks YouTube for a video that does not exist. No video is downloaded.</summary>
    internal static async Task RunLiveAsync(string root)
    {
        using var http = new HttpClient();
        var audio = new YouTubeAudio(http, Path.Combine(root, "tools"));
        await audio.SetUpAsync(_ => { }, default);
        var answer = await ThrowsAsync<InvalidDataException>(() => audio.FetchAsync("00000000000", Directory.CreateDirectory(Path.Combine(root, "audio")).FullName, Hour, Console.WriteLine, default));
        Check(audio.IsInstalled && answer is not null, "yt-dlp did not run, or its answer was not understood.");
        Console.WriteLine("SUCCESS real yt-dlp and Deno download and launch. Answer: " + answer!.Message);
    }

    internal static void ActAsTool(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        int load = Array.IndexOf(args, "--load-info-json");
        if (load < 0)
        {
            string id = args[^1].Split("v=")[1];
            if (id == Private) Fail("Private video. Sign in if you've been granted access to this video");
            if (id == Broken) Fail("Signature extraction failed");
            if (id == Slow) Thread.Sleep(60_000);
            Console.WriteLine(JsonSerializer.Serialize(new { id, title = "My “café”\n talk", duration = id == Long ? 5400 : 90, live_status = id == Live ? "is_live" : "not_live" }));
            return;
        }
        using var info = JsonDocument.Parse(File.ReadAllText(args[load + 1]));
        Console.WriteLine("[download] Destination");
        Console.WriteLine("studio 50 100");
        File.WriteAllText(args[Array.IndexOf(args, "--output") + 1].Replace("%(ext)s", "m4a"), info.RootElement.GetProperty("id").GetString() == Good ? "audio" : "");

        static void Fail(string reason) { Console.Error.WriteLine("ERROR: [youtube] id: " + reason); Environment.Exit(1); }
    }

    private static void AddDeno(string tools)
    {
        Directory.CreateDirectory(Path.Combine(tools, "deno-2.9.10"));
        File.WriteAllText(Path.Combine(tools, "deno-2.9.10", "deno.exe"), "deno");
    }

    private static T? Throws<T>(Action action) where T : Exception
    {
        try { action(); return null; }
        catch (T error) { return error; }
    }

    private static async Task<T?> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); return null; }
        catch (T error) { return error; }
    }

    private sealed class ToolSite : HttpMessageHandler
    {
        internal string Tool = "tool";
        internal bool WrongTool, Offline;
        internal int SumRequests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            string url = request.RequestUri!.AbsoluteUri, body = "unexpected";
            if (url.EndsWith("SHA2-256SUMS", StringComparison.Ordinal))
            {
                SumRequests++;
                if (Offline) throw new HttpRequestException("offline");
                body = $"{new string('0', 64)}  yt-dlp\n{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Tool))).ToLowerInvariant()}  yt-dlp.exe\n";
            }
            else if (url.EndsWith("/yt-dlp.exe", StringComparison.Ordinal)) body = WrongTool ? "wrong" : Tool;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
