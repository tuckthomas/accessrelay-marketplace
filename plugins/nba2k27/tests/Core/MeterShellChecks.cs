using System.Diagnostics;
using EliteScriptStudio.Core;
using EliteScriptStudio.Packs.Nba2K27;

internal static class MeterShellChecks
{
    private const int W = 400, H = 320;
    private static long At(int ms) => Stopwatch.Frequency * ms / 1000;

    internal static void Run()
    {
        foreach (int side in new[] { -1, 1 })
        {
            var detector = new NbaMeterDetector(new());
            // Identical fill, changing centroid, vanishing cap, then a camera move.
            var first = Read(detector, side, 110, 50, 175, 12, 0, 100);
            var gray = Read(detector, side, 110, 50, 175, 0, 4, 116);
            var small = Read(detector, side, 110, 50, 175, 3, -4, 133);
            var zoom = Read(detector, side, 258, 29, 215, 17, 3, 150);
            if (Math.Abs(first.Progress - .4) > .015 || Math.Abs(gray.Progress - first.Progress) > .009 ||
                Math.Abs(small.Progress - first.Progress) > .009 || Math.Abs(zoom.Progress - first.Progress) > .012 ||
                zoom.Span / first.Span is < 1.19 or > 1.26 || Math.Sign(zoom.Curvature) != -side)
                throw new Exception($"Shell progress changed with the cap or camera: {first}, {gray}, {small}, {zoom}");
            if (first.ParkedLine.HasValue || !gray.ParkedLine.HasValue)
                throw new Exception("The transverse line needs two matching observations.");
            var moved = Read(detector, side, 258, 29, 215, 0, 3, 167, .18);
            if (moved.ParkedLine.HasValue || Math.Abs(moved.Progress - zoom.Progress) > .01)
                throw new Exception("A moving marker influenced fill.");
            detector.Reset();
            if (Read(detector, side, 110, 50, 175, 0, 0, 184).ParkedLine.HasValue)
                throw new Exception("Marker identity leaked across attempts.");
        }
        DuplicateFits();
        DeepRepeat();
        Curves();
        Console.WriteLine("SUCCESS Physical rim, rail fit, fill, zoom, marker motion and isolated shot groups.");
    }

    private static void DuplicateFits()
    {
        // Local and full-screen fits as a tiny green cap disappears.
        static NbaMeterDetector.Measurement Strip(double x, double y, double h, double width, double progress) =>
            new(default, progress, .98, h, x, y, -.19 * h, .07 * h, width)
                { MeasuredFill = true, FillTopFromCap = h * (.96 - .90 * progress) };
        var local = Strip(723, 681.9, 189.58, 22.71, .2086);
        var wide = Strip(720.5, 700.6, 172.92, 17.53, .242);
        if (!NbaMeterDetector.SameStrip(local, wide) || !NbaMeterDetector.SameStrip(wide, local) ||
            NbaMeterDetector.SameStrip(local, wide with { TargetX = 740 }) ||
            NbaMeterDetector.SameStrip(local, wide with { FillTopFromCap = 110 }) ||
            NbaMeterDetector.SameStrip(local, wide with { Bow = -wide.Bow }))
            throw new Exception("Overlapping searches confused a shared strip with distinct meters.");
    }

    private static NbaMeterDetector.Shell Read(NbaMeterDetector detector, int side, double cx, double top,
        double h, double green, double shift, int ms, double tick = .12)
    {
        var pixels = new byte[W * H * 4];
        // Project each pixel onto a quadratic channel. Its two end faces and
        // the transverse line are perpendicular to the local tangent.
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            double t = (y - top) / h;
            for (int pass = 0; pass < 4; pass++)
            {
                double k = side * (.69 - 1.52 * t);
                t += ((x - cx - side * h * t * (.69 - .76 * t)) * k + y - top - t * h) / (h * (1 + k * k));
            }
            double off = Math.Abs(x - cx - side * h * t * (.69 - .76 * t)) *
                Math.Sqrt(1 + Math.Pow(.69 - 1.52 * t, 2)) / h;
            int i = (y * W + x) * 4;
            byte shade = 72;
            if (t is >= 0 and <= 1 && off <= .062)
            {
                shade = off >= .054 || t < .009 ? (byte)141 : (byte)105;
                if (t >= .622 && off < .026) shade = 183;
                if (Math.Abs(t - tick) < .012) shade = 186;
            }
            pixels[i] = pixels[i + 1] = pixels[i + 2] = shade;
            if (off < .057 && t > 0 && t * h < green)
            {
                pixels[i] = 52; pixels[i + 1] = 216; pixels[i + 2] = 32;
            }
        }
        var hint = new NbaMeterDetector.Measurement(default, .25, .99, h * 1.02, cx, top + h * .02 + shift,
            side * .19 * h, -side * .07 * h, .10 * h) { MeasuredFill = true, InferredCap = green == 0 };
        return detector.ReadShell(pixels, W, H, W * 4, hint, At(ms)) ?? throw new Exception($"Missing shell at {ms}.");
    }

    private static void DeepRepeat()
    {
        var timing = new NbaShotTiming();
        var shell = new NbaMeterDetector.Shell(300, 500, 671, 21, .85, 622, 520);
        VisionSignalContext Press(int n, int ms) => new(default(ControllerState), At(ms), 5, n, At(ms), true)
            { TriggerSample = new(At(ms), 0, 0, 0, 0) };
        void Open(int n, int ms, double x, bool repeat)
        {
            var context = Press(n, ms);
            timing.Begin(context, "key", false);
            if (timing.LockOpening(context, "key", shell with { RimX = x }, out var offset) != repeat ||
                offset != (repeat ? -2 : 0) || timing.LockOpening(context, "key", shell, out _) ||
                timing.UsedDeep(5, n) != repeat) throw new Exception("Deep selection changed after acquisition.");
        }
        void Report(int n, int ms, bool deep)
        {
            var receipt = new VisionActionReceipt(n, 5, n, 1, 2, 3, 54, .85, "key") { TriggerSample = Press(n, ms).TriggerSample };
            timing.Classify(receipt, deep);
            timing.Applied(receipt, 0, null, -2);
        }
        Open(1, 1000, 300, false);
        Report(1, 1000, true);
        Open(2, 5000, 325, true);
        Report(2, 5000, true);
        Open(3, 8000, 430, false);
        Report(3, 8000, false);
        Open(4, 12000, 430, false);
        Report(4, 12000, true);
        Open(5, 30000, 430, false);
    }

    private static void Curves()
    {
        var timing = new NbaShotTiming();
        var standing = new NbaMeterSweepTiming(.75);
        var deep = new NbaMeterSweepTiming(.75);
        standing.StartShot(timing, new(default(ControllerState), 1, 1, 1, 1, true), true);
        for (int i = 0; i < 16; i++)
            standing.Observe(new NbaMeterDetector.Measurement(default, .04 + .05 * i, .95, 175, 50, 50)
            {
                MeasuredFill = true, InferredCap = i is > 3 and < 10,
                Geometry = new(50, 50, 221, 21, .85, 212 - 8 * i, 70)
            }, false, 20 * i, true);
        timing.Classify(new(1, 1, 1, 1, 2, 3, 54, .85, "key"), true);
        standing.Resolve(timing, deep);
        if (standing.CompletedSweeps != 0 || deep.CompletedSweeps != 1)
            throw new Exception("A change in cap visibility lost or misclassified the sweep.");
        var directory = Directory.CreateTempSubdirectory("nba-shell-");
        var store = new NbaMeterTimingStore(directory.FullName, Guid.NewGuid(), "shell");
        try
        {
            store.Save(2560, 1440, [], moving: [NbaMeterSweep.FromLegacy([0, 20, 40, 70, 100, 120])], deep: deep.Snapshot());
            var ordinary = store.Load(2560, 1440, out _, out var moving, out var distant);
            if (ordinary.Length != 0 || moving.Length != 1 || distant.Length != 1 || moving[0].Times[^1] == distant[0].Times[^1])
                throw new Exception("Per-group timing curves were mixed on disk.");
        }
        finally { directory.Delete(true); }
    }
}
