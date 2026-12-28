using AccessRelayStudio.Core;
using System.Diagnostics;

namespace AccessRelay.GtaViDeadeye;

internal sealed class HeadTracker(AimOptions settings) : IVisionMovementTracker
{
    internal readonly record struct Head(double X, double Y, double Height, double Score);
    private Head? _locked;
    private long _lastSeen;
    private double _vx, _vy;
    private readonly List<Head> _heads = new(40);

    public VisionMovementDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        if (!AimHud.Visible(frame, scene.SourceWidth, scene.SourceHeight, stride))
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
        if (k.Length < 17 || !(pose.Confidence >= .30) || !(b.Height is >= .052 and <= .63) ||
            !(b.Width is >= .012 and <= .28) || b.Width > b.Height * .95) return null;
        if (b.Top + b.Height >= .83 && b.Height > .35 && b.Left < .49) return null;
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
            int duplicate = -1;
            for (int j = 0; j < _heads.Count; j++)
                if (Distance(_heads[j], head.X, head.Y, aspect) < .012) { duplicate = j; break; }
            if (duplicate < 0) _heads.Add(head);
            else if (head.Score > _heads[duplicate].Score) _heads[duplicate] = head;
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
            index = (index + steps % _heads.Count + _heads.Count) % _heads.Count;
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
        // Positive controller Y is up. Correct from the current observation
        // only, never integrating a prior command into a new position.
        double dx = target.X - .5, dy = (.5 - target.Y) / aspect;
        double error = Math.Sqrt(dx * dx + dy * dy);
        double gain = settings.Strength / 100.0;
        double speed = error <= .0025 ? 0 : Math.Min(.88, .135 + gain * Math.Min(1.0, error * 6));
        double scale = speed / Math.Max(.0001, error);
        return new($"Head {index + 1} of {_heads.Count}", dx * scale, dy * scale, Tracked: true)
            { Target = new(target.X, target.Y) };
    }
    private static double Distance(Head head, double x, double y, double aspect) =>
        Math.Sqrt(Math.Pow(head.X - x, 2) + Math.Pow((head.Y - y) / aspect, 2));
}
