using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Only the selected player's normalized joint measurements leave the gather.
// No names, frames or other players' skeletons are retained.
internal sealed record NbaGatherSample(double Ms, double Confidence, double HipX, double FootX,
    double Height, double Stance, double Lean, double KneeBendDegrees, double ElbowToWrist,
    double WristHeight, bool Nearby, double? Separation, double AnalysisMs, double? HeadLean);

internal sealed record NbaGather(string Motion, string Phase, bool Contest, bool Reliable,
    double HipVelocity, double FootVelocity, double WristVelocity, double ElbowToWristVelocity,
    double KneeBendChange, double SpanMs, string Provider, VisionCrop? SearchArea, NbaGatherSample[] Samples)
{
    // Keep an ordinary stationary shot on the existing profile. Derive the
    // other groups exclusively from evidence available before the first fill.
    internal string? Variant(bool moving, bool minimal)
    {
        if (!Reliable) return null;
        string kind = Motion == "fadeaway" ? "fadeaway" : moving ? "pullUp" : "stationary";
        if (!Contest && Phase != "catch" && kind != "fadeaway" && !(moving && minimal)) return null;
        return (minimal ? "minimalGreen." : "") + kind + (Phase == "catch" ? ".catch" : "") + (Contest ? ".contest" : "");
    }
}

internal sealed class NbaPoseGather
{
    private readonly List<NbaGatherSample> _samples = new(9);
    private VisionCrop? _torso;
    private (double X, double Y)? _mark;
    private long _last, _lastComplete;
    private string _provider = "";
    private bool _ambiguous;
    internal bool Locked { get; private set; }
    internal const int WindowMs = 350;

    internal void Reset()
    {
        _last = _lastComplete = 0;
        _samples.Clear();
        _mark = null;
        _torso = null;
        _ambiguous = Locked = false;
        _provider = "";
    }

    internal static VisionCrop ModelCrop((double X, double Y)? mark) => mark is { } p
        ? new(Math.Clamp(p.X - .20, 0, .60), Math.Clamp(p.Y - .56, 0, .36), .40, .64)
        : new(0, 0, 1, 1);

    // The shoulder region follows a fresh player indicator between inference
    // samples. A cut, stale sample or uncertain association restores discovery.
    internal VisionCrop? Area(long ticks, (double X, double Y)? mark)
    {
        if (_torso is not { } box || _ambiguous || ticks < _last ||
            Stopwatch.GetElapsedTime(_last, ticks).TotalMilliseconds > 220) return null;
        if (_mark is not { } old || mark is not { } p) return box;
        double dx = p.X - old.X, dy = p.Y - old.Y;
        if (Math.Abs(dx) > box.Width * .7 || Math.Abs(dy) > box.Height * .65) return null;
        return box with { Left = Math.Clamp(box.Left + dx, 0, 1 - box.Width),
            Top = Math.Clamp(box.Top + dy, 0, 1 - box.Height) };
    }

    internal void Observe(VisionSignalContext context, long now, int width, int height, (double X, double Y)? mark)
    {
        if (Locked || !context.Armed || context.ShotToken <= 0 || context.Pose is not { } sample ||
            sample.ShotToken != context.ShotToken || sample.SessionGeneration != context.SessionGeneration ||
            sample.CaptureTicks <= _last || sample.CaptureTicks < context.ShotStartedTimestamp ||
            sample.CaptureTicks > now || Stopwatch.GetElapsedTime(sample.CaptureTicks, now).TotalMilliseconds > 110 ||
            Stopwatch.GetElapsedTime(context.ShotStartedTimestamp, now).TotalMilliseconds > WindowMs) return;
        double aspect = (double)width / height;
        var prior = Area(now, mark);
        // One empty inference is not a competing identity. A still fresh
        // torso can survive it, but this frame supplies no velocity sample.
        if (sample.People.Length == 0 && prior.HasValue &&
            Stopwatch.GetElapsedTime(_last, sample.CaptureTicks).TotalMilliseconds <= 110) return;
        VisionPersonPose? best = null;
        double first = double.PositiveInfinity, second = double.PositiveInfinity;
        foreach (var person in sample.People)
        {
            var b = person.Bounds;
            var k = person.Keypoints;
            if (person.Confidence is not (>= .52 and <= 1) || b.Height is not (>= .085 and <= .75) || k.Length != 17 ||
                !Valid(k[5]) || !Valid(k[6]) || !Valid(k[11]) || !Valid(k[12])) continue;
            double x = (k[11].X + k[12].X) / 2;
            double y = Valid(k[15]) && Valid(k[16]) ? (k[15].Y + k[16].Y) / 2 : b.Top + b.Height;
            double score = 1 - person.Confidence;
            if (mark is { } p)
            {
                double dx = (x - p.X) * aspect / b.Height;
                double dy = (y - p.Y) / b.Height + .21;
                if (Math.Abs(dx) > .65 || Math.Abs(dy) > .5) continue;
                score += Math.Sqrt(dx * dx + dy * dy);
            }
            else if (prior is null && (sample.People.Length != 1 || person.Confidence < .75)) continue;
            if (prior is { } region)
            {
                double dx = (x - region.Left) / region.Width - .5;
                double dy = ((k[5].Y + k[6].Y) * .5 - region.Top) / region.Height - .45;
                if (Math.Abs(dx) > .65 || Math.Abs(dy) > .65) continue;
                score += Math.Sqrt(dx * dx + dy * dy);
            }
            if (score < first) { second = first; first = score; best = person; }
            else second = Math.Min(second, score);
        }
        if (best is null || second - first < .17)
        {
            // Never splice two players into a single velocity estimate.
            _ambiguous = true;
            _samples.Clear();
            _torso = null;
            return;
        }
        if (_lastComplete != 0 && Stopwatch.GetElapsedTime(_lastComplete, sample.CaptureTicks).TotalMilliseconds > 135)
            _samples.Clear();
        _last = sample.CaptureTicks;
        _ambiguous = false;
        _mark = mark;
        _provider = sample.Provider;
        var joints = best.Keypoints;
        double scale = best.Bounds.Height;
        var shoulders = Mid(5);
        var hips = Mid(11);
        double mid = (shoulders.X + hips.X) * .5;
        // In profile the far shoulder and hip project onto the near ones. Keep both
        // sides of the fixed-size HUD in reach even as the silhouette narrows.
        double shoulderWidth = Math.Abs(joints[5].X - joints[6].X);
        double hipWidth = Math.Abs(joints[11].X - joints[12].X);
        double profile = Math.Clamp(1 - Math.Max(shoulderWidth, hipWidth) * aspect / (.18 * scale), 0, 1);
        double w = Math.Clamp(Math.Max((1.35 + .65 * profile) * scale / aspect, 2 * shoulderWidth),
            .115 + .045 * profile, .43);
        double h = Math.Clamp(scale * 1.16, .22, .5);
        _torso = new(Math.Clamp(mid - w / 2, 0, 1 - w), Math.Clamp(shoulders.Y - h * .49, 0, 1 - h), w, h);

        // Require legs and arms for kinematics even when the torso alone is
        // sufficient to prioritize candidate search. COCO joints 5..16.
        for (int j = 7; j <= 16; j++) if (!Valid(joints[j])) return;
        // The rear camera often hides the face. Use the visible COCO head
        // landmarks (0..4) to corroborate lean without requiring a front view.
        double headX = 0, weight = 0;
        for (int j = 0; j < 5; j++)
        {
            var point = joints[j];
            if (!Valid(point) || point.Y >= shoulders.Y) continue;
            headX += point.X * point.Confidence;
            weight += point.Confidence;
        }
        double? headLean = weight >= .75 ? R((headX / weight - hips.X) * aspect / scale) : null;
        double closest = double.PositiveInfinity;
        bool nearby = false;
        foreach (var other in sample.People)
        {
            if (ReferenceEquals(other, best) || other.Confidence < .55 || other.Keypoints.Length != 17 ||
                other.Bounds.Height / scale is < .55 or > 1.6) continue;
            var k = other.Keypoints;
            if (!Valid(k[5]) || !Valid(k[6])) continue;
            double dx = ((k[5].X + k[6].X) * .5 - shoulders.X) * aspect / scale;
            double dy = ((k[5].Y + k[6].Y) * .5 - shoulders.Y) / scale;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            closest = Math.Min(closest, distance);
            if (distance < .75 && (distance < .47 || Reaching(k[9]) || Reaching(k[10]))) nearby = true;
        }
        var feet = Mid(15);
        double t = Stopwatch.GetElapsedTime(context.ShotStartedTimestamp, _last).TotalMilliseconds;
        _lastComplete = _last;
        if (_samples.Count < 10)
            _samples.Add(new(R(t), R(best.Confidence), R(hips.X * aspect), R(feet.X * aspect), R(scale),
                R(Math.Abs(joints[15].X - joints[16].X) * aspect / scale), R((shoulders.X - hips.X) * aspect / scale),
                R((Bend(11) + Bend(12)) * .5), R((Mid(7).Y - Mid(9).Y) / scale),
                R((shoulders.Y - Mid(9).Y) / scale), nearby, double.IsFinite(closest) ? R(closest) : null,
                R(sample.AnalysisMs), headLean));

        bool Reaching(VisionKeypoint hand) => Valid(hand) && hand.Y < shoulders.Y + .12 * scale &&
            Math.Abs(hand.X - shoulders.X) * aspect < .4 * scale;
        VisionPoint Mid(int j) => new((joints[j].X + joints[j + 1].X) / 2, (joints[j].Y + joints[j + 1].Y) / 2);
        double Bend(int j)
        {
            var hip = joints[j]; var knee = joints[j + 2]; var foot = joints[j + 4];
            double x = (knee.X - hip.X) * aspect, y = knee.Y - hip.Y;
            double u = (foot.X - knee.X) * aspect, v = foot.Y - knee.Y;
            return Math.Abs(Math.Atan2(x * v - y * u, x * u + y * v)) * 180 / Math.PI;
        }
        static bool Valid(VisionKeypoint p) => p.Confidence is >= .38 and <= 1 && p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;
    }

    internal NbaGather? Lock(long now, (double X, double Y)? mark, bool movingAtPress)
    {
        Locked = true;
        if (_samples.Count == 0) return null;
        var a = _samples[0]; var b = _samples[^1];
        double span = b.Ms - a.Ms;
        bool reliable = _samples.Count >= 3 && span >= 160 && Area(now, mark).HasValue &&
            Stopwatch.GetElapsedTime(_lastComplete, now).TotalMilliseconds <= 135 && _samples.Average(s => s.Confidence) >= .67;
        double scale = _samples.Average(s => s.Height);
        double hip = Slope(s => s.HipX) / scale, foot = Slope(s => s.FootX) / scale;
        double wrist = Slope(s => s.WristHeight), lift = Slope(s => s.ElbowToWrist);
        double bend = Slope(s => s.KneeBendDegrees) * span / 1000;
        // A pan translates both hips and feet. Demand relative travel AND
        // a changing stance before overriding a neutral movement input.
        double shift = Math.Abs(hip - foot) * span / 1000;
        bool stride = Math.Abs(b.Stance - a.Stance) > .10 && shift > .12 &&
            Math.Max(Math.Abs(hip), Math.Abs(foot)) > .55 && b.Height / a.Height is > .85 and < 1.18;
        bool moving = movingAtPress || stride;
        bool fade = moving && Math.Abs(b.Lean) > .135 && Math.Abs(b.Lean - a.Lean) > .09 && shift > .06 &&
            (b.HeadLean is not { } head || head * b.Lean > 0);
        string motion = !reliable ? "unknown" : fade ? "fadeaway" : moving ? "pullUp" : "stationary";
        bool caught = a.WristHeight > -.07 && b.WristHeight < -.14 && wrist < -.4 && lift < -.25 && bend > 8;
        string phase = !reliable ? "unknown" : caught ? "catch" : wrist > .35 && lift > .15 ? "rising" : "gather";
        bool contest = reliable && _samples.TakeLast(3).Count(s => s.Nearby) >= 2 &&
            (!a.Nearby || a.Separation - b.Separation > .12 || b.Separation < .47);
        return new(motion, phase, contest, reliable, R(hip), R(foot), R(wrist), R(lift), R(bend),
            R(span), _provider, Area(now, mark), _samples.ToArray());

        double Slope(Func<NbaGatherSample, double> read)
        {
            double mean = _samples.Average(p => p.Ms);
            double variance = _samples.Sum(p => (p.Ms - mean) * (p.Ms - mean));
            return variance > 0 ? 1000 * _samples.Sum(p => (p.Ms - mean) * read(p)) / variance : 0;
        }
    }

    private static double R(double value) => Math.Round(value, 4);
}
