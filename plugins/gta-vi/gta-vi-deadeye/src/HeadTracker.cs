using AccessRelay.GtaVi;
using AccessRelayStudio.Core;
using System.Diagnostics;

namespace AccessRelay.GtaViDeadeye;

internal sealed class HeadTracker(AimOptions settings) : IVisionMovementTracker
{
    internal readonly record struct Head(double X, double Y, double Height, double Score) : ITarget;
    private Head? _locked;
    private long _lastSeen;
    private double _vx, _vy;
    private readonly List<Head> _heads = new(40);

    public VisionMovementDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        if (!new AimHud(frame, scene.SourceWidth, scene.SourceHeight, stride).Visible())
        {
            Reset();
            return new("Waiting for an aiming reticle or ammunition display.");
        }
        return Track(scene.Sample.People, scene.HorizontalFlicks, scene.Sample.CaptureTicks,
            (double)scene.SourceWidth / scene.SourceHeight);
    }

    private void Reset()
    {
        _locked = null;
        _vx = _vy = 0;
        _lastSeen = 0;
    }

    // The first five COCO landmarks are nose, eyes and ears. Avoid using
    // the top of a box as a head when the face is behind a wall.
    internal static Head? Locate(VisionPersonPose pose)
    {
        var b = pose.Bounds;
        var k = pose.Keypoints;
        if (!Targeting.Candidate(pose, .30, .052, .83)) return null;
        // Tiny faces printed on signs can score highly. For uncertain boxes
        // require corroborating landmarks beyond the shoulders.
        if (pose.Confidence < .65 && Math.Max(k[13].Confidence, k[14].Confidence) < .70 &&
            (Math.Max(k[9].Confidence, k[10].Confidence) < .70 || Math.Max(k[11].Confidence, k[12].Confidence) < .75))
            return null;
        double x = 0, y = 0, sum = 0, best = 0;
        int count = 0;
        for (int i = 0; i < 5; i++)
        {
            var pt = k[i];
            if (!(pt.Confidence >= .27) || !double.IsFinite(pt.X) || !double.IsFinite(pt.Y)) continue;
            double w = pt.Confidence * (i is 1 or 2 ? 2 : 1);
            x += w * pt.X;
            y += w * pt.Y;
            best = Math.Max(best, pt.Confidence);
            sum += w;
            count++;
        }
        if (count < 2 || best < .38 || !(Math.Max(k[5].Confidence, k[6].Confidence) >= .32)) return null;
        x /= sum;
        y /= sum;
        if (!(x >= b.Left && x <= b.Left + b.Width && y >= b.Top - .01 && y < b.Top + b.Height * .42)) return null;
        if (Math.Max(k[5].Y, k[6].Y) <= y || b.Height > .4 && x is > .22 and < .47 && b.Top + b.Height > .79) return null;
        // Away from the reticle require either a solid detection or a
        // complete lower body. Incomplete portraits can resemble a person.
        if (Math.Abs(x - .5) > .09 && pose.Confidence < .70 &&
            Math.Max(k[15].Confidence, k[16].Confidence) < .78) return null;
        return new(x, y, b.Height, pose.Confidence * best);
    }

    internal VisionMovementDecision Track(VisionPersonPose[] people, int steps, long ticks, double aspect)
    {
        _heads.Clear();
        foreach (var person in people)
        {
            if (Locate(person) is not { } head) continue;
            Targeting.AddDistinct(_heads, head, aspect);
        }
        _heads.Sort(static (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        double elapsed = (ticks - _lastSeen) / (double)Stopwatch.Frequency;
        if (elapsed is <= 0 or > .18) Reset();
        int index = -1;
        double best = double.MaxValue;
        bool continuing = _locked.HasValue;
        for (int i = 0; i < _heads.Count; i++)
        {
            var head = _heads[i];
            double cost;
            if (_locked is { } prior)
            {
                double ratio = head.Height / prior.Height;
                if (ratio is < .52 or > 1.9) continue;
                cost = Distance(head, prior.X + _vx * elapsed, prior.Y + _vy * elapsed, aspect);
                if (cost > .035 + elapsed * .75) continue;
                cost += Math.Abs(Math.Log(ratio)) * .028;
            }
            else
            {
                cost = Distance(head, .5, .5, aspect);
                if (cost > settings.Radius / 100.0 || head.Score < .145) continue;
            }
            if (cost < best) { index = i; best = cost; }
        }
        if (index < 0)
        {
            if (steps == 0 || _heads.Count == 0) return new("Looking for a visible head.");
            index = steps > 0 ? -1 : 0;
        }
        if (steps != 0 && _heads.Count > 0)
        {
            index = Targeting.Cycle(index, steps, _heads.Count);
            continuing = false;
        }
        var target = _heads[index];
        if (continuing && _locked is { } last)
        {
            _vx = .5 * _vx + .5 * Math.Clamp((target.X - last.X) / elapsed, -.75, .75);
            _vy = .5 * _vy + .5 * Math.Clamp((target.Y - last.Y) / elapsed, -.75, .75);
        }
        else _vx = _vy = 0;
        _lastSeen = ticks;
        _locked = target;
        var aim = new VisionPoint(target.X, target.Y);
        var stick = Targeting.Steer(aim, aspect, settings.Strength, .0025, .135, .88);
        return new($"Head {index + 1} of {_heads.Count}", stick.X, stick.Y, Tracked: true) { Target = aim };
    }
    private static double Distance(Head head, double x, double y, double aspect) =>
        Targeting.Distance(head.X - x, head.Y - y, aspect);
}
