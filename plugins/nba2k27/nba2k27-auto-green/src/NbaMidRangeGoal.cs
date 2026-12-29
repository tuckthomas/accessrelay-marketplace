using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>What the Mid-Range Shots goal knows about one moment.</summary>
internal readonly record struct NbaOffenseView(NbaPhase Phase, bool Mine, int? Clock, CourtPoint? Me, IReadOnlyList<CourtPoint> Others, bool Attacking = true);

/// <summary>Right after a rebound or steal the picture still shows the basket the user was defending.
/// Being far from the visible basket proves that the camera has turned to the other one.</summary>
internal sealed class NbaAttack
{
    private const double Far = 30, Longest = 6;
    private double? _gained;
    private bool _turned;

    internal bool Update(double seconds, NbaPhase phase, CourtPoint? me)
    {
        if (phase == NbaPhase.TheirBall) (_gained, _turned) = (null, false);
        if (phase != NbaPhase.OurBall) return false;
        _gained ??= seconds;
        _turned |= me is { Length: > Far } || seconds - _gained > Longest;
        return _turned;
    }
}

/// <summary>Jump shots from inside or on the three-point line, never close shots, layups or dunks.
/// It lists what the player could do and how much each serves the goal. Studio's engine chooses,
/// and nothing here can reach a controller.</summary>
internal static class NbaMidRangeGoal
{
    internal const string Kind = "nba.midRange";
    // Feet from the basket. Nearer than this the game may turn a jump shot into a close shot.
    internal const double Nearest = 10;
    // Floor positions were up to 4 ft off in the recorded game. Unless the shot clock is running out,
    // step away from the edges instead of risking a three or a close shot.
    private const double Closest = 12, Farthest = 20;
    private const double Spot = 15, Room = 4, Hurry = 4;

    internal static bool Counts(NbaMake make) => make is { Points: 2, Feet: >= Nearest };

    /// <summary>Stepping on the line is still a two, so the line itself belongs to the inside.</summary>
    internal static bool InRange(CourtPoint at) => at.Length >= Nearest && !BeyondLine(at);
    internal static bool BeyondLine(CourtPoint at) => at.Length > 23.75 || Math.Abs(at.Across) > 22;

    /// <summary>The option, and where to run for it. A shot has no move.</summary>
    internal static (PlayOption Option, NbaMoveWish? Move)[] Options(NbaOffenseView view)
    {
        if (view.Phase is NbaPhase.Unknown or NbaPhase.Stopped) return [(new("wait", "The ball is not in play."), null)];
        if (view.Phase == NbaPhase.TheirBall) return [(new("defend", "The other team has the ball.", .5), null)];
        if (view.Me is not { } me) return [(new("wait", "Your player is not visible."), null)];

        if (!view.Attacking) return [(new("bringUp", "Bring the ball to your basket."), null)];

        var (spot, quality) = Best(me, view.Others);
        var path = spot - me;
        var stick = path.Unit() * Math.Min(1, path.Length / 3);
        var move = new NbaMoveWish(stick.Across, -stick.Out, spot, me, "midRange");
        if (!view.Mine) return [(Helps("getOpen", "A teammate has the ball. Get open in mid-range.", .4), move)];

        double room = Space(me, view.Others);
        bool sure = me.Length is >= Closest and <= Farthest, open = room >= Room, late = view.Clock <= Hurry;
        var shot = BeyondLine(me) ? new PlayOption("shootThree", "Beyond the three-point line.", .6) { Breaks = [Kind] }
            : !InRange(me) ? new PlayOption("shootClose", "Too close to the basket.", .6) { Breaks = [Kind] }
            : Helps("shootMidRange", late ? "The shot clock is running out." : !sure ? "Too near the edge of mid-range." : open ? "Open in mid-range." : "A defender is too close.",
                late ? 1 : open && sure ? .7 + .3 * Fit(me) : .2);
        return [(shot, null), (Helps("moveToMidRange", "Move to an open mid-range spot.", .3 + .3 * quality), move)];
    }

    private static PlayOption Helps(string id, string reason, double help) => new(id, reason) { Helps = new Dictionary<string, double> { [Kind] = help } };

    // Best around 15 ft, falling off toward the paint and the line.
    private static double Fit(CourtPoint at) => Math.Clamp(1 - Math.Abs(at.Length - Spot) / 9, 0, 1);

    // Teams look alike in street clothes, so a teammate also counts as someone in the way.
    private static double Space(CourtPoint at, IReadOnlyList<CourtPoint> others) => others.Count == 0 ? 20 : others.Min(o => (o - at).Length);

    private static (CourtPoint At, double Quality) Best(CourtPoint me, IReadOnlyList<CourtPoint> others)
    {
        (CourtPoint, double) best = (default, double.NegativeInfinity);
        for (int angle = -75; angle <= 75; angle += 15)
        {
            double a = angle * Math.PI / 180;
            var at = new CourtPoint(Math.Sin(a), Math.Cos(a)) * Spot;
            double quality = .7 * Math.Min(1, Space(at, others) / 8) + .3 * Math.Max(0, 1 - (at - me).Length / 30);
            if (quality > best.Item2) best = (at, quality);
        }
        return best;
    }
}
