extern alias dribble;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using AccessRelayStudio.Vision;

/// <summary>Writes what the current color heuristics see in a recording, one line per pose update.
/// Used as the baseline to beat and as a first guess while labeling. It never sends input.
/// With a detector it also writes what the add-ons conclude from its boxes, on the same pictures and poses.</summary>
internal static class BallLog
{
    private const int Rate = 30, Every = 2;

    internal static void Run(string modelsDir, string video, double from, double length, string output, int width, int height, string? detector = null)
    {
        using var models = new VisionAnalysisModels(NbaCaptureModels.Models, VisionExecutionProvider.Cuda, modelsDir, poseOnly: true);
        var pixels = new byte[width * height * 4];
        var thumb = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
        var region = new VisionCrop(0, 0, 1, 1);
        var hand = (IControllerPoseProvider)new dribble::AccessRelay.Dribble.DribbleFactory().Create(new GamePluginContext(".", null));
        var track = new NbaBallTrack();
        NbaHoop? hoop = null;
        using var objects = detector is null ? null : new Detector(detector);
        var sense = new NbaBallSense();
        // The same options as the frame collector in the training folder, so index i is the same picture in both.
        using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList =
            {
                "-nostdin", "-v", "error", "-threads", "2", "-protocol_whitelist", "file",
                "-ss", from.ToString("0.000", CultureInfo.InvariantCulture), "-t", length.ToString("0.000", CultureInfo.InvariantCulture),
                "-i", Path.GetFullPath(video), "-vf", FormattableString.Invariant($"fps={Rate}"),
                "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
            }
        })!;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var log = new StreamWriter(output);
        var clock = new Stopwatch();
        int lines = 0;
        for (int i = 0; decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length; i++)
        {
            double seconds = i / (double)Rate;
            long ticks = (long)((1 + seconds) * Stopwatch.Frequency);
            using var frame = new CapturedVisionFrame(pixels, width, height, ticks, i, 1, static () => { });
            objects?.Add(frame);
            if (i % Every != 0) continue;
            var (w, h) = VisionPoseWorker.Prepare(frame, region, thumb);
            var people = VisionPoseWorker.Analyze(models, thumb, w, h, region, default);
            clock.Restart();
            hoop = ProjectedCourt.FindHoop(pixels, width, height, width * 4, hoop);
            var ball = track.Observe(1 + seconds, pixels, width, height, width * 4, default, people, default, false);
            double colorMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            var read = objects?.Read(frame) ?? default;
            double detectorMs = clock.Elapsed.TotalMilliseconds;
            double aspect = width / (double)height;
            var seen = sense.Observe(read, people, aspect);
            log.WriteLine(JsonSerializer.Serialize(new
            {
                i, seconds = from + seconds, colorMs,
                hoop = hoop is { } r ? new[] { r.X, r.Y, r.Width } : null,
                ball = ball.Center is { } c ? new[] { c.X, c.Y } : null, ball.Contested,
                people = people.Where(p => p.Confidence >= .35).Select(p => new
                {
                    box = new[] { p.Bounds.Left, p.Bounds.Top, p.Bounds.Width, p.Bounds.Height }, score = p.Confidence,
                    left = Point(p, 9), right = Point(p, 10), hand = Hand(p, ticks, w, h),
                    detectedHand = read.Observed ? NbaDetectedBall.Hand(seen.Observed, p, aspect) : (int?)null
                }),
                detected = !read.Observed ? null : new
                {
                    ms = detectorMs, ball = seen.Observed is { } at ? new[] { at.X, at.Y } : null,
                    handler = seen.Handler is { } holder ? new[] { holder.Bounds.Left, holder.Bounds.Top, holder.Bounds.Width, holder.Bounds.Height } : null,
                    seen.HandlerChanged, seen.Contested, motion = seen.Motion.ToString(), rim = seen.Rim is { } rim ? new[] { rim.X, rim.Y, rim.Width } : null
                }
            }, Json));
            lines++;
        }
        decoder.WaitForExit();
        Console.WriteLine($"Wrote {lines} pose updates.");

        // One picture, looked at twice, gives the orange search its two agreeing looks. Nothing carries over to the next one.
        double Hand(VisionPersonPose person, long ticks, int w, int h)
        {
            var signal = hand.CreateSignal("auto-quick-stop")!;
            for (int look = 0; look < 2; look++)
                signal.Observe(new VisionSceneInput(new(0, 0, ticks + look, people(), 0, "Baseline"), region, width, height)
                    { Pixels = thumb.AsSpan(0, w * h * 4), Width = w, Height = h, Stride = w * 4 },
                    new(1, VisionSceneRole.Subject, true, person), 1);
            return signal.Read(ticks + 1);
            VisionPersonPose[] people() => [person];
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Studio's own model and scaling, one detection per pose update.</summary>
    private sealed class Detector : IDisposable
    {
        private readonly VisionObjectManifest _manifest;
        private readonly VisionObjectModel _model;
        private readonly Queue<VisionObjectImage> _recent = new();

        internal Detector(string path)
        {
            _manifest = VisionObjectManifest.Parse(File.ReadAllBytes(path));
            _model = new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, _manifest.Fp16!.File), _manifest, VisionExecutionProvider.Cuda);
        }

        internal void Add(CapturedVisionFrame frame)
        {
            var shape = _manifest.Input!;
            var region = new VisionCrop(0, 0, 1, 1);
            var fit = VisionLetterbox.Fit(frame.Width, frame.Height, region, shape.Width, shape.Height);
            var pixels = _recent.Count == shape.Frames ? _recent.Dequeue().Pixels : new byte[shape.Width * shape.Height * 4];
            VisionPoseWorker.CopyThumbnail(frame, region, fit.ContentWidth, fit.ContentHeight, pixels);
            _recent.Enqueue(new(pixels, fit));
        }

        internal VisionObjectRead Read(CapturedVisionFrame frame) => _recent.Count < _manifest.Input!.Frames ? default
            : new(VisionObjectState.Current, VisionObjectMode.Auto, new(_manifest.ModelId, frame.CaptureTicks, frame.SourceGeneration, frame.Sequence,
                _model.Detect([.. _recent], default)));

        public void Dispose() => _model.Dispose();
    }

    private static double[]? Point(VisionPersonPose p, int index) =>
        p.Keypoints.Length > index && p.Keypoints[index].Confidence >= .35 ? [p.Keypoints[index].X, p.Keypoints[index].Y] : null;
}
