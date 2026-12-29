using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class MeterShellChecks
{
    private const int W = 2560, H = 1440;
    private static long At(int ms) => Stopwatch.Frequency * ms / 1000;

    internal static void Run()
    {
        foreach (int side in new[] { -1, 1 })
        {
            var detector = new NbaMeterDetector(new());
            // One graphic, independent screen position. Shift the cap/locator
            // without changing the physical bottom or the fill.
            var first = Read(detector, side, 110, 50, 171, 12, 0, 100);
            var gray = Read(detector, side, 110, 50, 171, 0, 4, 116);
            var small = Read(detector, side, 110, 50, 171, 3, -4, 133);
            var moved = Read(detector, side, 258, 29, 171, 17, 3, 150);
            foreach (var reading in new[] { first, gray, small, moved })
                if (Math.Abs(reading.Span - 171) > 1e-6 || reading.Width != 21 ||
                    Math.Abs(reading.Progress - .378) > .015 || Math.Sign(reading.Curvature) != -side ||
                    Math.Abs(reading.Curvature - first.Curvature) > 1e-6)
                    throw new Exception($"The fixed shell changed with the cap or camera: {reading}");
            if (first.ParkedLine.HasValue || !gray.ParkedLine.HasValue)
                throw new Exception("The transverse line needs two matching observations.");
            var movingLine = Read(detector, side, 258, 29, 171, 0, 3, 167, .18);
            if (movingLine.ParkedLine.HasValue || Math.Abs(movingLine.Progress - moved.Progress) > .01)
                throw new Exception("A moving marker influenced fill.");
            detector.Reset();
            if (Read(detector, side, 110, 50, 171, 0, 0, 184).ParkedLine.HasValue)
                throw new Exception("Marker identity leaked across attempts.");
            var wood = Fit(detector, side, 110, 50, 171, 12, 0, 200, .12, floorHalfWidth: .12);
            if (wood is not { } floor || Math.Abs(floor.Foot - 221) > 2 ||
                Math.Abs(floor.Progress - first.Progress) > .01)
                throw new Exception($"Lost the meter against bright flooring: {wood}");
            if (Fit(detector, side, 110, 50, 171, 12, 0, 217, .12, floorHalfWidth: .028) != null)
                throw new Exception("A bright stripe under only the core was accepted as a lower rim.");
            if (Fit(detector, side, 110, 50, 171, 12, 0, 230, .12, .12, paleFloor: true) is not { } pale ||
                Math.Abs(pale.Foot - 221) > 2 || Math.Abs(pale.Progress - first.Progress) > .01)
                throw new Exception("The fixed meter lost the foot over a pale court line.");
            // A thin painted line can run on from one rail exactly where the
            // meter ends. That rail then meets a dark color, not bright wood.
            foreach (int rail in new[] { -1, 1 })
                if (Fit(detector, side, 110, 50, 171, 12, 0, 231, .12, .12, lineRail: rail) is not { } painted ||
                    Math.Abs(painted.Foot - 221) > 2 || Math.Abs(painted.Progress - first.Progress) > .01)
                    throw new Exception($"A painted line under rail {rail} hid the lower rim on side {side}.");
            // A boosted green window covers the rails over half the meter.
            // The rim beside it and the gray rails below still fix the shell.
            foreach (double fill in new[] { .622, .45, .30 })
                if (Fit(detector, side, 110, 50, 171, 105, 0, 232, .18, 0, fill, boosted: true) is not { } boosted ||
                    Math.Abs(boosted.Foot - 221) > 2 || Math.Abs(boosted.Progress - (1 - fill)) > .012)
                    throw new Exception($"A long green window hid the shell at gap {fill} on side {side}.");
            // A bright shoulder above one isolated row at the foot hid a continuous rising strip.
            var shoulder = Fit(detector, side, 110, 50, 171, 12, 0, 233, .12, 0, shoulderLuma: 160);
            if (shoulder is not { } recovered || Math.Abs(recovered.Progress - first.Progress) > .01)
                throw new Exception($"A bright rail near the foot hid the connected strip on side {side}.");
            if (Fit(detector, side, 110, 50, 171, 12, 0, 235, .12, 0, shoulderLuma: 170) is not null)
                throw new Exception("An obscured lower rim was treated as a verified foot.");
            foreach (double cap in new[] { 0d, 10d })
            {
                Fit(detector, side, 110, 50, 171, cap, 2, 240, .12, 0, .622);
                Fit(detector, side, 126, 57, 171, cap, -2, 257, .18, 0, .075);
            }
            // The parked tick straddled the old 31-row tip scan at 1440p.
            // A connected fill remains visible on both sides throughout the rise.
            foreach (double tick in new[] { .18, .24 })
            foreach (double gap in new[] { 17d, 10d, 5d, 1d, 7d, 13d, 20d })
            {
                Fit(detector, side, 150, 60, 171, 0, 0, 280, tick, 0, gap / 171, tintedTip: true);
                if (detector.FillEdge is not { Masked: false, GapPx: { } observed } || Math.Abs(observed - gap) > 2)
                    throw new Exception($"Parked marker {tick} hid the connected strip at {gap} px: {detector.FillEdge}.");
            }
            foreach (int height in new[] { 720, 1080, 1440, 2160 })
            {
                double scale = height / 1440d;
                var scaled = Read(detector, side, 260, 50, 171 * scale, 9 * scale, 0, 300);
                if (Math.Abs(scaled.Span - 171 * scale) > 1e-6 || scaled.Width != 21 * scale ||
                    Math.Abs(scaled.Progress - .378) > .025)
                    throw new Exception($"The full capture resolution did not fix the meter scale at {height}p: {scaled}");
            }
        }
        DuplicateFits();
        GrayStripClutter();
        OpeningColor();
        TipRatio();
        Curves();
        Console.WriteLine("SUCCESS Physical rim, fixed scale, fill, camera movement, marker motion and shared forecast measurements.");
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
                { MeasuredFill = true, FillTopFromCap = h * .96 - NbaMeterGeometry.SpanFromRibbon(h) * progress };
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
        Fit(detector, side, cx, top, h, green, shift, ms, tick, 0) ?? throw new Exception($"Missing shell at {ms}, span {h}, side {side}.");

    private static NbaMeterDetector.Shell? Fit(NbaMeterDetector detector, int side, double cx, double top,
        double h, double green, double shift, int ms, double tick, double floorHalfWidth, double? verifyGap = null,
        bool paleFloor = false, bool tintedTip = false, byte? shoulderLuma = null, int lineRail = 0,
        bool boosted = false)
    {
        double scale = h / 171;
        int w = (int)Math.Round(W * scale), height = (int)Math.Round(H * scale);
        var pixels = new byte[w * height * 4];
        // Paint the HUD independently, using radial distance to the middle
        // of the rail and tilted end faces. The background can hide a rim.
        double radius = 122 * scale, mid = 79 * scale;
        double centerX = cx - side * Math.Sqrt(radius * radius - mid * mid);
        for (int y = 0; y < top + 1.2 * h; y++)
        for (int x = Math.Max(0, (int)(cx - .5 * h)); x <= cx + .5 * h; x++)
        {
            double dx = (x - centerX) * side, dy = y - top - mid;
            if (dx <= 0) continue;
            double length = double.Hypot(dx, dy);
            double t = (dy * radius / length + mid) / h;
            double off = Math.Abs(length - radius) / h;
            int i = (y * w + x) * 4;
            byte shade = 72;
            if (t is >= 0 and <= 1 && off <= .062)
            {
                shade = off >= .054 || t < .009 ? (byte)141 : (byte)105;
                if (t >= (verifyGap ?? .622) && off < .026) shade = 183;
                if (shoulderLuma is { } shoulder && t is > .968 and < .995 && length > radius && off is > .032 and < .055)
                    shade = shoulder;
                if (Math.Abs(t - tick) < .012) shade = 186;
            }
            pixels[i] = pixels[i + 1] = pixels[i + 2] = shade;
            if (tintedTip && shade == 183 && t * h < 7)
            {
                pixels[i] = pixels[i + 2] = 156;
                pixels[i + 1] = 197;
            }
            if (t > 1 && off < floorHalfWidth)
            {
                pixels[i] = paleFloor ? (byte)150 : (byte)116;
                pixels[i + 1] = paleFloor ? (byte)160 : (byte)184;
                pixels[i + 2] = paleFloor ? (byte)170 : (byte)216;
            }
            if (t > 1 && lineRail != 0 && Math.Abs((length - radius) / h - lineRail * .0455) < .013)
            {
                pixels[i] = 55; pixels[i + 1] = 40; pixels[i + 2] = 170;
            }
            if (off < (boosted ? .052 : .057) && t > 0 && t * h < green && !(boosted && shade is 183 or 186))
            {
                // The boosted window's color as recorded, a little darker than the rim.
                pixels[i] = boosted ? (byte)25 : (byte)52; pixels[i + 1] = boosted ? (byte)190 : (byte)216; pixels[i + 2] = boosted ? (byte)35 : (byte)32;
            }
        }
        var hint = new NbaMeterDetector.Measurement(default, .25, .99, h * 1.02, cx, top + h * .02 + shift,
            side * .19 * h, -side * .07 * h, .10 * h) { MeasuredFill = true, InferredCap = green == 0 };
        var shell = detector.ReadShell(pixels, w, height, w * 4, hint, At(ms));
        if (verifyGap is { } fraction)
        {
            double x = cx, y = top + shift;
            var gap = detector.ReadEndpoint(pixels, w, height, w * 4, ref x, ref y, side, 17.5 * scale,
                174.8 * scale, green == 0, out var extent);
            if (shell is null || gap is not { } measured || extent is not { } filled ||
                Math.Abs(measured - h * fraction) > 2 || Math.Abs(measured + filled - h) > 1e-6 ||
                Math.Abs(y - top) > 2)
                throw new Exception($"Fixed rim and endpoint diverged for side {side}, cap {green}, gap {fraction * h}: rim {y}, gap {gap}, fill {extent}.");
        }
        return shell;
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
            // A misleading color centroid cannot move the fixed patch. A
            // provisional flat strip can still report genuine visible color.
            var displaced = meter with { VisibleCap = (150 + side * 12, 76) };
            var beforeFit = meter with { Geometry = null, VisibleCap = (150, 60), Height = span * .92 / .90 };
            if (detector.OpeningGreen(pixels, W, H, W * 4, displaced) != ratio ||
                detector.OpeningGreen(new MeterPixels(frame, W, H), W, H, W * 4, beforeFit) is not (>= .13 and <= .20) ||
                detector.OpeningGreen(pixels, W, H, W * 4, beforeFit with { VisibleCap = null }) is not null)
                throw new Exception("The projected rim displaced a visible tip or a missing patch became zero green.");
        }
    }

    private static void OpeningColor()
    {
        var timing = new NbaShotTiming();
        var context = new VisionSignalContext(default(ControllerState), 1, 5, 1, 1, true);
        var shot = timing.Begin(context, "key", false);
        shot = timing.ObserveGreen(shot, double.NaN);
        shot = timing.ObserveGreen(shot, .01);
        shot = timing.ObserveGreen(shot, .4);
        if (shot.Ratios.Length != 2 || shot.GreenRatio.HasValue ||
            shot.GreenEvidence != NbaShotTiming.GreenEvidence.Unknown)
            throw new Exception("Opening classified without three usable readings.");
        shot = timing.ObserveGreen(shot, 0);
        if (!shot.MinimalGreen || shot.GreenRatio != .01 ||
            timing.ObserveGreen(shot, .8) != shot)
            throw new Exception("The green measurement changed after the third reading.");
        var next = timing.Begin(context with { ShotToken = 2 }, "key", false);
        foreach (double color in new[] { .1, 0, .2, 0, 0 }) next = timing.ObserveGreen(next, color);
        if (next.MinimalGreen || !next.VisibleGreen || next.GreenRatio != .1 ||
            timing.Find(5, 1) != shot || timing.Find(6, 1) != null)
            throw new Exception("A prior shot, late contest or stale generation changed the meter group.");

        int token = 2;
        NbaShotTiming.Attempt Match(bool moving, int width, int height, params double[] ratios)
        {
            var opening = timing.Begin(context with { ShotToken = ++token }, "key", moving, scoreboard: true);
            foreach (double sample in ratios)
                opening = timing.ObserveGreen(opening, sample, .2, width, height);
            return opening;
        }
        // Theater opening with a one-pixel variation either side of its median.
        foreach (int matches in new[] { 15, 16, 17 })
        {
            var borderline = Match(false, W, H, 17d / 484, matches / 484d, 6d / 483);
            if (borderline.GreenEvidence != NbaShotTiming.GreenEvidence.Ambiguous ||
                borderline.GreenRatio != matches / 484d || borderline.MinimalGreen || borderline.VisibleGreen ||
                timing.ObserveGreen(borderline, 0) != borderline)
                throw new Exception("One uncertain color pixel changed the window label.");
        }
        var movingBorderline = Match(true, 1920, 1080, 8d / 272, 9d / 272, 3d / 272);
        if (movingBorderline.GreenEvidence != NbaShotTiming.GreenEvidence.Ambiguous ||
            movingBorderline.MinimalGreen || Match(true, W, H, 0, 0, 0).MinimalGreen ||
            !Match(false, W, H, 0, .01, .2).MinimalGreen)
            throw new Exception("Green detection lost its capture scale or movement classification.");
    }

    private static void Curves()
    {
        var timing = new NbaShotTiming();
        var standing = new NbaMeterSweepTiming(.75);
        standing.StartShot(timing, new(default(ControllerState), 1, 1, 1, 1, true), true);
        for (int i = 0; i < 16; i++)
        {
            standing.Observe(new NbaMeterDetector.Measurement(default, .04 + .05 * i, .95, 175, 50, 50)
            {
                MeasuredFill = true, InferredCap = i is > 3 and < 10,
                Geometry = new(50, 50, 221, 21, .85, 212 - 8 * i, 70)
            }, false, 20 * i, true);
        }
        timing.Confirm(new(1, 1, 1, 1, 2, 3, 54, .85, "key"));
        standing.Resolve(timing);
        if (standing.CompletedSweeps != 1)
            throw new Exception("Changing cap visibility interrupted the current sweep.");
        var directory = Directory.CreateTempSubdirectory("nba-shell-");
        var store = new NbaMeterTimingStore(directory.FullName, Guid.NewGuid(), "shell");
        try
        {
            var moving = new[] { NbaMeterSweep.FromLegacy([0, 20, 40, 70, 100, 120]) };
            var narrow = standing.Snapshot();
            store.Save(2560, 1440, narrow);
            var ordinary = store.Load(2560, 1440);
            if (ordinary.Length != 1 || !ordinary[0].Times.SequenceEqual(narrow[0].Times))
                throw new Exception("The current sweep did not round-trip.");
            var file = Directory.EnumerateFiles(directory.FullName, "*.json", SearchOption.AllDirectories).Single();
            File.WriteAllBytes(file, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 4, contextKey = "shell", width = 2560, height = 1440,
                references = moving, moving, deep = narrow, rails = new NbaMeterRails(175, 17)
            }, NbaMeterSettings.Json));
            ordinary = store.Load(2560, 1440, out var rails);
            if (ordinary.Length != 1 || !ordinary[0].Times.SequenceEqual(moving[0].Times) || rails?.HeightPx != 175)
                throw new Exception("Saved timing lost its shared curves or rails.");
        }
        finally { directory.Delete(true); }
    }
}
