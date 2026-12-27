using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal static class NbaPassingLane
{
    // A floor name is rendered below the player. Prefer matching visible feet
    // over treating the text itself as a player, especially on camera zooms.
    internal static CourtPoint? Locate(ProjectedCourt court, VisionPoint label,
        CourtPoint player, IReadOnlyList<CourtPoint> others)
    {
        CourtPoint estimate = court.OnFloor(label.X, label.Y);
        double best = .065;
        foreach (var point in others)
        {
            var screen = court.OnScreen(point);
            double error = Math.Abs(screen.X - label.X) * 1.6 + Math.Abs(screen.Y - label.Y);
            if (error >= best) continue;
            best = error;
            estimate = point;
        }
        return Math.Abs(estimate.Across) <= 25.75 && estimate.Out is >= -6 and <= 89 &&
            (estimate - player).Length > 3 ? estimate : null;
    }

    // Penalize bodies intersecting the finite passing segment, including a
    // defender at the catch point. Exclude the passer's own pose.
    internal static double Penalty(CourtPoint from, CourtPoint to, IReadOnlyList<CourtPoint> others)
    {
        var line = to - from;
        double length = line.Length;
        var direction = line.Unit();
        double clearance = 6;
        foreach (var body in others)
        {
            var offset = body - from;
            if (offset.Length < 1.8) continue;
            double along = Math.Clamp(offset.Dot(direction), 0, length);
            clearance = Math.Min(clearance, (offset - direction * along).Length);
        }
        return 4 * Math.Max(0, 3.75 - clearance) + Math.Max(0, length - 18) * .8 +
            Math.Max(0, 7 - length) * 1.3;
    }

    internal static bool Open(CourtPoint from, CourtPoint to, IReadOnlyList<CourtPoint> others) =>
        (to - from).Length is >= 5 and <= 24 && Penalty(from, to, others) <= 4;

    internal static double RunX(CourtPoint player, CourtPoint from, IReadOnlyList<CourtPoint> bodies)
    {
        // Keep sprinting upcourt. Favor the side with a clear return pass.
        double best = double.PositiveInfinity, x = 0;
        for (int i = -3; i <= 3; i++)
        {
            var point = player + new CourtPoint(i * 2.5, -10);
            if (Math.Abs(point.Across) > 22.5) continue;
            double score = Penalty(from, point, bodies) + Math.Abs(i) * .45 + Math.Abs(point.Across) * .06;
            if (score < best) (best, x) = (score, i * .22);
        }
        return x;
    }
}
