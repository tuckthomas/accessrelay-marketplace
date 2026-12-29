using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Learn only from unambiguous marker/pose pairs. A visual match cannot
/// update its own template or keep it alive indefinitely.</summary>
internal sealed class ControlledPlayer
{
    private (double Y, double B, double R) _shirt;
    private (double Y, double B, double R)? _shorts;
    private double _confirmed = double.NegativeInfinity, _seen = double.NegativeInfinity;
    private int _samples;
    private VisionPoint? _foot;

    internal void ResetMotion()
    {
        _foot = null;
        _seen = double.NegativeInfinity;
    }

    internal VisionPersonPose? Observe(in VisionSceneInput scene, VisionPoint? marker, double? baselineX = null)
    {
        double now = scene.Sample.CaptureTicks / (double)Stopwatch.Frequency;
        if (now - _confirmed is < 0 or > 18) _samples = 0;
        VisionPersonPose? best = null;
        double first = double.PositiveInfinity, second = double.PositiveInfinity;
        foreach (var p in scene.Sample.People)
        {
            if (p.Confidence < (marker.HasValue ? .25 : .4) || p.Bounds.Height < .06) continue;
            var foot = Foot(p);
            double score;
            if (marker is { } bar)
            {
                score = Math.Abs(foot.X - bar.X) + Math.Abs(foot.Y - bar.Y + .025);
                if (score > .065) continue;
            }
            else
            {
                // During the short inbound recovery, a similar uniform on the
                // opposite wing cannot establish a new track across the camera cut.
                if (baselineX is { } x && Math.Abs(foot.X - x) > .16) continue;
                if (_samples < 3 || p.Keypoints.Length < 13 || PlayerAppearance.Jersey(p, scene) is not { } shirt) continue;
                // Lighting changes under the backboard. Compare chroma with reduced
                // weight on brightness and reject partial spectator boxes by the HUD.
                if (foot.Y > .82 && (p.Bounds.Height < .18 || foot.X is < .26 or > .74)) continue;
                score = ColorDistance(shirt, _shirt);
                if (_shorts is { } shorts && NbaLockdownDefender.Legs(p, scene) is { } legs)
                    score = .7 * score + .3 * ColorDistance(legs, shorts);
                if (score > PlayerAppearance.SameJersey) continue;
                if (_foot is { } last && now - _seen is >= 0 and < .4)
                {
                    double motion = Math.Abs(foot.X - last.X) + Math.Abs(foot.Y - last.Y);
                    if (motion > .16) continue;
                    score += 35 * motion;
                }
            }
            if (score < first) { second = first; first = score; best = p; }
            else second = Math.Min(second, score);
        }
        if (best is null || second - first < (marker.HasValue ? .018 : 7)) return null;
        if (marker.HasValue && best.Keypoints.Length >= 13 && PlayerAppearance.Jersey(best, scene) is { } color)
        {
            if (_samples == 0 || ColorDistance(color, _shirt) > PlayerAppearance.SameJersey)
            {
                // One mismatched pair during a cut must never erase a confirmed identity.
                if (_samples >= 3) return null;
                _shirt = color;
                _shorts = null;
                _samples = 0;
            }
            if (now > _confirmed)
            {
                _shirt = (Blend(_shirt.Y, color.Y), Blend(_shirt.B, color.B), Blend(_shirt.R, color.R));
                if (NbaLockdownDefender.Legs(best, scene) is { } legs)
                    _shorts = _shorts is { } old
                        ? (Blend(old.Y, legs.Y), Blend(old.B, legs.B), Blend(old.R, legs.R)) : legs;
                _samples = Math.Min(3, _samples + 1);
                _confirmed = now;
            }
        }
        _foot = Foot(best);
        _seen = now;
        return best;
    }

    private static double ColorDistance((double Y, double B, double R) a, (double Y, double B, double R) b) =>
        PlayerAppearance.Difference((a.Y * .45, a.B, a.R), (b.Y * .45, b.B, b.R));

    private static double Blend(double a, double b) => .8 * a + .2 * b;
    private static VisionPoint Foot(VisionPersonPose p) =>
        new(p.Bounds.Left + p.Bounds.Width / 2, p.Bounds.Top + p.Bounds.Height);
}
