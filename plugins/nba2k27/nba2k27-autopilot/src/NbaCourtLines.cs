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

internal sealed class NbaLineTracker
{
    private const int Rays = 20;
    private readonly double[] _last = new double[NbaCourtLines.Count];
    private readonly double[] _seen = new double[NbaCourtLines.Count];
    private VisionPoint _anchor;
    private double _time = double.NegativeInfinity;

    internal void Reset() => _time = double.NegativeInfinity;

    // For display in the backcourt only. One pixel of apparent rim width can
    // move the far basket by several feet. The flattened top of the arc can
    // resemble the foul stripe here. Fit both wings and corners as well.
    internal static ProjectedCourt? WideView(NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride)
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
                if (Measure(edge, trial, pixels, w, h, stride, out int votes) is { } offset)
                    score += votes / (1 + Math.Abs(offset));
            if (score <= best) continue;
            best = score;
            fit = trial;
        }
        return fit;
    }

    internal NbaCourtLines Observe(double now, ProjectedCourt court, ReadOnlySpan<byte> pixels, int w, int h, int stride)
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
        var offsets = new double[NbaCourtLines.Count];
        for (int i = 0; i < offsets.Length; i++)
        {
            if (Measure(i, court, pixels, w, h, stride, out _) is { } measured)
            {
                visible |= 1 << i;
                if (now - _seen[i] < .12 && Math.Abs(measured - _last[i]) < .45)
                    measured = .65 * _last[i] + .35 * measured;
                _seen[i] = now;
                offsets[i] = _last[i] = measured;
            }
            else if (now - _seen[i] <= .25)
            {
                // Never refresh the age of a held measurement.
                held |= 1 << i;
                offsets[i] = _last[i];
            }
        }
        return new(offsets, visible, held);
    }

    private static double? Measure(int edge, ProjectedCourt court, ReadOnlySpan<byte> pixels, int w, int h, int stride, out int votes)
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
            if (Probe(court, center, normal, pixels, w, h, stride, edge >= NbaCourtLines.Arc ? 20 : 14) is not { } offset)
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
        ReadOnlySpan<byte> pixels, int w, int h, int stride, int steps)
    {
        int Index(double distance)
        {
            var p = court.OnScreen(center + normal * distance);
            int x = (int)Math.Round(p.X * w), y = (int)Math.Round(p.Y * h);
            return x < 0 || x >= w || y < h * .18 || y >= h * .9 ? -1 : y * stride + x * 4;
        }
        static int Low(ReadOnlySpan<byte> f, int i) => Math.Min(f[i], Math.Min(f[i + 1], f[i + 2]));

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
            if (ridge < 12) continue;
            double strength = Math.Min(85, ridge) + .35 * Math.Min(90, Math.Abs(before - after)) - Math.Abs(i) * .85;
            if (strength <= best) continue;
            hit = d;
            best = strength;
        }
        return hit;
    }
}
