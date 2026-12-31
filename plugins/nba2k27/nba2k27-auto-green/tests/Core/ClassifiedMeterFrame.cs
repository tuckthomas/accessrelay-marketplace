using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// Portable reference for the generic packed mask supplied by Studio's GPU tests.
internal sealed class ClassifiedMeterFrame : IVisionBandFrame, IVisionTileFrame
{
    byte[] IVisionTileFrame.PixelStorage => _pixels;
    byte[] IVisionTileFrame.TileStates => [];
    void IVisionTileFrame.EnsureTile(int tile) => throw new InvalidOperationException("CPU frame has all pixels.");
    private readonly uint[] _mask;
    private readonly byte[] _pixels;
    internal int Reads { get; private set; }
    internal int BandCalls { get; private set; }
    internal int BandEdgeCalls { get; private set; }
    internal bool AcceptAll { get; init; }
    internal bool EvaluateEdges { get; init; }
    public ReadOnlySpan<uint> Mask => _mask;
    public uint ReadPixel(int index) { Reads++; return BitConverter.ToUInt32(_pixels, index * 4); }

    public bool TryMeasureBands(ReadOnlySpan<VisionBand> bands, ReadOnlySpan<float> positions,
        VisionBandFilter filter, VisionBandContrast? contrast, VisionBandFill? fill, Span<VisionBandResult> results)
    {
        if (!bands.IsEmpty) BandCalls++;
        // A declined batch leaves all scores zero. No candidate may be lost to them.
        results[..bands.Length].Fill(AcceptAll ? new(positions.Length, positions.Length * 4096, 80, 80) : default);
        return AcceptAll;
    }

    public bool TryMeasureBandEdges(ReadOnlySpan<VisionBand> bands, float wallRadius, float outsideRadius,
        float minLumaDiff, float minChromaDiff, VisionBandFill? fill, Span<VisionBandResult> results)
    {
        if (!bands.IsEmpty) BandEdgeCalls++;
        if (!EvaluateEdges)
        {
            results[..bands.Length].Fill(default);
            return false;
        }
        for (int b = 0; b < bands.Length; b++)
        {
            var band = bands[b];
            int total = (int)Math.Round(band.Length) + 1, support = 0;
            double wx = band.Width * wallRadius, ox = band.Width * outsideRadius;
            for (int r = 0; r < total; r++)
            {
                double y = band.Y + r;
                var lw = Sample(band.X - wx, y);
                var lo = Sample(band.X - ox, y);
                var rw = Sample(band.X + wx, y);
                var ro = Sample(band.X + ox, y);
                bool sepL = Math.Abs(lw.Luma - lo.Luma) > minLumaDiff || Math.Abs(lw.Chroma - lo.Chroma) > minChromaDiff;
                bool sepR = Math.Abs(rw.Luma - ro.Luma) > minLumaDiff || Math.Abs(rw.Chroma - ro.Chroma) > minChromaDiff;
                if (sepL && sepR) support++;
            }
            results[b] = new(support, total, 0, 0);
        }
        return true;

        (double Luma, int Chroma) Sample(double x, double y)
        {
            int px = Math.Clamp((int)Math.Round(x), 0, WidthHint - 1);
            int py = Math.Clamp((int)Math.Round(y), 0, HeightHint - 1);
            int i = (py * WidthHint + px) * 4;
            int blue = _pixels[i], green = _pixels[i + 1], red = _pixels[i + 2];
            return ((red * 77 + green * 150 + blue * 29) / 256d, Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue)));
        }
    }

    internal int WidthHint { get; }
    internal int HeightHint { get; }

    internal ClassifiedMeterFrame(byte[] pixels, int w, int h, NbaMeterSettings settings)
    {
        _pixels = pixels;
        WidthHint = w;
        HeightHint = h;
        int pitch = (w + 7) / 8;
        _mask = new uint[pitch * h];
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Fixture", 83, 91, "A", "B", "C", true, "Push");
        using var predictor = new NbaMeterPredictor(profile, settings, VisionSettings.Default);
        var rules = predictor.ColorRules;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4, b = pixels[i], g = pixels[i+1], r = pixels[i+2];
            int lo = Math.Min(r, Math.Min(g,b)), hi = Math.Max(r, Math.Max(g,b));
            uint flags = 0;
            if (hi >= rules.MinimumPeak && hi-lo >= rules.MinimumChroma)
            {
                double angle = Math.Abs(NbaMeterDetector.Hue(r,g,b) - rules.HueDegrees);
                if (Math.Min(angle, 360-angle) <= rules.ToleranceDegrees) flags |= 1;
            }
            if (lo >= rules.NeutralFloor && hi-lo < rules.NeutralChromaLimit) flags |= 2;
            if (r >= rules.RedFloor && r-b >= rules.RedMinusBlue && g-b >= rules.GreenMinusBlue &&
                r-g >= rules.RedMinusGreenMin && r-g <= rules.RedMinusGreenMax) flags |= 4;
            _mask[y*pitch + x/8] |= flags << (4*(x%8));
        }
    }

    internal static void Check(INbaMeterDetector detector, NbaMeterSettings settings, byte[] pixels, int w, int h,
        NbaMeterDetector.Measurement? expected)
    {
        var frame = new ClassifiedMeterFrame(pixels, w, h, settings);
        var result = detector.Detect(new MeterPixels(frame, w, h), w, h, w*4);
        if (result != expected || frame.Reads >= pixels.Length)
            throw new Exception($"Classified meter geometry diverged or read the entire frame. Expected {expected}, got {result}.");
    }
}
