using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Writes what the defense sees in a recorded game: shots at the rim and the player's stamina bar.</summary>
internal static class DefenseReplay
{
    internal static void Run(string video, string output, string start, string length)
    {
        const int W = 2560, H = 1440, Stride = W * 4;
        var info = new ProcessStartInfo("ffmpeg") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in new[] { "-nostdin", "-v", "error", "-threads", "2", "-ss", start, "-t", length, "-i", video,
            "-vf", "fps=12", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) info.ArgumentList.Add(a);
        using var decoder = Process.Start(info)!;
        using var writer = new StreamWriter(output);
        var pixels = new byte[H * Stride];
        var tracker = new NbaRimFlight();
        object? Field(string name) => typeof(NbaRimFlight).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(tracker);
        double from = double.Parse(start, CultureInfo.InvariantCulture);
        for (int i = 0; decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length; i++)
        {
            int? clock = OpenCourtBoard.Read(pixels, W, H, Stride)?.Clock ?? NbaFrameClock.Read(pixels, W, H, Stride)?.Seconds;
            var watch = Stopwatch.StartNew();
            var cue = tracker.Observe(100 + i / 12.0, pixels, W, H, Stride, clock == 24);
            watch.Stop();
            var rim = (NbaHoop?)Field("_rim");
            double[]? At(VisionPoint? p) => p is { } q ? [Math.Round(q.X, 4), Math.Round(q.Y, 4)] : null;
            Span<NameplateStar> stars = stackalloc NameplateStar[6];
            watch.Restart();
            int count = NbaNameplate.FindStars(pixels, W, H, Stride, stars);
            var gauge = NbaNameplate.FindGauge(pixels, W, H, Stride, stars[..count]);
            double gaugeMs = Math.Round(watch.Elapsed.TotalMilliseconds, 2);
            Span<NameplateStar> low = stackalloc NameplateStar[6];
            watch.Restart();
            int lowCount = NbaNameplate.FindStars(pixels, W, H, Stride, low, .97);
            double lowMs = Math.Round(watch.Elapsed.TotalMilliseconds, 2);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                t = Math.Round(from + i / 12.0, 3), clock, cue = cue.ToString(), ms = Math.Round(watch.Elapsed.TotalMilliseconds, 2),
                bar = At(NbaStaminaBar.Find(pixels, W, H, Stride, null)),
                plate = At(NbaStaminaBar.Find(pixels, W, H, Stride, null, useNameplate: true)),
                gauge = At(gauge), stars = count, gaugeMs, lowMs,
                names = low[..lowCount].ToArray().Select(s => new[] { Math.Round(s.X / (double)W, 3), Math.Round(s.Y / (double)H, 3), s.Radius }).ToArray(),
                rim = rim is { } r ? new[] { Math.Round(r.X, 4), Math.Round(r.Y, 4) } : null,
                discs = ((IEnumerable)Field("_previous")!).Cast<object>().Select(d => d.ToString()).ToArray(),
            }));
        }
        decoder.WaitForExit();
    }
}
