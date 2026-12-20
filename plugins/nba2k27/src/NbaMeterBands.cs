using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    // Scratch is shared by sequential searches, never by two frames. Large or
    // unsupported batches use the ordinary detector with the same seed order.
    private const int MaxBands = 4096;
    private VisionBand[] _bands = [];
    private VisionBandResult[] _scores = [];
    private readonly List<(int Start, int Count, int Refine)> _ranges = [];
    private static readonly float[] CoarseRows = Enumerable.Range(2,28).Select(i => i/30f).ToArray();

    private void EnsureBands()
    {
        if (_bands.Length != 0) return;
        _bands = new VisionBand[MaxBands];
        _scores = new VisionBandResult[MaxBands];
    }

    private double OutlineWidth(Cap cap, int width, int height, bool reliable) =>
        reliable && _previous is { } prior && Math.Abs(cap.X-prior.TargetX)<width*.08 && Math.Abs(cap.Y-prior.TargetY)<height*.08
            ? Math.Max(cap.Width, prior.Thickness*.85) : cap.Width;

    private bool NearPrevious(Cap cap, int width, int height, bool reliable) =>
        reliable && _previous is { } prior && Math.Abs(cap.X-prior.TargetX)<width*.04 && Math.Abs(cap.Y-prior.TargetY)<height*.04;

    // The exact scorer requires 12 supported interior rows. Its weighted score
    // can only decrease with the end-of-ribbon and height penalties.
    private uint ScreenOutlines(MeterPixels pixels, int width, int height, Cap[] caps, bool reliable)
    {
        if (caps.Length == 0 || pixels.Bands is not { } gpu) return uint.MaxValue;
        EnsureBands();
        _ranges.Clear();
        int next = 0;
        foreach (var cap in caps)
        {
            int start = next;
            double bar = OutlineWidth(cap, width, height, reliable);
            for (double ratio=7.5; ratio<=13.6; ratio+=1.5)
            {
                double h=bar*ratio;
                if (h<height*.035 || h>height*.38 || cap.Y+h>=height) continue;
                for (int side=-1; side<=1; side+=2)
                for (double bow=.18; bow<=.261; bow+=.08)
                for (double end=-.20; end<=.081; end+=.14)
                    _bands[next++] = new(cap.X, cap.Y, h, side*bow*h, side*end*h, bar);
            }
            _ranges.Add((start, next-start, 0));
        }
        if (!gpu.TryMeasureBands(_bands.AsSpan(0,next), CoarseRows, new(.1f,70,255,18,34,12,true),
            new(.32f,.6f,25,55,.7f,55,50,.2f,.3f,.5f), null, _scores)) return uint.MaxValue;
        uint possible = 0;
        for (int k=0; k<caps.Length; k++)
        {
            var (start,count,_) = _ranges[k];
            // The CPU also attempts the previous shape when the coarse search fails.
            if (NearPrevious(caps[k], width, height, reliable)) possible |= 1u << k;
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

    private bool ScreenGray(MeterPixels pixels, int height)
    {
        if (_graySeeds.Count == 0 || pixels.Bands is not { } gpu) return false;
        EnsureBands();
        _ranges.Clear();
        int next = 0;
        foreach (var seed in _graySeeds)
        {
            if (next > MaxBands - MaxGrayFits) return false;
            int count = GrayBands(seed.X,seed.Y,seed.Height,seed.MeanWidth,height,_bands.AsSpan(next),out int refine);
            _ranges.Add((next,count,refine));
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
            var (start, count, _) = _ranges[k];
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
