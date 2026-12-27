using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class PoseGatherChecks
{
    private static long At(int ms) => Stopwatch.Frequency * 20 + ms * Stopwatch.Frequency / 1000;
    private static VisionSignalContext Shot(int ms, params VisionPersonPose[] people) =>
        new(default(ControllerState), At(ms), 2, 3, At(0), true)
        {
            Pose = new(2, 3, At(ms), people, 15, "synthetic"), HoldStartedTimestamp = At(0),
            HeldPaddles = PaddleButtons.LargeRight
        };

    private static VisionPersonPose Person(double x, double step = 0, double lean = 0, double drop = 0)
    {
        var k = new VisionKeypoint[17];
        for (int i = 0; i < 5; i++) k[i] = new(x + lean + (i - 2) * .002, .411, .88);
        for (int i = 0; i < 2; i++)
        {
            double d = 2 * i - 1;
            k[5 + i] = new(x + lean + d * .02, .45, .98);
            k[7 + i] = new(x + lean + d * .025, .485, .93);
            k[9 + i] = new(x + lean + d * .024, .44 + drop, .89);
            k[11 + i] = new(x + d * .01, .58, .99);
            k[13 + i] = new(x + d * (.015 + drop / 5), .64, .95);
            k[15 + i] = new(x - step + d * (.02 + step * .5), .70, .93);
        }
        return new(new(x - .05, .40, .10, .30), .94, k);
    }

    internal static NbaGather Analyze(string kind)
    {
        var gather = new NbaPoseGather();
        for (int ms = 0; ms <= 250; ms += 50)
        {
            double u = ms / 250d;
            double x = .5 + .04 * u;
            var person = Person(x, kind is "drive" or "fade" ? .027 * u : 0, kind == "fade" ? .032 * u : 0,
                kind == "catch" ? .075 * u : 0);
            var context = kind == "contest" && ms >= 200 ? Shot(ms, person, Person(x + .07)) : Shot(ms, person);
            gather.Observe(context, At(ms + 20), 2560, 1440, (x, .763));
        }
        return gather.Lock(At(320), (.54, .763), false) ?? throw new Exception("Missed the shooter.");
    }

    internal static void Run()
    {
        var stationary = Analyze("pan");
        if (stationary is not { Motion: "stationary", Reliable: true, Samples.Length: 6, SpanMs: 250 } ||
            stationary.Variant(false, false) is not null || stationary.HipVelocity <= .5 ||
            Math.Abs(stationary.HipVelocity - stationary.FootVelocity) > .01 ||
            Analyze("drive").Motion != "pullUp" || Analyze("fade").Motion != "fadeaway" ||
            Analyze("catch").Phase != "catch" || !Analyze("contest").Contest)
            throw new Exception("Gather motion, catch, camera pan or contest evidence was lost.");
        foreach (double x in new[] { .06, .5, .94 })
        {
            var gather = new NbaPoseGather();
            var side = Person(x);
            foreach (int joint in new[] { 5, 6, 11, 12 })
                side.Keypoints[joint] = side.Keypoints[joint] with { X = x };
            gather.Observe(Shot(0, side), At(20), 2560, 1440, (x, .763));
            if (gather.Area(At(20), null) is not { } box || box.Width < .33 ||
                box.Left < 0 || box.Left + box.Width > 1 || x < box.Left || x > box.Left + box.Width)
                throw new Exception("Side-on corner search lost its subject or left the viewport.");
        }
        var p = Person(.5);
        var g = new NbaPoseGather();
        g.Reset();
        g.Observe(Shot(0, p, Person(.505)), At(20), 1920, 1080, (.5, .763));
        if (g.Area(At(20), null).HasValue) throw new Exception("Ambiguous players restricted the search.");
        g.Observe(Shot(20, p) with { ShotToken = 5 }, At(40), 1920, 1080, null);
        g.Observe(Shot(20, p) with { SessionGeneration = 4 }, At(40), 1920, 1080, null);
        g.Observe(Shot(20, p), At(160), 1920, 1080, null);
        g.Observe(Shot(200, p), At(170), 1920, 1080, null);
        if (g.Area(At(220), null).HasValue) throw new Exception("A stale or future pose escaped its shot.");
        p.Keypoints[9] = default;
        g.Observe(Shot(230, p), At(245), 1920, 1080, (.5, .763));
        if (g.Area(At(245), (.5, .763)) is not { } body || body.Width * body.Height >= .15 ||
            g.Area(At(251), (.82, .763)).HasValue || g.Area(At(500), null).HasValue ||
            g.Lock(At(300), (.5, .763), false) is not null)
            throw new Exception("Missing arms should allow a fresh torso hint without a timing label.");
        g.Observe(Shot(310, Person(.5)), At(320), 1920, 1080, null);
        if (g.Lock(At(330), null, false) is not null) throw new Exception("A late result changed locked features.");
        g.Reset();
        g.Observe(Shot(355, Person(.5)), At(370), 1920, 1080, null);
        if (g.Area(At(370), null).HasValue) throw new Exception("Requested pose after the gather window.");
        for (int step = 1; step <= 6; step++)
        {
            int left = 153, top = 312;
            NbaMeterDetector.AlignSeeds(new(.2, .31, .2, .28), 2560, 1440, step, ref left, ref top);
            if ((left - 512) % step != 0 || (top - 446) % step != 0 || left < 153 || top < 312)
                throw new Exception("Cropped acquisition changed the sample grid.");
        }
        Lifetime(170);
        Lifetime(410);
        Lifetime(170, enabled: false);
        Lifetime(410, search: false);
        Preferences();
        Console.WriteLine("SUCCESS pre-meter poses, ambiguous identity, motion, catch, contest, grid and acquisition cutoff.");
    }

    private sealed class Detector : INbaMeterDetector
    {
        public bool Acquired;
        public bool Ambiguous => false;
        public VisionCrop? Area;
        public void Prioritize(VisionCrop? region) => Area = region;
        public void Reset() => Area = null;
        public NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int w, int h, int stride) =>
            Acquired ? new(new(.4, .5, .08, .2), .15, .95, 175, 50, 50, Thickness: 18) { MeasuredFill = true } : null;
    }

    private static void Preferences()
    {
        var timing = new NbaShotTiming();
        var fade = Analyze("fade");
        foreach (bool enabled in new[] { false, true })
        foreach (bool search in new[] { false, true })
        foreach (bool grouping in new[] { false, true })
        {
            timing.PoseOptions = new NbaMeterSettings
                { PoseDetection = enabled, PoseMeterSearch = search, PoseShotGrouping = grouping }.PoseOptions;
            var shot = timing.Begin(Shot(0), "key", false);
            timing.PoseOptions = new(!enabled, !search, !grouping);
            var result = timing.LockGather(shot, "key", fade);
            if (result.Pose.MeterSearch != (enabled && search) || result.Moving != (enabled && grouping) ||
                (result.Variant != null) != (enabled && grouping) || (result.Gather != null) != enabled)
                throw new Exception("Pose settings changed the wrong part of an in-flight shot.");
            if (timing.Begin(Shot(0) with { ShotToken = 4 }, "key", true) is not { Moving: true } next ||
                next.Pose.Enabled == enabled)
                throw new Exception("The next shot ignored updated preferences or lost controller movement.");
        }
    }

    private static void Lifetime(int acquiredAt, bool enabled = true, bool search = true)
    {
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Test", 83, 91, "A", "B", "C", true, "Push");
        var detector = new Detector();
        using var predictor = new NbaMeterPredictor(profile, new() { HoldMs = 0, TargetProgress = .75,
                PoseDetection = enabled, PoseMeterSearch = search },
            VisionSettings.Default, detector);
        byte[] pixels = new byte[160 * 90 * 4];
        for (int ms = 0; ms <= acquiredAt + 40; ms += 10)
        {
            detector.Acquired = ms >= acquiredAt;
            var context = Shot(ms, Person(.5));
            predictor.Observe(pixels, 160, 90, 640, ms + 1, 1, At(ms), context);
            if (predictor.PoseDetectionEnabled != enabled ||
                predictor.PoseRequest.HasValue != (enabled && ms < Math.Min(acquiredAt, 350)) ||
                predictor.PoseRequest is { } r && r.UntilTicks != At(350) ||
                (detector.Acquired || !enabled || !search) && detector.Area.HasValue)
                throw new Exception($"Unexpected pose request at {ms} ms with meter at {acquiredAt}.");
        }
    }
}
