using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using AccessRelayStudio.Vision;

// Tests the Mid-Range Shots goal on recorded games. It opens no capture source or controller.
internal static class AutopilotReplay
{
    private const int Width = 2560, Height = 1440;
    internal sealed record Text(double Seconds, NbaHudRead Read);

    /// <summary>Reads the game's text once and saves it, so the rules can be replayed in seconds.</summary>
    internal static void ReadClip(string runtimeRoot, string assets, string clip, string output, string from, string length, string readsPerSecond)
    {
        AutomaticCaptureModelChecks.LoadRuntime(runtimeRoot);
        using var models = new VisionAnalysisModels(Nba2K27AutomaticCapture.Models, VisionExecutionProvider.Cpu, assets, loadPose: false);
        double rate = Number(readsPerSecond), start = Number(from);
        using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-v", "error", "-threads", "2", "-protocol_whitelist", "file", "-ss", from, "-t", length, "-i", Path.GetFullPath(clip),
                "-vf", FormattableString.Invariant($"fps={rate},scale={Width}:{Height}"), "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }
        })!;
        var pixels = new byte[Width * Height * 4];
        var reads = new List<Text>();
        for (int i = 0; decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length; i++)
            reads.Add(new(start + i / rate, NbaHudRead.Parse(crop =>
            {
                int x = (int)(crop.Left * Width), y = (int)(crop.Top * Height), w = Math.Min(Width - x, (int)(crop.Width * Width)), h = Math.Min(Height - y, (int)(crop.Height * Height));
                return models.ReadText(pixels.AsSpan((y * Width + x) * 4), w, h, Width * 4);
            })));
        decoder.WaitForExit();
        if (decoder.ExitCode != 0 || reads.Count == 0) throw new InvalidDataException("The clip could not be read.");
        File.WriteAllText(output, JsonSerializer.Serialize(reads));
        Console.WriteLine($"Saved {reads.Count} text reads of {Path.GetFileName(clip)}.");
    }

    /// <summary>Joins saved text with a --defense-scan of the same clip and reports what the goal would do.</summary>
    internal static void Decide(string texts, string scanFolder, string report)
    {
        var reads = new Queue<Text>(JsonSerializer.Deserialize<Text[]>(File.ReadAllText(texts))!);
        var game = new NbaGameTracker();
        var engine = new GoalEngine([new(NbaMidRangeGoal.Kind)]);
        var attack = new NbaAttack();
        var rows = new List<object>();
        string last = "";
        void Hear(double until)
        {
            while (reads.TryPeek(out var next) && next.Seconds <= until)
            {
                reads.Dequeue();
                foreach (var make in game.Update(next.Seconds, next.Read))
                {
                    if (NbaMidRangeGoal.Counts(make)) engine.Count(NbaMidRangeGoal.Kind);
                    Console.WriteLine(FormattableString.Invariant($"{make.Seconds,6:0.0}s  made {make.Points} from {make.Feet:0.0} ft, mid-range total {engine.Progress(NbaMidRangeGoal.Kind)}"));
                }
            }
        }
        foreach (var (seconds, view, _) in DefenseReplay.Views(scanFolder))
        {
            Hear(seconds);
            var options = NbaMidRangeGoal.Options(new(game.Phase, game.Mine, game.Clock, view.Me?.At, view.Others, attack.Update(seconds, game.Phase, view.Me?.At)));
            var choice = engine.Choose(options.Select(o => o.Option).ToArray())!;
            var move = options.First(o => o.Option == choice.Option).Move;
            string now = $"{game.Phase} {choice.Option.Id}: {choice.Option.Reason}";
            if (now != last) Console.WriteLine(FormattableString.Invariant($"{seconds,6:0.0}s  {now}{(view.Me is { } me ? FormattableString.Invariant($" ({me.At.Length:0} ft)") : "")}"));
            last = now;
            rows.Add(new { seconds, phase = game.Phase.ToString(), mine = game.Mine, clock = game.Clock, points = game.Points, me = view.Me?.At, others = view.Others,
                choice = choice.Option.Id, reason = choice.Option.Reason, move, makes = engine.Progress(NbaMidRangeGoal.Kind) });
        }
        Hear(double.PositiveInfinity);
        File.WriteAllText(report, JsonSerializer.Serialize(rows, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static double Number(string value) => double.Parse(value, CultureInfo.InvariantCulture);
}
