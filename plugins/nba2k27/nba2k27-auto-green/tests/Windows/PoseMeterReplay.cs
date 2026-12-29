using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using AccessRelayStudio.Vision;

// Device-free comparison on the original capture clock. Inference runs
// synchronously here, but a sample cannot be used until its measured cost
// has elapsed on the recording. No future frame or historical grade is read.
internal sealed class PoseMeterReplay(VisionAnalysisModels model) : IMeterReplayPose
{
    private readonly byte[] _input = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
    private VisionPoseSample? _pending;
    private long _ready, _until, _last;
    private int _offered, _delivered;

    // Exercise the real asynchronous worker on synthetic, immediately returned
    // frame leases. This command has no capture source or output device.
    internal static void CheckWorker(string root, string assets, string backend)
    {
        AutomaticCaptureModelChecks.LoadRuntime(root);
        var regions = new Regions();
        using var worker = new VisionPoseWorker(Nba2K27AutomaticCapture.Models,
            Enum.Parse<VisionExecutionProvider>(backend, true), assets, regions);
        if (!SpinWait.SpinUntil(() => worker.Ready, TimeSpan.FromSeconds(45)))
            throw new Exception("Pose runner was not ready.");
        var tile = new byte[640 * 360 * 4];
        var times = new List<double>();
        int returned = 0;
        long tick = Stopwatch.Frequency / 1000;
        for (int shot = 1; shot <= 10; shot++)
        {
            long start = Stopwatch.GetTimestamp();
            var request = new VisionPoseRequest(new(.17, .18, .4, .64), start + 350 * tick);
            var context = new VisionSignalContext(default(ControllerState), start, 10, shot, start, true);
            using (var input = new CapturedVisionFrame(tile, 640, 360, start, shot, 1, () => returned++))
                worker.Offer(input, context, request);
            if (returned != shot) throw new Exception("A pose job retained a capture frame.");
            bool valid = shot % 2 == 0;
            if (shot == 1) worker.Cancel();
            if (shot == 3) context = context with { ShotToken = 0 };
            if (shot == 5) context = context with { StrokeAnchorTimestamp = start };
            if (shot == 7) context = context with { SessionGeneration = 12 };
            do
            {
                Thread.Sleep(2);
                using var next = new CapturedVisionFrame(tile, 640, 360, Stopwatch.GetTimestamp(), shot,
                    shot == 9 ? 2 : 1, static () => { });
                if (worker.Take(next, context) is not { } result) continue;
                if (!valid || result.CaptureTicks != start || result.ShotToken != shot || result.SessionGeneration != 10)
                    throw new Exception("A cancelled sample reached a new shot, source or session.");
                times.Add(result.AnalysisMs);
                break;
            } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 125);
        }
        if (!worker.Ready || times.Count < 3) throw new Exception("Pose worker did not resume after cancellation.");
        CheckScene(worker, regions, tile);
        Console.WriteLine($"SUCCESS {backend} cancellation, identity, source changes, immediate lease return and recovery. " +
            $"{times.Count}/5 timely samples, mean inference {times.Average():F2} ms.");
    }

    private sealed class Regions : IVisionSceneAnalyzer
    {
        internal readonly List<(VisionCrop Region, bool Pixels, bool Marked)> Seen = [];
        internal bool Fail;
        public VisionSceneView? Analyze(in VisionSceneInput input)
        {
            lock (Seen) Seen.Add((input.Region, !input.Pixels.IsEmpty, input.Subject.HasValue));
            return Fail ? throw new InvalidOperationException("Synthetic analyzer failure.") : new(input.Sample.CaptureTicks, []);
        }
        public void Reset() { }
    }

    // Closer looks alternate with whole frames. A broken analyzer must not stop pose samples.
    private static void CheckScene(VisionPoseWorker worker, Regions regions, byte[] tile)
    {
        if (!SpinWait.SpinUntil(() => { lock (regions.Seen) return regions.Seen.Count >= 3; }, 2000) || regions.Seen.Any(s => s.Pixels))
            throw new Exception("Shot samples did not reach the scene, or held up the shot for pixels.");
        long start = Stopwatch.GetTimestamp(), step = Stopwatch.Frequency / 10;
        regions.Seen.Clear();
        var focus = new VisionPoseRequest(new(.2, .1, .52, .74), 0) { Subject = new(.4, .7) };
        for (int i = 0; i < 9; i++)
        {
            if (i == 8) regions.Fail = true;
            using var frame = new CapturedVisionFrame(tile, 640, 360, start + i * step, 100 + i, 2, static () => { });
            // The marker disappears for a moment without losing the area around the player.
            worker.OfferOverlay(frame, i == 3 ? null : focus);
            if (!SpinWait.SpinUntil(() => worker.TakeOverlay() is not null, 1000)) throw new Exception("An overlay scan was lost.");
        }
        var whole = regions.Seen.Select(s => s.Region.Width > .99).ToArray();
        if (!whole.SequenceEqual([true, false, false, false, false, true, false, false, false]) || regions.Seen.Any(s => !s.Pixels) || regions.Seen[3].Marked)
            throw new Exception("The overlay did not alternate whole and closer scans.");
        if (!worker.Ready) throw new Exception("An analyzer failure stopped pose detection.");
    }

    internal static void Run(string runtimeRoot, string assets, string clips, string timing, string report, string backend)
    {
        runtimeRoot = Path.GetFullPath(runtimeRoot);
        if (!Enum.TryParse<VisionExecutionProvider>(backend, true, out var provider) || !Enum.IsDefined(provider))
            throw new ArgumentException("Choose CPU or CUDA.");
        AutomaticCaptureModelChecks.LoadRuntime(runtimeRoot);
        using var models = new VisionAnalysisModels(Nba2K27AutomaticCapture.Models, provider, assets, poseOnly: true);
        var replay = new PoseMeterReplay(models);
        models.DetectLive(replay._input, VisionPoseWorker.Size, VisionPoseWorker.Size, default);
        MeterDiagnosticChecks.Inspect(clips, report, timing == "-" ? null : timing, replayShots: true, poses: replay);
        Console.WriteLine($"Pose analysis {models.ExecutionProvider}, {replay._offered} offered, {replay._delivered} on time.");
        if (replay._delivered == 0) throw new InvalidOperationException("No pose samples reached the predictor.");
    }

    public VisionPoseSample? Take(VisionSignalContext shot, long ticks)
    {
        if (_pending is not { } p) return null;
        if (shot.ShotToken != p.ShotToken || shot.SessionGeneration != p.SessionGeneration || ticks > _until ||
            Stopwatch.GetElapsedTime(p.CaptureTicks, ticks).TotalMilliseconds > 110)
        { _pending = null; return null; }
        if (ticks < _ready) return null;
        _pending = null;
        _delivered++;
        return p;
    }

    public void Offer(byte[] pixels, int width, int height, long ticks, VisionSignalContext shot, VisionPoseRequest? request)
    {
        if (request is not { } r || !shot.Armed || shot.ShotToken == 0 || shot.StrokeAnchorTimestamp != 0)
        { _pending = null; return; }
        if (_pending is not null || Stopwatch.GetElapsedTime(_last, ticks).TotalMilliseconds < 40 ||
            Stopwatch.GetElapsedTime(ticks, r.UntilTicks).TotalMilliseconds < 25) return;
        _last = ticks;
        _until = r.UntilTicks;
        _offered++;
        long start = Stopwatch.GetTimestamp();
        using var frame = new CapturedVisionFrame(pixels, width, height, ticks, 0, 1, static () => { });
        var (w, h) = VisionPoseWorker.Prepare(frame, r.Region, _input);
        var people = VisionPoseWorker.Analyze(model, _input, w, h, r.Region, default);
        long duration = Stopwatch.GetTimestamp() - start;
        if (duration > Stopwatch.Frequency * .105) return;
        _pending = new(shot.SessionGeneration, shot.ShotToken, ticks, people,
            duration * 1000d / Stopwatch.Frequency, model.ExecutionProvider);
        _ready = ticks + duration;
    }
}
