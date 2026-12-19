namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    internal static int PixelOffset(int width, int height, int stride, double x, double y) =>
        Math.Clamp((int)Math.Round(y), 0, height - 1) * stride + 4 * Math.Clamp((int)Math.Round(x), 0, width - 1);

    private static int CapBackground(ReadOnlySpan<byte> pixels, int width, int height, int stride, Cap cap)
    {
        int total = 0;
        foreach (int x in (ReadOnlySpan<int>)[cap.Left - 2, cap.Right + 2])
        foreach (int y in (ReadOnlySpan<int>)[cap.Top - 2, cap.Bottom + 2])
        {
            int i = PixelOffset(width, height, stride, x, y);
            total += 2 * pixels[i + 1] - pixels[i] - pixels[i + 2];
        }
        return total / 4;
    }

    // A translucent neutral strip attenuates the court's tint. Accept moderate
    // residual tint only when both exterior samples agree and it points in
    // the same color direction. A uniform colored surface must fail this test.
    private static bool TintReduced(ReadOnlySpan<byte> p, int width, int height, int stride,
        double x, double y, double dx, double dy, double offset, int chroma)
    {
        if (chroma > 52) return false;
        int a = PixelOffset(width, height, stride, x - 1.3 * dx, y - 1.3 * dy);
        int b = PixelOffset(width, height, stride, x + 1.3 * dx, y + 1.3 * dy);
        int ar = p[a+2] - p[a+1], ab = p[a] - p[a+1], br = p[b+2] - p[b+1], bb = p[b] - p[b+1];
        if (Math.Abs(ar - br) > 24 || Math.Abs(ab - bb) > 24) return false;
        int r = (ar + br) / 2, blue = (ab + bb) / 2;
        int outside = Math.Max(0, Math.Max(r, blue)) - Math.Min(0, Math.Min(r, blue));
        if (outside < chroma + 14) return false;
        int at = PixelOffset(width, height, stride, x + offset * dx, y + offset * dy);
        int sr = p[at+2] - p[at+1], sb = p[at] - p[at+1];
        int dot = sr * r + sb * blue;
        return dot > 0 && Math.Abs(sr * blue - sb * r) <= .35 * dot;
    }

    internal static double BilinearLuma(ReadOnlySpan<byte> p, int width, int height, int stride, double x, double y)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int x0 = (int)x, y0 = (int)y;
        int a = y0 * stride + 4 * x0, b = x0 + 1 < width ? a + 4 : a;
        int row = y0 + 1 < height ? stride : 0;
        double u = x - x0, v = y - y0;
        double top = Luma(p, a) * (1 - u) + Luma(p, b) * u;
        double bottom = Luma(p, a + row) * (1 - u) + Luma(p, b + row) * u;
        return top * (1 - v) + bottom * v;

        static double Luma(ReadOnlySpan<byte> data, int i) =>
            (data[i + 2] * 77 + data[i + 1] * 150 + data[i] * 29) / 256d;
    }
}
