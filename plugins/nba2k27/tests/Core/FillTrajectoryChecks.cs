using EliteScriptStudio.Packs.Nba2K27;

internal static class FillTrajectoryChecks
{
    internal static void Run()
    {
        CheckFillSpeed();
        CheckRetraction();
        // A transverse tick moves past a stable fill, including its black border.
        foreach (int tick in new[] { 14, 19, 24 })
            if (Edge(6, tick) != new NbaFillEdge(6)) throw new Exception("A tick below the edge changed the measured gap.");
        if (Edge(14, 12) is not { Masked: true, GapPx: null } ||
            Edge(80, 9).GapPx.HasValue || Edge(0, -20).GapPx != 0 || Edge(9, -20).GapPx != 9)
            throw new Exception("The marker alone or a hidden fill was treated as a measured endpoint.");

        var trace = new NbaFillTrace();
        NbaFillTrajectory Check(params double?[] gaps)
        {
            trace.Reset();
            for (int i = 0; i < gaps.Length; i++)
                trace.Observe(new(gaps[i], gaps[i] is null), 16 * i, 18);
            return trace.Measure((gaps.Length - 1) * 16, 18)!;
        }
        if (Check(21, 14, 7, 1, 0, 5, 9, 10, 10, 11, 10) is not
            { Position: "reversed", PeakGapPx: 0, PeakFromAnchorMs: 64, SettledGapPx: 10, RetreatPx: 10, Reliable: true } ||
            Check(21, 14, 9, 6, 6, 6, 6, 6, 6) is not { Position: "short", PeakGapPx: 6, Reliable: true } ||
            Check(21, 12, 6, 0, 0, 0, 0, 0, 1, 1) is not { Position: "top", Reliable: true } ||
            Check(21, 14, 7, null, null, null, 9, 9, 9, 9, 9) is not { Reliable: false, MaskedSamples: 3 } ||
            Check(21, 14, 0, 10, 10, 10, 10, 10).Reliable || Check(9, 9, 9, 9, 9, 9).Reliable ||
            Check(21, 16, 6, 6, 6, 6, 6, 6, null, null, null, null, null, null, null).SettledGapPx.HasValue)
            throw new Exception("Peak, reversal or remaining distance was inferred from incomplete evidence.");
        Console.WriteLine("SUCCESS independent strip, marker occlusion, stable peak, remaining gap and reversal.");
    }

    private static void CheckRetraction()
    {
        var fall = new NbaRetractionSpeed();
        void Feed(params double[] gaps)
        {
            fall.Reset();
            for (int i = 0; i < gaps.Length; i++) fall.Observe(i * 16, gaps[i], 18);
        }
        Feed(21, 14, 7, 0, 4, 8, 12, 12, 12, 12, 12);
        if (fall.Measure(0, 12, 18) != .25 || fall.Measure(0, 6, 18) != null)
            throw new Exception("A stationary tail or incompatible stop changed the measured retreat.");
        Feed(16, 8, 0, 12, 12, 12);
        if (fall.Measure(0, 12, 18) != null) throw new Exception("A single downward jump established a rate.");
        Feed(16, 8, 0, 2, 16, 16, 16);
        if (fall.Measure(0, 16, 18) != null) throw new Exception("An inconsistent downward rate was accepted.");
        Feed(16, 8, 0, 2, 4, 16, 16);
        if (fall.Measure(0, 16, 18) != null) throw new Exception("A partial descent was projected across a jump.");
        Feed(16, 8, 0);
        fall.Observe(92, 4, 18);
        fall.Observe(108, 8, 18);
        if (fall.Measure(0, 8, 18) != null) throw new Exception("A missing interval became a timed reversal.");
        Feed(22, 15, 8, 1);
        fall.Observe(61, 7.5, 18);
        fall.Observe(78, 16, 18);
        if (fall.Measure(1, 16, 18) != .5) throw new Exception("Retraction ignored actual frame timestamps.");
        fall.Reset();
        if (fall.Measure(1, 16, 18) != null) throw new Exception("A retraction crossed shot boundaries.");
    }

    private static void CheckFillSpeed()
    {
        var speed = new NbaFillSpeed();
        var rise = speed.FromApproach([(10, .2), (26, .25), (42, .30), (58, .35)], .92 * 160, 18);
        if (rise is not { } rateFromRise || Math.Abs(rateFromRise - .46) > 1e-9 ||
            speed.FromApproach([(10, .4), (26, .45)], 160, 18) is not null)
            throw new Exception("The pre-stroke velocity lost its physical scale or leaked across shots.");
        void Expect(double expected, double tolerance = 1e-9)
        {
            if (speed.PixelsPerMs is not { } rate || !double.IsFinite(rate) || Math.Abs(rate - expected) > tolerance)
                throw new Exception($"Expected a rising speed of {expected} px/ms, got {speed.PixelsPerMs}.");
        }
        void Feed(params double[] gaps)
        {
            speed.Reset();
            for (int i = 0; i < gaps.Length; i++) speed.Observe(16 * i, gaps[i], 18);
        }

        foreach (double rate in new[] { .31, .537, .89 })
        {
            speed.Reset();
            foreach (var (ms, noise) in new[] { (0, 0d), (17, .45), (32, -.3), (53, .4), (67, -.2), (84, .1) })
                speed.Observe(ms, 105 - rate * ms + noise, 18);
            Expect(rate, .05);
        }
        Feed(120, 116, 112, 108, 104, 100, 90, 80, 70, 60, 50);
        Expect(.625); // The recent approach replaces the slower initial rise.
        Feed(84, 76, 68, 1, 52, 44, 36);
        Expect(.5); // A single false peak cannot set the speed.
        if (!speed.Discontinuous) throw new Exception("A rising jump was interpreted as a linear sweep.");
        Feed(84, 52, 44, 36);
        if (!speed.Discontinuous || speed.FromApproach([(0, .1), (16, .5), (32, .55), (48, .6)], 160, 18) != null)
            throw new Exception("The first discontinuous interval escaped velocity validation.");
        Feed(40, 32, 24, 16, 8, 0, 5, 10, 15, 10, 5, 0);
        if (speed.Discontinuous) throw new Exception("An earlier frame jump leaked into a fresh measurement.");
        Expect(.5);
        Feed(0, 5, 10, 15, 10, 5, 0);
        if (speed.PixelsPerMs.HasValue) throw new Exception("Motion after a reversal became an approach speed.");
        Feed(60, 48, 36, 24, 24, 24, 24, 24, 24, 24);
        Expect(.75);
        Feed(30, 30, 30, 0, 30, 30, 30);
        if (speed.PixelsPerMs.HasValue) throw new Exception("An isolated flash produced a fill speed.");
        Feed(21, 19, 21, 19, 21, 19, 21, 19);
        if (speed.PixelsPerMs.HasValue) throw new Exception("A stationary edge produced a fill speed.");
        Feed(74, 66, 58);
        speed.Observe(32, 54, 18);
        speed.Observe(30, 48, 18);
        speed.Observe(140, 20, 18);
        speed.Observe(156, 12, 18);
        if (speed.PixelsPerMs.HasValue) throw new Exception("A missing interval was counted as a rise.");
        Feed(54, 42, 30, 18);
        speed.Reset();
        if (speed.PixelsPerMs.HasValue) throw new Exception("Fill speed crossed a shot boundary.");
    }

    private static NbaFillEdge Edge(int gap, int marker)
    {
        var pixels = new byte[64 * 64 * 4];
        for (int y = 0; y < 40; y++)
        for (int x = -15; x <= 15; x++)
        {
            bool tick = y >= marker && y < marker + 4;
            bool fill = y >= gap && Math.Abs(x) <= 3 && y != marker + 4;
            var i = ((y + 8) * 64 + 32 + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(tick || fill ? 209 : 96);
        }
        return NbaMeterDetector.ReadFillEdge(pixels, 64, 64, 256, 32, 8, 1, 0, 18);
    }
}
