using EliteScriptStudio.Packs.Nba2K27;

internal static class FillOcclusionChecks
{
    internal static void Run()
    {
        const double bar = 17.5;
        var trace = new NbaFillTrace();
        NbaFillTrajectory Read(params NbaFillEdge[] edges)
        {
            trace.Reset();
            for (int i = 0; i < edges.Length; i++) trace.Observe(edges[i], i * 16, bar);
            return trace.Measure((edges.Length - 1) * 16, bar)!;
        }

        // The marker starts above the fill, crosses it, then sits over
        // the leading edge for several frames before leaving the meter.
        var rising = Frame(21, 14);
        var peak = Frame(5, 14);
        var covered = Frame(7, 4);
        var rest = Frame(7, -10);
        if (rising.GapPx != 21 || peak.GapPx != 5 || rest.GapPx != 7 ||
            covered is not { Masked: true, GapPx: null, ClearRows: 4 })
            throw new Exception("The marker or its border replaced a measured fill edge.");
        var shortShot = Read(rising, Frame(12, 14), peak, covered, covered, covered, covered,
            covered, covered, covered, rest, rest, rest, rest);
        if (shortShot is not { Reliable: true, Position: "short", PeakGapPx: 5, PeakFromAnchorMs: 32,
            VisibleSamples: 7, MaskedSamples: 7, SettledGapPx: 7 })
            throw new Exception("A covered interval lost the observed short peak or invented extra visible samples.");

        var hiddenTop = Frame(1, 0);
        var missing = default(NbaFillEdge);
        foreach (var unknown in new[] { hiddenTop, missing, new NbaFillEdge(null, true) })
        {
            if (Read(rising, Frame(12, 14), peak, covered, unknown, covered, rest, rest, rest, rest).Reliable ||
                Read(rising, Frame(12, 14), peak, peak, unknown, rest, rest, rest, rest).Reliable ||
                Read(rising, Frame(12, 14), peak, unknown, peak, peak, peak, peak).Reliable)
                throw new Exception("A hidden excursion or missing frame confirmed a short finish.");
        }
        if (Read(covered, covered, covered, covered, covered, covered) is not
            { Reliable: false, PeakGapPx: null, VisibleSamples: 0, SettledGapPx: null })
            throw new Exception("A marker-only trace produced an endpoint.");

        // A single visible peak with movement on both sides. The marker
        // covers one frame on the way back, then the strip settles.
        if (Read(new(19), new(12), new(5), new(1), covered, new(4), rest, rest, rest, rest) is not
            { Reliable: true, Position: "reversed", PeakGapPx: 1, PeakFromAnchorMs: 48, RetreatPx: 6 })
            throw new Exception("A time-supported single-frame reversal was lost at a moving marker.");
        if (Read(new(8), new(5), new(2), new(7), new(12), new(14), new(14), new(14), new(14)) is not
            { Reliable: true, Position: "reversed", PeakGapPx: 2, RetreatPx: 12 })
            throw new Exception("Retraction faster than the approach lost a clearly visible reversal.");
        if (Read(new(19), new(12), new(5), new(1), hiddenTop, covered, covered, rest, rest, rest, rest).Reliable ||
            trace.Measure(160, bar, 1.4, 48, 6.5) is not { Position: "reversed", PeakGapPx: 1, RetreatPx: 6 } ||
            trace.Measure(160, bar, 1.4, 64, 6.5)!.Reliable || trace.Measure(160, bar, 1.4, 48, 12)!.Reliable)
            throw new Exception("A covered return needs agreement on the visible peak frame and endpoint.");
        if (Read(new(21), new(14), new(0), new(4), rest, rest, rest, rest).Reliable ||
            Read(new(19), new(12), new(7), new(0), rest, rest, rest, rest).Reliable ||
            Read(new(19), new(12), new(5), hiddenTop, covered, rest, rest, rest, rest).Reliable)
            throw new Exception("An unsupported flash or a completely hidden top became a reversal.");

        trace.Reset();
        trace.Observe(rising, 0, bar);
        trace.Observe(new(12), 16, bar);
        trace.Observe(peak, 32, bar);
        trace.Observe(new(0), 32, bar);
        trace.Observe(covered, 96, bar);
        for (int i = 0; i < 5; i++) trace.Observe(rest, 112 + 16 * i, bar);
        if (trace.Measure(176, bar) is not { PeakGapPx: 5, Reliable: false })
            throw new Exception("Duplicate timestamps or a capture gap fabricated peak support.");
        Console.WriteLine("SUCCESS moving marker, bounded occlusion and single-frame reversals.");
    }

    private static NbaFillEdge Frame(int gap, int marker)
    {
        var pixels = new byte[64 * 64 * 4];
        for (int y = 0; y < 40; y++)
        for (int x = -14; x <= 14; x++)
        {
            bool wide = marker <= y && y < marker + 3;
            bool narrow = y >= gap && Math.Abs(x) <= 3 && y != marker + 3;
            int i = ((8 + y) * 64 + 32 + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(wide || narrow ? 216 : 91);
        }
        return NbaMeterDetector.ReadFillEdge(pixels, 64, 64, 256, 32, 8, 1, 0, 17.5);
    }
}
