using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record NbaDefenseView(string State, NbaBody? Me = null, NbaBody? Matchup = null, NbaMoveWish? Wish = null)
{
    // The detections behind this scan, for review. Null while a player is hidden.
    internal VisionPersonPose? MyPose { get; init; }
    internal VisionPersonPose? MatchupPose { get; init; }
    internal CourtPoint[] Others { get; init; } = [];
}

/// <summary>Follows only the user's player and one matchup, in feet around the basket, and asks the
/// plan what to do. It keeps its own state, shares nothing with shot timing, and has no output.</summary>
internal sealed class NbaLockdownDefender
{
    private const double Bridge = .4, PickRange = 20;
    // The stamina bar floats this many body heights below the player's feet.
    private const double BarDrop = .21;

    private sealed class Motion
    {
        internal CourtPoint At, Velocity, Slow;
        internal (double Y, double B, double R) Shirt;
        internal int Shirts;
        internal long Seen;

        internal void Move(CourtPoint next, long now)
        {
            double dt = Seen == 0 ? double.PositiveInfinity : Seconds(Seen, now);
            if (dt > Bridge) (At, Velocity, Slow) = (next, default, default);
            else
            {
                var guess = At + Velocity * dt;
                var miss = next - guess;
                At = guess + miss * .6;
                Velocity += miss * (.25 / Math.Max(dt, .03));
                if (Velocity.Length > 22) Velocity = Velocity.Unit() * 22;
                Slow += (Velocity - Slow) * (1 - Math.Exp(-dt / .3));
            }
            Seen = now;
        }

        internal void Wear((double Y, double B, double R)? color)
        {
            if (color is not { } c) return;
            double k = Shirts++ == 0 ? 1 : .15;
            Shirt = (Shirt.Y + (c.Y - Shirt.Y) * k, Shirt.B + (c.B - Shirt.B) * k, Shirt.R + (c.R - Shirt.R) * k);
        }

        // A large change of velocity within a third of a second is what a fake is made of.
        internal double Certainty => Math.Clamp(1.25 - (Velocity - Slow).Length / 9, 0, 1);
        internal CourtPoint Expected(long now) => At + Velocity * Math.Min(Bridge, Seconds(Seen, now));
        internal NbaBody Now(long now) => new(Expected(now), Velocity, Certainty);
        internal bool Alive(long now) => Seen > 0 && Seconds(Seen, now) <= Bridge;
    }

    private readonly record struct Seen(VisionPersonPose Pose, CourtPoint At, (double Y, double B, double R)? Shirt);

    private Motion _me = new(), _them = new();
    private double _camera;
    private NbaHoop? _hoop;
    private long _hoopSeen, _arrowSeen, _waiting;
    private CourtPoint? _pointed;
    private CourtPoint? _named;
    private int _namedVotes;
    private bool _locked, _arrowsKnown;

    internal NbaCourtView? Court { get; private set; }

    internal void Reset() { Release(); _me = new(); _camera = 0; _hoop = null; _arrowSeen = _waiting = 0; _arrowsKnown = false; Court = null; }

    /// <summary>Choose a matchup again the next time the player starts defending.</summary>
    internal void Release() { _them = new(); _locked = false; _named = _pointed = null; _namedVotes = 0; }

    /// <summary>Where to look next: both players, at more detail than a whole frame gives.</summary>
    internal VisionCrop? Region(long now)
    {
        if (Court is not { } court || !_me.Alive(now)) return null;
        var me = court.OnScreen(_me.Expected(now));
        var them = _locked && _them.Alive(now) ? court.OnScreen(_them.Expected(now)) : _pointed is { } spot ? court.OnScreen(spot) : me;
        double w = Math.Max(.46, Math.Abs(me.X - them.X) + .26), h = Math.Max(.6, Math.Abs(me.Y - them.Y) + .5);
        if (w > .8) return null;
        h = Math.Min(1, h);
        return new(Math.Clamp((me.X + them.X - w) / 2, 0, 1 - w), Math.Clamp(Math.Max(me.Y, them.Y) + .08 - h, 0, 1 - h), w, h);
    }

    internal NbaDefenseView Analyze(in VisionSceneInput input, NbaHoop? hoop, NbaDefenseMarks marks)
    {
        long now = input.Sample.CaptureTicks;
        double aspect = input.SourceWidth / (double)input.SourceHeight;
        if (_hoopSeen > 0 && Seconds(_hoopSeen, now) > 1.5) Reset();
        if (hoop is not null) (_hoop, _hoopSeen) = (hoop, now);
        MeasureCamera(input.Sample.People);
        // The camera moves, so an old hoop position would shift the whole floor.
        if (_camera == 0 || _hoop is not { } ring || Seconds(_hoopSeen, now) > .12 || NbaCourtView.From(ring, _camera, aspect) is not { } court)
        { Court = null; return new("noHoop"); }
        Court = court;

        // The crowd stands outside the lines, so floor position alone removes it.
        var seen = new List<Seen>();
        foreach (var pose in input.Sample.People)
            if (Hips(pose) is { } hips && Ground(pose, hips, _camera) is var foot && court.OnFloor(hips.X, foot) is var at && Inside(at))
                seen.Add(new(pose, at, NbaPlayerScene.Jersey(pose, input)));

        CourtPoint? bar = null;
        if (marks.Bar is { } b)
        {
            double k = BarDrop * NbaCourtView.HeightFrom(1, 1) / (1 - NbaCourtView.Horizon) / _camera;
            var spot = court.OnFloor(b.X, (b.Y + k * NbaCourtView.Horizon) / (1 + k));
            // The bar follows the player. A distant jump is another gold object, unless we lost them.
            if (!_me.Alive(now) || (spot - _me.Expected(now)).Length < 6) bar = spot;
        }
        if (bar is null && !_me.Alive(now)) return new("noPlayer") { Others = seen.Select(s => s.At).ToArray() };

        var mine = bar ?? _me.Expected(now);
        var (me, them) = Assign(seen, mine, bar is not null, now);
        if (bar is { } exact) _me.Move(exact, now);
        else if (me is { } body) _me.Move(body.At, now);
        if (me is { } worn && bar is not null) _me.Wear(worn.Shirt);
        if (Named(marks, seen, me, them, court, now) is { } named && named != them) { _them = new(); them = named; _locked = true; }
        else if (!_locked && !_arrowsKnown && _pointed is null && _waiting > 0 && Seconds(_waiting, now) > 2) { them = Nearest(seen, me); _locked = them is not null; }
        if (_locked) _waiting = 0; else if (_waiting == 0) _waiting = now;
        if (them is { } guarded) { _them.Move(guarded.At, now); _them.Wear(guarded.Shirt); }

        var own = _me.Now(now);
        var others = seen.Where(s => s != me && s != them).Select(s => s.At).ToArray();
        // The game hides the arrow only while the two players are close together.
        if (_locked && _arrowsKnown && Seconds(_arrowSeen, now) > 3 && (_them.At - own.At).Length > 9 || _locked && Seconds(_them.Seen, now) > 1.5) Release();
        if (!_locked) return new("noMatchup", own) { MyPose = me?.Pose, Others = others };
        if (!_them.Alive(now)) return new("matchupHidden", own) { MyPose = me?.Pose, Others = others };
        var other = _them.Now(now);
        return new(_arrowsKnown ? "guarding" : "guardingNearest", own, other, NbaDefensePlan.Decide(own, other, others)) { MyPose = me?.Pose, MatchupPose = them?.Pose, Others = others };
    }

    // Decides both players together. When their bodies overlap and only one is detected, the
    // other stays where they were heading instead of being swapped for the visible one.
    private (Seen? Me, Seen? Them) Assign(List<Seen> seen, CourtPoint mine, bool exact, long now)
    {
        const double Missing = 1.6;
        int bestMe = -1, bestThem = -1;
        double best = double.PositiveInfinity;
        for (int i = -1; i < seen.Count; i++)
        {
            double first = i < 0 ? Missing : Cost(seen[i], mine, _me, exact ? 3.5 : 4.5);
            if (double.IsInfinity(first)) continue;
            for (int j = -1; j < seen.Count; j++)
            {
                if (j >= 0 && (j == i || !_locked || Mine(seen[j]))) continue;
                double second = j < 0 ? Missing : Cost(seen[j], _them.Expected(now), _them, 3.5 + 8 * Math.Min(1, Seconds(_them.Seen, now)));
                if (first + second < best) (best, bestMe, bestThem) = (first + second, i, j);
            }
        }
        return (bestMe < 0 ? null : seen[bestMe], bestThem < 0 ? null : seen[bestThem]);

        // Near the rim a jump moves the user's body away from their bar. Never guard yourself.
        bool Mine(Seen person) => _me.Shirts >= 5 && _them.Shirts >= 5 && person.Shirt is { } shirt &&
            NbaPlayerScene.Difference(shirt, _me.Shirt) < 14 && NbaPlayerScene.Difference(shirt, _them.Shirt) > 1.6 * NbaPlayerScene.Difference(shirt, _me.Shirt);

        static double Cost(Seen person, CourtPoint expected, Motion motion, double reach)
        {
            double distance = (person.At - expected).Length;
            if (distance > reach) return double.PositiveInfinity;
            double clothes = motion.Shirts >= 3 && person.Shirt is { } shirt ? Math.Min(1.5, NbaPlayerScene.Difference(shirt, motion.Shirt) / 25) : .4;
            return distance / reach + clothes;
        }
    }

    // The game points at the assignment. Three scans that agree outrank everything else.
    private Seen? Named(NbaDefenseMarks marks, List<Seen> seen, Seen? me, Seen? them, in NbaCourtView court, long now)
    {
        Seen? named = null;
        double closest = 5;
        _pointed = null;
        foreach (var arrow in marks.Arrows)
        {
            var at = court.OnFloor(arrow.X, arrow.Y);
            // The user's own arrow sits beside the user.
            if (!Inside(at) || (at - _me.Expected(now)).Length < 5) continue;
            _pointed ??= at;
            foreach (var person in seen)
            {
                double distance = (person.At - at).Length;
                // A switch must be clear: an arrow between two people keeps the current matchup.
                if (them is { } held && person == held) distance -= 2;
                // The arrow lies at the feet, not on a cape. A lone body where the user should be is the user.
                var box = person.Pose.Bounds;
                bool worn = arrow.Y < box.Top + .5 * box.Height && Math.Abs(arrow.X - box.Left - box.Width / 2) < .5 * box.Width;
                bool self = me is null && person != them && (person.At - _me.Expected(now)).Length < 4;
                if (person == me || worn || self || distance >= closest) continue;
                (closest, named) = (distance, person);
            }
        }
        if (named is not { } who) { if (_named is not null && Seconds(_arrowSeen, now) > .5) (_named, _namedVotes) = (null, 0); return null; }
        _namedVotes = _named is { } before && (before - who.At).Length < 4 ? _namedVotes + 1 : 1;
        _named = who.At;
        if (_namedVotes >= 2) (_arrowSeen, _arrowsKnown) = (now, true);
        return _namedVotes >= (_locked ? 3 : 2) ? who : null;
    }

    // Some modes may not draw the arrow. Someone much nearer the basket is rarely our matchup.
    private Seen? Nearest(List<Seen> seen, Seen? me)
    {
        Seen? pick = null;
        double cost = PickRange;
        foreach (var person in seen)
        {
            double c = (person.At - _me.At).Length + Math.Max(0, _me.At.Length - person.At.Length - 2);
            if (person != me && c < cost) (cost, pick) = (c, person);
        }
        return pick;
    }

    // Standing people, crowd included, are all about the same height. Their size in the picture
    // gives the camera's height, and the median outvotes a crouch or a jump.
    private void MeasureCamera(VisionPersonPose[] people)
    {
        var heights = new List<double>();
        foreach (var pose in people)
        {
            var k = pose.Keypoints;
            if (pose.Confidence < .5 || Foot(pose) is not { } foot || !Valid(k[5]) || !Valid(k[6])) continue;
            double tall = foot - pose.Bounds.Top;
            if (tall > .04) heights.Add(NbaCourtView.HeightFrom(foot, tall));
        }
        if (heights.Count < 2) return;
        heights.Sort();
        // Bending players look short, which reads as a high camera. Favor the taller side.
        double seen = heights[heights.Count * 2 / 5];
        if (seen is < 14 or > 45) return;
        _camera = _camera == 0 ? seen : _camera + (seen - _camera) * Math.Min(.12, .02 * heights.Count);
    }

    // Another body often hides the feet in on-ball defense. A person who then looks far too
    // short is placed by the top of their head and a normal height instead.
    private static double Ground(VisionPersonPose pose, VisionPoint hips, double camera)
    {
        double foot = Foot(pose) ?? Math.Max(hips.Y + .47 * pose.Bounds.Height, pose.Bounds.Top + pose.Bounds.Height * .97);
        double k = NbaCourtView.HeightFrom(1, 1) / (1 - NbaCourtView.Horizon) / camera, top = pose.Bounds.Top;
        return foot - top < .66 * k * (foot - NbaCourtView.Horizon) ? (top - k * NbaCourtView.Horizon) / (1 - k) : foot;
    }

    private static VisionPoint? Hips(VisionPersonPose pose)
    {
        var k = pose.Keypoints;
        return k.Length == 17 && Valid(k[11]) && Valid(k[12]) ? new((k[11].X + k[12].X) / 2, (k[11].Y + k[12].Y) / 2) : null;
    }

    private static double? Foot(VisionPersonPose pose)
    {
        var k = pose.Keypoints;
        return k.Length == 17 && Valid(k[15]) && Valid(k[16]) ? (k[15].Y + k[16].Y) / 2 : null;
    }

    private static bool Inside(CourtPoint p) => Math.Abs(p.Across) < 26 && p.Out is > -6 and < 90;
    private static bool Valid(VisionKeypoint p) => p.Confidence >= .38;
    private static double Seconds(long from, long to) => (to - from) / (double)Stopwatch.Frequency;
}
