using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AccessRelayStudio.Packs.Nba2K27;

// Runs the overlay's own path over recorded video and writes one line per picture.
internal static class CourtReplay
{
    private const int W = 2560, H = 1440, Stride = W * 4;

    // Usage: --court-replay <game.mp4> <output.jsonl> <seconds per window> <start> [start ...]
    internal static void Run(string video, string output, double length, string[] starts)
    {
        var pixels = new byte[H * Stride];
        using var writer = new StreamWriter(output);
        foreach (var text in starts)
        {
            double start = double.Parse(text, CultureInfo.InvariantCulture);
            var folder = Directory.CreateTempSubdirectory("CourtReplay");
            var overlay = new NbaCourtOverlay(folder.FullName);
            overlay.Configure(JsonSerializer.Deserialize<JsonElement>("""{"showPaint":true,"showThreePoint":true}"""));
            var tracker = new NbaLineTracker();
            var info = new ProcessStartInfo("ffmpeg") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var a in new[] { "-nostdin", "-v", "error", "-threads", "2", "-ss", text, "-t",
                length.ToString(CultureInfo.InvariantCulture), "-i", video, "-vf", "fps=12.5", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" })
                info.ArgumentList.Add(a);
            using var decoder = Process.Start(info)!;
            var stream = decoder.StandardOutput.BaseStream;
            for (int i = 0; stream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length; i++)
            {
                double now = 10 + i * .08;
                var rim = StreetBasket.Find(pixels, W, H, Stride, null);
                var board = NbaBasket.Framed(pixels, W, H, Stride);
                var watch = Stopwatch.StartNew();
                var view = overlay.Measure(tracker, pixels, W, H, Stride, (long)(now * Stopwatch.Frequency));
                watch.Stop();
                object? drawn = null;
                if (view is { } seen && ProjectedCourt.From(seen.Rim, W / (double)H, seen.Scale) is { } court)
                {
                    double[] At(double x, double y) { var p = court.OnScreen(new(x, y)); return [Math.Round(p.X * W, 1), Math.Round(p.Y * H, 1)]; }
                    drawn = new
                    {
                        seen.Lines.Visible, seen.Lines.Held, fresh = seen.CaptureTicks == (long)(now * Stopwatch.Frequency),
                        arc = At(0, seen.Lines.Radius(0)), stripe = new[] { At(-seen.Lines.Lane(-1), seen.Lines.Top), At(seen.Lines.Lane(1), seen.Lines.Top) },
                        lane = new[] { Math.Round(seen.Lines.Lane(-1), 2), Math.Round(seen.Lines.Lane(1), 2) }, top = Math.Round(seen.Lines.Top, 2),
                        corner = new[] { Math.Round(seen.Lines.Corner(-1), 2), Math.Round(seen.Lines.Corner(1), 2) }, radius = Math.Round(seen.Lines.Radius(0), 2),
                        paths = new CourtLayers(true, true).Draw(court, seen.Lines, W, H, 0)!.Paths.Select(p => new
                        {
                            ink = p.Ink.ToString(), p.Estimated, at = p.Points.Select(q => new[] { Math.Round(q.X * W), Math.Round(q.Y * H) }),
                        }),
                    };
                }
                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    t = Math.Round(start + i * .08, 2), ms = Math.Round(watch.Elapsed.TotalMilliseconds, 1),
                    rim = rim is { } r ? new[] { Math.Round(r.X, 4), Math.Round(r.Y, 4), Math.Round(r.Width, 4) } : null,
                    board = board is { } f ? new[] { Math.Round(f.X, 4), Math.Round(f.Y, 4), Math.Round(f.Width, 4) } : null, drawn,
                }));
            }
            decoder.WaitForExit();
            folder.Delete(true);
        }
    }
}
