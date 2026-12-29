namespace AccessRelayStudio.Packs.Nba2K27;

// Body tracks are short-lived. No jersey or identity assumption is needed for collision checks.
internal sealed class NbaCourtRead
{
    internal readonly record struct Body(CourtPoint Position, CourtPoint Velocity, int Samples, double SeenAt,
        int Id, double? HeightFt, int HeightSamples);
    private int _nextId;
    internal IReadOnlyList<Body> Bodies => _tracks;
    internal double? PlayerHeightFt { get; private set; }
    private int _heightSamples;
    internal bool TallerDefender => _heightSamples >= 3 && PlayerHeightFt is { } own &&
        Defender is { HeightSamples: >= 3, HeightFt: { } height } && height - own >= .25;
    private List<Body> _tracks = [];
    private double _lastTime;
    internal Body? Defender { get; private set; }

    internal void Reset()
    {
        _tracks.Clear();
        Defender = null;
        PlayerHeightFt = null;
        _heightSamples = 0;
    }

    internal void Observe(double now, CourtPoint at, CourtPoint velocity, IReadOnlyList<CourtPoint> players,
        double? ownHeight = null, IReadOnlyDictionary<CourtPoint, double>? heights = null)
    {
        double dt = now - _lastTime;
        _lastTime = now;
        if (dt is <= 0 or > .35) Reset();
        if (ownHeight is { } own)
        {
            PlayerHeightFt = Blend(PlayerHeightFt, own, _heightSamples);
            _heightSamples++;
        }
        var next = new List<Body>(players.Count);
        Defender = null;
        double best = 0;
        foreach (var p in players)
        {
            if (!double.IsFinite(p.Length)) continue;
            // Require a unique match in both directions. Crossing tracks remain obstacles.
            double? height = heights != null && heights.TryGetValue(p, out double feet) ? feet : null;
            Body body = new(p, default, 1, now, 0, height, height.HasValue ? 1 : 0);
            double nearest = 1 + 20 * dt, runnerUp = double.PositiveInfinity;
            Body? match = null;
            foreach (var old in _tracks)
            {
                if (old.SeenAt < now - dt - .001) continue;
                double distance = (old.Position + old.Velocity * dt - p).Length;
                if (distance < nearest)
                {
                    runnerUp = nearest;
                    nearest = distance;
                    match = old;
                }
                else runnerUp = Math.Min(runnerUp, distance);
            }
            if (match is { } prior && runnerUp - nearest > .25 &&
                !players.Any(q => q != p && (prior.Position + prior.Velocity * dt - q).Length <= nearest + .25))
            {
                var delta = p - prior.Position;
                var measured = delta.Unit() * Math.Min(22, delta.Length / dt);
                body = new(p, prior.Samples == 1 ? measured : prior.Velocity * .55 + measured * .45,
                    (p - at).Length < 10 ? prior.Samples + 1 : 1, now, prior.Id,
                    height is { } ft ? Blend(prior.HeightFt, ft, prior.HeightSamples) : prior.HeightFt,
                    prior.HeightSamples + body.HeightSamples);
            }
            else body = body with { Id = ++_nextId };
            next.Add(body);
            var offset = p - at;
            if (body.Samples < 3 || offset.Length > 9) continue;
            double basketSide = -offset.Unit().Dot(at.Unit());
            double closing = (velocity - body.Velocity).Dot(offset.Unit());
            double mirror = velocity.Unit().Dot(body.Velocity.Unit());
            double score = 6 - offset.Length + 2 * basketSide + Math.Clamp(closing / 4, -2, 2)
                + 1.5 * mirror + .2 * Math.Min(6, body.Samples);
            if (score <= best || (basketSide < -.3 && closing < 2 && mirror < .6)) continue;
            best = score;
            Defender = body;
        }
        // An overlap can hide a defender for a few frames. Retain the
        // obstruction briefly without deriving motion from a stale point.
        foreach (var old in _tracks)
            if (now - old.SeenAt <= .32 && ((old.Position - at).Length < 9 ||
                Math.Abs(old.Position.Across) >= 17 && old.Position.Out <= 9) &&
                !next.Any(q => q.Id == old.Id) &&
                !next.Any(q => (q.Position - old.Position).Length <= 1 + 22 * dt))
                next.Add(old with { Velocity = default });
        _tracks = next;
    }

    private static double Blend(double? previous, double sample, int count) =>
        previous is { } value ? value + (sample - value) / Math.Min(6, count + 1) : sample;

    internal double Gap(CourtPoint at, double horizon)
    {
        double gap = 20;
        foreach (var body in _tracks)
        {
            // Check the whole segment. A fast closeout can cross the
            // shooting spot and already be moving away at the horizon.
            double speed2 = body.Velocity.Dot(body.Velocity);
            double closest = speed2 < .001 ? 0 : Math.Clamp((at - body.Position).Dot(body.Velocity) / speed2, 0, horizon);
            double predicted = (body.Position + body.Velocity * closest - at).Length;
            gap = Math.Min(gap, predicted);
        }
        return gap;
    }

    internal double Congestion(CourtPoint start, CourtPoint end)
    {
        var path = end - start;
        if (path.Length < .25) return 0;
        double cost = 0;
        foreach (var body in _tracks)
        {
            double along = (body.Position - start).Dot(path.Unit());
            if (along <= 0 || along >= path.Length) continue;
            cost += Math.Max(0, 3 - (start + path.Unit() * along - body.Position).Length);
        }
        return cost;
    }
}
