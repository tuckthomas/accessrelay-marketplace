using AccessRelayStudio.Core;

namespace AccessRelay.GtaVi;

// Identity coordinates may differ from the aim point (e.g. pelvis vs. knee).
internal interface ITarget
{
    double X { get; }
    double Y { get; }
    double Score { get; }
}

internal static class Targeting
{
    internal static bool Candidate(VisionPersonPose pose, double confidence, double minHeight, double playerBottom)
    {
        var b = pose.Bounds;
        return pose.Keypoints.Length >= 17 && pose.Confidence >= confidence &&
            b.Height >= minHeight && b.Height <= .63 && b.Width is >= .012 and <= .28 &&
            b.Width <= b.Height * .95 && !(b.Top + b.Height >= playerBottom && b.Height > .35 && b.Left < .49);
    }

    internal static double Distance(double x, double y, double aspect) =>
        Math.Sqrt(x * x + y * y / (aspect * aspect));

    internal static void AddDistinct<T>(List<T> targets, T candidate, double aspect) where T : struct, ITarget
    {
        for (int i = 0; i < targets.Count; i++)
        {
            var old = targets[i];
            if (Distance(old.X - candidate.X, old.Y - candidate.Y, aspect) >= .012) continue;
            if (candidate.Score > old.Score) targets[i] = candidate;
            return;
        }
        targets.Add(candidate);
    }

    internal static int Cycle(int index, int steps, int count) => (index + steps % count + count) % count;

    // Controller Y is positive up. Use only the latest measurement, never integrated stick output.
    internal static (double X, double Y, bool Centered) Steer(VisionPoint aim, double aspect, int strength,
        double tolerance, double minimum, double maximum)
    {
        double dx = aim.X - .5, dy = (.5 - aim.Y) / aspect;
        double error = Math.Sqrt(dx * dx + dy * dy);
        if (error <= tolerance) return (0, 0, true);
        double speed = Math.Min(maximum, minimum + strength / 100d * Math.Min(1, error * 6));
        double scale = speed / Math.Max(.0001, error);
        return (dx * scale, dy * scale, false);
    }
}
