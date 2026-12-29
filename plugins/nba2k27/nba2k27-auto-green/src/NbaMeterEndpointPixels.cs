namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    public double? WhiteLineGapPx { get; private set; }
    public NbaFillEdge FillEdge { get; private set; }
    public (int Split, int Solid) CapRows { get; private set; }

    // Measure the rails, cap and tempo marker in the same rows as the strip.
    // The fitted arc uses vertical distances. The fallback uses distance along the tip.
    private static (double X, double Y, double Nx, double Ny) TipRow(
        Arc? tracked, double x, double y, double nx, double ny, int d)
    {
        if (tracked is not { } arc) return (x - ny * d, y + nx * d, nx, ny);
        double row = arc.Rim + d, slope = arc.Tangent(row);
        double unit = 1 / Math.Sqrt(1 + slope * slope);
        return (arc.Center(row), row, unit, -slope * unit);
    }

    // The normal at the top of the same curve used by ReadRibbon. Measure the
    // distance to its outer edge in screen pixels, independently of green depth.
    internal double? ReadEndpoint(MeterPixels pixels, int width, int height, int stride,
        ref double x, ref double y, double side, double bar, double meterHeight, bool inferredCap, out double? extent)
    {
        extent = null;
        WhiteLineGapPx = null;
        FillEdge = default;
        CapRows = default;
        const double slope = .76 - .07;
        double nx = 1 / Math.Sqrt(1 + slope * slope), ny = -side * slope * nx;
        double hue = Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        int radius = Math.Clamp((int)Math.Ceiling(1.65 * bar), 12, 64);
        pixels.Queue(x, y, radius + .27 * meterHeight, radius, Math.Max(radius, 1.25 * meterHeight));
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
        bool fixedShape = _shape.Span > 0;
        bool tipVisible = best >= 0 || !fixedShape && inferredCap && GrayRim(pixels, width, height, stride, ref x, ref y, nx, ny, bar);
        if (best < 0) best = radius;
        double tipX = x + nx * center - ny * (best - radius);
        double tipY = y + ny * center + nx * (best - radius);
        double? connectedGap = null;
        Arc? tracked = null;
        if (fixedShape)
        {
            // Color can help relocate the HUD after release. It cannot move
            // the timing origin. The bottom and both rails must agree in the
            // current frame, including when the entire cap is obscured.
            var image = new ShellImage(pixels, width, height, stride, settings);
            double inset = _shape.Span - .96 * _shape.RibbonHeight;
            var match = image.Anchor(tipX + side * slope * inset, tipY + inset, (int)side, _shape);
            if (match is null && tipVisible)
                match = image.Anchor(x + side * slope * inset, y + inset, (int)side, _shape);
            if (match is not { } arc) return null;
            tracked = arc;
            tipY = arc.Rim;
            tipX = arc.Center(tipY);
            tipVisible = true;
            double tangent = arc.Tangent(tipY);
            nx = 1 / Math.Sqrt(1 + tangent * tangent);
            ny = -tangent * nx;
            connectedGap = image.Leading(arc, arc.Rim, arc.Foot) - arc.Rim;
        }
        x = tipX; y = tipY;
        if (tipX < bar || tipX >= width - bar || tipY < bar || tipY >= height - 2 * bar) return null;

        static bool White((double Luma, int Chroma) v) => v.Luma >= 148 && v.Chroma <= 45;
        // At the peak the narrow fill cuts through the colored tip. When the
        // fill retracts the center returns to the same color as both shoulders.
        // The transverse white marker cannot satisfy the shoulder test.
        if (tipVisible && !inferredCap && side != 0)
        {
            int split = 0, solid = 0, consecutive = 0;
            for (int d = 0; d < .90 * bar; d++)
            {
                var (cx, cy, ux, uy) = TipRow(tracked, tipX, tipY, nx, ny, d);
                bool ColorAt(MeterPixels frame, double offset)
                {
                    int px = (int)Math.Round(cx + offset * bar * ux), py = (int)Math.Round(cy + offset * bar * uy);
                    return (uint)px < (uint)width && (uint)py < (uint)height && MatchesCap(frame, py * stride + px * 4, hue);
                }
                if ((!ColorAt(pixels, -.39) && !ColorAt(pixels, -.46)) || (!ColorAt(pixels, .39) && !ColorAt(pixels, .46)))
                {
                    consecutive = 0;
                    continue;
                }
                int white = 0, colored = 0;
                for (int k = -1; k <= 1; k++)
                {
                    if (ColorAt(pixels, k * .10)) colored++;
                    else if (White(Pixel(pixels, width, height, stride, cx + k * .10 * bar * ux, cy + k * .10 * bar * uy))) white++;
                }
                consecutive = white >= 2 ? consecutive + 1 : 0;
                split = Math.Max(split, consecutive);
                if (colored >= 2) solid++;
            }
            CapRows = (split, solid);
        }
        // Measure the line across both rails separately from the narrow fill.
        // Keep reading while the line obscures the tip. Never use a missing
        // reading as zero, or a wide patch of floor as a transverse line.
        int run = 0;
        double markerRadius = 0;
        bool leftLit = false, rightLit = false;
        for (int d = -(int)(.6 * bar); d <= (fixedShape ? 3 : 2) * bar; d++)
        {
            var (cx, cy, ux, uy) = TipRow(tracked, tipX, tipY, nx, ny, d);
            bool a = White(Pixel(pixels, width, height, stride, cx - .44 * bar * ux, cy - .44 * bar * uy));
            bool b = White(Pixel(pixels, width, height, stride, cx + .44 * bar * ux, cy + .44 * bar * uy));
            // A tilted tick can cross the rails on adjacent rows. Require
            // both shoulders in the same uninterrupted bright run.
            if ((fixedShape ? a || b : a && b) && White(Pixel(pixels, width, height, stride, cx, cy)))
            {
                leftLit |= a;
                rightLit |= b;
                run++;
                continue;
            }
            if (leftLit && rightLit && run >= Math.Max(2, .08 * bar) && run <= .5 * bar)
            {
                WhiteLineGapPx = d - (run + 1) * .5;
                markerRadius = (run + 1) * .5; // Include the dark border on either side.
                break;
            }
            run = 0;
            leftLit = rightLit = false;
        }
        if (tipVisible && side != 0)
            FillEdge = ReadFillEdge(pixels, width, height, stride, tipX, tipY, nx, ny, bar, tracked);

        // Both estimates feed downstream timing independently. Reject a covered
        // edge in both channels before it can become a peak or a speed sample.
        bool AcceptEdge(double? gap)
        {
            if (side == 0) return gap.HasValue;
            double tolerance = NbaMeterFinish.EdgeTolerance(bar);
            double? strip = FillEdge.GapPx;
            bool covered = WhiteLineGapPx is { } line &&
                (gap is { } g && Math.Abs(g - line) <= markerRadius ||
                 strip is { } s && Math.Abs(s - line) <= markerRadius);
            if (covered || FillEdge.Masked && gap <= 1.24 * bar)
            {
                if (!FillEdge.Masked) FillEdge = new(null, true);
                return false;
            }
            double near = Math.Max(.15 * bar, tolerance + .5);
            if (gap > near)
            {
                // A detached bright tip cannot override a lower connected edge.
                if (strip <= tolerance + .5) FillEdge = default;
                return true;
            }
            if (gap is { } outer && strip is { } inner && Math.Abs(outer - inner) <= tolerance &&
                (outer > tolerance || inner <= tolerance + .5) &&
                (inner > tolerance || outer <= tolerance + .5) &&
                (outer > tolerance || inferredCap || CapRows.Split > 0 || CapRows.Solid == 0))
                return true;

            // No connected rise, or a solid band of green between the two
            // shoulders. Neither channel may report a tip contact.
            if (!FillEdge.Masked && strip <= near) FillEdge = default;
            return false;
        }

        if (tracked is { } fixedArc)
        {
            double? distance = connectedGap is { } found ? Math.Max(0, found) : null;
            if (!AcceptEdge(distance) || distance is not { } gap) return null;
            extent = fixedArc.Shape.Span - gap;
            return gap;
        }
        int start = -1, count = 0, last = -1;
        for (int d = 0; tipVisible && d <= 1.65 * bar; d++)
        {
            double cx = tipX - ny * d, cy = tipY + nx * d;
            bool a = White(Pixel(pixels, width, height, stride, cx - .39 * bar * nx, cy - .39 * bar * ny));
            bool b = White(Pixel(pixels, width, height, stride, cx + .39 * bar * nx, cy + .39 * bar * ny));
            // The moving tempo tick spans both rails and can hide the tip.
            // It cannot be the leading edge of the central fill.
            if (a && b)
            {
                if (d <= .18 * bar) { tipVisible = false; break; }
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
        if (tipVisible && count >= Math.Max(4, .34 * bar) && last >= 1.15 * bar)
        {
            if (!AcceptEdge(start)) return null;
            extent = FillExtent(pixels, width, height, stride, tipX, tipY, side, bar, meterHeight, nx, ny, start);
            return start;
        }
        AcceptEdge(null);
        // An early stroke can leave the entire fill below the narrow tip window.
        // Follow the curved rails to the bottom-connected strip. Never use this
        // coarser measurement to decide whether the last few pixels reached the top.
        if (meterHeight <= 0 || tipY + 1.24 * meterHeight >= height) return null;
        // ReadRibbon's origin is the center of the cap. The endpoint scan tracks
        // its outer edge, so account for the depth of the cap and lateral jitter.
        foreach (double depth in (ReadOnlySpan<double>)[.22, -.08])
        foreach (double shift in (ReadOnlySpan<double>)[0, -.18, .18])
        {
            double cx = tipX + (shift * nx - depth * ny) * bar, cy = tipY + (shift * ny + depth * nx) * bar;
            if (ReadRibbon(pixels, width, height, stride, cx, cy, side, bar, meterHeight, false, out _)
                is not { FillTopFromCap: { } edge } ribbon || edge < .8 * bar || Math.Abs(ribbon.FootOffsetPx) > .096 * meterHeight)
                continue;
            double dx = cx - tipX + side * edge * (.76 * (1 - edge / meterHeight) - .07);
            double dy = cy - tipY + edge;
            return Math.Sqrt(dx * dx + dy * dy);
        }
        return null;
    }

    // The transverse line can obscure the green edge without changing the fill.
    // Follow the white strip to its foot in the already queued crop. Project the
    // separation onto the direction of travel at the tip so camera pans cancel.
    private static double? FillExtent(MeterPixels pixels, int width, int height, int stride,
        double x, double y, double side, double bar, double h, double nx, double ny, int gap)
    {
        if (h <= 0 || y + 1.16 * h >= height) return null;
        int radius = (int)Math.Ceiling(.65 * bar);
        double cx = x - .22 * bar * ny, cy = y + .22 * bar * nx;
        int last = 0, run = 0;
        double footX = 0;
        for (int py = (int)(y + .80 * h); py <= y + 1.16 * h; py++)
        {
            double t = (py - cy) / h;
            int mid = (int)Math.Round(cx + side * h * (.76 * t * (1 - t) - .07 * t));
            int first = mid + radius + 1, end = mid - radius - 1, hits = 0;
            for (int px = mid - radius; px <= mid + radius; px++)
            {
                var p = Pixel(pixels, width, height, stride, px, py);
                if (p.Luma < 155 || p.Chroma > 32) continue;
                first = Math.Min(first, px);
                end = px;
                hits++;
            }
            if (hits < 2 || end - first + 1 > hits + 1 || hits > .95 * bar)
            {
                if (last > 0 && py - last >= 3) break;
                continue;
            }
            run++;
            last = py;
            footX = (first + end) / 2d;
        }
        if (run < .09 * h || last < y + .90 * h || last > y + 1.10 * h) return null;
        return nx * (last - y) - ny * (footX - x) - gap;
    }

    // When there is no colored target, the thin outer rim is the only visible
    // reference for the top. Require both gray shoulders behind a narrow bright
    // ridge. The wider moving tempo tick has no such shoulders or dark border.
    private static bool GrayRim(MeterPixels pixels, int width, int height, int stride,
        ref double x, ref double y, double nx, double ny, double bar)
    {
        double best = 0, bestX = x, bestY = y;
        int range = (int)Math.Ceiling(.85 * bar);
        for (int d = -range; d <= range; d++)
        for (int u = -range; u <= range; u += 2)
        {
            double cx = x + nx * u - ny * d, cy = y + ny * u + nx * d;
            double score = 0;
            int supports = 0;
            for (int k = -3; k <= 3; k++)
            {
                double px = cx + k * .12 * bar * nx, py = cy + k * .12 * bar * ny;
                var rim = Pixel(pixels, width, height, stride, px, py);
                if (rim.Chroma > 45 || rim.Luma is < 110 or > 182) continue;
                var outside = Pixel(pixels, width, height, stride, px + 2 * ny, py - 2 * nx);
                if (rim.Luma - outside.Luma < 16) continue;
                if (Math.Abs(k) == 3)
                {
                    var rail = Pixel(pixels, width, height, stride, px - 3 * ny, py + 3 * nx);
                    if (rail.Chroma > 36 || rail.Luma is < 60 or > 137 || rim.Luma - rail.Luma < 8) continue;
                    supports++;
                }
                score++;
            }
            if (supports < 2 || score < 5) continue;
            score -= .06 * (d * d + u * u) / bar;
            if (score > best) { best = score; bestX = cx; bestY = cy; }
        }
        if (best <= 0) return false;
        x = bestX; y = bestY;
        return true;
    }
}
