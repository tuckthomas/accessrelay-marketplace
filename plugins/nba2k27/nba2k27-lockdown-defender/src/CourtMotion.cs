namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Estimate movement from actual floor observations, independent of pose rate.</summary>
internal sealed class CourtMotion
{
    private readonly Queue<(double Time, CourtPoint Point)> _samples = new();
    private double _lastTime;
    private CourtPoint _lastPoint;

    internal void Reset() => _samples.Clear();

    internal NbaBody Observe(double seconds, CourtPoint at)
    {
        double step = seconds - _lastTime;
        if (step is <= 0 or > .35 || (at - _lastPoint).Length > 1.25 + 24 * step)
            Reset();
        _lastTime = seconds;
        _lastPoint = at;
        // At high frame rates a single pixel of foot jitter looks like a sprint.
        // Measure a short stride and compare it with the preceding one.
        while (_samples.Count > 0 && seconds - _samples.Peek().Time > .55) _samples.Dequeue();
        var recent = _samples.TryPeek(out var first) ? first : (seconds, at);
        foreach (var sample in _samples)
        {
            if (seconds - sample.Time < .10) break;
            recent = sample;
        }
        _samples.Enqueue((seconds, at));
        var (time, point) = recent;
        double dt = seconds - time;
        var delta = at - point;
        if (dt < .025 || delta.Length < .20) return new(at, default, 0);

        var velocity = delta.Unit() * Math.Min(NbaDefensePlan.TopSpeed, delta.Length / dt);
        double certainty = .45;
        if (time - first.Time >= .06)
        {
            var prior = point - first.Point;
            double agreement = velocity.Unit().Dot(prior.Unit());
            if (prior.Length > .25 && agreement < -.25)
            {
                // Discard the old lead as soon as the player plants and cuts.
                Reset();
                _samples.Enqueue((time, point));
                _samples.Enqueue((seconds, at));
                certainty = .20;
            }
            else if (prior.Length > .25 && agreement > 0)
            {
                var trend = (at - first.Point) * (1 / (seconds - first.Time));
                if (trend.Length > NbaDefensePlan.TopSpeed) trend = trend.Unit() * NbaDefensePlan.TopSpeed;
                velocity += (trend - velocity) * (.4 * agreement);
                certainty += .55 * agreement;
            }
        }
        return new(at, velocity, certainty * Math.Clamp((velocity.Length - 1) / 6, 0, 1));
    }
}
