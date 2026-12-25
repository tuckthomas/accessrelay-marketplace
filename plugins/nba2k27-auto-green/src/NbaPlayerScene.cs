using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// What the scene would have decided. Shot timing never reads it.
internal sealed record NbaSceneAssessment(string Court, int OffCourt, int OutOfReach, int? SubjectId,
    bool ProposedContest, bool UnfilteredContest);

/// <summary>Follows on-court players between pose samples for the overlay and diagnostics.
/// A person is dropped only when clearly above the floor, or too far away to reach the shot.</summary>
internal sealed class NbaPlayerScene : IVisionSceneAnalyzer
{
    private const double ArrivalSeconds = .6;
    private const double Reach = 1.0, ReleaseReach = 1.4;
    // The raised camera squeezes distance toward the basket to about half. Correct most of
    // it, because a jump also moves a player up the picture.
    private const double Depth = 1.6;
    internal const double SameJersey = 22, SameTeam = 30;

    private sealed class Track(int id)
    {
        internal readonly int Id = id;
        internal required VisionPersonPose Pose;
        internal double X, Y, Height, VelocityX, VelocityY;
        internal long Seen;
        internal int Hits, OffVotes, Colors, Team;
        internal bool OnCourt, Reachable;
        internal (double Y, double B, double R) Jersey;
        internal double OwnX, OwnY, Drift;
        internal long Born;
        internal bool Travelled;
        internal double? Separation, Closing;
        internal long SeparationAt;
        // A jump leaves the floor for less than a second. Require longer from a known player.
        internal bool OffCourt => OffVotes >= (OnCourt ? 14 : 2);
    }

    // Ground colors under people who move around the court and people who only stand.
    private sealed class Ground
    {
        internal (double Y, double B, double R) Color;
        internal double Walked, Stood;
    }

    private readonly List<Track> _tracks = [];
    private readonly List<Ground> _ground = [];
    private int _nextId = 1;
    private int? _subject;
    private int _rival, _rivalHits;
    private long _last;

    // Covers every defender who could arrive during a shot, at about twice the detail.
    internal static VisionPoseRequest Focus((double X, double Y) mark, long ticks) =>
        new(new(Math.Clamp(mark.X - .26, 0, .48), Math.Clamp(mark.Y - .62, 0, .26), .52, .74), ticks) { Subject = new(mark.X, mark.Y) };

    public void Reset() { _tracks.Clear(); _ground.Clear(); _subject = null; _last = 0; }

    public VisionSceneView? Analyze(in VisionSceneInput input)
    {
        long now = input.Sample.CaptureTicks;
        if (now <= _last || input.SourceWidth <= 0 || input.SourceHeight <= 0) return null;
        if (_last != 0 && Seconds(_last, now) > 1.2) Reset();
        _last = now;
        double aspect = input.SourceWidth / (double)input.SourceHeight;
        Follow(input, now, aspect);
        FindSubject(input.Subject, now, aspect);
        string court = "notChecked";
        if (!input.Pixels.IsEmpty)
        {
            if (input.Region.Width > .99) court = CheckFloor(input, now);
            foreach (var track in _tracks) if (track.Seen == now) ReadGround(track, input, now);
        }
        var subject = _tracks.Find(t => t.Id == _subject);
        if (subject is not null) { subject.OffVotes = 0; NameTeams(subject); }
        bool contest = false;
        foreach (var track in _tracks)
        {
            if (track.Seen != now || track == subject) continue;
            Measure(track, subject, now, aspect);
            contest |= subject is not null && subject.Seen == now && !track.OffCourt && RoleOf(track) != VisionSceneRole.Teammate &&
                Crowds(track.Pose, subject.Pose, aspect);
        }
        bool unfiltered = subject is not null && subject.Seen == now &&
            input.Sample.People.Any(p => !ReferenceEquals(p, subject.Pose) && Crowds(p, subject.Pose, aspect));

        int off = 0, far = 0;
        var people = new List<VisionScenePerson>(_tracks.Count);
        foreach (var track in _tracks)
        {
            // Bridge one or two missed scans, never longer.
            if (Seconds(track.Seen, now) > .2) continue;
            var role = track == subject ? VisionSceneRole.Subject : RoleOf(track);
            bool confirmed = track.Hits >= 2 || track == subject;
            bool relevant = confirmed && role != VisionSceneRole.Outside && (subject is null || track == subject || track.Reachable);
            if (role == VisionSceneRole.Outside) off++;
            else if (confirmed && !relevant) far++;
            people.Add(new(track.Id, role, relevant, track.Pose)
            {
                Separation = track.Separation is { } gap ? Math.Round(gap, 3) : null,
                ClosingSpeed = track.Closing is { } speed ? Math.Round(speed, 3) : null
            });
        }
        return new(now, people.ToArray(), new NbaSceneAssessment(court, off, far, subject?.Id, contest, unfiltered));
    }

    private void Follow(in VisionSceneInput input, long now, double aspect)
    {
        var (people, region) = (input.Sample.People, input.Region);
        var found = new List<(VisionPersonPose Pose, double X, double Y, double Height, (double Y, double B, double R)? Jersey)>(people.Length);
        foreach (var person in people)
        {
            if (person.Keypoints.Length != 17 || person.Bounds.Height <= 0) continue;
            var (x, y) = Torso(person);
            found.Add((person, x * aspect, y, person.Bounds.Height, Jersey(person, input)));
        }
        var pairs = new List<(double Cost, Track Track, int Person)>();
        foreach (var track in _tracks)
        {
            double dt = Seconds(track.Seen, now);
            double x = track.X + track.VelocityX * dt, y = track.Y + track.VelocityY * dt;
            for (int i = 0; i < found.Count; i++)
            {
                double height = (track.Height + found[i].Height) / 2, ratio = found[i].Height / track.Height;
                double distance = Math.Sqrt(Square(found[i].X - x) + Square(found[i].Y - y)) / height;
                if (ratio is < .55 or > 1.8 || distance > Math.Min(1.1, .4 + 1.5 * dt)) continue;
                // Clothing separates two players who overlap or cross.
                double clothes = track.Colors >= 3 && found[i].Jersey is { } shirt ? .5 * Math.Min(1, Difference(shirt, track.Jersey) / 60) : 0;
                pairs.Add((distance + .5 * Math.Abs(Math.Log(ratio)) + clothes, track, i));
            }
        }
        var used = new bool[found.Count];
        var moved = new List<(Track Track, double X, double Y, double Dt)>();
        foreach (var (_, track, index) in pairs.OrderBy(p => p.Cost))
        {
            if (used[index] || track.Seen == now) continue;
            used[index] = true;
            var next = found[index];
            double dt = Seconds(track.Seen, now);
            if (dt is > .008 and < .35)
            {
                double keep = track.Hits < 2 ? 0 : .5;
                track.VelocityX = keep * track.VelocityX + (1 - keep) * (next.X - track.X) / dt;
                track.VelocityY = keep * track.VelocityY + (1 - keep) * (next.Y - track.Y) / dt;
            }
            else track.VelocityX = track.VelocityY = 0;
            moved.Add((track, next.X - track.X, next.Y - track.Y, dt));
            (track.Pose, track.X, track.Y, track.Height, track.Seen) = (next.Pose, next.X, next.Y, next.Height, now);
            track.Hits++;
            Wear(track, next.Jersey);
        }
        Travel(moved);
        for (int i = 0; i < found.Count; i++)
            if (!used[i])
            {
                _tracks.Add(new(_nextId++) { Born = now,
                     Pose = found[i].Pose, X = found[i].X, Y = found[i].Y, Height = found[i].Height, Seen = now, Hits = 1 });
                Wear(_tracks[^1], found[i].Jersey);
            }
        // A zoomed shot sample says nothing about players outside its region.
        _tracks.RemoveAll(t => Seconds(t.Seen, now) > (region.Width > .99 || Contains(region, t.X / aspect, t.Y) ? .6 : 1.2));
        if (_subject is { } id && _tracks.All(t => t.Id != id)) _subject = null;
    }

    // Most people move together when the camera pans. Players also move against that shared motion.
    private static void Travel(List<(Track Track, double X, double Y, double Dt)> moved)
    {
        moved.RemoveAll(m => m.Dt is < .008 or > .35);
        // Too few people to tell the camera's movement from theirs.
        if (moved.Count < 6) return;
        double cameraX = moved.Select(m => m.X / m.Dt).Order().ElementAt(moved.Count / 2);
        double cameraY = moved.Select(m => m.Y / m.Dt).Order().ElementAt(moved.Count / 2);
        foreach (var (track, x, y, dt) in moved)
        {
            // Older movement fades, so slow perspective changes do not add up.
            double keep = Math.Exp(-dt / 2);
            (track.OwnX, track.OwnY) = (track.OwnX * keep + x - cameraX * dt, track.OwnY * keep + y - cameraY * dt);
            track.Drift = Math.Sqrt(Square(track.OwnX) + Square(track.OwnY)) / track.Height;
            if (track.Drift > .6) track.Travelled = true;
        }
    }

    // A spectator stands still on ground no player uses. Either fact alone proves nothing:
    // a corner defender waits on the court, and a player can chase the ball out of bounds.
    private void ReadGround(Track track, in VisionSceneInput input, long now)
    {
        var a = track.Pose.Keypoints[15]; var b = track.Pose.Keypoints[16];
        if (!Valid(a) || !Valid(b)) return;
        Span<int> red = stackalloc int[9], green = stackalloc int[9], blue = stackalloc int[9];
        double aspect = input.SourceWidth / (double)input.SourceHeight, foot = Math.Max(a.Y, b.Y), middle = (a.X + b.X) / 2;
        int count = 0;
        for (int row = 0; row < 3; row++) for (int column = -1; column <= 1; column++)
        {
            double x = (middle + column * .12 * track.Height / aspect - input.Region.Left) / input.Region.Width;
            double y = (foot + (.07 + row * .025) * track.Height - input.Region.Top) / input.Region.Height;
            if (x is < 0 or >= 1 || y is < 0 or >= 1) return;
            int i = (int)(y * input.Height) * input.Stride + (int)(x * input.Width) * 4;
            blue[count] = input.Pixels[i]; green[count] = input.Pixels[i + 1]; red[count++] = input.Pixels[i + 2];
        }
        red.Sort(); green.Sort(); blue.Sort();
        double r = red[4], g = green[4], u = blue[4], luma = .299 * r + .587 * g + .114 * u;
        (double Y, double B, double R) color = (.7 * luma, .564 * (u - luma), .713 * (r - luma));
        var ground = _ground.MinBy(p => Difference(p.Color, color));
        if (ground is null || Difference(ground.Color, color) > 16)
        {
            if (_ground.Count >= 24) _ground.Remove(_ground.MinBy(p => p.Walked + p.Stood)!);
            _ground.Add(ground = new() { Color = color });
        }
        bool standing = track.Id != _subject && !track.Travelled && Seconds(track.Born, now) > 1 && track.Drift < .3;
        if (track.Id == _subject || track.Travelled) ground.Walked++;
        else if (standing) ground.Stood++;
        if (ground.Walked + ground.Stood > 400) { ground.Walked /= 2; ground.Stood /= 2; }
        if (track.Travelled) track.OffVotes = 0;
        else if (ground.Walked * 4 > ground.Stood) track.OffVotes = Math.Max(0, track.OffVotes - 1);
        else if (ground.Stood >= 10) track.OffVotes = Math.Min(20, track.OffVotes + 1);
        track.OnCourt |= track.Travelled || !track.OffCourt && ground.Walked >= 10 && ground.Walked * 4 > ground.Stood;
    }

    // Uses the same indicator geometry as the shot gather. An unclear mark keeps the
    // current player only if that player is one of the candidates.
    private void FindSubject(VisionPoint? mark, long now, double aspect)
    {
        if (mark is not { } p) return;
        Track? best = null;
        double first = double.PositiveInfinity, second = double.PositiveInfinity;
        // A distant scan can miss the player entirely. That is not evidence of a change.
        bool current = _tracks.Exists(t => t.Id == _subject && t.Seen != now);
        foreach (var track in _tracks)
        {
            if (track.Seen != now) continue;
            var k = track.Pose.Keypoints;
            if (!Valid(k[11]) || !Valid(k[12])) continue;
            var b = track.Pose.Bounds;
            double foot = Valid(k[15]) && Valid(k[16]) ? (k[15].Y + k[16].Y) / 2 : b.Top + b.Height;
            double dx = ((k[11].X + k[12].X) / 2 - p.X) * aspect / b.Height, dy = (foot - p.Y) / b.Height + .21;
            if (Math.Abs(dx) > .65 || Math.Abs(dy) > .5) continue;
            current |= track.Id == _subject;
            double score = Math.Sqrt(dx * dx + dy * dy);
            if (score < first) { second = first; first = score; best = track; }
            else second = Math.Min(second, score);
        }
        if (best is not null && second - first >= .17)
        {
            // Bodies overlap around a shot. Do not hand the marker over because of one frame.
            _rivalHits = best.Id == _subject ? 0 : best.Id == _rival ? _rivalHits + 1 : 1;
            _rival = best.Id;
            if (!current || _rivalHits >= 4) SetSubject(best.Id);
        }
        else if (!current) SetSubject(null);
    }

    private void SetSubject(int? id)
    {
        if (_subject == id) return;
        _subject = id;
        _rivalHits = 0;
        foreach (var track in _tracks)
        {
            track.Separation = track.Closing = null;
            track.Reachable = false;
            track.Team = 0;
        }
    }

    private string CheckFloor(in VisionSceneInput input, long now)
    {
        var anchor = _tracks.Find(t => t.Id == _subject && t.Seen == now) ??
            _tracks.Where(t => t.Seen == now && !t.OffCourt && Feet(t.Pose).Seen && t.Pose.Confidence >= .5)
                .OrderByDescending(t => t.Height).FirstOrDefault();
        if (anchor is null) return "noAnchor";
        var (court, _) = Nba2K27AutomaticTracker.FindCourt(input.Pixels, input.Width, input.Height, input.Stride, anchor.Pose.Bounds);
        if (court.Length < 3) return "notFound";
        if (!Level(court)) return "uneven";
        var votes = new List<(Track Track, bool Off)>();
        int known = 0, lost = 0;
        foreach (var track in _tracks)
        {
            // Closer scans find many people that a whole frame misses. Judge those too.
            if (Seconds(track.Seen, now) > .12) continue;
            var (x, y, visible) = Feet(track.Pose);
            // Beside the detected floor there is no edge to compare with. Leave it undecided.
            if (TopEdge(court, x) is not { } edge) continue;
            double above = edge - y;
            bool off = above > .01 + (visible ? .12 : .2) * track.Height;
            if (!off && above > .01) continue;
            // An estimate that leaves out someone who runs with the players is wrong.
            if (off && track.Travelled) return "rejected";
            // The ground color decides for visible feet. This covers seats that hide them.
            if (visible) continue;
            if (track.OnCourt) { known++; if (off) lost++; }
            votes.Add((track, off));
        }
        // An estimate that evicts the anchor or most known players is wrong, not the players.
        if (votes.Exists(v => v.Track == anchor && v.Off) || known >= 2 && lost * 2 >= known) return "rejected";
        foreach (var (track, off) in votes)
            if (off) track.OffVotes++;
            else { track.OffVotes = 0; track.OnCourt = true; }
        return "found";
    }

    // The far edge of a real floor is nearly level in the game camera. Court artwork can
    // split the estimate into a slanted piece that leaves players outside it.
    private static bool Level(VisionPoint[] court)
    {
        double left = court.Min(p => p.X), width = court.Max(p => p.X) - left, low = 0, high = 1;
        for (int i = 0; i <= 4; i++)
        {
            if (TopEdge(court, left + width * (.2 + i * .15)) is not { } edge) return false;
            (low, high) = (Math.Max(low, edge), Math.Min(high, edge));
        }
        return width > .5 && low - high < .05;
    }

    internal static double? TopEdge(VisionPoint[] court, double x)
    {
        double? top = null;
        for (int i = 0; i < court.Length; i++)
        {
            var a = court[i]; var b = court[(i + 1) % court.Length];
            if (x < Math.Min(a.X, b.X) || x > Math.Max(a.X, b.X)) continue;
            double y = Math.Abs(b.X - a.X) < 1e-9 ? Math.Min(a.Y, b.Y) : a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
            top = top is { } old ? Math.Min(old, y) : y;
        }
        return top;
    }

    internal static (double Y, double B, double R)? Jersey(VisionPersonPose person, in VisionSceneInput input)
    {
        var k = person.Keypoints;
        if (input.Pixels.IsEmpty || !Valid(k[5]) || !Valid(k[6]) || !Valid(k[11]) || !Valid(k[12])) return null;
        double height = ((k[11].Y + k[12].Y) - (k[5].Y + k[6].Y)) / 2 * input.Height / input.Region.Height;
        double width = Math.Max(Math.Abs(k[5].X - k[6].X), Math.Abs(k[11].X - k[12].X)) * input.Width / input.Region.Width;
        return height < 6 || width < 3 ? null : Patch(k[5], k[6], k[11], k[12], input);
    }

    // The color of the middle of a body part with these four corners.
    internal static (double Y, double B, double R) Patch(VisionKeypoint topA, VisionKeypoint topB, VisionKeypoint endA, VisionKeypoint endB, in VisionSceneInput input)
    {
        Span<int> red = stackalloc int[25], green = stackalloc int[25], blue = stackalloc int[25];
        int count = 0;
        for (int row = 0; row < 5; row++) for (int column = 0; column < 5; column++)
        {
            double v = .15 + row * .15, u = .25 + column * .125;
            double x = Lerp(Lerp(topA.X, topB.X, u), Lerp(endA.X, endB.X, u), v);
            double y = Lerp(Lerp(topA.Y, topB.Y, u), Lerp(endA.Y, endB.Y, u), v);
            int i = Math.Clamp((int)((y - input.Region.Top) / input.Region.Height * input.Height), 0, input.Height - 1) * input.Stride +
                Math.Clamp((int)((x - input.Region.Left) / input.Region.Width * input.Width), 0, input.Width - 1) * 4;
            blue[count] = input.Pixels[i]; green[count] = input.Pixels[i + 1]; red[count++] = input.Pixels[i + 2];
        }
        // The median ignores a number, an arm or the ball covering part of the shirt.
        red.Sort(); green.Sort(); blue.Sort();
        double r = red[12], g = green[12], b = blue[12], luma = .299 * r + .587 * g + .114 * b;
        return (.7 * luma, .564 * (b - luma), .713 * (r - luma));
    }

    private static void Wear(Track track, (double Y, double B, double R)? color)
    {
        if (color is not { } shirt) return;
        double blend = track.Colors == 0 ? 1 : .25;
        track.Jersey = (Lerp(track.Jersey.Y, shirt.Y, blend), Lerp(track.Jersey.B, shirt.B, blend), Lerp(track.Jersey.R, shirt.R, blend));
        track.Colors++;
    }

    private void NameTeams(Track subject)
    {
        if (subject.Colors < 4) return;
        var others = _tracks.Where(t => t != subject && !t.OffCourt && t.OnCourt && t.Colors >= 4).ToArray();
        var rivals = RivalUniform(subject.Jersey, others.Select(t => t.Jersey).ToArray());
        foreach (var track in others)
        {
            int vote = rivals is not { } uniform ? 0 : Difference(track.Jersey, subject.Jersey) < SameJersey ? 1 :
                Difference(track.Jersey, uniform) < SameTeam ? -1 : 0;
            track.Team = vote == 0 ? track.Team - Math.Sign(track.Team) : Math.Clamp(track.Team + vote, -8, 8);
        }
    }

    // Name teams only when two uniforms are plainly visible: two others dressed like the
    // player and three alike opponents, allowing one exception such as a referee. Street
    // clothes stay unknown, because calling a defender a teammate is the worse mistake.
    internal static (double Y, double B, double R)? RivalUniform((double Y, double B, double R) mine, (double Y, double B, double R)[] others)
    {
        var different = others.Where(c => Difference(c, mine) >= SameJersey).ToArray();
        if (others.Length - different.Length < 2 || different.Length < 3) return null;
        (double Y, double B, double R) center = (Median(different, c => c.Y), Median(different, c => c.B), Median(different, c => c.R));
        int uniform = different.Count(c => Difference(c, center) < SameTeam);
        return Difference(center, mine) > 1.5 * SameTeam && uniform >= 3 && uniform >= different.Length - 1 ? center : null;
    }

    private static VisionSceneRole RoleOf(Track track) => track.OffCourt ? VisionSceneRole.Outside :
        track.Team >= 5 ? VisionSceneRole.Teammate : track.Team <= -5 ? VisionSceneRole.Opponent : VisionSceneRole.Unknown;

    private static void Measure(Track track, Track? subject, long now, double aspect)
    {
        if (subject is null || subject.Seen != now) return;
        if (Gap(track.Pose, subject.Pose, aspect, Depth) is not { } gap)
        {
            track.Separation = track.Closing = null;
            track.Reachable = false;
            return;
        }
        double dt = track.SeparationAt == 0 ? 0 : Seconds(track.SeparationAt, now);
        if (track.Separation is { } before && dt is > .008 and < .35)
        {
            // Smooth over about 100 ms regardless of the sample rate.
            double blend = track.Closing is null ? 1 : 1 - Math.Exp(-dt / .1);
            track.Closing = Lerp(track.Closing ?? 0, (before - gap) / dt, blend);
        }
        else track.Closing = null;
        (track.Separation, track.SeparationAt) = (gap, now);
        double arrival = gap - Math.Clamp(track.Closing ?? 0, 0, 4) * ArrivalSeconds;
        track.Reachable = arrival <= (track.Reachable ? ReleaseReach : Reach);
    }

    private static double? Gap(VisionPersonPose other, VisionPersonPose subject, double aspect, double depth = 1)
    {
        double scale = subject.Bounds.Height;
        // A very different size means a different depth, however close it looks on screen.
        if (other.Keypoints.Length != 17 || other.Bounds.Height / scale is < .55 or > 1.6) return null;
        var a = other.Keypoints; var b = subject.Keypoints;
        if (!Valid(a[5]) || !Valid(a[6]) || !Valid(b[5]) || !Valid(b[6])) return null;
        double dx = (a[5].X + a[6].X - b[5].X - b[6].X) / 2 * aspect, dy = (a[5].Y + a[6].Y - b[5].Y - b[6].Y) / 2;
        return Math.Sqrt(Square(dx) + Square(dy * depth)) / scale;
    }

    // Mirrors the live contest rule so the two answers can be compared shot by shot.
    private static bool Crowds(VisionPersonPose other, VisionPersonPose subject, double aspect)
    {
        if (other.Confidence < .55 || Gap(other, subject, aspect) is not { } gap || gap >= .75) return false;
        double scale = subject.Bounds.Height;
        double x = (subject.Keypoints[5].X + subject.Keypoints[6].X) / 2, y = (subject.Keypoints[5].Y + subject.Keypoints[6].Y) / 2;
        return gap < .47 || Reaching(other.Keypoints[9]) || Reaching(other.Keypoints[10]);
        bool Reaching(VisionKeypoint hand) => Valid(hand) && hand.Y < y + .12 * scale && Math.Abs(hand.X - x) * aspect < .4 * scale;
    }

    private static (double X, double Y, bool Seen) Feet(VisionPersonPose person)
    {
        var a = person.Keypoints[15]; var b = person.Keypoints[16];
        if (Valid(a) && Valid(b)) return ((a.X + b.X) / 2, Math.Max(a.Y, b.Y), true);
        var box = person.Bounds;
        return (box.Left + box.Width / 2, box.Top + box.Height, false);
    }

    private static (double X, double Y) Torso(VisionPersonPose person)
    {
        var k = person.Keypoints; var b = person.Bounds;
        return Valid(k[5]) && Valid(k[6]) && Valid(k[11]) && Valid(k[12])
            ? ((k[5].X + k[6].X + k[11].X + k[12].X) / 4, (k[5].Y + k[6].Y + k[11].Y + k[12].Y) / 4)
            : (b.Left + b.Width / 2, b.Top + b.Height * .36);
    }

    private static bool Contains(VisionCrop region, double x, double y) =>
        x >= region.Left && x <= region.Left + region.Width && y >= region.Top && y <= region.Top + region.Height;
    private static bool Valid(VisionKeypoint p) => p.Confidence is >= .38 and <= 1 && p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;
    private static double Median<T>(T[] items, Func<T, double> read) => items.Select(read).Order().ElementAt(items.Length / 2);
    internal static double Difference((double Y, double B, double R) a, (double Y, double B, double R) b) =>
        Math.Sqrt(Square(a.Y - b.Y) + Square(a.B - b.B) + Square(a.R - b.R));
    private static double Seconds(long from, long to) => (to - from) / (double)Stopwatch.Frequency;
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double Square(double value) => value * value;
}
