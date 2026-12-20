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
            // Theater shot 1. The bright wood under the lower end keeps the
            // core above the dark-edge threshold while both rails end together.
            var wood = Fit(detector, side, 110, 50, 175, 12, 0, 200, .12, floorHalfWidth: .12);
            if (wood is not { } floor || Math.Abs(floor.Foot - 225) > 2 ||
                Math.Abs(floor.Progress - first.Progress) > .01)
                throw new Exception($"Lost the meter against bright flooring: {wood}");
            if (Fit(detector, side, 110, 50, 175, 12, 0, 217, .12, floorHalfWidth: .028) != null)
                throw new Exception("A bright stripe under only the core was accepted as a lower rim.");
        }
        DuplicateFits();
        GrayStripClutter();
        OpeningColor();
        TipRatio();
        Curves();
        Console.WriteLine("SUCCESS Physical rim, rail fit, fill, zoom, marker motion and isolated shot groups.");
    }

    private static void GrayStripClutter()
    {
        var strip = new NbaMeterDetector.Measurement(default, .49, 1, 175, 260.7, 615.5)
            { MeasuredFill = true, InferredCap = true };
        foreach (var outline in new[] {
            new NbaMeterDetector.Measurement(default, 0, .556, 181, 354, 704),
            new NbaMeterDetector.Measurement(default, 0, .600, 182, 342, 716) })
        {
            if (!NbaMeterDetector.UnrelatedOutline(outline, strip) ||
                NbaMeterDetector.UnrelatedOutline(outline with { MeasuredFill = true }, strip) ||
                NbaMeterDetector.UnrelatedOutline(outline with { Score = .65 }, strip) ||
                NbaMeterDetector.UnrelatedOutline(outline with { TargetX = 265, TargetY = 620 }, strip) ||
                NbaMeterDetector.UnrelatedOutline(outline, strip with { InferredCap = false }) ||
                NbaMeterDetector.UnrelatedOutline(outline, null))
                throw new Exception("Weak color clutter displaced the gray strip or hid a false match.");
        }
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
        double h, double green, double shift, int ms, double tick = .12) =>
        Fit(detector, side, cx, top, h, green, shift, ms, tick, 0) ?? throw new Exception($"Missing shell at {ms}.");

    private static NbaMeterDetector.Shell? Fit(NbaMeterDetector detector, int side, double cx, double top,
        double h, double green, double shift, int ms, double tick, double floorHalfWidth)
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
            if (t > 1 && off < floorHalfWidth)
            {
                pixels[i] = 116; pixels[i + 1] = 184; pixels[i + 2] = 216;
            }
            if (off < .057 && t > 0 && t * h < green)
            {
                pixels[i] = 52; pixels[i + 1] = 216; pixels[i + 2] = 32;
            }
        }
        var hint = new NbaMeterDetector.Measurement(default, .25, .99, h * 1.02, cx, top + h * .02 + shift,
            side * .19 * h, -side * .07 * h, .10 * h) { MeasuredFill = true, InferredCap = green == 0 };
        return detector.ReadShell(pixels, W, H, W * 4, hint, At(ms));
    }

    private static void TipRatio()
    {
        var config = new NbaMeterSettings();
        var detector = new NbaMeterDetector(config);
        foreach (int side in new[] { -1, 1 })
        foreach (double scale in new[] { .65, 1, 1.3 })
        {
            var pixels = new byte[W * H * 4];
            double span = 171 * scale;
            var meter = new NbaMeterDetector.Measurement(default, .2, .99, span, 150, 60, side * 32)
                { MeasuredFill = true, Geometry = new(150, 57, 57 + span, 21 * scale, .85, 100, 70) };
            if (detector.OpeningGreen(pixels, W, H, W * 4, meter) != 0 ||
                detector.OpeningGreen(pixels, W, H, W * 4, meter with { TargetX = 0 }) is not null)
                throw new Exception("A clipped or missing patch was read as a valid color measurement.");
            for (int y = 40; y < 80; y++)
            for (int x = 130; x < 170; x++)
            {
                if (double.Hypot(x - 150, y - 60) > 5 * scale) continue;
                int i = (y * W + x) * 4;
                pixels[i] = (byte)config.TargetBlue;
                pixels[i + 1] = (byte)config.TargetGreen;
                pixels[i + 2] = (byte)config.TargetRed;
            }
            var frame = new ClassifiedMeterFrame(pixels, W, H, config);
            var ratio = detector.OpeningGreen(pixels, W, H, W * 4, meter);
            if (ratio is not (>= .13 and <= .20) ||
                detector.OpeningGreen(new MeterPixels(frame, W, H), W, H, W * 4, meter) != ratio)
                throw new Exception($"Scale, orientation or the packed color mask changed the green ratio ({ratio}).");
        }
    }

    private static void OpeningColor()
    {
        var timing = new NbaShotTiming();
        var context = new VisionSignalContext(default(ControllerState), 1, 5, 1, 1, true);
        var shot = timing.Begin(context, "key", false);
        shot = timing.ObserveGreen(shot, "key", double.NaN);
        shot = timing.ObserveGreen(shot, "key", NbaShotTiming.GreenThreshold);
        shot = timing.ObserveGreen(shot, "key", .4);
        if (shot.Ratios.Length != 2 || shot.GreenRatio.HasValue || shot.Offset != 0)
            throw new Exception("Opening classified without three usable readings.");
        shot = timing.ObserveGreen(shot, "key", 0);
        if (!shot.MinimalGreen || shot.Offset != -2 || shot.GreenRatio != NbaShotTiming.GreenThreshold ||
            timing.ObserveGreen(shot, "key", .8) != shot)
            throw new Exception("The first shot missed the minimal-green seed or changed groups.");
        var next = timing.Begin(context with { ShotToken = 2 }, "key", false);
        foreach (double color in new[] { .1, 0, .2, 0, 0 }) next = timing.ObserveGreen(next, "key", color);
        if (next.MinimalGreen || next.GreenRatio != .1 || next.Offset != 0 ||
            timing.Find(5, 1) != shot || timing.Find(6, 1) != null)
            throw new Exception("A prior shot, late contest or stale generation changed the meter group.");
    }

    private static void Curves()
    {
        var timing = new NbaShotTiming();
        var standing = new NbaMeterSweepTiming(.75);
        var minimal = new NbaMeterSweepTiming(.75);
        standing.StartShot(timing, new(default(ControllerState), 1, 1, 1, 1, true), true);
        for (int i = 0; i < 16; i++)
        {
            if (i == 3) minimal.AdoptOpening(standing);
            (i < 3 ? standing : minimal).Observe(new NbaMeterDetector.Measurement(default, .04 + .05 * i, .95, 175, 50, 50)
            {
                MeasuredFill = true, InferredCap = i is > 3 and < 10,
                Geometry = new(50, 50, 221, 21, .85, 212 - 8 * i, 70)
            }, false, 20 * i, true);
        }
        timing.Confirm(new(1, 1, 1, 1, 2, 3, 54, .85, "key"));
        standing.Resolve(timing);
        minimal.Resolve(timing);
        if (standing.CompletedSweeps != 0 || minimal.CompletedSweeps != 1)
            throw new Exception("A change in cap visibility lost or misclassified the sweep.");
        var directory = Directory.CreateTempSubdirectory("nba-shell-");
        var store = new NbaMeterTimingStore(directory.FullName, Guid.NewGuid(), "shell");
        try
        {
            store.Save(2560, 1440, [], moving: [NbaMeterSweep.FromLegacy([0, 20, 40, 70, 100, 120])], minimalGreen: minimal.Snapshot());
            var ordinary = store.Load(2560, 1440, out _, out var moving, out var narrow);
            if (ordinary.Length != 0 || moving.Length != 1 || narrow.Length != 1 || moving[0].Times[^1] == narrow[0].Times[^1])
                throw new Exception("Per-group timing curves were mixed on disk.");
            var file = Directory.EnumerateFiles(directory.FullName, "*.json", SearchOption.AllDirectories).Single();
            File.WriteAllBytes(file, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 4, contextKey = "shell", width = 2560, height = 1440,
                references = moving, moving, deep = narrow, rails = new NbaMeterRails(175, 17)
            }, NbaMeterSettings.Json));
            ordinary = store.Load(2560, 1440, out var rails, out moving, out narrow);
            if (ordinary.Length != 1 || moving.Length != 1 || narrow.Length != 0 || rails?.HeightPx != 175)
                throw new Exception("Legacy timing lost usable curves or seeded minimal green with distance data.");
        }
        finally { directory.Delete(true); }
    }
}
