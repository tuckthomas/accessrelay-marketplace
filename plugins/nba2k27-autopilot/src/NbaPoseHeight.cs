using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal readonly record struct NbaOffenseFrame(double? OwnHeightFt = null,
    IReadOnlyDictionary<CourtPoint, double>? Heights = null, CourtPoint? RingOnly = null, bool BlockScreen = false,
    NbaCornerFeet Feet = default);

// A pose is a projection, not a roster measurement. Use the same landmarks
// on both players so hats, raised hands and the camera zoom do not add height.
internal static class NbaPoseHeight
{
    internal static double? Estimate(ProjectedCourt court, VisionPersonPose? pose, double aspect)
    {
        if (pose is not { Confidence: >= .35, Keypoints.Length: >= 17 } ||
            pose.Bounds.Height < .075 || pose.Bounds.Top + pose.Bounds.Height >= .99) return null;
        var joints = pose.Keypoints;
        double foot = pose.Bounds.Top + pose.Bounds.Height;
        double depth = foot - court.Horizon;
        if (depth <= .12) return null;
        // Invert the vertical perspective of ProjectedCourt at this player's
        // feet. The focal length is expressed in image heights.
        const double focal = 1.05;
        double pitch = .5 - court.Horizon;
        double tilt = pitch / (focal * focal + pitch * pitch);
        double AboveFloor(double y) => court.CameraHeight * (foot - y) /
            (depth * (1 - tilt * (y - court.Horizon)));

        double best = 0;
        for (int side = 0; side < 2; side++)
        {
            var shoulder = joints[5 + side];
            var hip = joints[11 + side];
            var knee = joints[13 + side];
            var ankle = joints[15 + side];
            // The detector often gives a partially overlapping player a
            // modest box score while all four joints remain well resolved.
            if (shoulder.Confidence < .7 || hip.Confidence < .7 || knee.Confidence < .7 || ankle.Confidence < .7 ||
                !(shoulder.Y < hip.Y && hip.Y < knee.Y && knee.Y < ankle.Y) ||
                Math.Abs(ankle.Y - foot) > pose.Bounds.Height * .2) continue;
            // Skip foreshortened thighs, bent stances and running strides.
            double body = AboveFloor(shoulder.Y) - AboveFloor(ankle.Y);
            double torso = (AboveFloor(shoulder.Y) - AboveFloor(hip.Y)) / body;
            double shin = (AboveFloor(knee.Y) - AboveFloor(ankle.Y)) / body;
            if (torso is < .31 or > .46 || shin is < .23 or > .37 ||
                Math.Abs(shoulder.X - ankle.X) * aspect > (ankle.Y - shoulder.Y) * .32 ||
                Math.Abs(knee.X - (hip.X + ankle.X) / 2) * aspect > (ankle.Y - shoulder.Y) * .15) continue;
            // Shoulder to ankle spans roughly 77% of upright height.
            double height = body / .77;
            if (height is >= 5 and <= 8) best = Math.Max(best, height);
        }
        return best > 0 ? best : null;
    }
}
