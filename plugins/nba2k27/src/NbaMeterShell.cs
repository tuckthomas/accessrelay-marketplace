namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    // The locator supplies a search corridor. Fit both edges again in this picture,
    // so neither the centroid of a changing cap nor a saved screen position sets zero.
    internal readonly record struct Shell(double RimX, double Rim, double Foot, double Width, double Curvature,
        double LeadingEdge, double? ParkedLine)
    {
        internal double Span => Foot - Rim;
        // Preserve the six existing sweep landmarks. On recorded top finishes the
        // 15% and 75% crossings were 15% and 70% of the outside span respectively.
        internal double Progress => Math.Clamp(((Foot - LeadingEdge) / Span - .01) / .92, 0, 1);
    }

    private static Measurement Project(Measurement m, Shell shell)
    {
        // Express the fit in the locator's units for velocity tolerances and
        // post-stroke observation. The locator itself retains its own hint.
        double h = shell.Span * (.92 / .90), y = shell.Foot - .96 * h;
        return m with
        {
            Geometry = shell, Progress = shell.Progress, Height = h,
            TargetX = shell.RimX + Math.Sign(m.Bow) * .69 * (y - shell.Rim), TargetY = y,
            Bow = Math.Sign(m.Bow) * .19 * h, End = -Math.Sign(m.Bow) * .07 * h,
            Thickness = shell.Width / 1.2, FillTopFromCap = shell.LeadingEdge - y
        };
    }

    // Only the timing group uses color. Measure native pixels in a patch
    // tangent to the fitted tip, scaled with the shell, on either meter side.
    internal double? OpeningGreen(MeterPixels pixels, int width, int height, int stride, Measurement meter)
    {
        if (meter.Geometry is not { Span: >= 48 } shell || meter.Bow == 0) return null;
        double scale = shell.Span / 171, half = 11.5 * scale, above = 9.5 * scale, below = 11.5 * scale;
        double nx = 1 / Math.Sqrt(1 + .69 * .69), ny = -Math.Sign(meter.Bow) * .69 * nx;
        double hue = Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        double cx = meter.TargetX, cy = meter.TargetY;
        int radius = (int)Math.Ceiling(half * Math.Sqrt(2));
        if (cx < radius || cy < radius || cx + radius >= width || cy + radius >= height) return null;
        int total = 0, matches = 0;
        for (int y = (int)cy - radius; y <= (int)cy + radius; y++)
        for (int x = (int)cx - radius; x <= (int)cx + radius; x++)
        {
            double dx = x - cx, dy = y - cy, d = nx * dy - ny * dx;
            if (d < -above || d >= below || Math.Abs(nx * dx + ny * dy) >= half) continue;
            total++;
            if (MatchesCap(pixels, y * stride + x * 4, hue)) matches++;
        }
        return total > 0 ? (double)matches / total : null;
    }

    private Shell? _shell;
    private double? _lineFraction;
    private bool _lineMoved;
    private long _shellTicks;

    private void ClearShell()
    {
        _shell = null;
        _lineFraction = null;
        _lineMoved = false;
        _shellTicks = 0;
    }

    private readonly record struct Arc(double X, double Y, double Height, double Slope, double Bend, double Width)
    {
        internal double Center(double y)
        {
            double d = y - Y;
            return X + d * (Slope + Bend * d / Height);
        }
        internal double Tangent(double y) => Slope + 2 * Bend * (y - Y) / Height;
    }

    private readonly ref struct ShellImage(MeterPixels source, int width, int height, int stride)
    {
        private readonly MeterPixels pixels = source;
        private double At(double x, double y) => Pixel(pixels, width, height, stride, x, y).Luma;

        private double Rail(double predicted, double y, double half, int side)
        {
            double best = 0, edge = double.NaN;
            int radius = (int)Math.Ceiling(.72 * half);
            for (int j = -radius; j <= radius; j++)
            {
                double x = predicted + j;
                var inner = Pixel(pixels, width, height, stride, x - side * half * .29, y);
                if (inner.Chroma > 35 || inner.Luma is < 76 or > 130) continue;
                double ridge = At(x, y), outside = At(x + side * half * .20, y);
                double contrast = ridge - inner.Luma;
                if (contrast < 10 || ridge > 164) continue;
                double score = Math.Min(34, contrast) + Math.Clamp(ridge - outside, -8, 20) * .45
                    - Math.Abs(j) * 12 / half;
                if (score > best) { best = score; edge = x; }
            }
            return edge;
        }

        internal Arc? Fit(Measurement m)
        {
            int side = Math.Sign(m.Bow);
            double h = m.Height, b = m.Thickness;
            if (side == 0 || h < 50 || b < 5 || m.TargetY < 0 || m.TargetY + h * .93 >= height) return null;
            pixels.Queue(m.TargetX, m.TargetY, .40 * h, .16 * h, 1.14 * h);
            // Least squares for x = a + b*z + c*z² about the middle of the rail.
            double s1 = 0, s2 = 0, s3 = 0, s4 = 0, x0 = 0, x1 = 0, x2 = 0;
            int count = 0;
            Span<double> widths = stackalloc double[15];
            for (int i = 0; i < widths.Length; i++)
            {
                double t = .17 + i * .052, y = m.TargetY + t * h;
                double expected = m.TargetX + side * h * t * (.69 - .76 * t);
                double slope = side * (.69 - 1.52 * t), scale = Math.Sqrt(1 + slope * slope);
                double half = b * .60 * scale;
                double left = Rail(expected - half, y, half, -1), right = Rail(expected + half, y, half, 1);
                double span = (right - left) / scale;
                if (!double.IsFinite(span) || span < .89 * b || span > 1.53 * b ||
                    left < 1 || right >= width - 1) continue;
                widths[count++] = span;
                double z = t - .5, z2 = z * z, center = (left + right) / 2;
                s1 += z; s2 += z2; s3 += z2 * z; s4 += z2 * z2;
                x0 += center; x1 += z * center; x2 += z2 * center;
            }
            if (count < 7) return null;
            double a = s2 - s1 * s1 / count, cross = s3 - s1 * s2 / count, c = s4 - s2 * s2 / count;
            double det = a * c - cross * cross;
            if (det < .0005) return null;
            double r1 = x1 - s1 * x0 / count, r2 = x2 - s2 * x0 / count;
            double slopeFit = (c * r1 - cross * r2) / det, curve = (a * r2 - cross * r1) / det;
            if (-side * curve / h is < .56 or > 1.04 || Math.Abs(slopeFit / h) > .22) return null;
            widths[..count].Sort();
            return new((x0 - slopeFit * s1 - curve * s2) / count, m.TargetY + .5 * h, h,
                slopeFit / h, curve / h, widths[count / 2]);
        }

        private double Cross(Arc arc, double y, double fraction)
        {
            double k = arc.Tangent(y), u = arc.Width * fraction / Math.Sqrt(1 + k * k);
            return At(arc.Center(y) + u, y - k * u);
        }

        // The shell has a narrow ridge against a shadow across each end. Require
        // support across the tilted end, including shoulders outside the white fill.
        internal double? Rim(Arc arc, double guess)
        {
            double best = 0;
            double? edge = null;
            int radius = (int)Math.Ceiling(arc.Width * .65);
            for (int j = -radius; j <= radius; j++)
            {
                double y = guess + j;
                if (y < 1 || y >= height - 1 ||
                    Cross(arc, y + 1, -.47) > 155 && Cross(arc, y + 1, .47) > 155) continue;
                double score = 0;
                int support = 0;
                for (int i = -3; i <= 3; i++)
                {
                    double u = i * .115;
                    double ridge = Cross(arc, y, u);
                    double outside = Cross(arc, y - 1.6, u);
                    if (ridge < 112 || ridge - outside < 9) continue;
                    score += Math.Min(46, ridge - outside);
                    support++;
                }
                if (support < 4) continue;
                score -= 32 * Math.Abs(j) / radius;
                if (score > best) { best = score; edge = y; }
            }
            return edge;
        }

        internal double? Marker(Arc arc, double top, double span)
        {
            int count = 0;
            double sum = 0;
            for (double y = top + .055 * span; y < top + .24 * span; y++)
            {
                if (Cross(arc, y, -.45) < 150 || Cross(arc, y, .45) < 150 ||
                    Cross(arc, y, 0) < 150 || Cross(arc, y, -.25) < 145 || Cross(arc, y, .25) < 145) continue;
                sum += y;
                count++;
            }
            return count >= 2 && count <= .42 * arc.Width ? sum / count : null;
        }

        private double Strip(Arc arc, double y)
        {
            double k = arc.Tangent(y), dx = .09 * arc.Width / Math.Sqrt(1 + k * k);
            double x = arc.Center(y);
            return (BilinearLuma(pixels, width, height, stride, x, y) * 2 +
                BilinearLuma(pixels, width, height, stride, x + dx, y - k * dx) +
                BilinearLuma(pixels, width, height, stride, x - dx, y + k * dx)) / 4;
        }

        private bool InnerRails(Arc arc, double y, out double darker)
        {
            double left = Cross(arc, y, -.37), right = Cross(arc, y, .37);
            darker = Math.Min(left, right);
            return darker <= 135 && Math.Max(left, right) <= 164;
        }

        internal double? Foot(Arc arc, double guess)
        {
            // At the lower rim the white core ends between the two gray rails.
            // Inspect the inside as well as the outside of the edge. A bright
            // baseline on the court below the meter must not extend the shell.
            double best = 0;
            double? foot = null;
            int radius = (int)Math.Ceiling(arc.Width * .52);
            for (int j = -radius; j <= radius; j++)
            {
                double y = Math.Round(guess) + j;
                if (y >= height - 1) continue;
                double inner = Strip(arc, y - 2);
                if (inner < 152 || Pixel(pixels, width, height, stride, arc.Center(y - 2), y - 2).Chroma > 44) continue;
                double a = Strip(arc, y), b = Strip(arc, y + 1);
                if (a < 148 || b >= 148 || a - b < 4) continue;
                if (!InnerRails(arc, y - 3, out _)) continue;
                double score = Math.Min(50, inner - b) - Math.Abs(j) * 24 / radius;
                if (score > best) { best = score; foot = y + (a - 148) / (a - b); }
            }
            return foot ?? BrightFloorFoot(arc, guess, radius);
        }

        private double? BrightFloorFoot(Arc arc, double guess, int radius)
        {
            // Over bright hardwood the core can stay above 148 all the way
            // into the court. Find the first tilted cross-section where both
            // gray rails end and the neutral core gives way to colored floor.
            for (int j = -radius; j <= radius; j++)
            {
                double y = Math.Round(guess) + j;
                if (y >= height - 2 || !InnerRails(arc, y - 3, out double darker)) continue;
                double end = Math.Min(Cross(arc, y, -.37), Cross(arc, y, .37));
                if (end <= 135 || end - darker < 22) continue;
                var inside = Pixel(pixels, width, height, stride, arc.Center(y - 2), y - 2);
                var outside = Pixel(pixels, width, height, stride, arc.Center(y + 2), y + 2);
                if (inside.Chroma <= 44 && Strip(arc, y - 2) >= 152 &&
                    outside.Chroma > 44 && outside.Luma >= 148) return y;
            }
            return null;
        }

        internal double? Leading(Arc arc, double top, double foot)
        {
            // Walk UP from the foot. A detached white line, even when brilliantly
            // lit, cannot start a run. The fill must be flanked by unlit rails.
            int start = -1, lit = 0;
            int gap = Math.Max(1, (int)Math.Round(.095 * arc.Width));
            for (int y = (int)Math.Round(foot); y > top; y--)
            {
                if (start == -1 ? foot - y > .32 * arc.Width : start - y > gap + 1) break;
                if (Cross(arc, y, -.37) > 146 && Cross(arc, y, .37) > 146) continue;
                var center = Pixel(pixels, width, height, stride, arc.Center(y), y);
                if (center.Chroma > 44 || center.Luma < 130 || Strip(arc, y) < 143) continue;
                start = y;
                lit++;
            }
            if (lit < 4 || lit < .77 * (foot - start)) return null;
            double low = Strip(arc, start - 1), high = Strip(arc, start);
            return low < 143 && high - low >= 8 ? start - 1 + (143 - low) / (high - low) : start;
        }
    }

    internal Shell? ReadShell(MeterPixels pixels, int width, int height, int stride, Measurement m, long ticks)
    {
        var image = new ShellImage(pixels, width, height, stride);
        if (image.Fit(m) is not { } arc) return null;
        var top = image.Rim(arc, m.TargetY - .02 * m.Height);
        var foot = image.Foot(arc, m.TargetY + .96 * m.Height);
        if (foot is not { } bottom) return null;
        bool continuous = _shell is { } prior && ticks > _shellTicks &&
            ticks - _shellTicks <= System.Diagnostics.Stopwatch.Frequency * .07 &&
            Math.Sign(arc.Bend) == Math.Sign(prior.Curvature) && arc.Width / prior.Width is > .79 and < 1.26;
        if (!continuous) { _lineFraction = null; _lineMoved = false; }
        if (continuous && _shell is { } previous &&
            (top is null || Math.Abs(bottom - top.Value - previous.Span) > .28 * arc.Width &&
                Math.Abs(arc.Width / previous.Width - 1) < .04))
            top = bottom - previous.Span;
        if (top is not { } rim || (bottom - rim) / m.Height is < .87 or > 1.11) return null;
        double span = bottom - rim;
        double? parked = null;
        if (!_lineMoved && image.Marker(arc, rim, span) is { } line)
        {
            double fraction = (line - rim) / span;
            if (_lineFraction is { } last && Math.Abs(fraction - last) * span < .09 * arc.Width)
            {
                // A second stationary observation supports the physical rim during
                // zoom. A moving tick immediately loses its vote.
                span = (span + (bottom - line) / (1 - last)) / 2;
                parked = line;
            }
            else if (_lineFraction is { } priorFraction && Math.Abs(fraction - priorFraction) * span > .16 * arc.Width)
                _lineMoved = true;
            _lineFraction = fraction;
        }
        else _lineFraction = null;
        if (continuous && Math.Abs(span - _shell!.Value.Span) < arc.Width * .14)
            span = .65 * _shell.Value.Span + .35 * span;
        if (image.Leading(arc, bottom - span, bottom) is not { } leading) return null;
        _shellTicks = ticks;
        return _shell = new Shell(arc.Center(bottom - span), bottom - span, bottom, arc.Width, arc.Bend, leading, parked);
    }
}
