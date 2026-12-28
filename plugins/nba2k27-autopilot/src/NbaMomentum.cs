namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Predicts where the player comes to rest. The game answers the stick about .3 s after the video that
/// prompted it, so the sticks already sent keep moving the player after a release.</summary>
internal sealed class NbaMomentum
{
    private const double Delay = .3, Run = 13, Sprint = 17, Start = .35, Stop = .12, Step = .02;
    /// <summary>Feet traveled after a release for every ft/s, when no earlier stick is known.</summary>
    internal const double Release = .28;
    private readonly Queue<(double Time, CourtPoint Speed)> _sent = new();

    internal void Reset() => _sent.Clear();

    internal void Sent(double seconds, NbaAutopilotDecision choice)
    {
        while (_sent.TryPeek(out var old) && (old.Time >= seconds || seconds - old.Time > .5)) _sent.Dequeue();
        var stick = choice.Action == NbaAutopilotAction.Wait || choice.TriggerAutoGreen
            ? default : new CourtPoint(choice.StickX, -choice.StickY);
        _sent.Enqueue((seconds, stick.Length < .2 ? default : stick * (choice.Sprint ? Sprint : Run)));
    }

    internal CourtPoint Coast(double seconds, CourtPoint velocity)
    {
        if (!_sent.TryPeek(out var first) || seconds - first.Time < .1) return velocity * Release;
        CourtPoint moved = default, v = velocity;
        for (double t = Step; t <= Delay + .3; t += Step)
        {
            CourtPoint want = default;
            if (t < Delay)
            {
                want = velocity;
                foreach (var (time, speed) in _sent)
                    if (time <= seconds + t - Delay) want = speed;
            }
            v += (want - v) * (Step / (want.Length < v.Length ? Stop : Start));
            moved += v * Step;
        }
        return moved;
    }

    internal static CourtPoint Speed(IReadOnlyCollection<(double Time, CourtPoint Point)> path)
    {
        if (path.Count < 2) return default;
        double mean = path.Average(p => p.Time), spread = 0;
        CourtPoint sum = default;
        foreach (var (time, point) in path)
        {
            spread += (time - mean) * (time - mean);
            sum += point * (time - mean);
        }
        return spread < 1e-5 ? default : sum * (1 / spread);
    }
}
