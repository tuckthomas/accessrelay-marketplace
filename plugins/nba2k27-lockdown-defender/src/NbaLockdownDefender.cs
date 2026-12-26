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
/// plan what to do. Switching it on picks the closest opponent at that moment and keeps that one
/// until it is switched off. It shares nothing with shot timing, and has no output.</summary>
internal sealed class NbaLockdownDefender
{
    private const double Bridge = .4, PickRange = 20, PickSeconds = 1.5;
    // The stamina bar floats this many body heights below the player's feet.
    private const double BarDrop = .21;

    private sealed class Motion
    {
        internal CourtPoint At, Velocity, Slow;
        internal (double Y, double B, double R) Shirt, Legs;
        internal int Shirts, Pants;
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

        internal void Wear(Seen body)
        {
            if (body.Shirt is { } shirt) Shirt = Blend(Shirt, shirt, Shirts++);
            if (body.Legs is { } legs) Legs = Blend(Legs, legs, Pants++);

            static (double, double, double) Blend((double Y, double B, double R) old, (double Y, double B, double R) next, int count)
            {
                double k = count == 0 ? 1 : .15;
                return (old.Y + (next.Y - old.Y) * k, old.B + (next.B - old.B) * k, old.R + (next.R - old.R) * k);
            }
        }

        /// <summary>How different this person's clothes are. Shirt and legs must both match.</summary>
        internal double? Unlike(Seen body)
        {
            double? shirt = Shirts >= 3 && body.Shirt is { } s ? PlayerAppearance.Difference(s, Shirt) : null, legs = Pants >= 3 && body.Legs is { } l ? PlayerAppearance.Difference(l, Legs) : null;
            return shirt is { } a && legs is { } b ? Math.Max(a, b) : shirt ?? legs;
        }

        // A large change of velocity within a third of a second is what a fake is made of.
        internal double Certainty => Math.Clamp(1.25 - (Velocity - Slow).Length / 9, 0, 1);
        internal CourtPoint Expected(long now) => At + Velocity * Math.Min(Bridge, Seconds(Seen, now));
        internal NbaBody Now(long now) => new(Expected(now), Velocity, Certainty);
        internal bool Alive(long now) => Seen > 0 && Seconds(Seen, now) <= Bridge;
    }

    private readonly record struct Seen(VisionPersonPose Pose, CourtPoint At, (double Y, double B, double R)? Shirt, (double Y, double B, double R)? Legs);

    private Motion _me = new(), _them = new();
    private double _camera;
    private NbaHoop? _hoop;
    private long _hoopSeen, _pressed;
    private bool _locked, _gaveUp;
    private (double Y, double B, double R) _rivals;
    private int _uniforms;
    private CourtPoint? _candidate;
    private int _votes;

    internal bool On { get; private set; }
    internal NbaCourtView? Court { get; private set; }

    internal void Reset() { if (On) Toggle(); Cut(); _them = new(); _uniforms = 0; }

    /// <summary>The user's button. On picks the closest opponent, off forgets them.</summary>
    internal void Toggle()
    {
        On = !On;
        (_locked, _gaveUp, _pressed) = (false, false, 0);
    }

    // After a cutaway nobody is where they were. The matchup's clothes are all that still counts.
    private void Cut() { _me = new(); _them.Seen = 0; _camera = 0; _hoop = null; _hoopSeen = 0; _candidate = null; Court = null; }

    /// <summary>Where to look next: the players that matter, at more detail than a whole frame gives.</summary>
    internal VisionCrop? Region(long now)
    {
        if (Court is not { } court || !_me.Alive(now)) return null;
        var me = court.OnScreen(_me.Expected(now));
        // Without a matchup, everyone within reach has to fit, also those nearer the camera. Looking
        // closely before the button is pressed makes the choice ready at once.
        if (!_locked || !_them.Alive(now)) return new(Math.Clamp(me.X - .32, 0, .36), Math.Clamp(me.Y - .36, 0, .22), .64, .78);
        var them = court.OnScreen(_them.Expected(now));
        double w = Math.Max(.46, Math.Abs(me.X - them.X) + .26), h = Math.Max(.6, Math.Abs(me.Y - them.Y) + .5);
        if (w > .8) return null;
        h = Math.Min(1, h);
        return new(Math.Clamp((me.X + them.X - w) / 2, 0, 1 - w), Math.Clamp(Math.Max(me.Y, them.Y) + .08 - h, 0, 1 - h), w, h);
    }

    internal NbaDefenseView Analyze(in VisionSceneInput input, NbaHoop? hoop, VisionPoint? staminaBar)
    {
        long now = input.Sample.CaptureTicks;
        double aspect = input.SourceWidth / (double)input.SourceHeight;
        if (_hoopSeen > 0 && Seconds(_hoopSeen, now) > 1.5) Cut();
        if (On && _pressed == 0) _pressed = now;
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
                seen.Add(new(pose, at, PlayerAppearance.Jersey(pose, input), Legs(pose, input)));

        CourtPoint? bar = null;
        if (staminaBar is { } b)
        {
            double k = BarDrop * NbaCourtView.HeightFrom(1, 1) / (1 - NbaCourtView.Horizon) / _camera;
            var spot = court.OnFloor(b.X, (b.Y + k * NbaCourtView.Horizon) / (1 + k));
            // The bar follows the player. A distant jump is another gold object, unless we lost them.
            if (!_me.Alive(now) || (spot - _me.Expected(now)).Length < 6) bar = spot;
        }
        // Someone standing on the bar can hide it for a while. The user's clothes still tell.
        if (bar is null && !_me.Alive(now) && Recognize(seen, _me, null) is { } user) _me.Move(user.At, now);
        if (bar is null && !_me.Alive(now)) return new("noPlayer") { Others = seen.Select(s => s.At).ToArray() };

        var mine = bar ?? _me.Expected(now);
        var (me, them) = Assign(seen, mine, bar is not null, now);
        if (bar is { } exact) _me.Move(exact, now);
        else if (me is { } body) _me.Move(body.At, now);
        if (me is { } worn && bar is not null) _me.Wear(worn);
        if (input.Region.Width > .99) LearnUniforms(seen, me);

        if (!_locked && !_gaveUp)
        {
            // The closest opponent is already followed before the press, so the choice is who was
            // closest then, not some scans later. Two scans must agree on anyone new.
            var closest = Closest(seen, me);
            if (Agree(closest, 2) is { } near && near != them) { _them = new(); them = near; }
            _locked = On && them is { } followed && (me is null ? _me.Alive(now) && (followed.At - _me.Expected(now)).Length < PickRange : them == closest);
            _gaveUp = On && !_locked && Seconds(_pressed, now) > PickSeconds;
        }
        else if (_locked && them is null && !Following(now)) them = me is null ? null : Agree(Recognize(seen, _them, me), 2);
        if (them is { } guarded) { _them.Move(guarded.At, now); _them.Wear(guarded); }

        var own = _me.Now(now);
        var others = seen.Where(s => s != me && s != them).Select(s => s.At).ToArray();
        string? waiting = !On ? "off" : _gaveUp ? "nobodyClose" : !_locked ? "choosing" : !_them.Alive(now) ? "matchupHidden" : null;
        if (waiting is not null) return new(waiting, own) { MyPose = me?.Pose, Others = others };
        var other = _them.Now(now);
        return new("guarding", own, other, NbaDefensePlan.Decide(own, other, others)) { MyPose = me?.Pose, MatchupPose = them?.Pose, Others = others };
    }

    // Position identifies the matchup for a moment after they disappear. Later it could be anyone.
    private bool Following(long now) => _them.Seen > 0 && Seconds(_them.Seen, now) <= 1;

    // Decides both players together. When their bodies overlap and only one is detected, the
    // other stays where they were heading instead of being swapped for the visible one.
    private (Seen? Me, Seen? Them) Assign(List<Seen> seen, CourtPoint mine, bool exact, long now)
    {
        const double Missing = 1.6;
        int bestMe = -1, bestThem = -1;
        // After a longer gap, being near is no longer enough. The clothes must agree as well.
        bool late = Seconds(_them.Seen, now) > Bridge;
        double best = double.PositiveInfinity;
        for (int i = -1; i < seen.Count; i++)
        {
            // Whoever stands on the stamina bar is the user, whatever covers their clothes.
            double first = i < 0 ? Missing : Cost(seen[i], mine, _me, exact ? 3.5 : 4.5 + 8 * Math.Min(.5, Seconds(_me.Seen, now)), exact ? .3 : 1);
            if (double.IsInfinity(first)) continue;
            for (int j = -1; j < seen.Count; j++)
            {
                if (j >= 0 && (j == i || !Following(now) || Mine(seen[j], i >= 0) || late && !(_them.Unlike(seen[j]) < 25))) continue;
                double second = j < 0 ? Missing : Cost(seen[j], _them.Expected(now), _them, 3.5 + 8 * Math.Min(1, Seconds(_them.Seen, now)));
                if (first + second < best) (best, bestMe, bestThem) = (first + second, i, j);
            }
        }
        return (bestMe < 0 ? null : seen[bestMe], bestThem < 0 ? null : seen[bestThem]);

        // Near the rim a jump moves the user's body away from their bar. Never guard yourself.
        bool Mine(Seen person, bool found) => _me.Shirts >= 5 && _them.Shirts >= 5 && _me.Unlike(person) is { } own &&
            (found ? own < 20 && _them.Unlike(person) > 1.6 * own : _them.Unlike(person) > own);

        static double Cost(Seen person, CourtPoint expected, Motion motion, double reach, double trust = 1)
        {
            double distance = (person.At - expected).Length;
            if (distance > reach) return double.PositiveInfinity;
            double clothes = motion.Unlike(person) is { } unlike ? Math.Min(1.5, unlike / 30) : .4;
            return distance / reach + trust * clothes;
        }
    }

    // Teams can only be told apart by uniforms. In street clothes everyone counts as an opponent.
    private Seen? Closest(List<Seen> seen, Seen? me)
    {
        // Without the user's own body in view, the closest person could be the user.
        if (me is null) return null;
        Seen? pick = null;
        double closest = PickRange;
        foreach (var person in seen)
        {
            double distance = (person.At - _me.At).Length;
            bool teammate = _uniforms >= 3 && person.Shirt is { } shirt && PlayerAppearance.Difference(shirt, _me.Shirt) < PlayerAppearance.SameJersey &&
                PlayerAppearance.Difference(shirt, _me.Shirt) < PlayerAppearance.Difference(shirt, _rivals);
            if (person != me && !teammate && distance < closest) (closest, pick) = (distance, person);
        }
        return pick;
    }

    private void LearnUniforms(List<Seen> seen, Seen? me)
    {
        if (me is null || _me.Shirts < 4) return;
        var shirts = seen.Where(s => s != me && s.Shirt is not null).Select(s => s.Shirt!.Value).ToArray();
        if (PlayerAppearance.RivalUniform(_me.Shirt, shirts) is { } uniform) (_rivals, _uniforms) = (uniform, Math.Min(8, _uniforms + 1));
        else _uniforms = Math.Max(0, _uniforms - 1);
    }

    // Finds the same person again by clothes, and only when nobody else on the floor looks like
    // them. In matching uniforms that never happens, and the user chooses again.
    private static Seen? Recognize(List<Seen> seen, Motion who, Seen? except)
    {
        if (who.Shirts < 5 || who.Pants < 5) return null;
        var alike = seen.Where(s => s != except && s.Shirt is not null && s.Legs is not null).Select(s => (Person: s, Off: who.Unlike(s)!.Value)).OrderBy(s => s.Off).ToArray();
        return alike.Length > 0 && alike[0].Off < 12 && (alike.Length == 1 || alike[1].Off > alike[0].Off + 12) ? alike[0].Person : null;
    }

    // A scan that finds nobody neither confirms nor contradicts the last one.
    private Seen? Agree(Seen? person, int scans)
    {
        if (person is not { } p) return null;
        _votes = _candidate is { } before && (before - p.At).Length < 5 ? _votes + 1 : 1;
        _candidate = p.At;
        if (_votes < scans) return null;
        (_votes, _candidate) = (0, null);
        return p;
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

    // One thigh, the clearer one, so the floor between the legs stays out.
    internal static (double Y, double B, double R)? Legs(VisionPersonPose pose, in VisionSceneInput input)
    {
        var k = pose.Keypoints;
        if (input.Pixels.IsEmpty || k.Length < 15) return null;
        int side = k[13].Confidence >= k[14].Confidence ? 11 : 12;
        var (hip, knee) = (k[side], k[side + 2]);
        double half = .02 * pose.Bounds.Height * input.SourceHeight / input.SourceWidth;
        if (!Valid(hip) || !Valid(knee)) return null;
        return PlayerAppearance.Patch(hip with { X = hip.X - half }, hip with { X = hip.X + half }, knee with { X = knee.X - half }, knee with { X = knee.X + half }, input);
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
