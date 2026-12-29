using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>
/// Straight vertical constant-width detector for the NBA 2K27 "Arrow 2" graphic (Large, To The Side).
/// Initial geometry ratios come from the MyCourt preview (width/height ~0.176, height/width ~5.68).
/// Live rhythm-mode recordings are still required to verify and tune rising-fill contrast,
/// zero-green deep-shot fallback, and the white tempo tick mark.
/// </summary>
internal sealed class NbaArrow2MeterDetector(NbaMeterSettings settings) : INbaMeterDetector
{
    // Measure strictly across the straight parallel shaft between the arrowhead top and bottom notch.
    private const double ShaftTopFraction = 0.08;
    private const double ShaftBottomFraction = 0.90;
    private const double WallOffsetFraction = 0.48;
    private const double OutsideOffsetFraction = 0.72;
    private const int MaxBands = 4096;

    private bool[] _mask = [];
    private int[] _queue = [];
    private readonly List<(double Cx, double TipY, double Bar, double NominalH, int First, int Last)> _candidates = [];
    private VisionBand[] _bands = [];
    private VisionBandResult[] _scores = [];
    private bool[] _keepCandidate = [];
    private NbaMeterDetector.Measurement? _previous;
    private double _velocityX, _velocityY;
    private int _captureWidth, _captureHeight;
    private long _lastMeasurementTicks, _lastIndicatorScan, _lastIndicatorSeen;
    private (double X, double Y)? _indicator;
    private VisionCrop? _poseArea;
    public (double X, double Y)? PlayerIndicator => _indicator;
    public void Prioritize(VisionCrop? torso) => _poseArea = torso.HasValue ? ClipToViewport(torso.Value) : null;
    private VisionCrop? _acquisitionArea;
    public NbaNameTracker? Names { get; set; }
    private readonly NbaMeterMotion _motion = new();
    private int _localMisses;
    private NbaMeterRails? _savedRails;

    public bool Ambiguous { get; private set; }
    public bool HasRailIdentity { get; private set; }
    public NbaMeterRails? Rails { get; private set; }
    public bool RailsChanged => Rails.HasValue && Rails != _savedRails;

    public void Reset()
    {
        _motion.Reset();
        _poseArea = null;
        Ambiguous = false;
        HasRailIdentity = false;
        _previous = null;
        _lastMeasurementTicks = 0;
        _velocityX = _velocityY = 0;
        _localMisses = 0;
    }

    public void ResetSession()
    {
        Reset();
        _lastIndicatorScan = _lastIndicatorSeen = 0;
        _indicator = null;
        _acquisitionArea = null;
        RestoreRails(null);
        Rails = null;
        _captureWidth = _captureHeight = 0;
    }

    public void RestoreRails(NbaMeterRails? rails) => _savedRails = rails;

    public void ObserveIndicator(MeterPixels pixels, int width, int height, int stride, long captureTicks)
    {
        if (captureTicks <= 0) return;
        if (captureTicks < _lastIndicatorScan || (_lastIndicatorSeen > 0 && captureTicks - _lastIndicatorSeen > Stopwatch.Frequency * .15))
        {
            _lastIndicatorScan = _lastIndicatorSeen = 0;
            _indicator = null;
            _acquisitionArea = null;
            _localMisses = 0;
        }
        if (_lastIndicatorScan > 0 && captureTicks - _lastIndicatorScan < Stopwatch.Frequency * .04) return;
        _lastIndicatorScan = captureTicks;
        var found = Names is { } names ? names.Find(pixels, width, height, stride, captureTicks)
            : NbaMeterDetector.FindIndicator(pixels, width, height, stride);
        if (found is not { } center)
        {
            _acquisitionArea = null;
            _indicator = null;
            return;
        }
        bool consistent = _indicator is { } last && Math.Abs(last.X - center.X) < .08 && Math.Abs(last.Y - center.Y) < .08;
        _lastIndicatorSeen = captureTicks;
        _indicator = center;
        var viewport = settings.Viewport;
        if (!consistent || center.X < viewport.Left || center.X > viewport.Left + viewport.Width)
        {
            _acquisitionArea = null;
            return;
        }
        double w = Math.Min(.20, viewport.Width), h = Math.Min(.28, viewport.Height);
        double left = Math.Clamp(center.X - w * .5, viewport.Left, viewport.Left + (viewport.Width - w));
        double top = Math.Clamp(center.Y - .25 - h * .5, viewport.Top, viewport.Top + (viewport.Height - h));
        _acquisitionArea = new(left, top, w, h);
    }

    public NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int width, int height, int stride)
        => Detect(pixels, width, height, stride, 0);

    public NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int width, int height, int stride, long captureTicks)
    {
        if (_captureWidth != width || _captureHeight != height)
        {
            if (_captureHeight != 0) ResetSession();
            _captureWidth = width;
            _captureHeight = height;
            Rails = NbaMeterGeometry.Arrow2(settings, width, height);
        }
        if (!Rails.HasValue) return null;
        Ambiguous = false;
        HasRailIdentity = false;
        var viewport = settings.Viewport;
        if (_acquisitionArea.HasValue && (captureTicks < _lastIndicatorSeen ||
            captureTicks - _lastIndicatorSeen > Stopwatch.Frequency * .15))
        {
            _acquisitionArea = null;
            _indicator = null;
        }
        double dt = _lastMeasurementTicks > 0 && captureTicks > _lastMeasurementTicks
            ? (captureTicks - _lastMeasurementTicks) * 1000d / Stopwatch.Frequency : 0;
        if (dt is < 1 or > 70) { _velocityX = _velocityY = 0; dt = 0; }
        double dx = Math.Clamp(_velocityX * dt, -.06, .06);
        double dy = Math.Clamp(_velocityY * dt, -.06, .06);
        var search = _previous is { } last ? ClipToViewport(NbaMeterDetector.Expand(NbaMeterDetector.ShiftPredicted(last.Bounds, dx, dy), .6))
            : _poseArea ?? _acquisitionArea ?? viewport;
        bool hinted = _previous is null && search != viewport;
        var result = SearchColored(pixels, width, height, stride, search);
        if (hinted && !Ambiguous)
        {
            if (result is { } local && (_poseArea is null || !local.MeasuredFill))
            {
                var wide = SearchColored(pixels, width, height, stride, viewport);
                if (wide is { } other && !SameShaft(local, other) && other.Score >= local.Score - .06)
                {
                    Ambiguous = true;
                    return null;
                }
            }
            else if (result is null && ++_localMisses % 3 == 0)
            {
                result = SearchColored(pixels, width, height, stride, viewport);
            }
        }
        if (!Ambiguous && result is null && dt > 0 && _previous is { } tracked)
        {
            var pan = _motion.Pan(pixels, width, height, stride);
            var shifted = NbaMeterDetector.ShiftPredicted(tracked.Bounds, pan?.X / width ?? dx, pan?.Y / height ?? dy);
            var both = ClipToViewport(NbaMeterMotion.BothSides(shifted, width, height));
            result = SearchColored(pixels, width, height, stride, both);
            if (!Ambiguous && result is null) result = SearchNeutral(pixels, width, height, stride, both);
        }
        if (!Ambiguous && result is null && _previous is not null)
            result = SearchColored(pixels, width, height, stride, viewport);
        if (!Ambiguous && result is null)
            result = SearchNeutral(pixels, width, height, stride, search);
        if (!Ambiguous && result is null && search != viewport)
            result = SearchNeutral(pixels, width, height, stride, viewport);

        if (result is { } found)
        {
            _localMisses = 0;
            if (_previous is { } previous && dt > 0)
            {
                double vx = Math.Clamp((found.TargetX - previous.TargetX) / width, -.06, .06) / dt;
                double vy = Math.Clamp((found.TargetY - previous.TargetY) / height, -.06, .06) / dt;
                double weight = _velocityX == 0 && _velocityY == 0 ? 1 : .6;
                _velocityX += (vx - _velocityX) * weight;
                _velocityY += (vy - _velocityY) * weight;
            }
            else
            {
                _velocityX = _velocityY = 0;
            }
            if (captureTicks > 0) _motion.Capture(pixels, width, height, stride, found.Bounds);
            _previous = found;
            _lastMeasurementTicks = captureTicks;
        }
        return result;
    }

    public double? ReadEndpoint(MeterPixels pixels, int width, int height, int stride,
        ref double x, ref double y, double side, double bar, double meterHeight, bool inferredCap, out double? extent)
    {
        extent = null;
        if (NbaMeterGeometry.Arrow2(settings, width, height) is not { } shape) return null;
        (meterHeight, bar) = shape;
        if (bar < 5 || x < bar || x >= width - bar || y < 0 || y >= height - 2 * bar) return null;
        pixels.Queue(x, y, bar * .8 + 2, .55 * bar, meterHeight + .55 * bar);
        if (FindShaftTop(pixels, width, height, stride, x, y, bar, meterHeight) is not { } anchored) return null;
        y = anchored;
        double hue = NbaMeterDetector.Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        int half = Math.Max(3, (int)Math.Round(bar * .35));
        int maxDepth = Math.Clamp((int)Math.Ceiling(Math.Max(1.65 * bar, .80 * meterHeight)), 12, height);
        int topY = Math.Max(0, (int)Math.Round(y));
        int start = -1, count = 0, last = -1;
        for (int d = 0; d <= maxDepth && topY + d < height; d++)
        {
            int py = topY + d;
            var leftOut = NbaMeterDetector.Pixel(pixels, width, height, stride, x - bar * .72, py);
            var rightOut = NbaMeterDetector.Pixel(pixels, width, height, stride, x + bar * .72, py);
            // Skip a full-width horizontal white tempo tick spanning beyond both vertical walls.
            if (IsWhite(leftOut) && IsWhite(rightOut))
            {
                if (d <= .18 * bar) return null;
                continue;
            }
            int lit = 0, samples = 0;
            for (int dx = -half; dx <= half; dx += Math.Max(1, half / 2))
            {
                int i = NbaMeterDetector.PixelOffset(width, height, stride, x + dx, py);
                if (NbaMeterDetector.MatchesCap(pixels, i, hue, settings.ColorToleranceDegrees)) continue;
                var v = NbaMeterDetector.Pixel(pixels, width, height, stride, x + dx, py);
                samples++;
                if (IsWhite(v)) lit++;
            }
            if (samples == 0 || lit * 2 < samples) continue;
            if (start < 0 || d - last > Math.Max(3, .48 * bar)) { start = d; count = 0; }
            last = d;
            count++;
        }
        if (count < Math.Max(4, .34 * bar) || last < 1.15 * bar) return null;
        extent = meterHeight - start;
        return start;

        static bool IsWhite((double Luma, int Chroma) v) => v.Luma >= 148 && v.Chroma <= 45;
    }

    private NbaMeterDetector.Measurement? SearchColored(MeterPixels pixels, int width, int height, int stride, VisionCrop area)
    {
        int step = area.Width * width * area.Height * height <= 48000 ? 1 : Math.Max(1, height / 720);
        int left = Math.Min(width - 1, (int)(area.Left * width));
        int top = Math.Min(height - 1, (int)(area.Top * height));
        if (_previous is null && _poseArea == area && area != settings.Viewport)
            NbaMeterDetector.AlignSeeds(_acquisitionArea ?? settings.Viewport, width, height, step, ref left, ref top);
        int cols = Math.Max(1, Math.Min(width - left, (int)(area.Width * width)) / step);
        int rows = Math.Max(1, Math.Min(height - top, (int)(area.Height * height)) / step);
        int count = checked(cols * rows);
        if (_mask.Length < count) { _mask = new bool[count]; _queue = new int[count]; }
        double targetHue = NbaMeterDetector.Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        _mask.AsSpan(0, count).Clear();
        for (int y = 0; y < rows; y++)
        {
            if (pixels.Classified)
            {
                pixels.SeedCaps(_mask.AsSpan(y * cols, cols), left, top + y * step, step, targetHue, settings.ColorToleranceDegrees);
                continue;
            }
            int rowBase = (top + y * step) * stride + left * 4;
            for (int x = 0; x < cols; x++)
                _mask[y * cols + x] = NbaMeterDetector.MatchesCap(pixels, rowBase + x * step * 4, targetHue, settings.ColorToleranceDegrees);
        }

        _candidates.Clear();
        for (int start = 0; start < count; start++)
        {
            int next = _mask.AsSpan(start, count - start).IndexOf(true);
            if (next < 0) break;
            start += next;
            var blob = ReadComponent(start, cols, rows);
            double w = (blob.MaxX - blob.MinX + 1) * step;
            double capH = (blob.MaxY - blob.MinY + 1) * step;
            if (blob.Count < 8 || w < Math.Max(6, height * .008) || w > height * .08 || capH < 4) continue;
            double cx = left + (blob.MinX + blob.MaxX) * .5 * step;
            double capTop = top + blob.MinY * step;
            var (nominalH, bar) = Rails!.Value;
            if (capTop + nominalH >= height || w > bar * 1.35) continue;
            QueueCandidate(cx, capTop, bar, nominalH, height);
        }
        return RefineCandidates(pixels, width, height, stride, inferredCap: false, minConfidence: .65);
    }

    // Zero-green fallback for deep shots: locate a constant-width vertical white fill
    // bounded by parallel dark-bordered vertical walls matching Arrow 2's aspect ratio.
    private NbaMeterDetector.Measurement? SearchNeutral(MeterPixels pixels, int width, int height, int stride, VisionCrop area)
    {
        int step = Math.Max(1, height / 420);
        int left = (int)(area.Left * width), top = (int)(area.Top * height);
        if (_previous is null && _poseArea == area && area != settings.Viewport)
            NbaMeterDetector.AlignSeeds(_acquisitionArea ?? settings.Viewport, width, height, step, ref left, ref top);
        int right = (int)((area.Left + area.Width) * width), bottom = (int)((area.Top + area.Height) * height);
        int cols = (right - left) / step, rows = (bottom - top) / step;
        if (cols < 2 || rows < 2) return null;
        int count = checked(cols * rows);
        if (_mask.Length < count) { _mask = new bool[count]; _queue = new int[count]; }
        _mask.AsSpan(0, count).Clear();
        for (int y = 0; y < rows; y++)
        {
            int run = 0;
            int rowBase = (top + y * step) * stride + left * 4;
            for (int x = 0; x <= cols; x++)
            {
                bool lit = false;
                if (x < cols)
                {
                    if (pixels.Classified) lit = (pixels.FlagsAt(left + x * step, top + y * step) & 2) != 0;
                    else
                    {
                        int i = rowBase + x * step * 4;
                        int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                        int lo = Math.Min(b, Math.Min(g, r));
                        lit = lo >= 148 && Math.Max(b, Math.Max(g, r)) - lo < 24;
                    }
                    _mask[y * cols + x] = lit;
                }
                if (lit) run++;
                else
                {
                    if (run * step > height * .055) Array.Clear(_mask, y * cols + x - run, run);
                    run = 0;
                }
            }
        }
        _candidates.Clear();
        for (int start = 0; start < count; start++)
        {
            if (!_mask[start]) continue;
            var blob = ReadComponent(start, cols, rows);
            int bw = (blob.MaxX - blob.MinX + 1) * step, bh = (blob.MaxY - blob.MinY + 1) * step;
            if (blob.Count < 4 || bh < 2 * step || bw < 6 || bw > height * .07 || bh > height * .40) continue;
            double cx = left + (blob.MinX + blob.MaxX) * .5 * step;
            double footY = top + blob.MaxY * step;
            var (nominalH, bar) = Rails!.Value;
            double tipY = footY + 1 - nominalH;
            if (tipY < 0 || tipY + nominalH >= height) continue;
            QueueCandidate(cx, tipY, bar, nominalH, height);
        }
        var best = RefineCandidates(pixels, width, height, stride, inferredCap: true, minConfidence: .78);
        if (best is not null) HasRailIdentity = true;
        return best;
    }

    private void QueueCandidate(double cx, double tipY, double bar, double nominalH, int height)
    {
        int first = Math.Max(0, (int)Math.Ceiling(tipY + nominalH * ShaftTopFraction));
        int last = Math.Min(height - 1, (int)Math.Floor(tipY + nominalH * ShaftBottomFraction));
        if (last - first + 1 < 12) return;
        _candidates.Add((cx, tipY, bar, nominalH, first, last));
    }

    private bool ScreenCandidates(MeterPixels pixels, double minConfidence)
    {
        int count = _candidates.Count;
        if (count == 0 || count > MaxBands || pixels.Bands is not { } gpu) return false;
        if (_bands.Length < count)
        {
            int cap = Math.Min(MaxBands, Math.Max(32, count));
            _bands = new VisionBand[cap];
            _scores = new VisionBandResult[cap];
            _keepCandidate = new bool[cap];
        }
        for (int i = 0; i < count; i++)
        {
            var c = _candidates[i];
            int length = c.Last - c.First;
            if (length is < 1 or > 4096) return false;
            _bands[i] = new(c.Cx, c.First, length, 0, 0, c.Bar);
        }
        if (!gpu.TryMeasureBandEdges(_bands.AsSpan(0, count), (float)WallOffsetFraction, (float)OutsideOffsetFraction,
            12f, 16f, null, _scores.AsSpan(0, count)))
            return false;
        for (int i = 0; i < count; i++)
        {
            var score = _scores[i];
            bool keep = score.ContrastUnits > 0 && score.Support / (double)score.ContrastUnits >= minConfidence;
            _keepCandidate[i] = keep;
            if (keep)
            {
                var c = _candidates[i];
                pixels.Queue(c.Cx, c.TipY, c.Bar * .8 + 2, .55 * c.Bar, c.NominalH + .55 * c.Bar);
            }
        }
        return true;
    }

    private NbaMeterDetector.Measurement? RefineCandidates(MeterPixels pixels, int width, int height, int stride,
        bool inferredCap, double minConfidence)
    {
        int count = _candidates.Count;
        if (count == 0) return null;
        bool screened = ScreenCandidates(pixels, minConfidence);
        if (!screened && pixels.Classified)
        {
            for (int i = 0; i < count; i++)
            {
                var c = _candidates[i];
                pixels.Queue(c.Cx, c.TipY, c.Bar * .8 + 2, .55 * c.Bar, c.NominalH + .55 * c.Bar);
            }
        }
        NbaMeterDetector.Measurement? best = null;
        double second = 0;
        for (int i = 0; i < count; i++)
        {
            if (screened && !_keepCandidate[i]) continue;
            var c = _candidates[i];
            var candidate = ReadVerticalShaft(pixels, width, height, stride, c.Cx, c.TipY, c.Bar, c.NominalH, inferredCap);
            if (inferredCap)
            {
                if (candidate is not { } meter || meter.Score < minConfidence) continue;
                if (best is { } other && !SameShaft(meter, other)) { Ambiguous = true; return null; }
                if (best is null || meter.Score > best.Value.Score) best = meter;
            }
            else
            {
                if (candidate is not { } meter || meter.Score < .55) continue;
                bool same = best is { } cur && SameShaft(meter, cur);
                if (best is null || meter.Score > best.Value.Score)
                {
                    if (!same) second = best?.Score ?? 0;
                    best = meter;
                }
                else if (!same) second = Math.Max(second, meter.Score);
            }
        }
        if (!inferredCap && best is { } selected && second > selected.Score - .06) { Ambiguous = true; return null; }
        return best;
    }

    // Color and the neutral blob provide a search position only. Locate the
    // bottom of the bounded white shaft before projecting its fixed height.
    private static double? FindShaftTop(MeterPixels pixels, int width, int height, int stride,
        double cx, double tipY, double bar, double nominalH)
    {
        int foot = (int)Math.Round(tipY + nominalH), radius = (int)Math.Ceiling(.5 * bar);
        int supported = 0, end = -1;
        for (int y = Math.Max(0, foot - radius); y <= Math.Min(height - 1, foot + radius); y++)
        {
            var center = NbaMeterDetector.Pixel(pixels, width, height, stride, cx, y);
            if (center is { Luma: >= 148, Chroma: <= 45 } &&
                Wall(pixels, -1, y) && Wall(pixels, 1, y))
            {
                end = y;
                supported++;
            }
            else if (end >= 0 && y - end >= 2)
            {
                if (supported >= 4 && end + 1 >= nominalH) return end + 1 - nominalH;
                supported = 0;
                end = -1;
            }
        }
        return null;

        bool Wall(MeterPixels frame, int side, int y)
        {
            var edge = NbaMeterDetector.Pixel(frame, width, height, stride, cx + side * bar * WallOffsetFraction, y);
            var outer = NbaMeterDetector.Pixel(frame, width, height, stride, cx + side * bar * OutsideOffsetFraction, y);
            return Math.Abs(edge.Luma - outer.Luma) > 12 || Math.Abs(edge.Chroma - outer.Chroma) > 16;
        }
    }

    private static NbaMeterDetector.Measurement? ReadVerticalShaft(MeterPixels pixels, int width, int height, int stride,
        double cx, double tipY, double bar, double nominalH, bool inferredCap)
    {
        if (FindShaftTop(pixels, width, height, stride, cx, tipY, bar, nominalH) is not { } anchored) return null;
        tipY = anchored;
        int first = Math.Max(0, (int)Math.Ceiling(tipY + nominalH * ShaftTopFraction));
        int last = Math.Min(height - 1, (int)Math.Floor(tipY + nominalH * ShaftBottomFraction));
        int shaftRows = last - first + 1;
        if (shaftRows < 12) return null;

        double innerHalf = Math.Max(2, bar * .30);
        double wallOffset = bar * WallOffsetFraction;
        double outsideOffset = bar * OutsideOffsetFraction;

        // Estimate the unlit neutral rail luminance across the shaft interior.
        Span<int> hist = stackalloc int[256];
        hist.Clear();
        for (int y = first; y <= last; y += 2)
        {
            var l = NbaMeterDetector.Pixel(pixels, width, height, stride, cx - innerHalf * .8, y);
            var r = NbaMeterDetector.Pixel(pixels, width, height, stride, cx + innerHalf * .8, y);
            if (l.Chroma < 28 && l.Luma is >= 50 and <= 165) hist[(int)Math.Round(l.Luma)]++;
            if (r.Chroma < 28 && r.Luma is >= 50 and <= 165) hist[(int)Math.Round(r.Luma)]++;
        }
        int shade = 0, bestCount = 0;
        for (int level = 54; level <= 161; level++)
        {
            int c = 0;
            for (int k = level - 3; k <= level + 3; k++) c += hist[k];
            if (c > bestCount) { bestCount = c; shade = level; }
        }
        if (bestCount == 0) return null;

        double threshold = Math.Max(136, shade + 37);
        int supportedRows = 0, bodyRows = 0;
        int start = -1, end = -1, litRows = 0, bestStart = 0, bestEnd = 0, bestLit = 0;
        int gap = Math.Max(2, (int)Math.Round(bar * .16));

        for (int y = first; y <= last; y++)
        {
            bodyRows++;
            var leftWall = NbaMeterDetector.Pixel(pixels, width, height, stride, cx - wallOffset, y);
            var rightWall = NbaMeterDetector.Pixel(pixels, width, height, stride, cx + wallOffset, y);
            var leftOut = NbaMeterDetector.Pixel(pixels, width, height, stride, cx - outsideOffset, y);
            var rightOut = NbaMeterDetector.Pixel(pixels, width, height, stride, cx + outsideOffset, y);

            // Both vertical walls should separate from the exterior on neutral or colored courts.
            bool sepLeft = Math.Abs(leftWall.Luma - leftOut.Luma) > 12 || Math.Abs(leftWall.Chroma - leftOut.Chroma) > 16;
            bool sepRight = Math.Abs(rightWall.Luma - rightOut.Luma) > 12 || Math.Abs(rightWall.Chroma - rightOut.Chroma) > 16;
            if (sepLeft && sepRight) supportedRows++;

            // Average brightness across the straight inner shaft to suppress H.264 noise.
            // Ignore a horizontal white tempo tick bridging across both dark walls and outside the shaft.
            // Requiring the walls themselves to turn bright avoids skipping rows over a white court background.
            bool tickRow = leftWall.Luma >= 148 && leftWall.Chroma < 40
                && rightWall.Luma >= 148 && rightWall.Chroma < 40
                && leftOut.Luma >= 148 && leftOut.Chroma < 40
                && rightOut.Luma >= 148 && rightOut.Chroma < 40;
            if (tickRow) continue;
            double lumaSum = 0;
            int neutralSamples = 0, samples = 0;
            for (double dx = -innerHalf; dx <= innerHalf; dx += Math.Max(1, innerHalf / 2))
            {
                var p = NbaMeterDetector.Pixel(pixels, width, height, stride, cx + dx, y);
                lumaSum += p.Luma;
                if (p.Chroma < 30) neutralSamples++;
                samples++;
            }
            if (samples == 0 || neutralSamples * 2 < samples) continue;
            double avgLuma = lumaSum / samples;
            if (avgLuma < threshold) continue;
            if (start < 0 || y - end > gap) { start = y; litRows = 0; }
            end = y;
            litRows++;
            if (end >= tipY + nominalH * .76 && litRows >= 4 && litRows > bestLit)
            {
                bestStart = start;
                bestEnd = end;
                bestLit = litRows;
            }
        }
        double confidence = supportedRows / (double)Math.Max(1, bodyRows);
        if (confidence < .65 || (bestLit > 0 && bestLit < (bestEnd - bestStart + 1) * .75)) return null;

        double leadingEdge = bestEnd;
        double progress = 0;
        bool measuredFill = bestLit >= 4;
        if (measuredFill)
        {
            leadingEdge = bestStart;
            if (bestStart > first)
            {
                double before = RowLuma(pixels, width, height, stride, cx, innerHalf, bestStart - 1);
                double after = RowLuma(pixels, width, height, stride, cx, innerHalf, bestStart);
                if (before < threshold && after >= threshold && after - before >= 8)
                    leadingEdge = bestStart - .5 + (threshold - before) / (after - before);
            }
            progress = Math.Clamp((last - leadingEdge) / Math.Max(1, last - first), 0, 1);
        }

        double leftBound = Math.Max(0, cx - bar * .75) / width;
        double rightBound = Math.Min(width, cx + bar * .75) / width;
        double topBound = Math.Max(0, tipY) / height;
        double bottomBound = Math.Min(height, tipY + nominalH) / height;
        return new(new VisionCrop(leftBound, topBound, rightBound - leftBound, bottomBound - topBound),
            progress, confidence, nominalH, cx, tipY, Bow: 0, End: 0, Thickness: bar)
        {
            MeasuredFill = measuredFill,
            InferredCap = inferredCap,
            FillTopFromCap = measuredFill ? leadingEdge - tipY : null,
            ArrowTravelPx = Math.Max(1, last - first)
        };

        static double RowLuma(MeterPixels data, int w, int h, int pitch, double centerX, double halfW, int y)
        {
            double sum = 0;
            int n = 0;
            for (double dx = -halfW; dx <= halfW; dx += Math.Max(1, halfW / 2))
            {
                sum += NbaMeterDetector.BilinearLuma(data, w, h, pitch, centerX + dx, y);
                n++;
            }
            return n > 0 ? sum / n : 0;
        }
    }

    private (int MinX, int MaxX, int MinY, int MaxY, int Count) ReadComponent(int start, int cols, int rows)
    {
        int head = 0, tail = 1, minX = start % cols, maxX = minX, minY = start / cols, maxY = minY;
        _mask[start] = false;
        _queue[0] = start;
        while (head < tail)
        {
            int p = _queue[head++], x = p % cols, y = p / cols;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            for (int yy = Math.Max(0, y - 1); yy <= Math.Min(rows - 1, y + 1); yy++)
            for (int xx = Math.Max(0, x - 1); xx <= Math.Min(cols - 1, x + 1); xx++)
            {
                int n = yy * cols + xx;
                if (!_mask[n]) continue;
                _mask[n] = false;
                _queue[tail++] = n;
            }
        }
        return (minX, maxX, minY, maxY, tail);
    }

    private static bool SameShaft(NbaMeterDetector.Measurement a, NbaMeterDetector.Measurement b)
    {
        double tol = Math.Min(a.Thickness, b.Thickness) * .75;
        return Math.Abs(a.TargetX - b.TargetX) <= tol && Math.Abs(a.TargetY - b.TargetY) <= tol * 2
            && a.Height / b.Height is > .75 and < 1.25;
    }

    private VisionCrop ClipToViewport(VisionCrop area)
    {
        var v = settings.Viewport;
        double l = Math.Max(area.Left, v.Left), t = Math.Max(area.Top, v.Top);
        double r = Math.Min(area.Left + area.Width, v.Left + v.Width);
        double b = Math.Min(area.Top + area.Height, v.Top + v.Height);
        return r > l && b > t ? new(l, t, r - l, b - t) : v;
    }
}
