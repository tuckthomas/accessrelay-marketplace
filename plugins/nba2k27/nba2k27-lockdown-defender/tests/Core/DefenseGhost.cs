using AccessRelayStudio.Packs.Nba2K27;

/// <summary>A simulated defender that follows the plan's stick with a delay, limited acceleration
/// and limited speed. It shows where the plan would have moved the player in a recorded game.
/// The limits are estimates, and the recorded matchup does not react to it.</summary>
internal sealed class DefenseGhost(CourtPoint start, double delay = NbaDefensePlan.Delay)
{
    private const double Speed = NbaDefensePlan.TopSpeed, Acceleration = 32;
    private readonly Queue<(double At, CourtPoint Velocity)> _sent = new();
    private CourtPoint _wanted;
    private double _time = double.NaN;

    internal CourtPoint At { get; private set; } = start;
    internal CourtPoint Velocity { get; private set; }
    internal NbaBody Body => new(At, Velocity);

    internal void Send(double time, NbaMoveWish wish) => _sent.Enqueue((time + delay, new CourtPoint(wish.StickX, -wish.StickY) * Speed));

    internal void Advance(double time)
    {
        if (double.IsNaN(_time)) _time = time;
        for (; _time < time - 1e-9; _time += .01)
        {
            while (_sent.TryPeek(out var next) && next.At <= _time) _wanted = _sent.Dequeue().Velocity;
            var change = _wanted - Velocity;
            Velocity += change.Length > Acceleration * .01 ? change.Unit() * (Acceleration * .01) : change;
            At += Velocity * .01;
        }
    }
}
