using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Keep each shoe at its own depth. Averaging the two ankles can hide a
// planted inside foot, especially when the player turns toward the rim.
internal readonly record struct NbaCornerFeet(CourtPoint? Left, CourtPoint? Right, bool Uncertain = false)
{
    internal static NbaCornerFeet Observe(ProjectedCourt court, NbaCourtLines lines, CourtPoint at,
        VisionPoint? gauge, VisionPersonPose? pose)
    {
        int edge = at.Across < 0 ? NbaCourtLines.LeftCorner : NbaCourtLines.RightCorner;
        if (gauge is not { } marker || ((lines.Visible | lines.Held) & (1 << edge)) == 0)
            return new(null, null, true);
        if (pose is not { Keypoints.Length: >= 17 } || pose.Bounds.Height < .075 ||
            Math.Abs(pose.Bounds.Left + pose.Bounds.Width * .5 - marker.X) > .04 ||
            Math.Abs(pose.Bounds.Top + pose.Bounds.Height - marker.Y + .025) > .045)
            return default;

        CourtPoint? Shoe(VisionKeypoint ankle)
        {
            if (!(ankle.Confidence >= .55) ||
                Math.Abs(ankle.Y - pose.Bounds.Top - pose.Bounds.Height) > pose.Bounds.Height * .22) return null;
            // The ankle joint is above the sole. Projecting the joint directly
            // onto the floor biases both shoes toward the sideline.
            var foot = court.OnFloor(ankle.X, ankle.Y + .08 * pose.Bounds.Height);
            return (foot - at).Length <= 3.5 ? foot : null;
        }
        return new(Shoe(pose.Keypoints[15]), Shoe(pose.Keypoints[16]));
    }

    internal bool Clear(NbaCourtLines lines, CourtPoint at, CourtPoint coast)
    {
        if (Uncertain || coast.Length > .4) return false;
        // The marker cleared the stripe by 1.3 ft on a recorded 20'10" two.
        // Without two distinct ankles reserve room for the full stance.
        double room = Left is { } a && Right is { } b && (a - b).Length >= .45 ? .85 : 1.55;
        bool Center(CourtPoint p) => lines.ThreeGap(p) > room && Math.Abs(p.Across) < 24.2 && p.Out > -4;
        bool Shoe(CourtPoint p) => lines.ThreeGap(p) > .7 && Math.Abs(p.Across) < 24.6 && p.Out > -4.65;
        bool Safe(CourtPoint? foot) => foot is not { } p || (Shoe(p) && Shoe(p + coast));
        return Center(at) && Center(at + coast) && Safe(Left) && Safe(Right);
    }
}

// A momentary pair of good readings can occur mid-stride. Require a short
// uninterrupted plant, including on catches and on the last shot-clock tick.
internal sealed class NbaReleaseCheck
{
    private CourtPoint? _previous;
    private CourtPoint _start;
    private double _lastTime, _since;
    private bool _corner;
    private string? _goal;

    internal void Reset() => _previous = null;

    internal bool Confirm(double now, string goal, CourtPoint at, NbaCourtLines lines,
        double error, double limit)
    {
        bool corner = goal == NbaThreePointGoal.Kind && lines.InCorner(at);
        bool same = _previous is { } prior && _goal == goal && _corner == corner &&
            now - _lastTime > 0 && now - _lastTime <= (corner ? .2 : .3) &&
            (prior - at).Length <= .8 && prior.Length <= limit && lines.Eligible(goal, prior, error) &&
            (!corner || (at - _start).Length <= .45);
        if (!same)
        {
            _start = at;
            _since = now;
        }
        _previous = at;
        _lastTime = now;
        _corner = corner;
        _goal = goal;
        return same && (!corner || now - _since >= .15);
    }
}
