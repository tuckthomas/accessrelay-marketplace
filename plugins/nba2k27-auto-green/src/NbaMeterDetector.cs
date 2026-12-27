using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal interface INbaMeterDetector
{
    (double X, double Y)? PlayerIndicator => null;
    NbaNameTracker? Names { get => null; set { } }
    void Prioritize(VisionCrop? torso) { }
    NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int width, int height, int stride);
    NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int width, int height, int stride, long captureTicks)
        => Detect(pixels, width, height, stride);
    bool Ambiguous { get; }
    bool HasRailIdentity => false;
    double? WhiteLineGapPx => null;
    NbaFillEdge FillEdge => default;
    (int Split, int Solid) CapRows => default;
    NbaMeterRails? Rails => null;
    bool RailsChanged => false;
    void Reset();
    void ResetSession() => Reset();
    void RestoreRails(NbaMeterRails? rails) { }
    void ObserveIndicator(MeterPixels pixels, int width, int height, int stride, long captureTicks) { }
    double? ReadEndpoint(MeterPixels pixels, int width, int height, int stride,
        ref double x, ref double y, double side, double bar, double meterHeight, bool inferredCap, out double? extent)
    { extent = null; return null; }
}

internal static class NbaMeterDetectorFactory
{
    internal static INbaMeterDetector Create(NbaMeterSettings settings) => settings.ShotMeterGraphic switch
    {
        "Arrow 2" => new NbaArrow2MeterDetector(settings),
        _ => new NbaMeterDetector(settings)
    };
}

/// <summary>Curved-meter geometry. A location hint cannot qualify a shot.</summary>
internal sealed partial class NbaMeterDetector(NbaMeterSettings settings) : INbaMeterDetector
{
    internal readonly record struct Measurement(VisionCrop Bounds, double Progress, double Score, double Height, double TargetX, double TargetY,
        double Bow = 0, double End = 0, double Thickness = 0)
    {
        internal bool MeasuredFill { get; init; }
        internal bool InferredCap { get; init; }
        internal bool ConfirmedRelocation { get; init; }
        internal double? FillTopFromCap { get; init; }
        internal double FootOffsetPx { get; init; }
        internal double? ArrowTravelPx { get; init; }
        internal Shell? Geometry { get; init; }
        internal double TravelPx => Geometry?.Span ?? (Bow != 0
            ? NbaMeterGeometry.SpanFromRibbon(Height) : Height * .9);
        internal (double X, double Y)? VisibleCap { get; init; }
    }
    private bool[] _mask = [];
    private int[] _queue = [];
    private Measurement? _previous;
    private double _velocityX, _velocityY;
    private long _lastMeasurementTicks;
    private readonly record struct Cap(double X, double Y, double Width, int Area, int Left, int Top, int Right, int Bottom);
    public bool Ambiguous { get; private set; }
    public bool HasRailIdentity { get; private set; }
    private readonly NbaMeterMotion _motion = new();
    private int _caplessFrames;
    private VisionCrop? _poseArea;
    public (double X, double Y)? PlayerIndicator => _indicator;
    public void Prioritize(VisionCrop? torso) => _poseArea = torso.HasValue ? ClipToViewport(torso.Value) : null;
    public void Reset()
    {
        ClearShell();
        _motion.Reset();
        _poseArea = null;
        HasRailIdentity = _grayNeedsClear = Ambiguous = false;
        ConfirmedGrayOpening = null;
        _grayCandidateTicks = 0;
        _localMisses = _caplessFrames = 0;
        _grayCandidate = _previous = null;
        _lastMeasurementTicks = 0;
        _velocityX = _velocityY = 0;
    }
    public void ResetSession()
    {
        Reset();
        ClearSearchHint();
        RestoreRails(null);
        _captureWidth = _captureHeight = 0;
        _shape = default;
    }

    public Measurement? Detect(MeterPixels pixels, int width, int height, int stride)
        => Detect(pixels, width, height, stride, 0);

    public Measurement? Detect(MeterPixels pixels, int width, int height, int stride, long captureTicks)
    {
        if (!SelectGeometry(width, height)) return null;
        Ambiguous = false;
        ConfirmedGrayOpening = null;
        HasRailIdentity = false;
        var viewport = settings.Viewport;
        if (AcquisitionArea.HasValue && (captureTicks < _lastIndicatorSeen ||
            captureTicks - _lastIndicatorSeen > Stopwatch.Frequency * .15))
            ClearSearchHint();
        double dt = _lastMeasurementTicks > 0 && captureTicks > _lastMeasurementTicks
            ? (captureTicks - _lastMeasurementTicks) * 1000d / Stopwatch.Frequency : 0;
        if (dt > 70 && _previous is { MeasuredFill: false })
        {
            _previous = null;
            _lastMeasurementTicks = 0;
        }
        // Velocities are normalized picture distances per millisecond. Never
        // extrapolate across a broken capture clock or beyond identity expiry.
        if (dt is < 1 or > 70) { _velocityX = _velocityY = 0; dt = 0; }
        double dx = Math.Clamp(_velocityX * dt, -.06, .06);
        double dy = Math.Clamp(_velocityY * dt, -.06, .06);
        var search = _previous is { } last ? ClipToViewport(Expand(ShiftPredicted(last.Bounds, dx, dy), .6))
            : _poseArea ?? AcquisitionArea ?? viewport;
        bool hinted = _previous is null && search != viewport;
        VisionCrop grayArea = search;
        var result = Search(pixels, width, height, stride, search);
        if (hinted && !Ambiguous)
        {
            // A confirmed torso gives priority to a measured local ribbon.
            // A HUD-only hint still needs a viewport-wide ambiguity check.
            if (result is { } local && (_poseArea is null || !local.MeasuredFill))
            {
                var wide = Search(pixels, width, height, stride, viewport);
                if (wide is { } other && !SameCap(local, other) && other.Score >= local.Score - .06)
                    Ambiguous = true;
                if (Ambiguous) return null;
            }
            else if (result is null && ++_localMisses % 3 == 0)
            {
                // Inspect the whole viewport for colored meters. Widen gray
                // search in stages, including a full retry on persistent misses.
                var fallback = AcquisitionArea ?? viewport;
                grayArea = _localMisses % 9 == 0 ? viewport : ClipToViewport(Expand(fallback, .4));
                result = Search(pixels, width, height, stride, viewport);
                if (_poseArea.HasValue && result is { MeasuredFill: false }) result = null;
            }
        }
        bool followingGray = _grayCandidate.HasValue && !Ambiguous && result is not { MeasuredFill: true };
        if (followingGray)
            result = FindGrayMeter(pixels, width, height, stride, viewport, captureTicks);
        // A stripe behind the foot can break the coarse color scan while
        // both rails and the bottom-connected strip remain fully visible.
        if (!Ambiguous && result is { MeasuredFill: false, Progress: > .03 } outline)
            result = MeasureRibbon(pixels, width, height, stride, outline, captureTicks, true) ?? outline;
        if (!Ambiguous && result is not { MeasuredFill: true } &&
            _previous is { MeasuredFill: true } prior && _caplessFrames < 3)
        {
            var recovered = TrackRibbon(pixels, width, height, stride, prior, result, dx * width, dy * height, dt);
            if (HasRailIdentity)
            {
                _caplessFrames++;
                result = recovered is { } strip ? MeasureRibbon(pixels, width, height, stride, strip, captureTicks, false) : null;
            }
        }
        if (!Ambiguous && dt > 0 && result is not { MeasuredFill: true } &&
            _previous is { MeasuredFill: true } tracked)
        {
            result = Recover(pixels, width, height, stride, captureTicks, tracked, dx, dy, dt);
            if (Ambiguous) return null;
        }
        if (!HasRailIdentity && !Ambiguous && result is null && _previous is not null)
        {
            result = Search(pixels, width, height, stride, settings.Viewport);
            // The predictor rejects an unrelated gray meter beyond its identity
            // limits. A new colorless candidate must also pass the global check.
            grayArea = _previous is { MeasuredFill: true } ? ClipToViewport(Expand(search, .8)) : viewport;
        }
        if (!followingGray && !HasRailIdentity && !Ambiguous && result is null)
            result = FindGrayMeter(pixels, width, height, stride, grayArea, captureTicks);
        else if (!followingGray && !HasRailIdentity)
            _grayCandidate = null;
        if (!HasRailIdentity && result is { MeasuredFill: true }) _caplessFrames = 0;
        if (result is { MeasuredFill: true, Geometry: null } located && !HasRailIdentity)
            result = MeasureRibbon(pixels, width, height, stride, located, captureTicks, true);
        // Even a strong colored tip can lose its foot against a court marking.
        if (!Ambiguous && result is null && dt > 0 && _previous is { Geometry: not null } lastShell)
            result = Refit(pixels, width, height, stride, lastShell, dx * width, dy * height, captureTicks, dt);
        // The predictor bounds how long identity may survive a missing detection.
        if (result is { } found)
        {
            _localMisses = 0;
            // An empty outline is not a location measurement. Even a single
            // transient HUD component must leave the next search open.
            if (!found.MeasuredFill && found.Progress <= .03)
            {
                _previous = null;
                _velocityX = _velocityY = 0;
                _lastMeasurementTicks = 0;
            }
            else
            {
                if (_previous is { } previous && dt > 0)
                {
                    // A clipped or resized bounding box can move while the cap stays put.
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
                if (found.MeasuredFill && captureTicks > 0) _motion.Capture(pixels, width, height, stride, found.Bounds);
                _previous = found;
                _lastMeasurementTicks = captureTicks;
            }
        }
        return result;
    }

    private Measurement? Recover(MeterPixels pixels, int width, int height, int stride,
        long ticks, Measurement prior, double dx, double dy, double dt)
    {
        // Use the measured pan as an alternative to meter velocity, never add
        // it twice. Camera motion by itself cannot establish meter identity.
        var pan = _motion.Pan(pixels, width, height, stride);
        double x = pan?.X ?? dx * width, y = pan?.Y ?? dy * height;
        var area = ClipToViewport(NbaMeterMotion.BothSides(ShiftPredicted(prior.Bounds, x / width, y / height), width, height));
        var candidate = Search(pixels, width, height, stride, area);
        if (Ambiguous) return null;
        if (candidate is { MeasuredFill: true } colored)
        {
            // Use the regular predictor's scale, reversal and jump checks.
            HasRailIdentity = false;
            return colored;
        }
        if (prior.Geometry.HasValue && pan.HasValue &&
            Refit(pixels, width, height, stride, prior, x, y, ticks, dt) is { } moved) return moved;
        return null;
    }

    private Measurement? Refit(MeterPixels pixels, int width, int height, int stride,
        Measurement prior, double dx, double dy, long ticks, double dt)
    {
        // Refit both rail edges, the bottom and the connected fill from THIS frame.
        // The old cap is only a seed. Never substitute the predicted fill or position.
        double step = .22 * _shape.RailWidth;
        foreach (double offset in (ReadOnlySpan<double>)[0, -1, 1])
        {
            var seed = prior with { TargetX = prior.TargetX + dx + offset * step, TargetY = prior.TargetY + dy,
                VisibleCap = null, InferredCap = true, Score = Math.Min(prior.Score, .80) };
            if (ReadShell(pixels, width, height, stride, seed, ticks, prior.Progress, dt) is not { } shell) continue;
            var fit = Project(seed, shell);
            HasRailIdentity = true;
            return fit with { Bounds = RibbonBounds(width, height, fit.TargetX, fit.TargetY, fit.Bow) };
        }
        return null;
    }

    private Measurement? MeasureRibbon(MeterPixels pixels, int width, int height, int stride, Measurement located,
        long captureTicks, bool visible)
    {
        if (ReadShell(pixels, width, height, stride, located, captureTicks) is { } shell)
        {
            var measured = Project(located, shell);
            return measured with { Bounds = RibbonBounds(width, height, measured.TargetX, measured.TargetY, measured.Bow) };
        }
        // With no ridge (flat artwork), the verified bottom of the connected
        // strip is still a vertical anchor. Never carry an old position into
        // this frame, or return an unscaled reading after losing the rails.
        double shift = located.FootOffsetPx;
        if (_shell.HasValue || located.FillTopFromCap is not { } edge ||
            Math.Abs(shift) > .11 * .96 * _shape.RibbonHeight) return null;
        double y = located.TargetY + shift, side = Math.Sign(located.Bow);
        if (y < 0 || y + .96 * _shape.RibbonHeight >= height) return null;
        return located with
        {
            Bounds = RibbonBounds(width, height, located.TargetX + side * .69 * shift, y, side),
            TargetX = located.TargetX + side * .69 * shift, TargetY = y,
            Height = _shape.RibbonHeight, Thickness = _shape.Bar,
            Bow = side * .19 * _shape.RibbonHeight, End = -side * .07 * _shape.RibbonHeight,
            FootOffsetPx = 0, FillTopFromCap = edge - shift, Progress = CurvedProgress(_shape.RibbonHeight, edge - shift),
            VisibleCap = visible ? (located.TargetX, located.TargetY) : null
        };
    }

    private Measurement? TrackRibbon(MeterPixels pixels, int width, int height, int stride,
        Measurement prior, Measurement? tip, double dx, double dy, double elapsedMs)
    {
        // The search is bounded by the last real cap and samples native-resolution pixels.
        // Check both the rails and their outer boundaries so a flat gray patch cannot hold identity.
        if (tip is { } current && Math.Abs(current.TargetX - prior.TargetX) < width * .04 &&
            Math.Abs(current.TargetY - prior.TargetY) < height * .04)
        {
            dx = current.TargetX - prior.TargetX;
            dy = current.TargetY - prior.TargetY;
            elapsedMs = 0;
        }
        double bestReading = 0;
        Measurement? result = null;
        // Leave the fine search spacing intact for a stationary cap. Only fast
        // extrapolation needs the wider neighborhood after a long frame gap.
        double bar = _shape.Bar, step = Math.Max(1, bar * .18);
        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) > bar * .5)
            step *= Math.Clamp(elapsedMs / 20, 1, 2);
        foreach (double y in (ReadOnlySpan<double>)[0, -step, step])
        foreach (double x in (ReadOnlySpan<double>)[0, -step, step])
        {
            var reading = ReadRibbon(pixels, width, height, stride, prior.TargetX + dx + x, prior.TargetY + dy + y,
                Math.Sign(prior.Bow), bar, _shape.RibbonHeight, verifyOutline: true, out double score);
            if (score > 0) HasRailIdentity = true;
            if (reading is not { } m || score <= bestReading) continue;
            bestReading = score;
            result = m with { InferredCap = prior.InferredCap };
        }
        return result;
    }

    private Measurement? Search(MeterPixels pixels, int width, int height, int stride, VisionCrop search)
    {
        // Use native pixels for a small tracked patch. Larger scans seed cap
        // components at reduced resolution and refine each cap at native scale.
        int step = search.Width * width * search.Height * height <= 48000 ? 1 : Math.Max(1, height / 720);
        int left = Math.Min(width - 1, (int)(search.Left * width)), top = Math.Min(height - 1, (int)(search.Top * height));
        if (_previous is null && _poseArea == search && search != settings.Viewport)
            AlignSeeds(AcquisitionArea ?? settings.Viewport, width, height, step, ref left, ref top);
        int columns = Math.Max(1, Math.Min(width - left, (int)(search.Width * width)) / step);
        int rows = Math.Max(1, Math.Min(height - top, (int)(search.Height * height)) / step);
        int count = checked(columns * rows);
        if (_mask.Length < count) { _mask = new bool[count]; _queue = new int[count]; }
        double targetHue = Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        bool green = targetHue - settings.ColorToleranceDegrees >= 60 && targetHue + settings.ColorToleranceDegrees <= 180;
        int lanes = Vector<uint>.Count;
        bool vectorize = green && BitConverter.IsLittleEndian && Vector.IsHardwareAccelerated
            && width - left >= lanes && lanes % step == 0;
        var channel = new Vector<uint>(255);
        _mask.AsSpan(0, count).Clear();
        for (int y = 0; y < rows; y++)
        {
            if (pixels.Classified)
            {
                pixels.SeedCaps(_mask.AsSpan(y * columns, columns), left, top + y * step, step, targetHue, settings.ColorToleranceDegrees);
                continue;
            }
            var row = pixels.Cpu.Slice((top + y * step) * stride + left * 4, (width - left) * 4);
            int x = 0;
            if (vectorize)
            {
                // Skip blocks which cannot contain a qualifying green seed. Every
                // surviving pixel still goes through the configured hue test.
                var packed = MemoryMarshal.Cast<byte, uint>(row);
                int batch = lanes / step;
                for (; x <= columns - batch; x += batch)
                {
                    var v = new Vector<uint>(packed.Slice(x * step));
                    var b = v & channel;
                    var g = (v >> 8) & channel;
                    var r = (v >> 16) & channel;
                    var minimum = Vector.Max(new Vector<uint>(100), Vector.Min(r, b) + new Vector<uint>(40));
                    if (Vector.EqualsAll(Vector.GreaterThanOrEqual(g, Vector.Max(minimum, Vector.Max(r, b))), Vector<uint>.Zero)) continue;
                    for (int j = 0; j < batch; j++)
                        _mask[y * columns + x + j] = MatchesCap(row, (x + j) * step * 4, targetHue);
                }
            }
            for (; x < columns; x++)
                _mask[y * columns + x] = MatchesCap(row, x * step * 4, targetHue);
        }
        var caps = new List<Cap>(16);
        _deepCaps.Clear();
        for (int start = 0; start < count; start++)
        {
            int next = _mask.AsSpan(start, count - start).IndexOf(true);
            if (next < 0) break;
            start += next;
            var (minX, maxX, minY, maxY, tail, sumX, sumY) = ReadComponent(start, columns, rows);
            double w=(maxX-minX+1)*step,h=(maxY-minY+1)*step;
            if (green) SeedDeepCap(left, top, step, columns, tail, w, h);
            if(tail<2 || tail>Math.Max(400,height*height*.0003) || w>height*.045 || h>height*.035 || Math.Max(w,h)<Math.Max(2, _shape.Bar * .16))continue;
            caps.Add(new(left+sumX/tail*step,top+sumY/tail*step,Math.Sqrt(w*w+h*h),tail,
                Math.Max(0,left+minX*step-step+1),Math.Max(0,top+minY*step-step+1),
                Math.Min(width-1,left+maxX*step+step-1),Math.Min(height-1,top+maxY*step+step-1)));
        }
        Measurement? best=null;double second=0;
        bool hasReliablePrior = _previous is { } priorState && priorState.Progress >= .15;
        var ranked = caps.OrderByDescending(c=>c.Area).Take(24);
        uint possible = uint.MaxValue;
        if (pixels.Classified)
        {
            var selectedCaps = ranked.ToArray();
            ranked = selectedCaps;
            possible = ScreenOutlines(pixels, height, selectedCaps);
            for (int k=0; k<selectedCaps.Length; k++)
            {
                var cap = selectedCaps[k];
                QueueRibbon(pixels, cap.X, cap.Y, _shape.RibbonHeight, _shape.Bar + 4);
            }
        }
        int capIndex = 0;
        foreach(var cap in ranked)
        {
            bool tryOutline = (possible & (1u << capIndex++)) != 0;
            // The top feedback strip often contains several strong green text
            // components. A confirmed on-court hint still permits a measured
            // ribbon there, but a weak outline cannot lock onto the banner.
            bool banner = AcquisitionArea is { } play && cap.Y < height * Math.Min(.10, play.Top);
            var candidate = ReadCurvedFill(pixels, width, height, stride, cap, targetHue);
            if (candidate is null && green && !banner && cap.Area < 32)
            {
                var border = cap with { Left = Math.Max(0, cap.Left - 1), Right = Math.Min(width - 1, cap.Right + 1),
                    Top = Math.Max(0, cap.Top - 1), Bottom = Math.Min(height - 1, cap.Bottom + 1) };
                candidate = ReadCurvedFill(pixels, width, height, stride, border, targetHue, recoverMutedEdge: true);
            }
            if (candidate is null && !banner && tryOutline) candidate = FitOutline(pixels, width, height, stride, cap);
            if(candidate is not { } value || value.Score<.55)continue;
            if (_shell.HasValue && _shellTicks == _lastMeasurementTicks && UnrelatedOutline(value, _previous)) continue;
            if (!value.MeasuredFill && value.Score < .78 && !hasReliablePrior &&
                Progress(pixels, width, height, stride, value) <= .03) continue;
            bool sameMeter = best is { } current && SameCap(value,current);
            if(best is null || value.Score>best.Value.Score){if(!sameMeter)second=best?.Score??0;best=value;}else if(!sameMeter)second=Math.Max(second,value.Score);
        }
        // A larger window is only considered when no normal cap has already
        // located a measured ribbon.
        if (best is not { MeasuredFill: true })
        {
            if (pixels.Classified)
                foreach (var (x, y, _, _) in _deepCaps)
                    QueueRibbon(pixels, x, y, _shape.RibbonHeight, _shape.Bar + 4);
            foreach (var (x, y, side, _) in _deepCaps)
            {
                if (ReadDeepCap(pixels, width, height, stride, x, y, side) is not { } value || value.Score < .55) continue;
                bool sameMeter = best is { } current && SameCap(value, current);
                if (best is not { MeasuredFill: true } || value.Score > best.Value.Score)
                { if (!sameMeter) second = best?.Score ?? 0; best = value; }
                else if (!sameMeter) second = Math.Max(second, value.Score);
            }
        }
        if(best is { } found && second>found.Score-.06){Ambiguous=true;return null;}
        if(best is not { } selected)return null;
        return selected.MeasuredFill ? selected : selected with { Progress = Progress(pixels, width, height, stride, selected) };
    }
    internal bool MatchesCap(MeterPixels pixels, int i, double targetHue) => MatchesCap(pixels, i, targetHue, settings.ColorToleranceDegrees);
    internal static bool MatchesCap(MeterPixels pixels, int i, double targetHue, double toleranceDegrees)
    {
        if (pixels.Classified)
        {
            int flags = pixels.Flags(i);
            if ((flags & 8) == 0) return (flags & 1) != 0;
        }
        int b = pixels[i], g = pixels[i+1], r = pixels[i+2], high = Math.Max(r, Math.Max(g,b));
        if (high < 100 || high - Math.Min(r, Math.Min(g,b)) < 40) return false;
        double difference = Math.Abs(Hue(r,g,b) - targetHue);
        return Math.Min(difference, 360 - difference) <= toleranceDegrees;
    }

    private Measurement? FitOutline(MeterPixels pixels, int width, int height, int stride, Cap cap)
    {
        Measurement? best = null;
        Span<VisionBand> bands = stackalloc VisionBand[OutlineCount];
        int count = OutlineBands(cap, height, bands);
        for (int i = 0; i < count; i++)
        {
            var (x, y, h, bow, end, bar) = bands[i];
            double score = Score(pixels, width, height, stride, x, y, h, bow, end, bar);
            if (score < .55 || best is { } last && score <= last.Score) continue;
            best = new(RibbonBounds(width, height, x, y, Math.Sign(bow)), 0, score, h, x, y, bow, end, _shape.Bar);
        }
        return best;
    }

    private VisionCrop RibbonBounds(int width, int height, double x, double y, double side)
    {
        double h = _shape.RibbonHeight, bar = _shape.Bar;
        double left = Math.Max(0, x - (side < 0 ? .27 : .10) * h - bar);
        double right = Math.Min(width, x + (side > 0 ? .27 : .10) * h + bar);
        double top = Math.Max(0, y - bar), bottom = Math.Min(height, y + h + bar);
        return new(left / width, top / height, (right - left) / width, (bottom - top) / height);
    }

    // The queued indices remain available to the caller until the next component.
    private (int MinX, int MaxX, int MinY, int MaxY, int Count, double SumX, double SumY) ReadComponent(int start, int columns, int rows)
    {
        int head = 0, tail = 1, minX = start % columns, maxX = minX, minY = start / columns, maxY = minY;
        double sumX = 0, sumY = 0;
        _mask[start] = false;
        _queue[0] = start;
        while (head < tail)
        {
            int p = _queue[head++], x = p % columns, y = p / columns;
            sumX += x; sumY += y;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            for (int yy = Math.Max(0, y - 1); yy <= Math.Min(rows - 1, y + 1); yy++)
            for (int xx = Math.Max(0, x - 1); xx <= Math.Min(columns - 1, x + 1); xx++)
            {
                int neighbor = yy * columns + xx;
                if (!_mask[neighbor]) continue;
                _mask[neighbor] = false;
                _queue[tail++] = neighbor;
            }
        }
        return (minX, maxX, minY, maxY, tail, sumX, sumY);
    }
    private static bool SameCap(Measurement a,Measurement b)
    {
        double radius=Math.Min(a.Thickness,b.Thickness)*.75;
        if(Math.Abs(a.TargetX-b.TargetX)>radius || Math.Abs(a.TargetY-b.TargetY)>radius || a.Height/b.Height is < .75 or > 1.25)return false;
        double intersectionWidth=Math.Max(0,Math.Min(a.Bounds.Left+a.Bounds.Width,b.Bounds.Left+b.Bounds.Width)-Math.Max(a.Bounds.Left,b.Bounds.Left));
        double intersectionHeight=Math.Max(0,Math.Min(a.Bounds.Top+a.Bounds.Height,b.Bounds.Top+b.Bounds.Height)-Math.Max(a.Bounds.Top,b.Bounds.Top));
        return intersectionWidth*intersectionHeight>=.6*Math.Min(a.Bounds.Width*a.Bounds.Height,b.Bounds.Width*b.Bounds.Height);
    }
    private static double Score(MeterPixels p,int width,int height,int stride,double x,double y,double h,double bow,double end,double w)
    {
        // A score is zero unless at least 12 rows have a neutral interior. Check
        // that exact condition before sampling the much wider exterior.
        int supported = 0;
        for (int row = 2; row < 30 && supported < 14; row++)
        {
            if (supported + 30 - row < 12) return 0;
            double t = row/30d, cx = x+bow*4*t*(1-t)+end*t, cy = y+h*t;
            var middle = Pixel(p,width,height,stride,cx,cy);
            if (middle.Chroma >= 35 || middle.Luma <= 70) continue;
            double slope = (bow*4*(1-2*t)+end)/h, nx = 1/Math.Sqrt(1+slope*slope), ny = -slope*nx;
            var a = Pixel(p,width,height,stride,cx-nx*w*.1,cy-ny*w*.1);
            var b = Pixel(p,width,height,stride,cx+nx*w*.1,cy+ny*w*.1);
            if (a.Chroma < 35 && b.Chroma < 35 && Math.Min(a.Luma,b.Luma) > 70 &&
                Math.Max(middle.Luma, Math.Max(a.Luma,b.Luma))-Math.Min(middle.Luma, Math.Min(a.Luma,b.Luma)) < 18)
                supported++;
        }
        if (supported < 12) return 0;
        double total=0;
        for(int row=2;row<30;row++)
        {
            double t=row/30d,cx=x+bow*4*t*(1-t)+end*t,cy=y+h*t;
            double slope=(bow*4*(1-2*t)+end)/h,nx=1/Math.Sqrt(1+slope*slope),ny=-slope*nx;
            var middle=Pixel(p,width,height,stride,cx,cy);
            var outA=Pixel(p,width,height,stride,cx-nx*w*.6,cy-ny*w*.6);
            var outB=Pixel(p,width,height,stride,cx+nx*w*.6,cy+ny*w*.6);
            double neutral=middle.Chroma<25 && middle.Luma>55 ? 1:0;
            double sepA=Math.Max(Math.Abs(middle.Luma-outA.Luma),(outA.Chroma-middle.Chroma)*.7);
            double sepB=Math.Max(Math.Abs(middle.Luma-outB.Luma),(outB.Chroma-middle.Chroma)*.7);
            double contrast=Math.Clamp(Math.Min(sepA,sepB)/55,0,1);
            var rimA=Pixel(p,width,height,stride,cx-nx*w*.32,cy-ny*w*.32);
            var rimB=Pixel(p,width,height,stride,cx+nx*w*.32,cy+ny*w*.32);
            double rimSepA=Math.Max(Math.Abs(rimA.Luma-outA.Luma),(outA.Chroma-rimA.Chroma)*.7);
            double rimSepB=Math.Max(Math.Abs(rimB.Luma-outB.Luma),(outB.Chroma-rimB.Chroma)*.7);
            total+=neutral*.2+contrast*.3+Math.Clamp(Math.Min(rimSepA,rimSepB)/50,0,1)*.5;
        }
        // Penalize candidates whose gray ribbon interior keeps running past t = 1.0 (truncated early fit).
        int pastEndRibbon = 0;
        for(int ext=1;ext<=3;ext++)
        {
            double t=1d+ext*.045,cx=x+bow*4*t*(1-t)+end*t,cy=y+h*t;
            if(cy>=height-1)break;
            double slope=(bow*4*(1-2*t)+end)/h,nx=1/Math.Sqrt(1+slope*slope),ny=-slope*nx;
            var middle=Pixel(p,width,height,stride,cx,cy);
            var innerA=Pixel(p,width,height,stride,cx-nx*w*.1,cy-ny*w*.1);
            var innerB=Pixel(p,width,height,stride,cx+nx*w*.1,cy+ny*w*.1);
            if(middle.Chroma<35 && innerA.Chroma<35 && innerB.Chroma<35
                && Math.Min(middle.Luma,Math.Min(innerA.Luma,innerB.Luma))>70
                && Math.Max(middle.Luma,Math.Max(innerA.Luma,innerB.Luma))-Math.Min(middle.Luma,Math.Min(innerA.Luma,innerB.Luma))<18)
                pastEndRibbon++;
        }
        // A ribbon has a flat neutral interior across its width. Poster/text strokes
        // below a green feedback box can otherwise achieve a plausible edge score.
        return Math.Max(0, Math.Min(1,total/28*1.6*(supported>=14?1d:.88)) - pastEndRibbon*.12);
    }
    private double Progress(MeterPixels p,int width,int height,int stride,Measurement meter)
    {
        int left=Math.Max(0,(int)(meter.Bounds.Left*width)),top=Math.Max(0,(int)(meter.TargetY+meter.Height*.1));
        int right=Math.Min(width,(int)Math.Ceiling((meter.Bounds.Left+meter.Bounds.Width)*width));
        int bottom=Math.Min(height,(int)Math.Ceiling(meter.TargetY+meter.Height+meter.Thickness*.4));
        int columns=right-left,rows=bottom-top,count=columns*rows;
        if(count<=0)return 0;
        if(_mask.Length<count){_mask=new bool[count];_queue=new int[count];}
        // Match the acquisition sampling scale. A one-pixel interruption at 720p
        // spans two native rows at 1440p; a fixed radius of two would split the
        // rising fill there and report only the bottom half of the meter.
        int bridgeRadius = Math.Max(2, (int)Math.Ceiling(height / 720d) + 1);
        for(int yy=0;yy<rows;yy++)for(int xx=0;xx<columns;xx++)
        {
            var sample=Pixel(p,width,height,stride,left+xx,top+yy);
            double t=(top+yy-meter.TargetY)/meter.Height;
            double cx=meter.TargetX+meter.Bow*4*t*(1-t)+meter.End*t;
            _mask[yy*columns+xx]=sample.Chroma<35&&sample.Luma>=180&&Math.Abs(left+xx-cx)<meter.Thickness*.9;
        }
        double progress=0;int bestArea=0;
        for(int start=0;start<count;start++)
        {
            if(!_mask[start])continue;
            int head=0,tail=1,minY=start/columns,maxY=minY,minX=start%columns,maxX=minX;
            _queue[0]=start;_mask[start]=false;
            while(head<tail)
            {
                int index=_queue[head++],xx=index%columns,yy=index/columns;
                minY=Math.Min(minY,yy);maxY=Math.Max(maxY,yy);minX=Math.Min(minX,xx);maxX=Math.Max(maxX,xx);
                // Bridge only a resolution-scaled, one-720p-pixel compression gap.
                for(int dy=-bridgeRadius;dy<=bridgeRadius;dy++)for(int dx=-bridgeRadius;dx<=bridgeRadius;dx++)
                {int nx=xx+dx,ny=yy+dy;if(nx<0||nx>=columns||ny<0||ny>=rows)continue;int n=ny*columns+nx;if(_mask[n]){_mask[n]=false;_queue[tail++]=n;}}
            }
            // The detached horizontal tempo tick cannot satisfy the bottom-connected, vertical fill test.
            bool bottomAnchored = top+maxY>=meter.TargetY+meter.Height*.82 && maxX-minX<=meter.Thickness*2.2;
            double minVerticalSpan = bottomAnchored ? Math.Max(3, meter.Thickness*.35) : meter.Thickness*.8;
            if(top+maxY<meter.TargetY+meter.Height*.72 || maxY-minY<minVerticalSpan || tail<5 || maxX-minX>meter.Height*.7)continue;
            // This coarse acquisition scan cannot see into the tip. Report
            // only the observed rise and let the rail fit resolve the rest.
            if (tail > bestArea)
            {
                bestArea = tail;
                progress = meter.Bow != 0
                    ? CurvedProgress(meter.Height, top + minY - meter.TargetY)
                    : Math.Clamp((meter.TargetY + meter.Height - (top + minY)) / (meter.Height * .9), 0, 1);
            }
        }
        return progress;
    }
    internal static (double Luma,int Chroma) Pixel(MeterPixels p,int width,int height,int stride,double x,double y)
    {
        int i=PixelOffset(width,height,stride,x,y);
        uint bgra = p.Pixel(i);
        int b = (byte)bgra, g = (byte)(bgra >> 8), r = (byte)(bgra >> 16);
        return ((r*77+g*150+b*29)/256d, Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b)));
    }
    internal static double Hue(int r,int g,int b)
    {
        int max=Math.Max(r,Math.Max(g,b)),min=Math.Min(r,Math.Min(g,b)),delta=max-min;if(delta==0)return 0;
        double hue=max==r?60d*(g-b)/delta:max==g?120+60d*(b-r)/delta:240+60d*(r-g)/delta;return hue<0?hue+360:hue;
    }
    internal static VisionCrop ShiftPredicted(VisionCrop b, double dx, double dy)
    {
        double l = Math.Clamp(b.Left + dx, 0, Math.Max(0, 1 - b.Width));
        double t = Math.Clamp(b.Top + dy, 0, Math.Max(0, 1 - b.Height));
        return b with { Left = l, Top = t };
    }
    internal static VisionCrop Expand(VisionCrop b,double factor)
    {
        double l=Math.Max(0,b.Left-b.Width*factor),t=Math.Max(0,b.Top-b.Height*factor),r=Math.Min(1,b.Left+b.Width*(1+factor)),bottom=Math.Min(1,b.Top+b.Height*(1+factor));
        return new(l,t,r-l,bottom-t);
    }
    NbaMeterRails? INbaMeterDetector.Rails => Rails;
    bool INbaMeterDetector.RailsChanged => RailsChanged;
    void INbaMeterDetector.RestoreRails(NbaMeterRails? rails) => RestoreRails(rails);
    void INbaMeterDetector.ObserveIndicator(MeterPixels pixels, int width, int height, int stride, long captureTicks)
        => ObserveIndicator(pixels, width, height, stride, captureTicks);
    double? INbaMeterDetector.ReadEndpoint(MeterPixels pixels, int width, int height, int stride,
        ref double x, ref double y, double side, double bar, double meterHeight, bool inferredCap, out double? extent)
        => ReadEndpoint(pixels, width, height, stride, ref x, ref y, side, bar, meterHeight, inferredCap, out extent);
}
