namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    // The locator only supplies a search corridor. The two rails and foot
    // locate the fixed artwork in this picture, including during a camera pan.
    internal readonly record struct Shell(double RimX, double Rim, double Foot, double Width, double Curvature,
        double LeadingEdge, double? ParkedLine)
    {
        internal double Span => Foot - Rim;
        internal double Progress => NbaMeterGeometry.FillFraction(Foot - LeadingEdge, Span);
    }

    private static Measurement Project(Measurement m, Shell shell)
    {
        // Express the fit in the locator's units for velocity tolerances and
        // post-stroke observation. The locator itself retains its own hint.
        double h = new NbaMeterGeometry(shell.Span, shell.Width).RibbonHeight, y = shell.Foot - .96 * h;
        return m with
        {
            Geometry = shell, MeasuredFill = true, FootOffsetPx = 0, Progress = shell.Progress, Height = h,
            TargetX = shell.RimX + Math.Sign(m.Bow) * .69 * (y - shell.Rim), TargetY = y,
            Bow = Math.Sign(m.Bow) * .19 * h, End = -Math.Sign(m.Bow) * .07 * h,
            Thickness = shell.Width / 1.2, FillTopFromCap = shell.LeadingEdge - y
        };
    }

    // Only the window label uses color. Measure native pixels in a patch
    // tangent to the fitted tip, scaled with the shell, on either meter side.
    internal double? OpeningGreen(MeterPixels pixels, int width, int height, int stride, Measurement meter)
    {
        if (!meter.MeasuredFill || meter.Bow == 0) return null;
        // A verified shell fixes the sampling patch even when the cap shrinks,
        // disappears or overlaps a court line. Only a provisional flat ribbon
        // without a shell can supply a separate observed color location.
        var tip = meter.Geometry.HasValue ? null : meter.VisibleCap;
        if (meter.Geometry is null && !tip.HasValue) return null;
        double span = meter.TravelPx;
        if (!double.IsFinite(span) || span < 48) return null;
        double scale = span / NbaMeterGeometry.CurveSpan1440, half = 11.5 * scale, above = 9.5 * scale, below = 11.5 * scale;
        double nx = 1 / Math.Sqrt(1 + .69 * .69), ny = -Math.Sign(meter.Bow) * .69 * nx;
        double hue = Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        double cx = tip?.X ?? meter.TargetX, cy = tip?.Y ?? meter.TargetY;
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
        if (total == 0 || matches == 0 && meter.Geometry is null) return null;
        return (double)matches / total;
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

    // Both mirrored sides share the same centerline. At 1440p the maximum
    // bow is 79.25 pixels below the rim and the rail center radius is 122.
    // Only the translation and reflection can vary from frame to frame.
    private readonly record struct Arc(double X, double Y, int Side, NbaMeterGeometry Shape)
    {
        internal double Width => Shape.RailWidth;
        private double Radius => 122 * Shape.Scale;
        private double Horizontal(double y)
        {
            double dy = y - Y;
            return Math.Sqrt(Math.Max(1, Radius * Radius - dy * dy));
        }
        internal double Center(double y) => X + Side * (Horizontal(y) - Radius);
        internal double Tangent(double y) => -Side * (y - Y) / Horizontal(y);
        internal double Bend => -Side * Shape.Span / (2 * Radius);
        internal double Foot => Y + (NbaMeterGeometry.CurveSpan1440 - 79.25) * Shape.Scale;
        internal double Rim => Foot - Shape.Span;
        internal Arc Move(double dx, double dy) => this with { X = X + dx, Y = Y + dy };
    }

    private readonly ref struct ShellImage(MeterPixels source, int width, int height, int stride, NbaMeterSettings settings)
    {
        private readonly MeterPixels pixels = source;
        private readonly double hue = Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        private double At(double x, double y) => Pixel(pixels, width, height, stride, x, y).Luma;

        private double Rail(double predicted, double y, double half, int side)
        {
            double best = 0, edge = double.NaN;
            int radius = (int)Math.Ceiling(.72 * half);
            for (int j = -radius; j <= radius; j++)
            {
                double x = predicted + j;
                var inner = Pixel(pixels, width, height, stride, x - side * half * .29, y);
                // Beside a large green window the rim is still brighter than
                // the window's own color, so those rows locate the rail too.
                bool window = inner.Chroma > 60 && MatchesCap(pixels, PixelOffset(width, height, stride, x - side * half * .29, y), hue, settings.ColorToleranceDegrees);
                if (!window && inner.Chroma > 35 || inner.Luma is < 76 or > 130) continue;
                double ridge = At(x, y), outside = At(x + side * half * .20, y);
                double contrast = ridge - inner.Luma;
                if (contrast < 10 || ridge > 164) continue;
                double score = Math.Min(34, contrast) + Math.Clamp(ridge - outside, -8, 20) * .45
                    - Math.Abs(j) * 12 / half;
                if (score > best) { best = score; edge = x; }
            }
            return edge;
        }

        internal Arc? Anchor(double targetX, double targetY, int side, NbaMeterGeometry shape)
        {
            if (Locate(targetX, targetY, side, shape) is not { } arc ||
                Foot(arc, arc.Foot) is not { } bottom || bottom < shape.Span ||
                Math.Abs(bottom - arc.Foot) > .35 * shape.RailWidth) return null;
            return arc.Move(0, bottom - arc.Foot);
        }

        private Arc? Locate(double targetX, double targetY, int side, NbaMeterGeometry shape)
        {
            double span = shape.Span, widthPx = shape.RailWidth;
            double bottom = targetY + .96 * shape.RibbonHeight;
            if (side == 0 || widthPx < 5 || bottom - span < 0 || bottom >= height) return null;
            pixels.Queue(targetX, bottom - span, .42 * span, .16 * span, 1.18 * span);
            // The bright strip supplies a rough starting position. Find the
            // screen translation supported by both rails. Never fit scale,
            // curvature or the top edge to the colored blob or white tick.
            var seed = new Arc(targetX + side * 28 * shape.Scale,
                bottom - span + 79.25 * shape.Scale, side, shape);
            double s = 0, ss = 0, e = 0, es = 0;
            int count = 0;
            for (int i = 0; i < 15; i++)
            {
                double y = bottom - span * (.83 - i * .052);
                double expected = seed.Center(y), slope = seed.Tangent(y);
                double half = widthPx * .5 * Math.Sqrt(1 + slope * slope);
                double left = Rail(expected - half, y, half, -1), right = Rail(expected + half, y, half, 1);
                if (!double.IsFinite(left + right) || left < 1 || right >= width - 1 ||
                    (right - left) / (2 * half) is < .75 or > 1.27) continue;
                double residual = (left + right) * .5 - expected;
                s += slope; ss += slope * slope;
                e += residual; es += residual * slope;
                count++;
            }
            double det = count * ss - s * s;
            if (count < 7 || det < .025 * count * count) return null;
            double dy = (s * e - count * es) / det, dx = (e + s * dy) / count;
            if (Math.Abs(dy) > widthPx * .65 || Math.Abs(dx) > widthPx * .60) return null;
            return seed.Move(dx, dy);
        }

        private double Cross(Arc arc, double y, double fraction)
        {
            double k = arc.Tangent(y), u = arc.Width * fraction / Math.Sqrt(1 + k * k);
            return At(arc.Center(y) + u, y - k * u);
        }

        // A bright green window beside the fill is not the white marker.
        private bool Colored(Arc arc, double y, double fraction)
        {
            double k = arc.Tangent(y), u = arc.Width * fraction / Math.Sqrt(1 + k * k);
            return Pixel(pixels, width, height, stride, arc.Center(y) + u, y - k * u).Chroma > 60;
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

        // A rail is neutral gray. Where it ends, the court shows instead: bright
        // wood, or a painted line of any brightness.
        private double PastRail(Arc arc, double y) => Math.Min(PastRail(arc, y, -.37), PastRail(arc, y, .37));
        private double PastRail(Arc arc, double y, double fraction)
        {
            double k = arc.Tangent(y), u = arc.Width * fraction / Math.Sqrt(1 + k * k);
            var pixel = Pixel(pixels, width, height, stride, arc.Center(y) + u, y - k * u);
            return pixel.Chroma > 44 ? 255 : pixel.Luma;
        }

        private double? BrightFloorFoot(Arc arc, double guess, int radius)
        {
            // Over bright hardwood the core can stay above 148 all the way
            // into the court. Find the first tilted cross-section where both
            // gray rails end. On a pale stripe the fill and the surface can
            // both be white, but the contrast across the channel disappears.
            for (int j = -radius; j <= radius; j++)
            {
                double y = Math.Round(guess) + j;
                if (y >= height - 2 || !InnerRails(arc, y - 3, out double darker)) continue;
                double end = PastRail(arc, y);
                if (end <= 135 || end - darker < 22) continue;
                var inside = Pixel(pixels, width, height, stride, arc.Center(y - 2), y - 2);
                var outside = Pixel(pixels, width, height, stride, arc.Center(y + 2), y + 2);
                if (inside.Chroma > 44 || Strip(arc, y - 2) < 152 || outside.Luma < 148) continue;
                if (outside.Chroma > 44) return y - .5;
                double beyond = PastRail(arc, y + 2);
                if (beyond > 135 && Strip(arc, y + 2) - beyond < 18 &&
                    Strip(arc, y - 3) - darker > 36) return y - .5;
            }
            return null;
        }

        internal double? Leading(Arc arc, double top, double foot)
        {
            // Walk UP from the foot. A detached white line, even when brilliantly
            // lit, cannot start a run. The fill must be flanked by unlit rails.
            int start = -1, lit = 0, pending = -1;
            int gap = Math.Max(1, (int)Math.Round(.095 * arc.Width));
            int markerGap = Math.Max(gap, (int)Math.Ceiling(.54 * arc.Width));
            // The dark border and one lit shoulder can precede the first
            // full marker row. Only a two-rail marker may bridge that gap.
            int markerSearch = gap + Math.Max(1, (int)Math.Ceiling(.08 * arc.Width));
            bool marker = false;
            int lastLeft = int.MaxValue, lastRight = int.MaxValue;
            for (int y = (int)Math.Round(foot), rim = (int)Math.Floor(top); y >= rim; y--)
            {
                if (start == -1 ? foot - y > .32 * arc.Width : start - y > (marker ? markerGap : markerSearch) + 1) break;
                var center = Pixel(pixels, width, height, stride, arc.Center(y), y);
                if (center.Chroma > 44 || center.Luma < 130 || Strip(arc, y) < 143) continue;
                bool left = Cross(arc, y, -.37) > 146 && !Colored(arc, y, -.37);
                bool right = Cross(arc, y, .37) > 146 && !Colored(arc, y, .37);
                if (left || right)
                {
                    // A bright shoulder at the foot can leave an isolated row below
                    // the real strip. Discard the false start and search again within
                    // the original foot window. Never bridge a gap in an established run.
                    if (lit is > 0 and < 4 && left != right && start - y > gap)
                    {
                        start = -1;
                        lit = 0;
                    }
                    // A tilted marker can cross the two rails one row apart.
                    // A single bright shoulder cannot connect a detached tip.
                    if (left) lastLeft = y;
                    if (right) lastRight = y;
                    marker |= lit >= 4 && lastLeft <= y + 1 && lastRight <= y + 1;
                    pending = -1;
                    continue;
                }
                if (!marker && start >= 0 && start - y > gap + 1) break;
                if (marker)
                {
                    if (pending != y + 1) { pending = y; continue; }
                    marker = false;
                    pending = -1;
                    lit++;
                }
                start = y;
                lit++;
            }
            if (lit < 4 || lit < .77 * (foot - start)) return null;
            double low = Strip(arc, start - 1), high = Strip(arc, start);
            return low < 143 && high - low >= 8 ? start - 1 + (143 - low) / (high - low) : start;
        }
    }

    internal Shell? ReadShell(MeterPixels pixels, int width, int height, int stride, Measurement m, long ticks, double? previousProgress = null, double elapsedMs = 0)
    {
        if (!SelectGeometry(width, height)) return null;
        var shape = _shape;
        var image = new ShellImage(pixels, width, height, stride, settings);
        if (image.Anchor(m.TargetX, m.TargetY, Math.Sign(m.Bow), shape) is not { } arc) return null;
        double bottom = arc.Foot, rim = arc.Rim;
        if (image.Leading(arc, rim, bottom) is not { } leading) return null;
        if (previousProgress is { } previous)
        {
            double rise = NbaMeterGeometry.FillFraction(bottom - leading, shape.Span) - previous;
            var view = settings.Viewport;
            if (rise < 1 / shape.Span || rise > .006 * elapsedMs + 2 / shape.Span ||
                arc.Center(rim) < view.Left * width || arc.Center(rim) >= (view.Left + view.Width) * width ||
                rim < view.Top * height || bottom >= (view.Top + view.Height) * height) return null;
        }
        bool continuous = _shell is { } prior && ticks > _shellTicks &&
            ticks - _shellTicks <= System.Diagnostics.Stopwatch.Frequency * .07 &&
            Math.Sign(arc.Bend) == Math.Sign(prior.Curvature) && prior.Width == shape.RailWidth;
        if (!continuous) { _lineFraction = null; _lineMoved = false; }
        // The marker is diagnostic evidence only. It never changes the rim,
        // the length of the sweep or the measured white fill.
        double? parked = null;
        if (!_lineMoved && image.Marker(arc, rim, shape.Span) is { } line)
        {
            double fraction = (line - rim) / shape.Span;
            if (_lineFraction is { } last && Math.Abs(fraction - last) * shape.Span < .09 * arc.Width)
                parked = line;
            else if (_lineFraction is { } prev && Math.Abs(fraction - prev) * shape.Span > .16 * arc.Width)
                _lineMoved = true;
            _lineFraction = fraction;
        }
        else _lineFraction = null;
        _shellTicks = ticks;
        return _shell = new Shell(arc.Center(rim), rim, bottom, shape.RailWidth, arc.Bend, leading, parked);
    }
}
