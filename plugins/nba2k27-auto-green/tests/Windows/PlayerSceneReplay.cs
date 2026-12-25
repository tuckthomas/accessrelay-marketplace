using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using AccessRelayStudio.Vision;

// Runs whole-frame scans of a saved clip through the real pose model and player tracking.
// It opens no capture source or output device. Results are for visual review, not acceptance.
internal static class PlayerSceneReplay
{
    internal static void Run(string runtimeRoot, string assets, string clip, string report, string backend, string scansPerSecond)
    {
        AutomaticCaptureModelChecks.LoadRuntime(runtimeRoot);
        using var models = new VisionAnalysisModels(Nba2K27AutomaticCapture.Models, Enum.Parse<VisionExecutionProvider>(backend, true), assets, poseOnly: true);
        const int width = 2560, height = 1440;
        double rate = double.Parse(scansPerSecond, System.Globalization.CultureInfo.InvariantCulture);
        using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-v", "error", "-threads", "2", "-protocol_whitelist", "file", "-i", Path.GetFullPath(clip),
                "-vf", FormattableString.Invariant($"fps={rate},scale={width}:{height}"), "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }
        })!;
        var pixels = new byte[width * height * 4];
        var image = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
        double whole = double.NegativeInfinity, marked = double.NegativeInfinity;
        VisionCrop lastFocus = default;
        var scene = new NbaPlayerScene();
        var scans = new List<object>();
        VisionPoint[] court = [];
        for (int i = 0; decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length; i++)
        {
            // Alternates whole and closer scans exactly like the overlay worker.
            var mark = NbaMeterDetector.FindIndicator(pixels, width, height, width * 4);
            VisionPoseRequest? focus = mark is { } point ? NbaPlayerScene.Focus(point, 0) : null;
            if (focus is not null) { lastFocus = focus.Value.Region; marked = i / rate; }
            else if (i / rate - marked < 1.5) focus = new(lastFocus, 0);
            bool near = focus is not null && i / rate - whole < .45;
            if (!near) whole = i / rate;
            var region = near ? focus!.Value.Region : new VisionCrop(0, 0, 1, 1);
            using var frame = new CapturedVisionFrame(pixels, width, height, i + 1, i + 1, 1, static () => { });
            var (w, h) = VisionPoseWorker.Prepare(frame, region, image);
            var people = VisionPoseWorker.Analyze(models, image, w, h, region, default);
            var sample = new VisionPoseSample(0, 0, (long)((1 + i / rate) * Stopwatch.Frequency), people, 0, models.ExecutionProvider);
            long started = Stopwatch.GetTimestamp();
            var view = scene.Analyze(new(sample, region, width, height) { Subject = focus?.Subject, Pixels = image.AsSpan(0, w * h * 4), Width = w, Height = h, Stride = w * 4 });
            if (!near && people.Length > 0) court = Nba2K27AutomaticTracker.FindCourt(image, w, h, w * 4, people.MaxBy(p => p.Bounds.Height)!.Bounds).Item1;
            scans.Add(new { seconds = i / rate, mark = focus?.Subject, region, detected = people.Length, court = court, confidences = people.Select(p => Math.Round(p.Confidence, 2)),
                ankles = people.Select(p => Math.Round(Math.Min(p.Keypoints[15].Confidence, p.Keypoints[16].Confidence), 2)), trackingMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds, view });
        }
        decoder.WaitForExit();
        if (decoder.ExitCode != 0 || scans.Count == 0) throw new InvalidDataException("The clip could not be read.");
        File.WriteAllText(report, JsonSerializer.Serialize(scans, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        Console.WriteLine($"Scanned {scans.Count} frames of {Path.GetFileName(clip)}.");
    }
}
