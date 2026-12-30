using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Turns boxes from the shared detector into the answers the color searches give.
/// Distances use the height of a player, so they do not depend on camera zoom.</summary>
internal static class NbaDetectedBall
{
    // The first class is required. A model without a rim leaves the hoop finder in charge.
    internal static readonly IReadOnlyList<string> Classes = ["ball", "rim"];
    internal const double InHand = .19;

    internal static double Distance(VisionPoint a, VisionPoint b, double aspect)
    {
        double dx = (a.X - b.X) * aspect, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    internal static double Seconds(VisionObjectDetections found) => found.CaptureTicks / (double)Stopwatch.Frequency;

    // There is one ball. A box that continues the track beats a slightly better match elsewhere.
    internal static VisionPoint? Center(VisionObjectDetections found, VisionPoint? predicted, double aspect)
    {
        double best = 0;
        VisionPoint? center = null;
        foreach (var item in found.Objects)
        {
            if (item.Label != Classes[0]) continue;
            var at = new VisionPoint(item.Bounds.Left + item.Bounds.Width / 2, item.Bounds.Top + item.Bounds.Height / 2);
            double score = item.Confidence + (predicted is { } next && Distance(next, at, aspect) < .06 ? .2 : 0);
            if (score <= best) continue;
            best = score;
            center = at;
        }
        return center;
    }

    /// <summary>Left (-1), right (1) or neither, with the same reach as the color search.
    /// A side needs both wrists, because a hidden wrist can be the closer one.</summary>
    internal static int Hand(VisionPoint? ball, VisionPersonPose person, double aspect, bool oneWrist = false)
    {
        if (ball is not { } center || person.Keypoints.Length < 11 || person.Bounds.Height <= 0) return 0;
        double Reach(int index, double confidence)
        {
            var wrist = person.Keypoints[index];
            return wrist.Confidence < confidence ? double.PositiveInfinity
                : Distance(center, new(wrist.X, wrist.Y), aspect) / person.Bounds.Height;
        }
        double left = Reach(9, .4), right = Reach(10, .4);
        if (double.IsFinite(left) && double.IsFinite(right))
            return Math.Min(left, right) > InHand || Math.Abs(left - right) < .05 ? 0 : left < right ? -1 : 1;
        if (!oneWrist) return 0;
        (left, right) = (Reach(9, .35), Reach(10, .35));
        return Math.Min(left, right) > InHand ? 0 : left < right ? -1 : 1;
    }
}

/// <summary>Shadow compare counts. Nothing that plays the game reads them.</summary>
internal sealed class BallComparison
{
    private long _compared, _agreed, _detector, _color, _frame = -1;

    internal VisionObjectComparison? Result => Interlocked.Read(ref _compared) is > 0 and var total
        ? new(total, Interlocked.Read(ref _agreed), Interlocked.Read(ref _detector), Interlocked.Read(ref _color)) : null;

    /// <summary>Counts one detection once. Zero means that the method found nothing.</summary>
    internal void Add(VisionObjectRead read, int color, int detected)
    {
        if (read is not { Observed: true, Detections: { } found } || Interlocked.Exchange(ref _frame, found.FrameSequence) == found.FrameSequence) return;
        Interlocked.Increment(ref _compared);
        if (color == detected) Interlocked.Increment(ref _agreed);
        else if (color == 0) Interlocked.Increment(ref _detector);
        else if (detected == 0) Interlocked.Increment(ref _color);
    }
}
