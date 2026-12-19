namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    // The normal at the top of the same curve used by ReadRibbon. Measure the
    // distance to its outer edge in screen pixels, independently of green depth.
    internal double? ReadEndpoint(ReadOnlySpan<byte> pixels, int width, int height, int stride,
        ref double x, ref double y, double side, double bar)
    {
        const double slope = .76 - .07;
        double nx = 1 / Math.Sqrt(1 + slope * slope), ny = -side * slope * nx;
        double hue = Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        int radius = Math.Clamp((int)Math.Ceiling(1.65 * bar), 12, 64);
        int rows = 2 * radius + 1;
        Span<double> left = stackalloc double[rows], right = stackalloc double[rows];
        Span<int> hits = stackalloc int[rows];
        left.Fill(double.PositiveInfinity); right.Fill(double.NegativeInfinity); hits.Clear();
        int x0 = Math.Max(0, (int)x - radius), x1 = Math.Min(width - 1, (int)x + radius);
        int y0 = Math.Max(0, (int)y - radius), y1 = Math.Min(height - 1, (int)y + radius);
        for (int py = y0; py <= y1; py++)
        for (int px = x0; px <= x1; px++)
        {
            if (!MatchesCap(pixels, py * stride + px * 4, hue)) continue;
            double dx = px - x, dy = py - y;
            int row = radius + (int)Math.Round(-ny * dx + nx * dy);
            if ((uint)row >= (uint)rows) continue;
            double u = nx * dx + ny * dy;
            left[row] = Math.Min(left[row], u);
            right[row] = Math.Max(right[row], u);
            hits[row]++;
        }

        // A filled cap often splits into two small colored ends. Require
        // support on both sides on adjacent rows, even with the middle white.
        int best = -1;
        double bestDistance = double.PositiveInfinity, center = 0;
        int support = Math.Max(2, (int)(.18 * bar));
        for (int i = 0; i + 1 < rows; i++)
        {
            if (hits[i] < support || hits[i + 1] < support) continue;
            double a = right[i] - left[i], b = right[i + 1] - left[i + 1];
            if (Math.Min(a, b) < .60 * bar || Math.Max(a, b) > 1.55 * bar) continue;
            double mid = (left[i] + right[i] + left[i + 1] + right[i + 1]) / 4;
            if (Math.Abs(mid - (left[i] + right[i]) / 2) > .14 * bar) continue;
            if (best >= 0 && i - best < .65 * bar && Math.Abs(mid - center) < .4 * bar) continue;
            double distance = mid * mid + (i - radius) * (i - radius);
            if (distance < bestDistance) { best = i; bestDistance = distance; center = mid; }
        }
        if (best < 0) return null;
        double tipX = x + nx * center - ny * (best - radius);
        double tipY = y + ny * center + nx * (best - radius);
        x = tipX; y = tipY;
        if (tipX < bar || tipX >= width - bar || tipY < bar || tipY >= height - 2 * bar) return null;

        static bool White((double Luma, int Chroma) v) => v.Luma >= 148 && v.Chroma <= 45;
        int start = -1, count = 0, last = -1;
        for (int d = 0; d <= 1.65 * bar; d++)
        {
            double cx = tipX - ny * d, cy = tipY + nx * d;
            bool a = White(Pixel(pixels, width, height, stride, cx - .39 * bar * nx, cy - .39 * bar * ny));
            bool b = White(Pixel(pixels, width, height, stride, cx + .39 * bar * nx, cy + .39 * bar * ny));
            // The moving tempo tick spans both rails and can hide the tip.
            // It cannot be the leading edge of the central fill.
            if (a && b)
            {
                if (d <= .18 * bar) return null;
                continue;
            }
            int bright = 0;
            for (int k = -1; k <= 1; k++)
                if (White(Pixel(pixels, width, height, stride, cx + k * .11 * bar * nx, cy + k * .11 * bar * ny))) bright++;
            if (bright < 2 || a || b) continue;
            if (start < 0 || d - last > Math.Max(3, .48 * bar)) { start = d; count = 0; }
            last = d;
            count++;
        }
        return count >= Math.Max(4, .34 * bar) && last >= 1.15 * bar ? start : null;
    }
}
