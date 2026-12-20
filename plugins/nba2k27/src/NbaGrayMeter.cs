using System.Diagnostics;
using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    private Measurement? _grayCandidate;
    private long _grayCandidateTicks;
    private bool _grayNeedsClear;
    internal (long Ticks, Measurement Meter)? ConfirmedGrayOpening { get; private set; }

    private Measurement? FindGrayMeter(MeterPixels pixels, int width, int height, int stride,
        VisionCrop initial, long captureTicks)
    {
        var prior = _grayCandidate;
        var area = prior is { } nearby ? Expand(nearby.Bounds, 1) : initial;
        bool searchedViewport = area == settings.Viewport;
        var found = SearchGray(pixels, width, height, stride, area);
        if (found is { } local && prior is null && initial != settings.Viewport)
        {
            // Retain the second sampling alignment for a partially filled
            // ribbon. A known torso only needs the second pass inside its box.
            var wide = SearchGray(pixels, width, height, stride,
                _poseArea.HasValue ? initial : settings.Viewport, viewportGrid: true);
            if (wide is { } other && !SameCap(local, other))
            {
                if (!SameStrip(local, other)) Ambiguous = true;
                else if (other.Score > local.Score) found = other;
            }
            if (Ambiguous) found = null;
        }
        if (found is null && !Ambiguous && prior.HasValue)
        {
            found = SearchGray(pixels, width, height, stride, settings.Viewport);
            searchedViewport = true;
        }
        if (found is { } gray)
        {
            double verifiedHeight = Rails?.HeightPx ?? (_sessionMeasuredFill ? _sessionHeight : 0);
            found = AlignGrayFill(gray, verifiedHeight, height);
            if (ReadShell(pixels, width, height, stride, found.Value, captureTicks) is { } shell)
                found = found.Value with { Geometry = shell };
        }
        long priorTicks = _grayCandidateTicks;
        _grayCandidate = found;
        _grayCandidateTicks = captureTicks;
        if (found is not { } current) { _grayNeedsClear = false; return null; }
        // A tiny colored tip can disappear again while the same white strip
        // keeps rising. A recent measured strip can confirm the first gray
        // frame, but an outline, a jump or an implausible rise cannot.
        if (prior is null && _previous is { MeasuredFill: true } strip && _lastMeasurementTicks > 0)
        {
            double elapsed = (captureTicks - _lastMeasurementTicks) * 1000d / Stopwatch.Frequency;
            double rise = current.Progress - strip.Progress;
            if (elapsed is > 0 and <= 70 && strip.Score >= .65 && current.Score >= .80 &&
                Math.Sign(strip.Bow) == Math.Sign(current.Bow) && current.Height / strip.Height is >= .85 and <= 1.18 &&
                current.Thickness / strip.Thickness is >= .75 and <= 1.35 &&
                NearStrip(current, strip) &&
                rise >= 1 / strip.Height && rise <= .006 * elapsed + 2 / strip.Height)
            {
                HasRailIdentity = true;
                _grayNeedsClear = false;
                return current;
            }
        }
        if (prior is not { } last || Math.Sign(current.Bow) != Math.Sign(last.Bow) ||
            current.Height / last.Height is < .85 or > 1.18)
        {
            _grayNeedsClear = current.Progress >= .65;
            return null;
        }
        // A still HUD symbol or the end of the previous shot cannot establish a new meter.
        bool continuing = _previous is { MeasuredFill: true } tracked && SameCap(tracked, last);
        bool jumped = Math.Abs(current.TargetX - last.TargetX) > last.Height * .55 ||
            Math.Abs(current.TargetY - last.TargetY) > last.Height * .42;
        if (jumped || Math.Abs(current.Bounds.Left - last.Bounds.Left) > .08 ||
            Math.Abs(current.Bounds.Top - last.Bounds.Top) > .08)
        {
            // A camera move shifts the whole meter. Confirm a unique shape
            // and continuous fill before carrying timing across that shift.
            double elapsed = (captureTicks - priorTicks) * 1000d / Stopwatch.Frequency;
            double rise = current.Progress - last.Progress;
            bool matches = continuing && elapsed is > 0 and <= 70 &&
                last.Score >= .85 && current.Score >= .85 &&
                current.Thickness / last.Thickness is >= .8 and <= 1.25 &&
                rise >= 1.5 / last.Height && rise <= .006 * elapsed + 2 / last.Height;
            if (matches && !searchedViewport)
            {
                var wide = SearchGray(pixels, width, height, stride, settings.Viewport);
                if (Ambiguous) { _grayCandidate = null; return null; }
                matches = wide is { } only && SameCap(only, current);
            }
            if (matches) current = current with { ConfirmedRelocation = true };
            else if (jumped)
            {
                _grayNeedsClear = current.Progress >= .65;
                return null;
            }
        }
        if (_grayNeedsClear || !continuing && (last.Progress >= .65 || current.Progress - last.Progress < 1.5 / last.Height))
            return null;
        // Release the opening measurement only once the next frame has
        // confirmed both the same rails and a rising fill.
        if (!continuing && priorTicks > 0 && priorTicks < captureTicks)
            ConfirmedGrayOpening = (priorTicks, last.Geometry is { } geometry ? Project(last, geometry) : last);
        HasRailIdentity = true;
        return current;
    }

    private static bool NearStrip(Measurement candidate, Measurement strip) =>
        Math.Abs(candidate.TargetX - strip.TargetX) <= .35 * strip.Height &&
        Math.Abs(candidate.TargetY - strip.TargetY) <= .30 * strip.Height;

    // Ignore weak color clutter outside the known strip. Still check
    // measured fill against the tracked rails.
    internal static bool UnrelatedOutline(Measurement candidate, Measurement? previous) =>
        !candidate.MeasuredFill && candidate.Score < .65 &&
        previous is { MeasuredFill: true, InferredCap: true, Score: >= .80, Progress: >= .15 } strip &&
        !NearStrip(candidate, strip);

    // Two searches of the same frame can fit different heights to a fading
    // tip. Require BOTH ends of the measured white strip to coincide in the
    // image before treating these as duplicate fits. Never bridge frames here.
    internal static bool SameStrip(Measurement a, Measurement b)
    {
        if (!a.MeasuredFill || !b.MeasuredFill || a.FillTopFromCap is not { } edgeA ||
            b.FillTopFromCap is not { } edgeB || Math.Sign(a.Bow) != Math.Sign(b.Bow) ||
            Math.Min(a.Height, b.Height) < .85 * Math.Max(a.Height, b.Height)) return false;
        double radius = .3 * Math.Min(a.Thickness, b.Thickness);
        static double X(Measurement m, double t) => m.TargetX + 4 * m.Bow * t * (1 - t) + m.End * t;
        return double.Hypot(X(a, .96) - X(b, .96), a.TargetY - b.TargetY + .96 * (a.Height - b.Height)) <= radius &&
            double.Hypot(X(a, edgeA / a.Height) - X(b, edgeB / b.Height), a.TargetY - b.TargetY + edgeA - edgeB) <= radius;
    }

    // Gray detection starts at the foot of the lit strip. Keep both observed ends of
    // that strip fixed when aligning the inferred tip with a verified rail length.
    internal static Measurement AlignGrayFill(Measurement meter, double verifiedHeight, int pictureHeight)
    {
        meter = meter with { InferredCap = true };
        if (verifiedHeight <= 0 || Math.Abs(meter.Height / verifiedHeight - 1) > .08 ||
            meter.FillTopFromCap is not { } edge) return meter;
        double shift = .96 * (meter.Height - verifiedHeight);
        double tip = meter.TargetY + shift;
        if (tip < 0 || tip >= pictureHeight) return meter;
        double top = Math.Max(0, tip - meter.Thickness) / pictureHeight;
        double bottom = meter.Bounds.Top + meter.Bounds.Height;
        if (bottom <= top) return meter;
        double scale = verifiedHeight / meter.Height;
        return meter with
        {
            TargetY = tip, Height = verifiedHeight, Bow = meter.Bow * scale, End = meter.End * scale,
            Bounds = meter.Bounds with { Top = top, Height = bottom - top },
            FillTopFromCap = edge - shift, Progress = CurvedProgress(verifiedHeight, edge - shift)
        };
    }

    private readonly List<(double X, double Y, int Height, double MeanWidth)> _graySeeds = [];

    private Measurement? SearchGray(MeterPixels pixels, int width, int height, int stride, VisionCrop area,
        bool viewportGrid = false)
    {
        var viewport = settings.Viewport;
        int step = Math.Max(1, height / 420);
        int left = (int)(Math.Max(viewport.Left, area.Left) * width);
        int top = (int)(Math.Max(viewport.Top, area.Top) * height);
        if (viewportGrid && area != viewport)
            AlignSeeds(viewport, width, height, step, ref left, ref top);
        else if (_previous is null && _grayCandidate is null && _poseArea == area && area != viewport)
            AlignSeeds(AcquisitionArea ?? viewport, width, height, step, ref left, ref top);
        int right = (int)(Math.Min(viewport.Left + viewport.Width, area.Left + area.Width) * width);
        int bottom = (int)(Math.Min(viewport.Top + viewport.Height, area.Top + area.Height) * height);
        int cols = (right - left) / step, rows = (bottom - top) / step;
        if (cols < 2 || rows < 2) return null;
        int count = cols * rows;
        if (_mask.Length < count) { _mask = new bool[count]; _queue = new int[count]; }
        // Seed from the connected bright interior. Large neutral surfaces have no
        // paired gray edges and need not enter the component search.
        for (int y = 0; y < rows; y++)
        {
            int row = y * cols, run = 0, pos = (top + y * step) * stride + left * 4;
            for (int x = 0; x <= cols; x++, pos += 4 * step)
            {
                bool lit = false;
                if (x < cols)
                {
                    if (pixels.Classified) lit = (pixels.FlagsAt(left + x * step, top + y * step) & 2) != 0;
                    else
                    {
                        int b = pixels[pos], g = pixels[pos + 1], r = pixels[pos + 2];
                        int low = Math.Min(b, Math.Min(g, r));
                        lit = low >= 148 && Math.Max(b, Math.Max(g, r)) - low < 22;
                    }
                    _mask[row + x] = lit;
                }
                if (lit) { run++; continue; }
                if (run * step > height * .035) Array.Clear(_mask, row + x - run, run);
                run = 0;
            }
        }

        _graySeeds.Clear();
        for (int start = 0; start < count; start++)
        {
            if (!_mask[start]) continue;
            var blob = ReadComponent(start, cols, rows);
            int w = (blob.MaxX - blob.MinX + 1) * step, h = (blob.MaxY - blob.MinY + 1) * step;
            if (blob.Count < 3 || h < 2 * step || h > height * .38 || w > height * .12 || w > 2 * h) continue;
            double meanWidth = (double)blob.Count * step * step / h;
            if (meanWidth < 1 || meanWidth > height * .032) continue;
            int footCount = 0;
            double footX = 0;
            for (int k = 0; k < blob.Count; k++)
            {
                int p = _queue[k];
                if (p / cols < blob.MaxY - 1) continue;
                footX += p % cols; footCount++;
            }
            double xEnd = left + step * footX / footCount, yEnd = top + step * blob.MaxY;
            _graySeeds.Add((xEnd, yEnd, h, meanWidth));
        }

        bool screened = ScreenGray(pixels, height);
        if (pixels.Classified && !screened)
        {
            foreach (var (xEnd, yEnd, h, meanWidth) in _graySeeds)
            {
                double max = Math.Min(Math.Min(height * .38, yEnd), h / .055);
                double extent = Math.Min(max, Math.Max(KnownGrayHeight * 1.05, meanWidth * 18 * 1.12));
                if (extent >= Math.Max(height * .035, h / 1.05))
                    pixels.Queue(xEnd, yEnd, extent * .32, extent * .94, extent * .06);
            }
        }

        Measurement? best = null;
        Span<VisionBand> local = stackalloc VisionBand[MaxGrayFits];
        for (int k = 0; k < _graySeeds.Count; k++)
        {
            var (xEnd, yEnd, h, meanWidth) = _graySeeds[k];
            int start = 0, fits, refine;
            if (screened) (start, fits, refine) = _ranges[k];
            else fits = GrayBands(xEnd, yEnd, h, meanWidth, height, local, out refine);
            var candidate = FitGray(pixels, width, height, stride, h, meanWidth, step,
                screened ? _bands.AsSpan(start, fits) : local[..fits], refine, screened ? _scores.AsSpan(start, fits) : default);
            if (candidate is not { } meter) continue;
            if (meter.TargetX < viewport.Left * width || meter.TargetX >= (viewport.Left + viewport.Width) * width ||
                meter.TargetY < viewport.Top * height) continue;
            if (best is { } other && !SameCap(meter, other) && !SameStrip(meter, other))
            { Ambiguous = true; return null; }
            if (best is null || meter.Score > best.Value.Score) best = meter;
        }
        return best;
    }

    private double KnownGrayHeight => _grayCandidate?.Height ?? Rails?.HeightPx ?? (_sessionMeasuredFill ? _sessionHeight : 0);

    private const int MaxGrayFits = 9 * 2 * 3;

    private int GrayBands(double xEnd, double yEnd, double fillHeight, double meanWidth, int height,
        Span<VisionBand> bands, out int refine)
    {
        double known = KnownGrayHeight;
        double estimated = meanWidth * 18;
        ReadOnlySpan<double> heights = [known, known * 1.05, known * .95, estimated, estimated * .9, estimated * 1.12, estimated * .8];
        ReadOnlySpan<double> refinements = [known * 1.025, known * .975];
        int count = 0;
        refine = 0;
        for (int i = 0; i < heights.Length + refinements.Length; i++)
        {
            if (i == heights.Length) refine = count;
            double h = i < heights.Length ? heights[i] : refinements[i - heights.Length];
            if (h < height * .035 || h > height * .38 || fillHeight > h * 1.05 || fillHeight < h * .055 || yEnd < h) continue;
            double bar = Rails is { } saved && Math.Abs(h / saved.HeightPx - 1) <= .08 ? saved.ThicknessPx : h / 8.4;
            for (int side = -1; side <= 1; side += 2)
            {
                // The bottom of the curved strip is slightly past the tip on the horizontal axis.
                double center = xEnd + side * .04 * h, y = yEnd - .96 * h;
                foreach (double shift in (ReadOnlySpan<double>)[0, -.18, .18])
                {
                    double x = center + shift * bar;
                    bands[count++] = new(x, y, h, side*.19*h, -side*.07*h, bar);
                }
            }
        }
        return count;
    }

    private Measurement? FitGray(MeterPixels pixels, int width, int height, int stride, double fillHeight, double meanWidth,
        int step, ReadOnlySpan<VisionBand> bands, int refine, ReadOnlySpan<VisionBandResult> scores)
    {
        Measurement? best = null;
        double bestFit = double.NegativeInfinity;
        double known = KnownGrayHeight;
        double reference = known > 0 ? known : meanWidth * 18;
        for (int i=0; i<bands.Length; i++)
        {
            // Preserve the CPU rule that only a validated fit may enter refinement.
            if (i == refine && (known <= 0 || !best.HasValue)) break;
            if (!scores.IsEmpty && !PossibleFill(scores[i])) continue;
            var (x,y,h,bow,_,bar) = bands[i];
            int side = Math.Sign(bow);
            if (!HasGrayEdges(pixels, width, height, stride, x, y, side, h, bar)) continue;
            var reading = ReadRibbon(pixels, width, height, stride, x, y, side,
                bar, h, verifyOutline: true, out double outline);
            if (reading is not { } m || outline < .81 ||
                Math.Abs(m.Progress * .9 * m.Height - fillHeight) > Math.Max(2 * step, bar * .65)) continue;
            double fit = outline - .65 * Math.Abs(m.Height / reference - 1)
                - .30 * Math.Abs(m.Progress * .9 * m.Height - fillHeight) / bar;
            if (fit > bestFit)
            {
                best = m with { Score = outline };
                bestFit = fit;
            }
        }
        return best;
    }

    private static bool HasGrayEdges(MeterPixels pixels, int width, int height, int stride,
        double cx, double cy, int side, double h, double bar)
    {
        int matched = 0;
        foreach (double t in (ReadOnlySpan<double>)[.24, .39, .55, .71, .84])
        {
            double x = cx + side * h * (.76 * t * (1 - t) - .07 * t), y = cy + h * t;
            double slope = side * (.76 * (1 - 2 * t) - .07), dx = bar / Math.Sqrt(1 + slope * slope), dy = -slope * dx;
            var a = Pixel(pixels, width, height, stride, x - .38 * dx, y - .38 * dy);
            var b = Pixel(pixels, width, height, stride, x + .38 * dx, y + .38 * dy);
            if (a.Luma is < 62 or > 168 || Math.Abs(a.Luma - b.Luma) > 15 ||
                a.Chroma >= 25 && !TintReduced(pixels,width,height,stride,x,y,dx,dy,-.38,a.Chroma) ||
                b.Chroma >= 25 && !TintReduced(pixels,width,height,stride,x,y,dx,dy,.38,b.Chroma)) continue;
            double shade = (a.Luma + b.Luma) * .5;
            if (HasRailOutline(pixels, width, height, stride, x, y, dx, dy, shade))
                matched++;
        }
        return matched >= 3;
    }
}
