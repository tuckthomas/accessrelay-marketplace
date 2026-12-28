using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Feet and height use fractions of the source image. A pixel match is
// deliberately separate from a pose: it must never invent wrist keypoints.
internal readonly record struct PlayerTrack(VisionPoint Foot, double Height, string Source)
{
    internal bool Valid => Height > 0;
}

internal sealed class NbaPlayerTrack
{
    private readonly record struct Color(double L, double U, double V)
    {
        internal double Difference(Color b) =>
            .28 * Math.Abs(L - b.L) + Math.Abs(U - b.U) + Math.Abs(V - b.V);
        internal Color Blend(Color b) => new(.85*L+.15*b.L, .85*U+.15*b.U, .85*V+.15*b.V);
    }

    // Head, jersey, waist, shorts, lower legs and footwear. Avoid using
    // uniform color as the sole identity signal when players dress alike.
    private static ReadOnlySpan<double> Levels => [.09, .28, .45, .59, .79, .94];
    private readonly Color[] _kit = new Color[6];
    private int _samples;
    private PlayerTrack _last;
    private VisionPoint _velocity;
    private double _seen = double.NegativeInfinity, _learned = double.NegativeInfinity;
    internal bool Learned => _samples >= 3;

    private static bool Sample(ReadOnlySpan<byte> frame, int w, int h, int stride, PlayerTrack track,
        Span<Color> colors)
    {
        double size = track.Height * h;
        if (size < 28 || track.Foot.Y - track.Height < 0 || track.Foot.Y >= .91 ||
            track.Foot.X*w < size*.12 || track.Foot.X*w >= w - size*.12) return false;
        for (int i = 0; i < colors.Length; i++)
        {
            // Average small patches on both sides of the player's center.
            double b = 0, g = 0, r = 0;
            for (int j = -1; j <= 1; j++)
            for (int k = -2; k <= 2; k++)
            {
                int x = (int)(track.Foot.X*w + size*k*(i == 0 ? .019 : .036));
                int y = (int)(track.Foot.Y*h - size*(1 - Levels[i] + j*.022));
                int n = y*stride + x*4;
                b += frame[n]; g += frame[n+1]; r += frame[n+2];
            }
            double l = (r + g + b) / 45;
            double scale = 100 / (Math.Max(45, l) * 15);
            colors[i] = new(l, (r-g)*scale, (b-g)*scale);
        }
        return true;
    }

    private double Error(ReadOnlySpan<Color> colors)
    {
        double total = 0;
        for (int i = 0; i < colors.Length; i++)
            total += Math.Min(100, colors[i].Difference(_kit[i])) * (i is 1 or 3 ? 1.5 : 1);
        return total / 7;
    }

    internal PlayerTrack Observe(double now, ReadOnlySpan<byte> frame, int w, int h, int stride,
        VisionPoint? marker, VisionPersonPose? subject, VisionPersonPose[] people, CourtBoundary? floor)
    {
        if (now < _learned || now - _learned > 90) _samples = 0;
        double dt = now - _seen;
        bool continuous = dt is > 0 and <= .45;
        if (!continuous) _velocity = default;
        var predicted = new VisionPoint(_last.Foot.X + _velocity.X * Math.Min(.18, Math.Max(0,dt)),
            _last.Foot.Y + _velocity.Y * Math.Min(.18, Math.Max(0,dt)));
        Span<Color> colors = stackalloc Color[6];
        if (marker is { } bar && subject is { Confidence: >= .45 } pose)
        {
            var b = pose.Bounds;
            var foot = new VisionPoint(b.Left + b.Width/2, b.Top + b.Height);
            var tracked = new PlayerTrack(foot, b.Height, "pose");
            if (Math.Abs(foot.X-bar.X) < .04 && Math.Abs(foot.Y-bar.Y+.025) < .045 &&
                Sample(frame,w,h,stride,tracked,colors))
            {
                int nearby = 0;
                foreach (var p in people)
                    if (Math.Abs(p.Bounds.Left+p.Bounds.Width/2-bar.X) < .045 &&
                        Math.Abs(p.Bounds.Top+p.Bounds.Height-bar.Y+.025) < .055) nearby++;
                if (nearby == 1 && (!Learned || Error(colors) < 44))
                {
                    for (int i = 0; i < colors.Length; i++)
                        _kit[i] = _samples == 0 ? colors[i] : _kit[i].Blend(colors[i]);
                    _samples = Math.Min(3, _samples+1);
                    _learned = now;
                }
                return Remember(tracked,now);
            }
        }

        if (Learned && (marker.HasValue || (continuous && floor.HasValue)))
        {
            PlayerTrack best = default;
            double first = double.PositiveInfinity, second = first;
            foreach (var poseCandidate in people)
            {
                var b = poseCandidate.Bounds;
                var foot = new VisionPoint(b.Left+b.Width/2, b.Top+b.Height);
                var origin = marker ?? predicted;
                if (Math.Abs(foot.X-origin.X) > (marker.HasValue ? .045 : .10) ||
                    Math.Abs(foot.Y-origin.Y) > (marker.HasValue ? .075 : .14)) continue;
                var track = new PlayerTrack(foot,b.Height,"appearance");
                if (!Sample(frame,w,h,stride,track,colors)) continue;
                double score = Error(colors) + 90*Math.Abs(foot.X-origin.X) + 50*Math.Abs(foot.Y-origin.Y);
                if (score < first) { second = first; first = score; best = track; }
                else second = Math.Min(score,second);
            }
            if (first < 40 && second-first > 6) return Remember(best,now);
            if (!marker.HasValue && second-first <= 6) return default;

            // Search the original image when the pose is missing. Pixel-only
            // observations may move the track but cannot retrain or perpetuate it.
            if (!marker.HasValue && (now-_learned > 1.25 || !continuous)) return default;
            var center = marker is { } point ? new VisionPoint(point.X,point.Y-.025) : predicted;
            double height = continuous ? _last.Height : Math.Clamp(.30*center.Y,.095,.32);
            double bestCost = double.PositiveInfinity;
            PlayerTrack alternate = default;
            double altCost = bestCost;
            for (int j = -4; j <= 4; j++)
            for (int i = -5; i <= 5; i++)
            for (int k = -1; k <= 1; k++)
            {
                double size = height*(1+k*.13);
                var foot = new VisionPoint(center.X + i*height*h/w*.095, center.Y + j*height*.075);
                if (floor is { } court && !marker.HasValue)
                {
                    var at = court.Court.OnFloor(foot.X,foot.Y);
                    if (foot.Y < court.Top || at.Across < court.Left || at.Across > court.Right ||
                        at.Out is < -5.25 or > 88.75) continue;
                }
                var track = new PlayerTrack(foot,size,"pixels");
                if (!Sample(frame,w,h,stride,track,colors)) continue;
                double cost = Error(colors) + (Math.Abs(i)+Math.Abs(j))*(marker.HasValue ? 1.7 : .8);
                if (cost < bestCost)
                {
                    if (best.Valid && Separated(best,track)) { altCost = bestCost; alternate = best; }
                    bestCost = cost;
                    best = track;
                }
                else if (cost < altCost && Separated(best,track)) { alternate = track; altCost = cost; }
            }
            if (bestCost < 34 && (!alternate.Valid || !Separated(best,alternate) || altCost-bestCost > 4))
                return Remember(best,now);
        }
        // The marker still locates the search area before the outfit is known.
        if (marker is { } m)
            return new(new(m.X,m.Y-.025), Math.Clamp(.30*m.Y,.09,.32),"marker");
        return default;
    }

    private static bool Separated(PlayerTrack a, PlayerTrack b) =>
        Math.Abs(a.Foot.X-b.Foot.X) > .15*a.Height || Math.Abs(a.Foot.Y-b.Foot.Y) > .34*a.Height;

    private PlayerTrack Remember(PlayerTrack track, double now)
    {
        double dt = now-_seen;
        if (dt is > 0 and <= .45)
            _velocity = new(Math.Clamp((track.Foot.X-_last.Foot.X)/dt,-.45,.45),
                Math.Clamp((track.Foot.Y-_last.Foot.Y)/dt,-.6,.6));
        _seen = now;
        return _last = track;
    }
}
