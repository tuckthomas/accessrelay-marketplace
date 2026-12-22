namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Where a player is on the floor and how fast their hips are moving, in feet and seconds.
/// Certainty falls from 1 toward 0 while they change speed or direction, as in a hesitation.</summary>
internal readonly record struct NbaBody(CourtPoint At, CourtPoint Velocity, double Certainty = 1);

/// <summary>A movement a behavior would like to make. It is only a wish: nothing here can reach a
/// controller. Stick values run from -1 to 1, right and up the picture.</summary>
internal readonly record struct NbaMoveWish(double StickX, double StickY, CourtPoint Target, CourtPoint Expected, string Reason);

/// <summary>Decides how to stay between one player and the basket. It knows floor positions only,
/// so recordings, tests and later features can all use it without a picture or a controller.</summary>
internal static class NbaDefensePlan
{
    // Seconds from seeing a move until the game shows our answer: about 80 ms to scan plus
    // the 90 to 150 ms that saved shots took to register.
    internal const double Delay = .2;
    private const double Cushion = 5, ExtraCushion = 2.5, Still = .5, PickUp = 30, Brake = .3;
    // Fastest sprint seen in the recorded game, in feet per second.
    internal const double TopSpeed = 18;

    internal static NbaMoveWish Decide(NbaBody me, NbaBody matchup, IReadOnlyList<CourtPoint> others, double delay = Delay)
    {
        double certainty = Math.Clamp(matchup.Certainty, 0, 1);
        // Momentum carries a player who runs steadily. Do not chase one who is changing direction.
        var expected = matchup.At + matchup.Velocity * (delay * certainty);
        double distance = expected.Length;
        // When unsure, give ground toward the basket instead of lunging at a fake.
        // A player running at the basket needs more room, because turning to run with them takes time.
        double rushing = Math.Max(0, -matchup.Velocity.Dot(expected.Unit()));
        double gap = Math.Min(Cushion + ExtraCushion * (1 - certainty) + Brake * rushing, distance * .5);
        // Wait near the three-point line for someone still bringing the ball up.
        var target = expected.Unit() * Math.Min(distance - gap, PickUp - Cushion);
        var mine = me.At + me.Velocity * delay;
        string reason = certainty < .5 ? "giveGround" : "mirror";
        if (Screen(mine, target, others) is { } way) (target, reason) = (way, "aroundScreen");
        var error = target - mine;
        if (error.Length < Still && matchup.Velocity.Length < 2) return new(0, 0, target, expected, "set");
        // Position matters more than matching their pace. Copying all of it overruns a crossover.
        var speed = matchup.Velocity * (.6 * certainty) + error * 4;
        var stick = speed * (1 / Math.Max(TopSpeed, speed.Length));
        return new(stick.Across, -stick.Out, target, expected, reason);
    }

    // Steps around a body standing on the straight path, on the side that is already nearer.
    private static CourtPoint? Screen(CourtPoint from, CourtPoint to, IReadOnlyList<CourtPoint> others)
    {
        var path = to - from;
        if (path.Length < 2) return null;
        var along = path.Unit();
        foreach (var body in others)
        {
            var offset = body - from;
            double ahead = offset.Dot(along), side = offset.Across * along.Out - offset.Out * along.Across;
            if (ahead < .5 || ahead > Math.Min(path.Length, 6) || Math.Abs(side) > 1.8) continue;
            double pass = side > 0 ? -2.2 : 2.2;
            return body + new CourtPoint(along.Out, -along.Across) * pass;
        }
        return null;
    }

    /// <summary>In front means nearer the basket than the matchup and close to their straight line to it.</summary>
    internal static bool InFront(CourtPoint me, CourtPoint matchup) => OffLine(me, matchup) is <= 2.5;

    /// <summary>Feet between a defender and the matchup's straight line to the basket, or null when beaten.</summary>
    internal static double? OffLine(CourtPoint me, CourtPoint matchup)
    {
        var lane = matchup.Unit();
        double depth = me.Dot(lane);
        return depth > matchup.Length ? null : Math.Abs(me.Across * lane.Out - me.Out * lane.Across);
    }
}
