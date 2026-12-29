using System.Numerics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Distances in the same rim-relative floor coordinates as the player's feet.
// Each edge has its own evidence. An occluded corner can't shift the opposite wing.
internal readonly partial struct NbaCourtLines(double[]? offsets, int visible, int held)
{
    internal const int Left = 0, Right = 1, Stripe = 2, LeftCorner = 3, RightCorner = 4,
        Arc = 5, Sectors = 5, Count = Arc + Sectors;
    internal const double SectorAngle = 27 * Math.PI / 180;
    internal int Visible { get; } = visible;
    internal int Held { get; } = held;
    private double Offset(int i) => offsets?[i] ?? 0;
    internal double Lane(double sign) => NbaMidRangeGoal.HalfLane + Offset(sign < 0 ? Left : Right);
    internal double Top => NbaMidRangeGoal.FreeThrow + Offset(Stripe);
    internal double Corner(double sign) => Math.Min(22 + Offset(sign < 0 ? LeftCorner : RightCorner),
        EndRadius(sign) - .05);
    private double EndRadius(double sign) => 23.75 + Offset(sign < 0 ? Arc : Arc + Sectors - 1);
    internal double Join(double sign) => Math.Asin(Corner(sign) / EndRadius(sign));
    // Include the transition to the arc so a stance straddling the join
    // cannot be treated as a wing shot by moving the marker a few inches.
    internal bool InCorner(CourtPoint p) => Math.Abs(p.Across) >= 16 &&
        p.Out <= Math.Max(10, EndRadius(p.Across) * Math.Cos(Join(p.Across)) + 1);
    internal double Radius(double angle)
    {
        if (!double.IsFinite(angle)) return 23.75;
        double index = Math.Clamp(angle / SectorAngle + 2, 0, Sectors - 1);
        int i = (int)index;
        return 23.75 + Offset(Arc + i) * (1 - (index - i)) + Offset(Arc + Math.Min(i + 1, Sectors - 1)) * (index - i);
    }

    internal double PaintGap(CourtPoint p) => Math.Max(Math.Abs(p.Across) - Lane(p.Across), p.Out - Top);
    internal bool InPaint(CourtPoint p, double margin = 0) => PaintGap(p) <= margin;
    internal bool SideExit(CourtPoint p) => Math.Abs(p.Across) - Lane(p.Across) > p.Out - Top;
    internal double ThreeGap(CourtPoint p) => Math.Max(Math.Abs(p.Across) - Corner(p.Across),
        p.Length - Radius(Math.Atan2(p.Across, p.Out)));

    internal static CourtPoint Direction(double angle) => new(Math.Sin(angle), Math.Cos(angle));
    internal double Outer(CourtPoint unit) => Math.Min(Corner(unit.Across) / Math.Max(.001, Math.Abs(unit.Across)),
        Radius(Math.Atan2(unit.Across, unit.Out)));

    internal CourtPoint ShootingSpot(CourtPoint direction, bool mid)
    {
        var ray = direction.Unit();
        double inner = Math.Min(Lane(ray.Across) / Math.Max(.001, Math.Abs(ray.Across)), Top / Math.Max(.001, ray.Out));
        double outer = Outer(ray);
        return ray * (mid ? (inner + outer) / 2 : outer + 1.75);
    }
}

internal readonly record struct NbaCourtFit(ProjectedCourt? Court, NbaHoop Rim, bool Confirmed);

// The paint never moves on the floor. Learn where each line is once, then keep
// it there. Later readings only refine it, and a body can't switch it off.
internal sealed class NbaLineTracker
{
    private const int Rays = 20;
    // The projection reads the top of the arc slightly short on every court.
    private static readonly double[] Lens = [0, 0, 0, .15, .12, .05, -.29, -.47, -.3, .03];
    private readonly double[] _line = [.. Lens];
    private readonly int[] _count = new int[NbaCourtLines.Count];
    private readonly double[] _other = new double[NbaCourtLines.Count];
    private readonly int[] _others = new int[NbaCourtLines.Count];
    private readonly double[] _seen = new double[NbaCourtLines.Count];
    private VisionPoint _anchor;
    private double _time = double.NegativeInfinity, _zoom, _zoomSeen = double.NegativeInfinity;

    // Street courts have white lines. Some indoor courts have dark lines on a
    // bright floor. One court has one kind, so never mix them in a picture.
    internal bool Dark { get; private set; }
    private const int Settled = 3, Sections = 4;
    private int _proven, _rival;

    internal NbaLineTracker() => Array.Fill(_seen, double.NegativeInfinity);

    // Where the lines are, without evidence from this picture.
    internal NbaCourtLines Known => new([.. _line], 0, 0);

    // A new view of the same court. The camera has to be found again.
    internal void Reset() => _time = _zoomSeen = double.NegativeInfinity;

    // The free throw line gives the depth of the view. While a body covers it,
    // use the other lines. The width of the red ring is off by several feet.
    internal NbaCourtFit Locate(double now, NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        double aspect = w / (double)h, age = now - _zoomSeen;
        var court = Dark ? null : rim.Y < .18 ? null : NbaLaneLines.Measure(rim, pixels, w, h, stride);
        if (court is { } lane) _zoom = Zoom(lane, rim, aspect);
        else
        {
            if (age is >= 0 and <= 3) court = Refit(rim, pixels, w, h, stride);
            if (court == null && Search(rim, pixels, w, h, stride, Dark) is { } wide)
            {
                court = wide;
                _zoom = Zoom(wide, rim, aspect);
            }
        }
        if ((court == null || _proven < Settled) && Rival(court, rim, pixels, w, h, stride) is { } other)
        {
            court = other;
            _zoom = Zoom(other, rim, aspect);
        }
        if (Dark && court.HasValue) court = Anchor(rim, pixels, w, h, stride) ?? court;
        bool confirmed = court.HasValue;
        if (confirmed) _zoomSeen = now;
        else if (age is not (>= 0 and <= 1)) return new(null, rim, false);
        rim = rim with { Width = rim.Y * _zoom / aspect };
        return new(court ?? ProjectedCourt.From(rim, aspect), rim, confirmed);
    }

    // The free throw line gives the depth here too. Start from a court that
    // fits every section, then move it until that line is exactly in place.
    private ProjectedCourt? Anchor(NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        double aspect = w / (double)h, before = 0, beforeAt = double.NaN, best = .5, zoom = double.NaN;
        for (int n = -6; n <= 6; n++)
        {
            double at = _zoom + n * .0006;
            if (ProjectedCourt.From(rim with { Width = rim.Y * at / aspect }, aspect) is not { } court ||
                Measure(NbaCourtLines.Stripe, court, pixels, w, h, stride, out _, true) is not { } offset)
            {
                beforeAt = double.NaN;
                continue;
            }
            // Two neighbors on opposite sides of the line give the exact place.
            double off = Math.Abs(offset), place = at;
            if (!double.IsNaN(beforeAt) && before * offset <= 0 && Math.Abs(before - offset) is > 1e-6 and < 1)
                (off, place) = (0, beforeAt + (at - beforeAt) * before / (before - offset));
            if (off < best) (best, zoom) = (off, place);
            (before, beforeAt) = (offset, at);
        }
        if (double.IsNaN(zoom)) return null;
        _zoom = zoom;
        return ProjectedCourt.From(rim with { Width = rim.Y * zoom / aspect }, aspect);
    }

    private static ProjectedCourt? Search(NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride, bool dark) =>
        dark || rim.Y < .18 ? WideView(rim, pixels, w, h, stride, dark) : null;

    // Try the other kind of line only while this kind doesn't explain the
    // picture. It takes over after it has explained several pictures in a row.
    private ProjectedCourt? Rival(ProjectedCourt? own, NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        var other = !Dark ? Search(rim, pixels, w, h, stride, true)
            : rim.Y >= .18 ? NbaLaneLines.Measure(rim, pixels, w, h, stride) : Search(rim, pixels, w, h, stride, false);
        int theirs = other is { } trial ? Support(trial, pixels, w, h, stride, !Dark) : 0;
        int ours = theirs > 0 && own is { } court ? Support(court, pixels, w, h, stride, Dark) : 0;
        if (theirs == 0 || theirs <= 2 * ours)
        {
            _rival = 0;
            return null;
        }
        if (++_rival < Settled) return null;
        Dark = !Dark;
        _rival = _proven = 0;
        Lens.CopyTo(_line, 0);
        Array.Clear(_count);
        Array.Clear(_others);
        Array.Fill(_seen, double.NegativeInfinity);
        return other;
    }

    // Evidence for a whole court, which needs lines on several sides of it.
    private static int Support(ProjectedCourt court, ReadOnlySpan<byte> pixels, int w, int h, int stride, bool dark)
    {
        int total = 0, sections = 0, arcs = 0;
        for (int edge = 0; edge < NbaCourtLines.Count; edge++)
        {
            if (Measure(edge, court, pixels, w, h, stride, out int votes, dark) is null) continue;
            total += votes;
            sections++;
            if (edge >= NbaCourtLines.Arc) arcs++;
        }
        return sections >= Sections && arcs >= 2 && sections > arcs ? total : 0;
    }

    // Rim width that produces this court, relative to the height of the rim.
    private static double Zoom(ProjectedCourt court, NbaHoop rim, double aspect)
    {
        double low = .1, high = .24;
        for (int i = 0; i < 20; i++)
        {
            double middle = (low + high) / 2;
            if (ProjectedCourt.From(rim with { Width = rim.Y * middle / aspect }, aspect) is { } trial &&
                trial.Horizon > court.Horizon) low = middle;
            else high = middle;
        }
        return (low + high) / 2;
    }

    private ProjectedCourt? Refit(NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        ProjectedCourt? fit = null;
        double aspect = w / (double)h, best = 24, zoom = _zoom;
        for (int n = -8; n <= 8; n++)
        {
            double trial = _zoom + n * .0012, score = -.5 * Math.Abs(n);
            if (ProjectedCourt.From(rim with { Width = rim.Y * trial / aspect }, aspect) is not { } court) continue;
            for (int edge = 0; edge < NbaCourtLines.Count; edge++)
                if (_count[edge] > 0 && Measure(edge, court, pixels, w, h, stride, out int votes, Dark) is { } offset)
                    score += votes / (1 + 6 * Math.Abs(offset - _line[edge]));
            if (score <= best) continue;
            best = score;
            fit = court;
            zoom = trial;
        }
        _zoom = zoom;
        return fit;
    }

    // For display in the backcourt only. One pixel of apparent rim width can
    // move the far basket by several feet. The flattened top of the arc can
    // resemble the foul stripe here. Fit both wings and corners as well.
    internal static ProjectedCourt? WideView(NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride, bool dark = false)
    {
        ProjectedCourt? fit = null;
        double best = 28;
        double aspect = (double)w / h;
        ReadOnlySpan<int> probes = [NbaCourtLines.Stripe, NbaCourtLines.LeftCorner, NbaCourtLines.RightCorner,
            NbaCourtLines.Arc + 1, NbaCourtLines.Arc + 3];
        for (int n = 0; n <= 20; n++)
        {
            double width = rim.Y * (.13 + n * .003) / aspect;
            if (ProjectedCourt.From(rim with { Width = width }, aspect) is not { } trial) continue;
            double score = 0;
            foreach (int edge in probes)
                if (Measure(edge, trial, pixels, w, h, stride, out int votes, dark) is { } offset)
                    score += votes / (1 + Math.Abs(offset));
            if (score <= best) continue;
            best = score;
            fit = trial;
        }
        return fit;
    }

    // Without a confirmed depth a reading only holds for this picture.
    internal NbaCourtLines Observe(double now, ProjectedCourt court, ReadOnlySpan<byte> pixels, int w, int h, int stride,
        bool confirmed = true)
    {
        if (w < 320 || h < 180 || stride < (long)w * 4 || pixels.Length < (long)h * stride)
        {
            Reset();
            return default;
        }
        var anchor = court.OnScreen(new(0, 23.75));
        if (now < _time || now - _time > .28 || Math.Abs(anchor.X - _anchor.X) > .025 ||
            Math.Abs(anchor.Y - _anchor.Y) > .035) Array.Fill(_seen, double.NegativeInfinity);
        _time = now;
        _anchor = anchor;
        int visible = 0, held = 0;
        double[] offsets = [.. _line];
        for (int i = 0; i < offsets.Length; i++)
        {
            if (Measure(i, court, pixels, w, h, stride, out _, Dark) is { } measured && (!confirmed || Learn(i, measured)))
            {
                visible |= 1 << i;
                _seen[i] = now;
                offsets[i] = confirmed ? _line[i] : measured;
            }
            else if (now - _seen[i] <= 1) held |= 1 << i;
        }
        int sections = BitOperations.PopCount((uint)visible);
        if (confirmed && _proven < Settled && sections >= Sections) _proven++;
        return new(offsets, visible, held);
    }

    // A shoe or a parallel stripe is wrong for a moment. A different court
    // is wrong in the same place until the line is learned again.
    private bool Learn(int i, double measured)
    {
        if (_count[i] == 0 || Math.Abs(measured - _line[i]) <= .3)
        {
            _count[i]++;
            _line[i] = _count[i] == 1 ? measured : _line[i] + (measured - _line[i]) * Math.Max(.04, 1d / _count[i]);
            _others[i] = 0;
            return true;
        }
        _others[i] = _others[i] > 0 && Math.Abs(measured - _other[i]) <= .3 ? _others[i] + 1 : 1;
        _other[i] = _others[i] == 1 ? measured : _other[i] + (measured - _other[i]) / _others[i];
        if (_others[i] < Math.Clamp(_count[i], 3, 20)) return false;
        _line[i] = _other[i];
        _count[i] = _others[i];
        _others[i] = 0;
        return true;
    }

    private static double? Measure(int edge, ProjectedCourt court, ReadOnlySpan<byte> pixels, int w, int h, int stride, out int votes, bool dark)
    {
        Span<double> hits = stackalloc double[Rays];
        Span<int> samples = stackalloc int[Rays];
        int count = 0;
        for (int k = 0; k < Rays; k++)
        {
            double u = (k + .5) / Rays;
            double side = edge is NbaCourtLines.Left or NbaCourtLines.LeftCorner ? -1 : 1;
            CourtPoint center, normal;
            if (edge == NbaCourtLines.Stripe)
            {
                center = new(15 * (u - .5), NbaMidRangeGoal.FreeThrow);
                normal = new(0, 1);
            }
            else if (edge < NbaCourtLines.Arc)
            {
                bool lane = edge < NbaCourtLines.Stripe;
                center = new(side * (lane ? NbaMidRangeGoal.HalfLane : 22), -4.5 + u * (lane ? 17.5 : 12));
                normal = new(side, 0);
            }
            else
            {
                normal = NbaCourtLines.Direction((edge - NbaCourtLines.Arc - 2.5 + u) * NbaCourtLines.SectorAngle);
                center = normal * 23.75;
            }
            if (Probe(court, center, normal, pixels, w, h, stride, edge >= NbaCourtLines.Arc ? 20 : 14, dark) is not { } offset)
                continue;
            hits[count] = offset;
            samples[count++] = k;
        }

        // Keep the densest group of offsets. Require support distributed over
        // the segment so a shoe, a jersey or a crossing stripe can't win.
        int best = 6;
        double? result = null;
        for (int i = 0; i < count; i++)
        {
            int n = 0, first = Rays, last = 0;
            double sum = 0;
            for (int j = 0; j < count; j++)
            {
                if (Math.Abs(hits[j] - hits[i]) > .36) continue;
                first = Math.Min(first, samples[j]);
                last = samples[j];
                sum += hits[j];
                n++;
            }
            if (n <= best || last - first < Rays / 2) continue;
            result = sum / n;
            best = n;
        }
        votes = result.HasValue ? best : 0;
        return result;
    }

    // Probe across the expected stripe in floor space. Sampling both flanks
    // rejects broad highlights and works on tan wood as well as painted floors.
    private static double? Probe(ProjectedCourt court, CourtPoint center, CourtPoint normal,
        ReadOnlySpan<byte> pixels, int w, int h, int stride, int steps, bool dark)
    {
        int Index(double distance)
        {
            var p = court.OnScreen(center + normal * distance);
            int x = (int)Math.Round(p.X * w), y = (int)Math.Round(p.Y * h);
            return x < 0 || x >= w || y < h * .18 || y >= h * .9 ? -1 : y * stride + x * 4;
        }
        // White paint is bright in every color. Red, blue or black paint on a
        // bright floor is darkest in green, whatever color the floor has.
        int Low(ReadOnlySpan<byte> f, int i) => dark ? 255 - f[i + 1] : Math.Min(f[i], Math.Min(f[i + 1], f[i + 2]));

        double best = 0;
        double? hit = null;
        for (int i = -steps; i <= steps; i++)
        {
            double d = i * .12;
            int at = Index(d);
            if (at < 0 || Low(pixels, at) < 120) continue;
            int a = Index(d - .45), b = Index(d + .45);
            if (a < 0 || b < 0) continue;
            int white = Low(pixels, at), before = Low(pixels, a), after = Low(pixels, b);
            int ridge = white - Math.Max(before, after);
            if (ridge < (dark ? 28 : 12)) continue;
            double strength = Math.Min(85, ridge) + .35 * Math.Min(90, Math.Abs(before - after)) - Math.Abs(i) * .85;
            if (strength <= best) continue;
            hit = d;
            best = strength;
        }
        return hit;
    }
}
