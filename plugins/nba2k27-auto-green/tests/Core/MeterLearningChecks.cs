using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class MeterLearningChecks
{
    // The synthetic ribbon is 139 pixels long in a full 1152p capture.
    private const int Width = 2048, Height = 1152;
    private const double Target = .75;

    internal static void Run()
    {
        CheckWeakFrames();
        CheckGrayAcquisition();
        CheckGrayCourt();
        CheckWhiteLine();
        CheckDeepWindow();
        CheckSearchAndMotion();
        CheckBaselineTracking();
        CheckSampling();
        CheckOfflineColdStartAndBaselineSeed();
        CheckGroupSweepsPersist();
        string directory = Directory.CreateTempSubdirectory("nba-meter-learning-").FullName;
        try
        {
            var profile = Nba2K27ShotProfile.Create() with { Base = "Base", UpperRelease1 = "Upper 1", UpperRelease2 = "Upper 2",
                UsesShotMeter = true, MeterReleaseType = "Release", MeterTimingDirectory = directory };
            var settings = VisionSettings.Default with { CaptureSourceKey = "direct-test", MinimumConfidence = .65 };
            var config = new NbaMeterSettings { Enabled = true, GameBuild = "fixture", HoldMs = 0, TargetProgress = Target };
            var store = new NbaMeterTimingStore(directory, profile.Id, config.TuningContextKey(profile, settings));
            var pixels = new byte[Width * Height * 4];
            var detector = new NbaMeterDetector(config);
            using (var predictor = new NbaMeterPredictor(profile, config, settings))
            {
                for (int hold = 1; hold <= 2; hold++)
                {
                    Render(pixels, .18, twoMeters: true);
                    if (detector.Detect(pixels, Width, Height, Width * 4) is not null || !detector.Ambiguous)
                        throw new Exception("The two-meter BGRA frame did not exercise pre-acquisition ambiguity.");
                    var search = Observe(0);
                    if (search.InvalidateAttempt || search.Acquired) throw new Exception("Ambiguity before acquisition cancelled the shot.");
                    for (int ms = 16; ms <= 352; ms += 16)
                    {
                        Render(pixels, .18 + .002 * (ms - 16));
                        if (ms == 16)
                        {
                            detector.Reset();
                            if (detector.Detect(pixels, Width, Height, Width * 4) is not { MeasuredFill: true, Progress: > .15 and < .25 })
                                throw new Exception("The first single-meter BGRA frame did not yield a measured fill above 15%.");
                        }
                        var reading = Observe(ms);
                        if (ms == 16 && !reading.Acquired) throw new Exception("The predictor did not recover after the ambiguous frame.");
                    }
                    detector.Reset();

                    VisionSignalObservation Observe(int ms)
                    {
                        long start = hold * Stopwatch.Frequency;
                        long timestamp = start + ms * Stopwatch.Frequency / 1000;
                        return predictor.Observe(pixels, Width, Height, Width * 4, 100 * hold + ms / 16, 1, timestamp,
                            new(default(ControllerState), timestamp, 1, hold, start, true)
                            { HoldStartedTimestamp = start, HeldPaddles = PaddleButtons.LargeRight });
                    }
                }
            }
            var saved = store.Load(Width, Height, out var rails);
            if (rails is not { } restored || Math.Abs(restored.HeightPx - 139.84) > 1e-6 ||
                Math.Abs(restored.ThicknessPx - 14) > 1e-6)
                throw new Exception($"Verified rail dimensions did not survive reopening: {rails}.");
            var otherCamera = new NbaMeterTimingStore(directory, profile.Id,
                config.TuningContextKey(profile with { CameraView = "2K Low" }, settings));
            otherCamera.Load(Width, Height, out var otherRails);
            store.Load(Width / 2, Height / 2, out var scaledRails);
            if (otherRails.HasValue || scaledRails.HasValue) throw new Exception("Rail dimensions crossed camera or capture size.");
            var reopened = new NbaMeterDetector(config);
            reopened.RestoreRails(rails);
            Render(pixels, .35, capHalfWidth: 5);
            if (reopened.Detect(pixels, Width, Height, Width * 4) is not { MeasuredFill: true, Progress: > .30 and < .4 })
                throw new Exception("A small first cap overruled measured rails after reopening.");
            reopened.ResetSession();
            if (reopened.Rails.HasValue || reopened.RailsChanged) throw new Exception("Session reset retained the last rail scale.");
            otherCamera.Save(Width, Height, [], new NbaMeterRails(double.NaN, 17));
            otherCamera.Load(Width, Height, out otherRails);
            if (otherRails.HasValue) throw new Exception("Invalid rail geometry was persisted.");
            otherCamera.Save(Width, Height, [], rails);
            if (otherCamera.Load(Width, Height, out otherRails).Length != 0 || otherRails != rails)
                throw new Exception("Geometry-only persistence invented sweep evidence.");
            if (saved.Length != 2 || saved.Any(sweep => sweep.Levels[0] * Target <= .15 || sweep.Levels[^1] != 1))
                throw new Exception("Cold-cache learning lost the two late-acquired sweeps or fabricated a missing crossing.");

            var history = new NbaMeterSweepTiming(Target);
            history.Restore(saved);
            double? earliest = null;
            detector.ResetSession();
            for (int ms = 0; ms < 336; ms += 16)
            {
                Render(pixels, .18 + .002 * ms);
                var reading = detector.Detect(pixels, Width, Height, Width * 4);
                var estimate = history.Observe(reading, detector.Ambiguous, ms, trackingAcquired: ms > 0);
                if (estimate is { Uncertainty: <= 12, Tau: > 120 }) earliest ??= estimate.Tau;
            }
            if (!earliest.HasValue) throw new Exception("A matching shot could not use the saved partial sweeps.");

            int completedBeforeNegative = history.CompletedSweeps;
            history.BeginHold();
            for (int ms = 0; ms <= 400; ms += 16)
            {
                // The cache has no evidence below its first observed level. A near-cap start
                // has too little visible travel to become a third calibration reference.
                double progress = ms < 192 ? .151 + ms * .00008 : .70 + (ms - 192) * .0004;
                var sample = new NbaMeterDetector.Measurement(new(.25, .25, .05, .2), progress, .98, 140, 200, 90) { MeasuredFill = true };
                if (ms == 192) history.BeginHold();
                if (history.Observe(sample, false, ms, trackingAcquired: true) is not null)
                    throw new Exception("The add-on matched outside the overlap with a measured reference.");
            }
            if (history.CompletedSweeps != completedBeforeNegative) throw new Exception("A near-cap sighting was saved as a full sweep.");
            Console.WriteLine($"SUCCESS two ambiguous openings and first fills above 15% learned from BGRA with an empty cache; a matching shot forecast {earliest:F1} ms ahead after reopening.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    // Pose and match shot types keep their own meter speeds across sessions.
    private static void CheckGroupSweepsPersist()
    {
        // Cold-start persistence check: groups save/load cleanly and tolerate damaged entries.
        string directory = Directory.CreateTempSubdirectory("nba-group-sweeps-").FullName;
        try
        {
            var profile = Nba2K27ShotProfile.Create() with { Base = "Base", UpperRelease1 = "Upper 1", UpperRelease2 = "Upper 2",
                IsOnline = true, UsesShotMeter = true, MeterReleaseType = "Release", MeterTimingDirectory = directory };
            var settings = VisionSettings.Default with { CaptureSourceKey = "direct-test", MinimumConfidence = .65 };
            var config = new NbaMeterSettings { Enabled = true, GameBuild = "fixture", HoldMs = 0, TargetProgress = Target };
            var store = new NbaMeterTimingStore(directory, profile.Id, config.TuningContextKey(profile, settings));
            var pose = NbaMeterSweep.FromLegacy([0, 30, 60, 90, 120, 150]);
            const string lane = "match.minimalGreen";
            store.Save(Width, Height, [], groups: new() { ["postFade"] = [pose], [lane] = [pose] });
            var loaded = store.LoadGroups(Width, Height);
            if (loaded.GetValueOrDefault(lane) is not [var keptLane] || !keptLane.Times.SequenceEqual(pose.Times) ||
                loaded.GetValueOrDefault("postFade") is not [var keptFade] || !keptFade.Times.SequenceEqual(pose.Times))
                throw new Exception("Saved group sweeps did not survive reopening.");

            // Every pose and match group together must still fit in a readable cache.
            var full = Enumerable.Range(0, NbaMeterTimingStore.MaximumGroups).ToDictionary(i => $"match.minimalGreen.stationary.catch.contest.{i}",
                _ => Enumerable.Repeat(new NbaMeterSweep([.2012345678901234, .32, .46, .64, .8, 1],
                    [0, 81.12345678901234, 156.12345678901234, 237.12345678901234, 292.12345678901234, 367.12345678901234]), NbaMeterSweepTiming.Capacity).ToArray());
            store.Save(Width, Height, [pose], groups: full);
            if (store.LoadGroups(Width, Height).Count != full.Count || store.Load(Width, Height).Length != 1)
                throw new Exception("A full set of shot types made the timing cache unreadable.");

            // One damaged group cannot discard the others.
            string file = Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Single();
            var damaged = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            damaged["groups"] = new System.Text.Json.Nodes.JsonObject
            {
                ["empty"] = null, ["broken"] = System.Text.Json.Nodes.JsonNode.Parse("[{\"levels\":[1],\"times\":[0]}]"),
                [lane] = System.Text.Json.JsonSerializer.SerializeToNode(new[] { pose }, NbaMeterSettings.Json)
            };
            File.WriteAllText(file, damaged.ToJsonString());
            if (store.LoadGroups(Width, Height) is not { Count: 1 } valid || !valid.ContainsKey(lane) || store.Load(Width, Height).Length != 1)
                throw new Exception("A damaged group affected the other saved sweeps.");
            Console.WriteLine("SUCCESS group sweeps survive reopening, stay separate and tolerate a damaged group.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void CheckWhiteLine()
    {
        var pixels = new byte[Width * Height * 4];
        var detector = new NbaMeterDetector(new());
        foreach (int? marker in new int?[] { 21, 8, null })
        {
            Render(pixels, .52);
            if (marker is { } location)
            {
                for (int y = 132; y < 185; y++)
                for (int x = 225; x < 285; x++)
                {
                    double dx = x - 245, dy = y - 145;
                    if (Math.Abs(.824 * dx - .568 * dy) > 13 ||
                        Math.Abs(.568 * dx + .824 * dy - location) > 2) continue;
                    pixels.AsSpan((y * Width + x) * 4, 3).Fill(224);
                }
            }
            double cx = 245, cy = 145;
            var gap = detector.ReadEndpoint(pixels, Width, Height, Width * 4, ref cx, ref cy, 1, 17, 139, false, out _);
            if (gap is < 42 || (marker.HasValue
                ? detector.WhiteLineGapPx is not { } line || Math.Abs(line - marker.Value) > 4
                : detector.WhiteLineGapPx.HasValue))
                throw new Exception($"Line {marker} was measured as {detector.WhiteLineGapPx} with fill gap {gap}.");
        }
    }

    private static void CheckSampling()
    {
        // Padded 2 x 2 image, with deliberately different pixel values on each row.
        byte[] grid = [0,0,0,255, 40,40,40,255, 255,255,255,255, 80,80,80,255, 120,120,120,255, 255,255,255,255];
        if (NbaMeterDetector.BilinearLuma(grid, 2, 2, 12, .25, .5) != 50 ||
            NbaMeterDetector.BilinearLuma(grid, 2, 2, 12, 2, 2) != 120)
            throw new Exception("Subpixel sampling crossed a row boundary or ignored fractional coordinates.");
        var pixels = new byte[Width * Height * 4];
        Render(pixels, .42);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != pixels[i + 1]) continue;
            // A warm court, with the same tint attenuated on the gray and white surfaces.
            bool court = pixels[i] == 38;
            int gray = court ? 145 : pixels[i], tint = court ? 50 : 18;
            pixels[i] = (byte)(gray - tint); pixels[i + 1] = (byte)gray; pixels[i + 2] = (byte)(gray + tint);
        }
        var result = new NbaMeterDetector(new()).Detect(pixels, Width, Height, Width * 4);
        if (result is not { MeasuredFill: true, Progress: > .38 and < .46, FillTopFromCap: { } edge } || edge == Math.Round(edge))
            throw new Exception($"The tinted rail fixture did not yield a subpixel leading edge: {result}");
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i + 1] == 145) { pixels[i] = 127; pixels[i + 2] = 163; }
        if (new NbaMeterDetector(new()).Detect(pixels, Width, Height, Width * 4) is { MeasuredFill: true })
            throw new Exception("Uniform tint without background attenuation passed as a neutral rail.");

        Render(pixels, .38);
        for (int y = 130; y <= 160; y++)
        for (int x = 230; x <= 260; x++)
        {
            int at = 4 * (y * Width + x);
            if (pixels[at+1] != 210 || Math.Abs(x - 245) <= 1 && Math.Abs(y - 145) <= 1) continue;
            pixels[at] = 107; pixels[at+1] = 135; pixels[at+2] = 104;
        }
        var muted = new NbaMeterDetector(new());
        muted.RestoreRails(new(139, 17));
        if (muted.Detect(pixels, Width, Height, Width * 4) is not { MeasuredFill: true, Progress: > .33 and < .43 })
            throw new Exception("A strong cap seed lost its diluted perimeter.");
    }

    private static void CheckBaselineTracking()
    {
        const int stride = Width * 4;
        var pixels = new byte[stride * Height];
        var motion = new NbaMeterMotion();
        var bounds = new VisionCrop(.45, .32, .04, .16);
        var random = new Random(491);
        random.NextBytes(pixels);
        motion.Capture(pixels, Width, Height, stride, bounds);
        var shifted = new byte[pixels.Length];
        foreach (int delta in new[] { -24, 24 })
        {
            int offset = delta * 4 + 6 * stride;
            Array.Copy(pixels, 0, shifted, offset, pixels.Length - offset);
            if (motion.Pan(shifted, Width, Height, stride) is not { } pan || pan.X != delta || pan.Y != 6)
                throw new Exception("Camera translation did not follow the background.");
        }
        Array.Fill(shifted, (byte)107);
        if (motion.Pan(shifted, Width, Height, stride) != null)
            throw new Exception("A camera cut supplied an unverified shift.");
        motion.Reset();
        if (motion.Pan(pixels, Width, Height, stride) != null)
            throw new Exception("Camera motion leaked into a new shot.");

        foreach (int side in new[] { -1, 1 })
        foreach (var (scenario, travel) in new (string, int[])[]
        {
            ("stationary corner", [0, 0, 0, 0, 0]),
            ("baseline drive", [0, 24, 52, 82, 110]),
            ("baseline fade", [0, 16, 22, 8, -18])
        })
        {
            var detector = new NbaMeterDetector(new());
            int start = side < 0 ? 126 : Width - 126;
            for (int i = 0; i < travel.Length; i++)
            {
                int center = start - side * travel[i];
                Render(pixels, .17 + .05 * i, shift: center - 245, mirror: side > 0);
                var seen = detector.Detect(pixels, Width, Height, stride, Stopwatch.Frequency * (1000 + 17 * i) / 1000);
                if (seen is not { MeasuredFill: true } meter || Math.Abs(meter.TargetX - center) > 6 ||
                    Math.Abs(meter.Progress - (.17 + .05 * i)) > .05)
                    throw new Exception($"{scenario}, side {side}: tracking failed on frame {i}.");
            }

            // Cross to the opposite side of the player in one frame, outside the velocity crop.
            int target = start - side * 176;
            Render(pixels, .42, shift: target - 245, mirror: side < 0);
            if (detector.Detect(pixels, Width, Height, stride, Stopwatch.Frequency * 1085 / 1000)
                is not { MeasuredFill: true } moved || Math.Abs(moved.TargetX - target) > 6)
                throw new Exception($"{scenario}: a side switch lost the meter.");
            Array.Clear(pixels);
            if (detector.Detect(pixels, Width, Height, stride, Stopwatch.Frequency * 1102 / 1000) != null)
                throw new Exception("Missing pixels generated a meter reading.");
        }
        Console.WriteLine("SUCCESS stationary corners, baseline drives, fades, side switches and camera pans in both directions.");
    }

    private static void CheckSearchAndMotion()
    {
        var pixels = new byte[Width * Height * 4];
        var detector = new NbaMeterDetector(new());
        long time = Stopwatch.Frequency;
        NbaMeterDetector.Measurement? Read(int ms) =>
            detector.Detect(pixels, Width, Height, Width * 4, time + Stopwatch.Frequency * ms / 1000);

        // A single gold line is not a confirmed indicator. Two hits can only
        // narrow acquisition. Background clutter can still fool a location hint.
        for (int y = 428; y <= 430; y++)
        for (int x = 210; x < 280; x++)
        {
            int index = 4 * (y * Width + x);
            pixels[index] = 15; pixels[index + 1] = 145; pixels[index + 2] = 175;
        }
        detector.ObserveIndicator(pixels, Width, Height, Width * 4, time);
        if (detector.AcquisitionArea.HasValue) throw new Exception("One idle sample narrowed acquisition.");
        detector.ObserveIndicator(pixels, Width, Height, Width * 4, time + Stopwatch.Frequency / 20);
        if (detector.AcquisitionArea is not { Width: .20, Height: .28 } || Read(60) is not null)
            throw new Exception("The idle hint was lost or acquired a meter without rails.");
        detector.Reset();
        Render(pixels, .3, twoMeters: true);
        if (Read(80) is not null || !detector.Ambiguous) throw new Exception("A weak hint hid an uncertain match.");
        detector.Reset();
        detector.Prioritize(new(.075, .08, .10, .22));
        if (Read(85) is not { MeasuredFill: true, TargetX: > 240 and < 250 } || detector.Ambiguous)
            throw new Exception("A distant false match overruled the shooter's measured ribbon.");
        detector.Reset();
        detector.Prioritize(new(.07, .08, .24, .22));
        if (Read(90) is not null || !detector.Ambiguous)
            throw new Exception("A pose crop accepted an uncertain local match.");
        detector.Reset();
        detector.Prioritize(new(.075, .08, .10, .22));
        Render(pixels, .25, shift: 280);
        if (Read(100) is not null || Read(116) is not null || Read(132) is not { MeasuredFill: true })
            throw new Exception("A stale search hint prevented wider acquisition.");
        detector.ResetSession();
        if (detector.AcquisitionArea.HasValue) throw new Exception("Search hint survived a source change.");
        Render(pixels, .24);
        if (Read(150) is null) throw new Exception("Missing first moving frame.");
        Render(pixels, .31, shift: 12);
        if (Read(166) is null) throw new Exception("Missing second moving frame.");
        Render(pixels, .4, capVisible: false, shift: 42);
        if (Read(206) is not { MeasuredFill: true, TargetX: > 283 and < 291 } || !detector.HasRailIdentity)
            throw new Exception("A 40 ms interval lost the capless meter moving 30 pixels.");
        detector.ResetSession();
        Render(pixels, .78);
        Read(250);
        Render(pixels, .86);
        Read(266);
        Render(pixels, .94, capVisible: false, shift: 2);
        if (Read(316) is not { MeasuredFill: true, Progress: > .9 } || !detector.HasRailIdentity)
            throw new Exception("A long interval discarded fine tracking around a stationary cap.");
    }

    private static void CheckWeakFrames()
    {
        var pixels = new byte[Width * Height * 4];
        var detector = new NbaMeterDetector(new());
        NbaMeterDetector.Measurement? Read() => detector.Detect(pixels, Width, Height, Width * 4);

        Render(pixels, .25);
        if (Read() is not { MeasuredFill: true }) throw new Exception("The reference meter was missing.");
        Render(pixels, .34, capVisible: false, shift: 2);
        if (Read() is not { MeasuredFill: true, Progress: > .29 and < .39 } || !detector.HasRailIdentity)
            throw new Exception("Lost the moving fill edge when the colored cap faded.");
        Render(pixels, 0, capVisible: false, shift: 2);
        if (Read() is not null || !detector.HasRailIdentity)
            throw new Exception("Unlit rails acquired an invented fill measurement or lost their identity.");
        Array.Fill(pixels, (byte)107);
        if (Read() is not null || detector.HasRailIdentity)
            throw new Exception("A flat patch of rail color retained the meter.");
        detector.Reset();
        Render(pixels, .4, capVisible: false);
        if (Read() is not null || detector.HasRailIdentity)
            throw new Exception("A new shot inherited the old cap.");

        // The fourth capless frame switches from the local ribbon to gray
        // geometry. It already has three independent measurements of the rise.
        detector.ResetSession();
        for (int i = 0; i < 7; i++)
        {
            Render(pixels, .25 + i * .04, capVisible: i == 0, shift: i);
            var observed = detector.Detect(pixels, Width, Height, Width * 4, Stopwatch.Frequency * (1000 + i * 17) / 1000);
            if (observed is not { MeasuredFill: true } || i >= 4 && !observed.Value.InferredCap)
                throw new Exception($"A continuous rising meter dropped during the color-to-gray handoff on frame {i}.");
        }

        detector.ResetSession();
        Render(pixels, 0);
        detector.Detect(pixels, Width, Height, Width * 4, Stopwatch.Frequency);
        for (int i = 0; i < 2; i++)
        {
            Render(pixels, .14 + .08 * i, capVisible: false, shift: 420);
            var observed = detector.Detect(pixels, Width, Height, Width * 4, Stopwatch.Frequency * (1500 + i * 17) / 1000);
            if (i == 0 ? observed.HasValue : observed is not { MeasuredFill: true, InferredCap: true })
                throw new Exception("An empty outline locked the search away from a new gray meter or skipped confirmation.");
        }
    }

    private static void CheckGrayAcquisition()
    {
        var pixels = new byte[Width * Height * 4];
        foreach (bool mirror in new[] { false, true })
        {
            var detector = new NbaMeterDetector(new());
            NbaMeterDetector.Measurement? Read(double progress, int shift = 0, bool two = false)
            {
                Render(pixels, progress, two, capVisible: false, shift: shift, mirror: mirror);
                return detector.Detect(pixels, Width, Height, Width * 4);
            }
            for (int i = 0; i < 3; i++)
                if (Read(.16) is not null) throw new Exception("A stationary gray shape acquired a shot.");
            var found = Read(.23, 5);
            if (found is not { MeasuredFill: true, Progress: > .17 and < .29 } || !detector.HasRailIdentity)
                throw new Exception($"Moving gray meter failed to acquire from its own rails and advancing fill (mirror={mirror}): {found}.");
            if (Read(.35, 16) is not { MeasuredFill: true, Progress: > .28 and < .42 })
                throw new Exception("The gray meter lost its advancing fill as it moved.");
            detector.Reset();
            Read(.15, two: true);
            if (Read(.25, two: true) is not null || !detector.Ambiguous)
                throw new Exception("Ambiguous gray pixels passed the rising fill check.");
            detector.Reset();
            if (Read(.9) is not null || Read(.94) is not null || Read(.39) is not null || Read(.45) is not null)
                throw new Exception("A previous shot's nearly full gray meter acquired a new shot.");
            Array.Fill(pixels, (byte)107);
            detector.Detect(pixels, Width, Height, Width * 4);
            if (Read(.16) is not null || Read(.25) is not { MeasuredFill: true })
                throw new Exception("A new gray meter could not acquire after the previous one cleared.");
        }

        var colored = new NbaMeterDetector(new());
        Render(pixels, .28);
        var before = colored.Detect(pixels, Width, Height, Width * 4);
        Render(pixels, .36, capHalfWidth: 6.5);
        var after = colored.Detect(pixels, Width, Height, Width * 4);
        if (before is not { MeasuredFill: true } || after is not { MeasuredFill: true, Progress: > .31 and < .41 } ||
            Math.Abs(before.Value.Height - after.Value.Height) > 6)
            throw new Exception("A shorter colored tip erased the new fill or changed the verified ribbon length.");
    }

    private static void CheckGrayCourt()
    {
        var pixels = new byte[Width * Height * 4];
        foreach (bool mirror in new[] { false, true })
        {
            var detector = new NbaMeterDetector(new());
            detector.RestoreRails(new(139, 17));
            NbaMeterDetector.Measurement? Read(int ms, double progress, bool rim = true, bool duplicate = false, int shift = 0)
            {
                Render(pixels, progress, duplicate, capVisible: false, shift: shift, mirror: mirror, grayCourt: true, rim: rim);
                return detector.Detect(pixels, Width, Height, Width * 4, ms * Stopwatch.Frequency / 1000);
            }
            if (Read(400, .13) is not null || Read(432, .13) is not null)
                throw new Exception("A static rim acquired a meter without rising fill.");
            if (Read(464, .21) is not { InferredCap: true, MeasuredFill: true, Progress: > .16 and < .27 } ||
                detector.ConfirmedGrayOpening is not { } opening || opening.Ticks != 432 * Stopwatch.Frequency / 1000)
                throw new Exception("A gray-on-gray meter lost its confirmed first reading.");
            if (Read(496, .30) is not { Progress: > .25 and < .36 } || detector.ConfirmedGrayOpening.HasValue)
                throw new Exception("A tracked meter reused its opening or lost the rising edge.");
            if (Read(513, .37, shift: 120) is not { ConfirmedRelocation: true, Progress: > .34 and < .40 })
                throw new Exception("A single rising meter lost a frame when the camera moved.");
            if (Read(530, .37) is not null)
                throw new Exception("A stationary fill in a new location replaced a tracked rise.");
            detector.Reset();
            Read(540, .13);
            Read(557, .21);
            if (Read(574, .30, shift: 120, duplicate: true) is not null || !detector.Ambiguous)
                throw new Exception("An ambiguous camera move took over a tracked shot.");
            detector.Reset();
            if (Read(600, .14, false) is not null || Read(632, .23, false) is not null)
                throw new Exception("An unsupported white strip passed the gray court outline check.");
            detector.Reset();
            Read(700, .14, duplicate: true);
            if (Read(732, .23, duplicate: true) is not null || !detector.Ambiguous)
                throw new Exception("Low-contrast clutter gave a false match.");
        }
    }

    private static void CheckOfflineColdStartAndBaselineSeed()
    {
        string directory = Directory.CreateTempSubdirectory("nba-meter-offline-").FullName;
        try
        {
            var config = new NbaMeterSettings { Enabled = true, Activation = "tap", Trigger = "largeRight",
                StrokeDurationMs = 48, AnchorFraction = .85, GameBuild = "fixture", HoldMs = 0, TargetProgress = Target };
            var settings = VisionSettings.Default with { CaptureSourceKey = "direct-test", MinimumConfidence = .65,
                EstimatedVideoDelayMs = 60, EstimatedInputDelayMs = 15, MaximumUncertaintyMs = 12,
                PluginAssistance = config.Export() };
            var offline = Nba2K27ShotProfile.Create() with { Name = "Offline test", UsesShotMeter = true, MeterTimingDirectory = directory };
            var online = offline with { Id = Guid.NewGuid(), Name = "Online", IsOnline = true };
            var target = new NbaMeterTimingStore(directory, offline.Id, config.TuningContextKey(offline, settings),
                config.ShotMeterGraphic, config.ShotMeterSize, config.ShotMeterPlacement, offline.CameraView);
            var pixels = new byte[Width * Height * 4];

            // At TargetProgress = 1.0, live power-law forecasting qualifies on shot 1 with zero saved sweeps.
            ExpectForecast(config with { TargetProgress = 1 }, 1);
            ExpectForecast(config with { TargetProgress = 1, Activation = "hold" }, 1);
            // With power-law forecasting, TargetProgress = 0.75 also qualifies on shot 1 without saved sweeps.
            ExpectForecast(config, 1);
            ExpectForecast(config with { Activation = "hold" }, 1);

            // A 100% target can match the entire observed prefix of a 75% shot while
            // projecting an extra 60 ms at the end. Never let that curve drive shot 1.
            NbaMeterSweep[] wrongTail = [NbaMeterSweep.FromLegacy([0, 36, 78, 132, 180, 300]),
                NbaMeterSweep.FromLegacy([0, 36, 78, 132, 180, 300])];
            var legacy = online with { LegacySetup = new(true, online.HeightInches) };
            Write(online, config with { TargetProgress = 1 }, wrongTail);
            Write(online, config with { GameBuild = "different build" }, wrongTail);
            Write(online with { CameraView = "2K Low" }, config, wrongTail);
            Write(legacy, config with { ShotMeterGraphic = "Arrow 2" }, wrongTail, tagged: false);
            Write(offline with { IsOnline = true }, config, wrongTail);
            Write(online, config, wrongTail, source: settings with { CaptureSourceKey = "other" });
            // Sibling profiles can be malformed or edited. Only the key in the
            // measurement file and its filename can identify the original setup.
            File.WriteAllText(Path.Combine(directory, $"{online.Id:N}.json"), """{"profile":null}""");
            var corrupt = online with { Id = Guid.NewGuid() };
            File.WriteAllText(CachePath(corrupt), "{");
            var renamed = online with { Id = Guid.NewGuid() };
            File.Copy(CachePath(online, config with { TargetProgress = 1 }), CachePath(renamed));
            Write(online with { Id = Guid.NewGuid() }, config, [wrongTail[0]]);
            Write(online with { Id = Guid.NewGuid() }, config, [wrongTail[1]]);
            if (target.LoadBaseline(Width, Height, offline, config, settings).Length != 0)
                throw new Exception("The meter borrowed an incompatible, malformed or incomplete reference.");
            ExpectForecast(config, 1);

            // A compatible key alone cannot guarantee a matching jumper. An
            // unsuitable seed must be replaced after two clean, un-stroked rises.
            Write(online, config, [NbaMeterSweep.FromLegacy([0, 12, 24, 36, 48, 60]),
                NbaMeterSweep.FromLegacy([0, 14, 28, 42, 56, 70])]);
            if (target.LoadBaseline(Width, Height, offline, config, settings).Length != 2)
                throw new Exception("The incompatible-pace test did not exercise borrowed references.");
            ExpectForecast(config, 1);

            // Both a current online sibling and a pre-mode cache can seed a new
            // offline profile on its very first attempt, even with an unreadable profile.
            NbaMeterSweep[] matching = [NbaMeterSweep.FromLegacy([0, 36, 78, 132, 180, 240]),
                NbaMeterSweep.FromLegacy([0, 38, 80, 135, 184, 244])];
            // A pre-mode profile may already have measured the same rise. Do not
            // make the first two CrewHQ attempts rebuild that baseline.
            File.Delete(CachePath(online)); // Remove the incompatible pace fixture above.
            var crew = config with { GameMode = "crew-hq" };
            var crewStore = new NbaMeterTimingStore(directory, online.Id, crew.TuningContextKey(online, settings));
            Write(online, config with { GameMode = "theater" }, matching);
            if (crewStore.LoadBaseline(Width, Height, online, crew, settings).Length != 2)
                throw new Exception("Same-profile mode switch did not seed provisional fill curves.");
            if (crewStore.Load(Width, Height).Length != 0)
                throw new Exception("Cross-mode baseline was promoted without feedback.");
            File.Delete(CachePath(online, config with { GameMode = "theater" }));
            Write(online, config, matching);
            ExpectForecast(crew, 1, online);
            if (crewStore.Load(Width, Height).Length != 0)
                throw new Exception("Pre-mode timing was promoted without feedback.");
            var theater = config with { GameMode = "theater" };
            var other = new NbaMeterTimingStore(directory, online.Id, theater.TuningContextKey(online, settings));
            if (other.LoadBaseline(Width, Height, online, theater, settings).Length != 2 || other.Load(Width, Height).Length != 0)
                throw new Exception("Pre-mode curve did not seed Theater provisionally without promoting timing.");
            ExpectForecast(config, 1);
            File.Delete(CachePath(online));
            Write(legacy, config, matching, tagged: false);
            ExpectForecast(config, 1);
            Console.WriteLine("SUCCESS Configured tap and hold learn after two rises. Only compatible sibling curves seed shot one.");

            string CachePath(Nba2K27ShotProfile p, NbaMeterSettings? cfg = null) => Path.Combine(directory, "MeterTiming",
                $"{p.Id:N}.{(cfg ?? config).TuningContextKey(p, settings)}.{Width}x{Height}.json");

            void Write(Nba2K27ShotProfile p, NbaMeterSettings cfg, NbaMeterSweep[] sweeps, bool tagged = true,
                VisionSettings? source = null)
            {
                string key = cfg.TuningContextKey(p, source ?? settings);
                var store = tagged ? new NbaMeterTimingStore(directory, p.Id, key, cfg.ShotMeterGraphic, cfg.ShotMeterSize,
                    cfg.ShotMeterPlacement, p.CameraView) : new NbaMeterTimingStore(directory, p.Id, key);
                store.Save(Width, Height, sweeps);
            }

            void ExpectForecast(NbaMeterSettings cfg, int expectedShot, Nba2K27ShotProfile? selected = null)
            {
                bool hold = cfg.Activation == "hold";
                var configured = settings with { PluginAssistance = cfg.Export() };
                int first = 0;
                using (var predictor = new NbaMeterPredictor(selected ?? offline, cfg, configured))
                {
                    for (int shot = 1; shot <= 3 && first == 0; shot++)
                    {
                        long start = shot * Stopwatch.Frequency;
                        for (int ms = 16; ms <= 288; ms += 16)
                        {
                            Render(pixels, .12 + .0025 * (ms - 16));
                            long ts = start + ms * Stopwatch.Frequency / 1000;
                            var obs = predictor.Observe(pixels, Width, Height, Width * 4, 100 * shot + ms / 16, 1, ts,
                                new(default(ControllerState), ts, 1, shot, start, true)
                                {
                                    HoldStartedTimestamp = hold ? start : 0, TriggerSample = new(start, 0, 0, 0, 0),
                                    HeldPaddles = hold ? PaddleButtons.LargeRight : PaddleButtons.None
                                });
                            if (obs.TimeToTargetMs is >= 100)
                            {
                                first = shot;
                                break;
                            }
                            if (obs.InvalidateAttempt)
                            {
                                if (hold) throw new Exception("Hold test cancelled before the physical release.");
                                break;
                            }
                        }
                        if (first > 0) break;
                        long release = start + 304 * Stopwatch.Frequency / 1000;
                        predictor.Observe(pixels, Width, Height, Width * 4, 100 * shot + 19, 1, release,
                            new(default(ControllerState), release, 1, 0, 0, true));
                    }
                }
                if (first != expectedShot)
                    throw new Exception($"{cfg.Activation} expected first forecast on shot {expectedShot}, received {first}.");
                if (target.Load(Width, Height).Length != 0)
                    throw new Exception("Unconfirmed or borrowed curves were written to the receiving profile's cache.");
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    // Heat check lengthens the green window far beyond the normal thin cap.
    private static void CheckDeepWindow()
    {
        var config = new NbaMeterSettings { Enabled = true };
        var plain = new byte[Width * Height * 4];
        var pixels = new byte[plain.Length];
        long frame = Stopwatch.Frequency / 60;
        foreach (bool mirror in new[] { false, true })
        foreach (uint color in new[] { 0xff3cb630u, 0xff5af546u })
        foreach (double window in new[] { .16, .25, .35, .45 })
        {
            var normal = new NbaMeterDetector(config);
            var boosted = new NbaMeterDetector(config);
            var classified = new NbaMeterDetector(config);
            long ticks = Stopwatch.Frequency;
            for (double progress = .15; progress <= .96; progress += .04, ticks += frame)
            {
                Render(plain, progress, mirror: mirror, rim: true);
                Render(pixels, progress, mirror: mirror, rim: true, capVisible: false, window: window, windowColor: color);
                if (normal.Detect(plain, Width, Height, Width * 4, ticks) is not { MeasuredFill: true } expected)
                    throw new Exception($"The normal meter was not measured at {progress:F2}.");
                if (boosted.Detect(pixels, Width, Height, Width * 4, ticks) is not { MeasuredFill: true } found)
                    throw new Exception($"A {window:P0} green window hid the meter at {progress:F2} (mirror {mirror}, color {color:x}).");
                // Live frames reach the detector as a color mask with on-demand pixels.
                var gpu = new MeterPixels(new ClassifiedMeterFrame(pixels, Width, Height, config), Width, Height);
                if (classified.Detect(gpu, Width, Height, Width * 4, ticks) is not { MeasuredFill: true } live ||
                    Math.Abs(live.Progress - found.Progress) > .002)
                    throw new Exception($"A {window:P0} green window read differently from classified pixels at {progress:F2}.");
                if (Math.Abs(found.Progress - expected.Progress) > .02 || Math.Abs(found.TargetX - expected.TargetX) > 3 ||
                    Math.Abs(found.TargetY - expected.TargetY) > 3)
                    throw new Exception($"A {window:P0} green window moved the reading at {progress:F2}: {found.Progress:F3} instead of {expected.Progress:F3}.");
            }
        }
        // The same green shape without a gray ribbon below it is not a meter.
        Render(pixels, .3, capVisible: false, window: .35, ribbon: false);
        var empty = new NbaMeterDetector(config);
        for (int i = 1; i <= 3; i++)
            if (empty.Detect(pixels, Width, Height, Width * 4, i * frame) is not null)
                throw new Exception("A green shape without a ribbon was accepted as a meter.");
    }

    private static void Render(byte[] pixels, double progress, bool twoMeters = false, bool capVisible = true,
        int shift = 0, bool mirror = false, double capHalfWidth = 8, bool grayCourt = false, bool rim = false,
        double window = 0, bool ribbon = true, uint windowColor = 0xff3cb630)
    {
        // The rails and the moving inner fill are rasterized independently of the detector.
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()).Fill(grayCourt ? 0xff757575 : 0xff262626);
        DrawMeter(245 + shift);
        if (twoMeters) DrawMeter(536);

        void DrawMeter(int centerX)
        {
            const int centerY = 145;
            const double bar = 17, length = 139;
            // Progress spans the physical 136.8 px curve at 1152p. The
            // 139 px locator includes extra space beyond the artwork.
            double leading = .96 - progress * (171 * Height / 1440d) / length;
            for (int y = centerY - 12; y <= centerY + length + 4; y++)
            for (int x = centerX - 42; x <= centerX + 42; x++)
            {
                double dx = (x - centerX) * (mirror ? -1 : 1), dy = y - centerY, t = dy / length;
                for (int i = 0; i < 3; i++)
                {
                    double slope = .76 * (1 - 2 * t) - .07;
                    double horizontal = dx - length * (.76 * t * (1 - t) - .07 * t);
                    t += (horizontal * slope + dy - t * length) / (length * (1 + slope * slope));
                }
                double distance = Math.Sqrt(Math.Pow(dx - length * (.76 * t * (1 - t) - .07 * t), 2) + Math.Pow(dy - t * length, 2));
                int offset = 4 * (y * Width + x);
                if (rim && t is >= .04 and <= .98 && distance > .55 * bar && distance < .72 * bar)
                    pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = distance < .63 * bar ? (byte)139 : (byte)82;
                if (ribbon && t is >= .04 and <= .98 && distance <= .55 * bar)
                {
                    byte shade = t >= leading && t <= .96 && distance <= .24 * bar ? (byte)184 : (byte)107;
                    pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = shade;
                    pixels[offset + 3] = 255;
                }
                // A boosted window keeps its outer end and grows toward the foot.
                if (window > 0 && t >= -.02 && t <= window && distance <= .55 * bar &&
                    !(ribbon && t >= leading && distance <= .24 * bar))
                    BitConverter.TryWriteBytes(pixels.AsSpan(offset), windowColor);
                if (capVisible && Math.Abs(dx * .8 - dy * .6) <= capHalfWidth && Math.Abs(dx * .6 + dy * .8) <= 2)
                {
                    pixels[offset] = 95; pixels[offset + 1] = 210; pixels[offset + 2] = 80; pixels[offset + 3] = 255;
                }
            }
        }
    }
}
