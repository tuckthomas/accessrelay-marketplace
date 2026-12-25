using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    // Scratch is shared by sequential searches, never by two frames. Large or
    // unsupported batches use the ordinary detector with the same seed order.
    private const int MaxBands = 4096;
    private VisionBand[] _bands = [];
    private VisionBandResult[] _scores = [];
    private readonly List<(int Start, int Count)> _ranges = [];
    private static readonly float[] CoarseRows = Enumerable.Range(2,28).Select(i => i/30f).ToArray();

    private void EnsureBands()
    {
        if (_bands.Length != 0) return;
        _bands = new VisionBand[MaxBands];
        _scores = new VisionBandResult[MaxBands];
    }

    private const int OutlineCount = 6;
    private int OutlineBands(Cap cap, int height, Span<VisionBand> bands)
    {
        double h = _shape.RibbonHeight;
        if (cap.Y + h >= height) return 0;
        int next = 0;
        for (int side = -1; side <= 1; side += 2)
        foreach (double shift in (ReadOnlySpan<double>)[0, -.12, .12])
        {
            double x = cap.X + shift * _shape.RailWidth;
            bands[next++] = new(x, cap.Y, h, side * .19 * h, -side * .07 * h, _shape.RailWidth);
        }
        return next;
    }

    // The exact scorer requires 12 supported interior rows. Its weighted score
    // can only decrease with the end-of-ribbon and height penalties.
    private uint ScreenOutlines(MeterPixels pixels, int height, Cap[] caps)
    {
        if (caps.Length == 0 || pixels.Bands is not { } gpu) return uint.MaxValue;
        EnsureBands();
        _ranges.Clear();
        int next = 0;
        foreach (var cap in caps)
        {
            int start = next;
            next += OutlineBands(cap, height, _bands.AsSpan(next));
            _ranges.Add((start, next-start));
        }
        if (!gpu.TryMeasureBands(_bands.AsSpan(0,next), CoarseRows, new(.1f,70,255,18,34,12,true),
            new(.32f,.6f,25,55,.7f,55,50,.2f,.3f,.5f), null, _scores)) return uint.MaxValue;
        uint possible = 0;
        for (int k=0; k<caps.Length; k++)
        {
            var (start,count) = _ranges[k];
            for (int j=start; j<start+count; j++)
            {
                var score = _scores[j];
                if (score.Support < 12 || score.MaximumContrast / 28 * 1.6 < .38) continue;
                possible |= 1u << k;
                break;
            }
        }
        return possible;
    }

    private static bool PossibleFill(VisionBandResult score) =>
        score.Support >= 3 && score.BrightRows >= 5 && score.LastBrightRow > 0;

    private bool ScreenGray(MeterPixels pixels)
    {
        if (_graySeeds.Count == 0 || pixels.Bands is not { } gpu) return false;
        EnsureBands();
        _ranges.Clear();
        int next = 0;
        foreach (var seed in _graySeeds)
        {
            if (next > MaxBands - MaxGrayFits) return false;
            int count = GrayBands(seed.X, seed.Y, seed.Height, _bands.AsSpan(next));
            _ranges.Add((next,count));
            next += count;
        }
        // The exact tint test can admit chroma through 52. Test all five
        // interior offsets against the lowest possible brightness threshold.
        if (!gpu.TryMeasureBands(_bands.AsSpan(0,next), [.24f,.39f,.55f,.71f,.84f],
            new(.38f,62,168,15,52,3, Border: new(.78f,1.15f,15,30,.44f,.055f,5,9,32,9,23)),
            null, new(.06f,1.24f,.1f,.22f,136,52,2,.83f,1.12f), _scores))
            return false;
        for (int k = 0; k < _ranges.Count; k++)
        {
            var (start, count) = _ranges[k];
            double extent = 0;
            for (int j = start; j < start + count; j++)
                if (PossibleFill(_scores[j])) extent = Math.Max(extent, _bands[j].Length);
            if (extent <= 0) continue;
            var seed = _graySeeds[k];
            pixels.Queue(seed.X, seed.Y, extent * .32, extent * .94, extent * .06);
        }
        return true;
    }

    private static void QueueRibbon(MeterPixels pixels, double x, double y, double length, double bar) =>
        pixels.Queue(x, y, length * .29, bar, length * 1.08);
}
