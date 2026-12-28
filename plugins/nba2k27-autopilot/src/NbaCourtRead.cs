namespace AccessRelayStudio.Packs.Nba2K27;

// Body tracks are short-lived. No jersey or identity assumption is needed for collision checks.
internal sealed class NbaCourtRead
{
    internal readonly record struct Body(CourtPoint Position, CourtPoint Velocity, int Samples, double SeenAt);
    private List<Body> _tracks = [];
    private double _lastTime;
    internal Body? Defender { get; private set; }

    internal void Reset()
    {
        _tracks.Clear();
        Defender = null;
    }

    internal void Observe(double now, CourtPoint at, CourtPoint velocity, IReadOnlyList<CourtPoint> players)
    {
        double dt = now - _lastTime;
        _lastTime = now;
        if (dt is <= 0 or > .35) Reset();
        var next = new List<Body>(players.Count);
        Defender = null;
        double best = 0;
        foreach (var p in players)
        {
            if (!double.IsFinite(p.Length)) continue;
            // Require a unique match in both directions. Crossing tracks remain obstacles.
            Body body = new(p, default, 1, now);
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
                    (p - at).Length < 10 ? prior.Samples + 1 : 1, now);
            }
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
            if (now - old.SeenAt <= .32 && (old.Position - at).Length < 9 &&
                !next.Any(q => (q.Position - old.Position).Length <= 1 + 22 * dt))
                next.Add(old with { Velocity = default });
        _tracks = next;
    }

    internal double Gap(CourtPoint at, double horizon)
    {
        double gap = 20;
        foreach (var body in _tracks)
        {
            double predicted = (body.Position + body.Velocity * horizon - at).Length;
            predicted = Math.Min(predicted, (body.Position - at).Length);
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
