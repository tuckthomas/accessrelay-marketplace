using System.Text.Json.Serialization;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record NbaModeBaseline(double TimingMs, double TempoMs)
{
    // A replacement must not resurrect a previous correction for identical baseline values.
    // Omit the new field on existing calibrations to preserve their configuration keys.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CopyId { get; init; }
}

internal sealed record NbaTuningPolicy
{
    public bool Locked { get; init; }
    public bool Filter { get; init; }
    public bool Rollback { get; init; }
    public bool Limits { get; init; }
    public double StepMs { get; init; } = 4;
    public double SessionMs { get; init; } = 12;
    public double ProfileMs { get; init; } = 80;
    public void Validate()
    {
        if (!(StepMs is >= .1 and <= 100 && SessionMs >= StepMs && SessionMs <= ProfileMs && ProfileMs <= 1000))
            throw new InvalidDataException("Set increasing shot, session and profile limits between 0.1 and 1,000 ms. A shot can change by at most 100 ms.");
    }
}

// A new session starts a new budget. Each lane keeps its own starting point.
internal sealed class NbaTuningGuard
{
    private readonly Dictionary<string, double> _starts = [];
    private readonly Queue<(bool Green, double Timing, double Tempo)> _window = new();
    private long _session;
    private string? _key;
    private (double Timing, double Tempo)? _rollback;

    internal void Start(long session, string key)
    {
        if (_session == session && key == _key) return;
        _session = session;
        _key = key;
        _starts.Clear();
        _window.Clear();
        _rollback = null;
    }

    internal double? Limit(NbaTuningPolicy policy, string lane, double current, double? target)
    {
        if (!policy.Limits || target is null) return target;
        if (!_starts.TryGetValue(lane, out var start)) _starts[lane] = start = current;
        double low = Math.Max(-policy.ProfileMs, Math.Max(current - policy.StepMs, start - policy.SessionMs));
        double high = Math.Min(policy.ProfileMs, Math.Min(current + policy.StepMs, start + policy.SessionMs));
        // A newly configured cap must never force an unsolicited correction.
        if (low > high || current < low || current > high) return null;
        double bounded = Math.Clamp(target.Value, low, high);
        return bounded == current && target != current ? null : bounded;
    }

    internal (double Timing, double Tempo)? Observe(bool green, double timing, double tempo)
    {
        if (_rollback is { } pending)
        {
            if (Math.Abs(pending.Timing - timing) > .001 || Math.Abs(pending.Tempo - tempo) > .001) return pending;
            _rollback = null;
        }
        _window.Enqueue((green, timing, tempo));
        if (_window.Count < 20) return null;
        var first = _window.Take(10).ToArray();
        int recent = _window.Skip(10).Count(x => x.Green);
        _window.Dequeue();
        if (first.Count(x => x.Green) < 8 || recent > 4) return null;
        var best = first.Where(x => x.Green).OrderBy(x => x.Timing).ToArray();
        var previous = best[best.Length / 2];
        _window.Clear();
        if (previous.Timing == timing && previous.Tempo == tempo) return null;
        return _rollback = (previous.Timing, previous.Tempo);
    }
}
