using EliteScriptStudio.Packs.Nba2K27;

internal static class FillTrajectoryChecks
{
    internal static void Run()
    {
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
