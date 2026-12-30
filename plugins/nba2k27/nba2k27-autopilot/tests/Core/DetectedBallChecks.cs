using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>What the add-ons conclude from shared detector boxes, and what happens without them.</summary>
internal static class DetectedBallChecks
{
    private const int W = 640, H = 360;
    private const double Aspect = 16d / 9;
    private static long _sequence;
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static void Run(IVisionMovementPlugin lockdown)
    {
        Hands();
        SleeveIsNotTheBall();
        ColoredShortsAreNotTheBall();
        PassAcrossOtherWrists();
        HiddenBall();
        Contested();
        PassToOurPlayer();
        StealNeedsTwoLooks();
        ShotAtTheRim();
        ShadowChangesNothing(lockdown);
        Console.WriteLine("PASS detected ball: hands, sleeve, passes, hidden and contested ball, steals, rebounds and shadow comparison.");
    }

    // One picture from the detector. No ball means that it looked and found nothing.
    private static VisionObjectRead See(double seconds, (double X, double Y)? ball, VisionObjectMode mode = VisionObjectMode.Auto,
        (double X, double Y, double Width)? rim = null, long source = 1)
    {
        var objects = ImmutableArray.CreateBuilder<VisionObject>();
        if (ball is { } b) objects.Add(new(0, "ball", .8, new(b.X - .008, b.Y - .014, .016, .028)));
        if (rim is { } r) objects.Add(new(1, "rim", .9, new(r.X - r.Width / 2, r.Y - .008, r.Width, .016)));
        return new(VisionObjectState.Current, mode, new("test@1", (long)(seconds * Stopwatch.Frequency), source, ++_sequence, objects.ToImmutable()));
    }

    // A standing player, 0.3 of the picture high, with both hands at the hips.
    private static VisionPersonPose Player(double x, double foot = .8, double height = .3, (double X, double Y)? left = null, (double X, double Y)? right = null)
    {
        var joints = new VisionKeypoint[17];
        double width = height * .4 / Aspect;
        joints[9] = left is { } l ? new(l.X, l.Y, .9) : new(x - width / 2, foot - height * .5, .9);
        joints[10] = right is { } r ? new(r.X, r.Y, .9) : new(x + width / 2, foot - height * .5, .9);
        return new(new(x - width / 2, foot - height, width, height), .95, joints);
    }

    private static void Hands()
    {
        var player = Player(.5, left: (.46, .65), right: (.54, .65));
        Check(NbaDetectedBall.Hand(new(.455, .66), player, Aspect) == -1 && NbaDetectedBall.Hand(new(.545, .66), player, Aspect) == 1, "Wrong hand.");
        Check(NbaDetectedBall.Hand(new(.5, .65), player, Aspect) == 0, "Chose a side between both hands.");
        Check(NbaDetectedBall.Hand(new(.62, .65), player, Aspect) == 0, "Took a ball out of reach for a held ball.");
        Check(NbaDetectedBall.Hand(null, player, Aspect) == 0, "Found a hand without a ball.");
        player.Keypoints[9] = player.Keypoints[9] with { Confidence = .1 };
        Check(NbaDetectedBall.Hand(new(.545, .66), player, Aspect) == 0 && NbaDetectedBall.Hand(new(.545, .66), player, Aspect, oneWrist: true) == 1,
            "A hidden wrist can be the closer one unless the caller accepts one wrist.");
    }

    // The color search takes an orange sleeve beside the wrist for a ball. A detector that looked and
    // found nothing must not start that search. A detector that did not look must.
    private static void SleeveIsNotTheBall()
    {
        var pixels = new byte[W * H * 4];
        var person = Player(.5, .575, .25, (.5, .461), (.58, .5));
        for (int y = 162; y < 170; y++)
        for (int x = 316; x < 324; x++)
            (pixels[(y * W + x) * 4], pixels[(y * W + x) * 4 + 1], pixels[(y * W + x) * 4 + 2]) = (32, 102, 200);
        var marker = new VisionPoint(.56, .575);
        VisionSceneInput Scene(VisionObjectRead read) => new(new(0, 0, Stopwatch.Frequency, [person], 0, "test"), new(0, 0, 1, 1), W, H)
            { Pixels = pixels, Width = W, Height = H, Stride = W * 4, Objects = read };
        var color = new NbaBallHandDetector();
        // The same choice that the live session makes.
        DefensiveCue Cue(VisionObjectRead read) => read.Drives
            ? NbaDefensiveActions.Observe(read, new NbaBallSense(), [person], marker, Aspect, out _)
            : NbaDefensiveActions.Observe(Scene(read), marker, color, out _);
        Check(Cue(default) == DefensiveCue.CloseDribble, "The sleeve does not reproduce the color mistake.");
        Check(Cue(See(1, null)) == DefensiveCue.None, "A fresh result without a ball fell back to colors.");
        foreach (var state in new[] { VisionObjectState.Off, VisionObjectState.Missing, VisionObjectState.Loading, VisionObjectState.Late, VisionObjectState.Failed })
            Check(Cue(new(state, VisionObjectMode.Auto)) == DefensiveCue.CloseDribble, $"No fallback while the detector is {state}.");
        Check(Cue(See(1, null, VisionObjectMode.Compare)) == DefensiveCue.CloseDribble, "Shadow compare acted on the detector.");
    }

    // The same rule for the ball that decides possession and pass calls.
    private static void ColoredShortsAreNotTheBall()
    {
        const int w = 800, h = 450;
        var pixels = new byte[w * h * 4];
        Array.Fill(pixels, (byte)149);
        for (int y = 248; y < 261; y++)
        for (int x = 432; x < 445; x++)
            (pixels[(y * w + x) * 4], pixels[(y * w + x) * 4 + 1], pixels[(y * w + x) * 4 + 2]) = (88, 38, 25);
        var player = new PlayerTrack(new(.515, .725), .3, "test");
        BallRead Look(NbaBallTrack track, double t, VisionObjectRead read) =>
            track.Observe(t, pixels, w, h, w * 4, player, [], default, false, read.Drives ? read.Detections : null);
        Check(Look(new(), 1, default).PlayerContact, "The blue patch does not reproduce the color mistake.");
        Check(Look(new(), 1, new(VisionObjectState.Late, VisionObjectMode.Auto)).PlayerContact, "No fallback for a late detector.");
        Check(Look(new(), 1, See(1, null)) is { PlayerContact: false, Center: null }, "An empty result started the color search.");
        // Also not along the expected path of a ball that was visible before.
        var track = new NbaBallTrack();
        Look(track, 1, See(1, (.545, .56)));
        Check(Look(track, 1.05, See(1.05, null)) is { PlayerContact: false, Center: null }, "An empty result started the color search on the ball's path.");
        // Switching back to colors works in the middle of a possession.
        Check(Look(track, 1.1, default).PlayerContact, "Heuristics only did not take over at once.");
    }

    private static void PassAcrossOtherWrists()
    {
        VisionPersonPose from = Player(.2), between = Player(.5), to = Player(.8);
        VisionPersonPose[] people = [from, between, to];
        var sense = new NbaBallSense();
        double t = 1;
        BallSense Step((double, double)? ball) => sense.Observe(See(t += 1 / 30.0, ball), people, Aspect);
        Step((.235, .65));
        Check(ReferenceEquals(Step((.235, .66)).Handler, from), "Two looks did not find the handler.");
        int changes = 0;
        BallSense last = default;
        // .5 s across the court, right past the hands of the player between them.
        for (int i = 1; i < 15; i++)
        {
            last = Step((.235 + i * .036, .655));
            if (last.HandlerChanged || ReferenceEquals(last.Handler, between)) changes++;
        }
        Check(changes == 0, $"A pass gave the ball to {changes} players on its way.");
        for (int i = 0; i < 3; i++)
        {
            last = Step((.765, .655));
            if (last.HandlerChanged) changes++;
        }
        Check(changes == 1 && ReferenceEquals(last.Handler, to), "Missed the catch or counted it twice.");

        // The ball leaves everyone's reach.
        sense.Reset();
        Step((.235, .65)); Step((.235, .65));
        BallMotion[] pass = [.. Enumerable.Range(1, 5).Select(i => Step((.235 + i * .03, .52)).Motion)];
        Check(pass[^1] == BallMotion.Pass, $"A pass was not seen as one: {string.Join(' ', pass)}.");
        sense.Reset();
        Step((.235, .65)); Step((.235, .65));
        BallMotion[] shot = [.. Enumerable.Range(1, 6).Select(i => Step((.235 + i * .012, .65 - i * .05)).Motion)];
        Check(shot[^1] == BallMotion.Shot, $"A rising ball over the handler was not a shot: {string.Join(' ', shot)}.");
    }

    private static void HiddenBall()
    {
        var sense = new NbaBallSense();
        var player = Player(.4);
        BallSense See(double t, (double, double)? ball, VisionPersonPose person, VisionObjectRead? read = null) =>
            sense.Observe(read ?? DetectedBallChecks.See(t, ball), [person], Aspect);
        See(1, (.43, .7), player);
        See(1.05, (.43, .68), player);
        var hidden = See(1.1, null, player);
        Check(hidden is { Observed: null, Predicted: not null, Examined: true } && ReferenceEquals(hidden.Handler, player), "Lost the handler behind the first hidden dribble.");
        Check(See(1.4, null, player).Handler is not null, "The bridge was shorter than one dribble.");
        Check(See(1.5, null, player).Handler is null, "A prediction renewed the contact.");
        sense.Reset();
        See(2, (.43, .7), player);
        See(2.05, (.43, .7), player);
        Check(See(2.1, null, Player(.7)).Handler is null, "The hidden ball followed a player who was never near it.");
        sense.Reset();
        // The ball flew away before it disappeared.
        See(3, (.43, .68), player);
        See(3.03, (.43, .68), player);
        for (int i = 1; i < 4; i++) See(3.03 + i * .03, (.43 + i * .05, .55), player);
        Check(See(3.18, null, player).Handler is null, "The handler kept a ball that had left.");
        // A ball that falls back toward the player was not in their hands when it disappeared.
        sense.Reset();
        See(5, (.43, .68), player);
        See(5.03, (.43, .68), player);
        for (int i = 0; i < 3; i++) See(5.06 + i * .03, (.43, .4 + i * .06), player);
        var falling = See(5.18, null, player);
        Check(falling.Predicted is { Y: > .59 } && falling.Handler is null, "A falling ball counted as held.");
        // A held ball that stays hidden ends too, even when nothing moves.
        sense.Reset();
        See(6, (.43, .7), player);
        See(6.05, (.43, .7), player);
        Check(See(6.4, null, player).Handler is not null && See(6.5, null, player).Handler is null, "A hidden ball kept its handler too long.");
        // One box can meet two poses. It must not become two looks.
        sense.Reset();
        var once = DetectedBallChecks.See(4, (.43, .7));
        See(4, null, player, once);
        var again = See(4, null, player, once);
        Check(again is { Repeated: true, Handler: null }, "One box counted as two looks.");
        // Another video source starts over.
        Check(See(4.05, null, player, DetectedBallChecks.See(4.05, (.43, .7), source: 2)).Handler is null, "A source change kept the old candidate.");
    }

    private static void Contested()
    {
        var sense = new NbaBallSense();
        // Both players hold a hand on the ball.
        VisionPersonPose first = Player(.45, right: (.5, .6)), second = Player(.55, left: (.502, .6));
        for (int i = 0; i < 6; i++)
        {
            var read = sense.Observe(See(1 + i * .05, (.501, .6)), [first, second], Aspect);
            Check(read is { Contested: true, Handler: null }, "A contested ball got an owner.");
        }
    }

    private static void PassToOurPlayer()
    {
        var pixels = new byte[W * H * 4];
        var mine = new PlayerTrack(new(.7, .8), .3, "test");
        var passer = new VisionPoint(.3, .8);
        var names = new HandlerBadges(false, true, OtherFoot: passer);
        BallRead[] Play(bool detector, params (double X, double Y)?[] path)
        {
            var track = new NbaBallTrack();
            return [.. path.Select((ball, i) => track.Observe(1 + i * .05, pixels, W, H, W * 4, mine, [], names, false,
                detector ? See(1 + i * .05, ball).Detections : null))];
        }
        var pass = Play(true, (.32, .65), (.32, .66), (.4, .6), (.47, .6), (.54, .6), (.61, .6), (.68, .62));
        Check(pass[1] is { AtHandler: true, HandlerContact: true, PlayerContact: false }, "Missed the passer's ball.");
        Check(pass[2..6].All(r => !r.PlayerContact), "A ball in the air counted as a catch.");
        Check(pass[4].Incoming || pass[5].Incoming, "Missed the incoming pass.");
        Check(pass[6].PlayerContact, "Missed the catch.");
        // Nothing in the picture: a wrong pass request must not come from a guess.
        var gone = Play(true, (.32, .65), (.32, .65), null, null, null, null, null, null, null, null, null, null);
        Check(gone.Skip(2).All(r => !r.PlayerContact && !r.HandlerContact && r.Center is null), "A hidden ball renewed a contact.");
        Check(gone[2].AtHandler && !gone[11].AtHandler, "The handler hold must be short.");
        Check(Play(false, [.. Enumerable.Repeat<(double, double)?>((.68, .62), 3)]).All(r => r.Center is null), "The color search read a detector box.");

        var repeated = new NbaBallTrack();
        var box = See(5, (.68, .62)).Detections;
        Check(repeated.Observe(5, pixels, W, H, W * 4, mine, [], default, false, box).PlayerContact &&
            repeated.Observe(5.01, pixels, W, H, W * 4, mine, [], default, false, box) is { NearPlayer: true, PlayerContact: false },
            "One box counted as two contacts.");
        // Two players over one ball leave the owner open, so no catch and no call.
        var close = new NbaBallTrack();
        var overlap = new HandlerBadges(true, true, OtherFoot: new(.72, .8));
        for (int i = 0; i < 4; i++)
            Check(close.Observe(6 + i * .05, pixels, W, H, W * 4, mine, [], overlap, false, See(6 + i * .05, (.71, .62)).Detections)
                is { Contested: true, PlayerContact: false, AtHandler: false }, "A contested catch got an owner.");
    }

    private static void StealNeedsTwoLooks()
    {
        var opponent = Player(.55, .8, .3);
        var self = Player(.5, .8, .3);
        var marker = new VisionPoint(.5, .8 + .025);
        var guard = new VisionMovementDecision("Guard", 0, 0, true) { Target = new(0, 14) };
        int Steals(Func<int, VisionObjectRead> look, int count = 4)
        {
            var actions = new NbaDefensiveActions(false, true);
            var sense = new NbaBallSense();
            int steals = 0;
            for (int i = 0; i < count; i++)
            {
                var cue = NbaDefensiveActions.Observe(look(i), sense, [self, opponent], marker, Aspect, out var handler);
                if (actions.Decide(10 + i * .05, new(0, 12), guard, cue, handler).Action == NbaAutopilotAction.Steal) steals++;
            }
            return steals;
        }
        Check(Steals(i => See(10 + i * .05, (.58, .7))) == 1, "No reach for a low dribble, or more than one.");
        var same = See(10, (.58, .7));
        Check(Steals(_ => same) == 0, "One box caused a reach.");
        var held = See(10.05, (.58, .7));
        Check(Steals(i => i == 0 ? same : held) == 0, "Two boxes gave a handler and a dribble at once.");
        Check(Steals(i => See(10 + i * .05, i < 2 ? (.58, .7) : null)) == 0, "Reached for a ball that nobody can see.");
        Check(Steals(i => See(10 + i * .05, (.58, .52))) == 0, "Reached for a raised ball.");
        Check(Steals(i => See(10 + i * .05, (.52, .7)), 8) <= 1, "Reached repeatedly at a contested ball.");
    }

    private static void ShotAtTheRim()
    {
        const int w = 2560, h = 1440, rimX = 1254, rimY = 256;
        double rim = .155 * rimY;
        var court = new byte[w * h * 4];
        void Fill(byte[] pixels, int x, int y, int width, int height, (int R, int G, int B) color)
        {
            for (int row = y; row < y + height; row++)
            for (int col = x; col < x + width; col++)
                (pixels[(row * w + col) * 4], pixels[(row * w + col) * 4 + 1], pixels[(row * w + col) * 4 + 2]) = ((byte)color.B, (byte)color.G, (byte)color.R);
        }
        Fill(court, 0, 0, w, h, (18, 18, 16));
        var empty = court.ToArray();
        Fill(court, 1184, 177, 140, 86, (205, 206, 200));
        Fill(court, 1190, 183, 128, 74, (40, 38, 32));
        Fill(court, 1234, 252, 40, 8, (238, 66, 78));
        // No ball is drawn. Its color cannot matter.
        DefensiveCue Play(byte[] pixels, bool ball, bool ring, bool repeat = false)
        {
            var tracker = new NbaRimFlight();
            var best = DefensiveCue.None;
            for (int i = 0; i < 12; i++)
            {
                double x = 4.2 - (i - 4) * .75, y = -3.6 + (i - 4) * (i - 4) * .125;
                var read = See(10 + i / 12.0, ball && i is >= 4 and <= 9 ? ((rimX + x * rim) / w, (rimY + y * rim) / h) : null,
                    rim: ring ? (rimX / (double)w, rimY / (double)h, 40d / w) : null);
                for (int pose = 0; pose < (repeat ? 2 : 1); pose++)
                {
                    var cue = tracker.Observe(10 + i / 12.0 + pose * .01, pixels, w, h, w * 4, false, read.Detections);
                    if (cue > best) best = cue;
                }
            }
            return best;
        }
        Check(Play(court, true, false) == DefensiveCue.AtRim, "A model without a rim class lost the existing hoop finder.");
        Check(Play(court, true, true, repeat: true) == DefensiveCue.AtRim, "Repeated boxes broke the flight.");
        Check(Play(empty, true, true) == DefensiveCue.AtRim, "A detected rim did not replace a hidden hoop.");
        Check(Play(empty, true, false) == DefensiveCue.None, "Timed a rebound without any rim.");
        Check(Play(court, false, true) == DefensiveCue.None, "A shot appeared without a ball.");
    }

    // The same pictures and times, once per mode. Shadow compare must give the exact decisions of Heuristics only.
    private static void ShadowChangesNothing(IVisionMovementPlugin lockdown)
    {
        const int w = 1280, h = 720;
        long f = Stopwatch.Frequency;
        var random = new Random(27);
        var frames = Enumerable.Range(0, 60).Select(i =>
        {
            var pixels = new byte[w * h * 4];
            void Paint(int x, int y, int width, int height, byte r, byte g, byte b)
            {
                for (int row = y; row < y + height; row++)
                for (int col = x; col < x + width; col++)
                    (pixels[(row * w + col) * 4], pixels[(row * w + col) * 4 + 1], pixels[(row * w + col) * 4 + 2]) = (b, g, r);
            }
            int player = 560 + i * 2;
            Paint(player, 470, 94, 5, 190, 160, 30);
            Paint(player + 94, 470, 22, 5, 75, 160, 180);
            Paint(626, 150, 28, 6, 200, 0, 0);
            Paint(626, 156, 28, 19, 200, 200, 200);
            Paint(player + 60, 400, 12, 12, 200, 102, 32);
            double x = (player + 47) / (double)w;
            VisionPersonPose[] people = [Player(x, .64, .25, right: ((player + 66) / (double)w, 406d / h)), Player(x + .09, .62, .24)];
            return (Pixels: pixels, People: people, Ball: ((double, double)?)(random.NextDouble() < .8 ? (x + random.NextDouble() * .15 - .03, .5 + random.NextDouble() * .1) : null));
        }).ToArray();

        (string[] Decisions, JsonElement Status) Play(Func<int, VisionObjectRead> objects, bool ours)
        {
            var session = new NbaLiveAutopilotSession(new(), _ => { }, lockdown);
            var decisions = new string[frames.Length];
            for (int i = 0; i < frames.Length; i++)
            {
                long tick = f + i * f / 20;
                if (i % 5 == 0)
                    session.ObserveHud(new(tick, new Dictionary<string, VisionTextRegion[]>
                    {
                        ["stats"] = [new("PTS", .99, new(.1, .5, .1, .1))],
                        ["clocks"] = [new((20 - i / 20).ToString(), .99, new(ours ? .07 : .83, .78, .04, .04))],
                    }));
                decisions[i] = session.Analyze(new(new(0, 0, tick, frames[i].People, 0, "test"), new(0, 0, 1, 1), w, h)
                    { Objects = objects(i) }, frames[i].Pixels, w * 4).ToString();
            }
            return (decisions, session.ExportStatus());
        }
        foreach (bool ours in new[] { true, false })
        {
            string side = ours ? "attack" : "defense";
            var heuristics = Play(_ => default, ours);
            var compare = Play(i => See(1 + i / 20.0, frames[i].Ball, VisionObjectMode.Compare), ours);
            Check(heuristics.Decisions.Distinct().Count() > 1, $"The {side} scene never produced a decision.");
            Check(heuristics.Decisions.SequenceEqual(compare.Decisions), $"Shadow compare changed the {side}.");
            string Rest(JsonElement status) => string.Join(',', status.EnumerateObject().Where(p => p.Name != "ballDetector").Select(p => p.ToString()));
            Check(Rest(heuristics.Status) == Rest(compare.Status), $"Shadow compare changed the state of the {side}.");
            Check(heuristics.Status.GetProperty("ballDetector").ValueKind == JsonValueKind.Null, "Counted comparisons without a detector.");
            var counts = compare.Status.GetProperty("ballDetector").GetProperty(ours ? "possession" : "defense");
            Check(counts.GetProperty("compared").GetInt64() > 0, $"Shadow compare did not count the {side}.");
            // Auto without a current result has to be the same as no detector.
            Check(heuristics.Decisions.SequenceEqual(Play(_ => new(VisionObjectState.Late, VisionObjectMode.Auto), ours).Decisions), $"A late detector changed the {side}.");
        }
    }
}
