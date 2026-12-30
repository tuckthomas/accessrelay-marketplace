using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class DefenseChecks
{
    private const double Aspect = 16 / 9.0;
    private static readonly NbaHoop Hoop = new(.48, .2, .017);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    internal static void Run()
    {
        Floor();
        FindsHoop();
        ShadedBasket();
        IndoorBasket();
        YellowFloor();
        FindsBar();
        SubjectLock();
        BaselineRecovery();
        ArrowCoverage();
        SitPaint();
        Live();
        DetectedHandler();
        Choices();
        var sag = new CoordinatedDefense(false);
        Check(sag.Move(2.2, new(8, 20), null).X < 0, "Paint coverage.");
        Check(sag.Move(2.4, null, null).X < 0, "Brief defensive occlusion.");
        Check(!sag.Move(2.7, null, null).Tracked, "Expired defensive position.");
        sag.Reset();
        Check(!sag.Move(2.3, null, null).Tracked, "Position crossed possessions.");
        Check(new CoordinatedDefense(true).Move(1, new(0, 10), new(12, 16)).X > 0, "Ball handler coverage.");
        double drive = Guard(Drive, 1.8), cross = Guard(Crossover, 2.4);
        Check(drive > .95, $"A straight drive got past the plan ({drive:P0}).");
        // A hard change of direction still wins some ground. This only guards against getting worse.
        Check(cross > .5, $"A crossover got past the plan ({cross:P0}).");
        Overlap();
        ClosestOpponent();
        Teammates();
        KeepsLock();
        Console.WriteLine($"SUCCESS defense plan, court positions, stamina bar, closest opponent, uniforms, kept matchup and overlapping players. In front: drive {drive:P0}, crossover {cross:P0}.");
    }

    // Reaches 11 ft/s in about half a second, as a player does from a standstill.
    private static double Run(double t) => t - .25 * (1 - Math.Exp(-t / .25));
    private static CourtPoint Drive(double t) => new(6 - 1.5 * Run(t), 26 - 11 * Run(t));

    // Right for .7 s, then hard left toward the basket.
    private static CourtPoint Crossover(double t) => t < .7 ? new(9 * Run(t), 25 - 2 * Run(t)) : new(9 * Run(.7) - 11 * Run(t - .7), 25 - 2 * Run(.7) - 8 * Run(t - .7));

    private static double Guard(Func<double, CourtPoint> path, double seconds)
    {
        var start = path(0);
        var ghost = new DefenseGhost(start - start.Unit() * 4);
        CourtPoint last = start, velocity = default, slow = default;
        int front = 0, all = 0;
        for (double t = 0; t < seconds; t += .08)
        {
            ghost.Advance(t);
            var at = path(t);
            if (t > 0) velocity += ((at - last) * (1 / .08) - velocity) * .5;
            slow += (velocity - slow) * .23;
            last = at;
            ghost.Send(t, NbaDefensePlan.Decide(ghost.Body, new(at, velocity, Math.Clamp(1.25 - (velocity - slow).Length / 9, 0, 1)), []));
            all++;
            if (NbaDefensePlan.InFront(ghost.At, at)) front++;
        }
        return front / (double)all;
    }

    private static void Choices()
    {
        NbaBody me = new(new(0, 20), default);
        var steady = NbaDefensePlan.Decide(me, new(new(0, 24), new(10, 0)), []);
        Check(steady.StickX > .5 && steady.Expected.Across > 1.5, "The plan did not lead a steady run.");
        var fake = NbaDefensePlan.Decide(me, new(new(0, 24), new(10, 0), .1), []);
        Check(fake.Expected.Across < .5 && fake.Target.Out < steady.Target.Out - 1 && fake.StickY > 0, "The plan lunged at a possible fake.");
        var set = NbaDefensePlan.Decide(new(new(0, 19), default), new(new(0, 24), default), []);
        Check(set is { StickX: 0, StickY: 0, Reason: "set" }, "The plan moved while already in front.");
        var beaten = NbaDefensePlan.Decide(new(new(0, 24), default), new(new(0, 14), new(0, -8)), []);
        Check(beaten.StickY > .8, "A beaten defender did not run back toward the basket.");
        var screened = NbaDefensePlan.Decide(new(new(-6, 20), default), new(new(8, 22), default), [new(-3, 20)]);
        Check(screened.Reason == "aroundScreen" && Math.Abs(screened.Target.Out - 20) > 1, "The plan ran into a screen.");
        foreach (var wish in new[] { steady, fake, beaten, screened })
            Check(wish.StickX * wish.StickX + wish.StickY * wish.StickY <= 1.0001, "A stick value left the stick's range.");
        Check(NbaDefensePlan.InFront(new(0, 18), new(0, 22)) && !NbaDefensePlan.InFront(new(0, 26), new(0, 22)) && !NbaDefensePlan.InFront(new(6, 15), new(0, 22)),
            "Being in front was judged wrongly.");
    }

    // Lane corners measured in a saved frame: 16 ft wide and 19 ft long, on a 1600 by 892 picture.
    private static void Floor()
    {
        var court = NbaCourtView.From(new(776 / 1600.0, 180 / 892.0, .017), 25.5, 1600 / 892.0)!.Value;
        CourtPoint At(double x, double y) => court.OnFloor(x / 1600, y / 892);
        var (a, b, c, d) = (At(655, 318), At(900, 318), At(617, 427), At(928, 427));
        Check(Math.Abs((b - a).Length - 16) < 1.6 && Math.Abs((d - c).Length - 16) < 1.6 && Math.Abs(c.Out - a.Out - 19) < 2, "The painted lane has the wrong size.");
        Check(Math.Abs(a.Across + b.Across) < 2 && Math.Abs(a.Out + 5.25) < 3, "The basket is in the wrong place.");
        foreach (var p in new CourtPoint[] { new(0, 0), new(-20, 10), new(12, 40) })
        {
            var s = court.OnScreen(p);
            Check((court.OnFloor(s.X, s.Y) - p).Length < .01, "Floor and picture positions do not match.");
        }
    }

    private const int W = 2560, H = 1440;
    private static byte[] Blank()
    {
        var pixels = new byte[W * H * 4];
        for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2]) = (90, 120, 130);
        return pixels;
    }
    private static void Fill(byte[] p, int x, int y, int w, int h, (int R, int G, int B) c)
    {
        for (int row = y; row < y + h; row++) for (int column = x; column < x + w; column++)
        { int i = (row * W + column) * 4; (p[i], p[i + 1], p[i + 2]) = ((byte)c.B, (byte)c.G, (byte)c.R); }
    }

    private static void FindsHoop()
    {
        var pixels = Blank();
        Check(NbaCourtView.FindHoop(pixels, W, H, W * 4) is null, "An empty picture had a hoop.");
        Fill(pixels, 1500, 420, 60, 30, (200, 40, 40));
        Fill(pixels, 1200, 280, 44, 10, (210, 60, 50));
        Fill(pixels, 1204, 290, 36, 36, (210, 210, 210));
        Check(NbaCourtView.FindHoop(pixels, W, H, W * 4) is { } hoop && Math.Abs(hoop.X * W - 1222) < 6 && Math.Abs(hoop.Y * H - 285) < 6, "The rim was missed or a red shirt replaced it.");
    }

    // Open Court Athletics: a white-framed board, and red paint with a pale
    // shoe on it behind the baseline that passes for a ring with a net.
    private static void IndoorBasket()
    {
        var pixels = new byte[W * H * 4];
        for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2]) = (16, 18, 18);
        Fill(pixels, 0, 330, W, 60, (104, 12, 24));
        Fill(pixels, 1330, 340, 62, 12, (225, 40, 50));
        Fill(pixels, 1330, 352, 62, 38, (214, 212, 216));
        Check(StreetBasket.Find(pixels, W, H, W * 4, null) is { Y: > .22 }, "Fixture no longer shows the false basket.");
        Fill(pixels, 1184, 177, 140, 86, (205, 206, 200));
        Fill(pixels, 1190, 183, 128, 74, (40, 38, 32));
        Fill(pixels, 1234, 252, 40, 8, (238, 66, 78));
        var tracking = new DefensiveTracking();
        for (int i = 0; i < 5; i++)
        {
            var seen = tracking.Observe(1 + i * .08, pixels, W, H, W * 4).Hoop;
            Check(seen is { } s && Math.Abs(s.X * W - 1254) < 6 && Math.Abs(s.Y * H - 256) < 8, $"Took red paint for the basket: {seen}.");
        }
    }

    // Open Court Athletics paints its floor in the gold of the stamina bar, which leaves only faint edges.
    private static void YellowFloor()
    {
        var pixels = new byte[W * H * 4];
        Fill(pixels, 0, 0, W, H, (205, 207, 109));
        Star(pixels, 971, 706);
        Check(new DefensiveTracking().Observe(1, pixels, W, H, W * 4).Marker == null, "A name without a bar became the player.");
        // A painted line has one dark edge and no blue end.
        Fill(pixels, 940, 667, 180, 8, (190, 60, 60));
        Check(new DefensiveTracking().Observe(1, pixels, W, H, W * 4).Marker == null, "A painted line became the player.");
        Fill(pixels, 940, 660, 180, 24, (205, 207, 109));
        Fill(pixels, 954, 664, 146, 12, (170, 172, 92));
        Fill(pixels, 954, 667, 146, 6, (188, 191, 104));
        Fill(pixels, 1078, 667, 22, 6, (100, 176, 192));
        var tracking = new DefensiveTracking();
        Check(tracking.Observe(1, pixels, W, H, W * 4).Marker is { } bar && Math.Abs(bar.X * W - 1027) < 12 && Math.Abs(bar.Y * H - 669) < 6,
            "Lost the player on a yellow floor.");
    }

    private static void Star(byte[] pixels, int x, int y)
    {
        const double outer = 10, inner = 4.2;
        for (int dy = -13; dy <= 13; dy++)
        for (int dx = -13; dx <= 13; dx++)
        {
            double r = Math.Sqrt(dx * dx + dy * dy), turn = Math.Atan2(dx, -dy) / Math.PI * 180 + 360;
            if (r > 13) continue;
            double a = Math.Abs((turn + 36) % 72 - 36) / 180 * Math.PI, tip = Math.PI / 5;
            bool white = r <= outer * inner * Math.Sin(tip) / (outer * Math.Sin(a) + inner * Math.Sin(tip - a));
            Fill(pixels, x + dx, y + dy, 1, 1, white ? (235, 235, 235) : (6, 6, 6));
        }
    }

    private static void FindsBar()
    {
        var pixels = Blank();
        Fill(pixels, 800, 920, 150, 30, (180, 160, 170));
        Fill(pixels, 800, 920, 120, 6, (220, 190, 40));
        Fill(pixels, 920, 920, 30, 6, (60, 170, 180));
        Check(NbaStaminaBar.Find(pixels, W, H, W * 4, null) == null, "Court art replaced the stamina bar.");
        Fill(pixels, 1000, 800, 120, 6, (220, 190, 40)); Fill(pixels, 1120, 800, 30, 6, (60, 170, 180));
        // A gold shirt is not a bar.
        Fill(pixels, 400, 700, 90, 120, (220, 190, 40));
        Check(NbaStaminaBar.Find(pixels, W, H, W * 4, null) is { } bar && Math.Abs(bar.X * W - 1075) < 20 && Math.Abs(bar.Y * H - 802) < 6, "The stamina bar was missed.");
    }

    private static void ShadedBasket()
    {
        var pixels = new byte[W * H * 4];
        Fill(pixels, 1318, 236, 13, 4, (205, 125, 133));
        var tracking = new DefensiveTracking();
        Check(tracking.Observe(1, pixels, W, H, W * 4).Hoop == null, "Isolated red fleck became a basket.");
        Fill(pixels, 1302, 206, 45, 4, (88, 88, 93));
        Fill(pixels, 1302, 206, 5, 32, (88, 88, 93));
        Fill(pixels, 1342, 206, 5, 32, (88, 88, 93));
        Fill(pixels, 1060, 1096, 174, 8, (210, 175, 32));
        Fill(pixels, 1234, 1096, 24, 8, (45, 152, 180));
        var defense = new CoordinatedDefense(false);
        var scene = new VisionSceneInput(new(0, 0, Stopwatch.Frequency, [], 0, "test"), new(0, 0, 1, 1), W, H);
        var move = defense.Analyze(scene, pixels, W * 4);
        Check(move is { Tracked: true, Sprint: true, Y: > .8 } && defense.WorldPosition is { Y: > 42 },
            "Shaded net stopped the transition.");
        Array.Clear(pixels);
        var cut = new VisionSceneInput(scene.Sample with { CaptureTicks = 2 * Stopwatch.Frequency }, scene.Region, W, H);
        Check(!defense.Analyze(cut, pixels, W * 4).Tracked, "A stale basket survived a cut.");
    }

    // The tracker checks draw simple people on a floor seen by a 25 ft high camera.
    private static readonly NbaCourtView Court = NbaCourtView.From(Hoop, 25, Aspect)!.Value;
    private static readonly (int R, int G, int B) Red = (190, 30, 40), Teal = (30, 150, 150), White = (235, 235, 235);
    private sealed record Player(CourtPoint At, (int R, int G, int B) Shirt);

    private static VisionPersonPose Pose(CourtPoint at)
    {
        var foot = Court.OnScreen(at);
        double h = NbaCourtView.HeightFrom(foot.Y, 1) / 25, w = h / Aspect, top = foot.Y - h;
        var k = new VisionKeypoint[17];
        for (int i = 0; i < 5; i++) k[i] = new(foot.X, top + .06 * h, .9);
        for (int side = 0; side < 2; side++)
        {
            double d = side * 2 - 1;
            k[5 + side] = new(foot.X + d * .12 * w, top + .2 * h, .95);
            k[7 + side] = k[9 + side] = new(foot.X + d * .15 * w, top + .4 * h, .9);
            k[11 + side] = new(foot.X + d * .09 * w, top + .52 * h, .95);
            k[13 + side] = new(foot.X + d * .08 * w, top + .75 * h, .9);
            k[15 + side] = new(foot.X + d * .08 * w, foot.Y, .9);
        }
        return new(new(foot.X - .18 * w, top, .36 * w, h), .9, k);
    }

    private const int SmallW = 832, SmallH = 468;
    private static NbaDefenseView Scan(NbaLockdownDefender defender, double seconds, Player[] seen, CourtPoint? bar, bool hoop = true)
    {
        var pixels = new byte[SmallW * SmallH * 4];
        foreach (var player in seen)
        {
            var k = Pose(player.At).Keypoints;
            for (int y = (int)(k[5].Y * SmallH); y <= k[11].Y * SmallH; y++) for (int x = (int)(k[5].X * SmallW); x <= k[6].X * SmallW; x++)
            {
                if (x < 0 || y < 0 || x >= SmallW || y >= SmallH) continue;
                int i = (y * SmallW + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)player.Shirt.B, (byte)player.Shirt.G, (byte)player.Shirt.R);
            }
        }
        VisionPoint? mark = null;
        if (bar is { } b) { var p = Pose(b).Bounds; mark = new(p.Left + p.Width / 2, p.Top + p.Height * 1.21); }
        var sample = new VisionPoseSample(0, 0, (long)((5 + seconds) * Stopwatch.Frequency), seen.Select(p => Pose(p.At)).ToArray(), 0, "synthetic");
        return defender.Analyze(new(sample, new(0, 0, 1, 1), 2560, 1440) { Pixels = pixels, Width = SmallW, Height = SmallH, Stride = SmallW * 4 },
            hoop ? Hoop : null, mark);
    }

    // The matchup drives past. For four scans only one body is found.
    private static void Overlap()
    {
        var defender = new NbaLockdownDefender();
        defender.Toggle();
        for (int i = 0; i < 24; i++)
        {
            CourtPoint me = new(0, 20), them = new(-7 + .6 * i, 23 - .1 * i);
            Player[] seen = i is >= 10 and < 14 ? [new(them, Teal)] : [new(them, Teal), new(me, Red), new(new(14, 8), White)];
            var view = Scan(defender, i * .08, seen, i is >= 9 and < 15 ? null : me);
            if (i < 4) continue;
            Check(view.Me is { } own && (own.At - me).Length < 2.5, $"The user's player moved to someone else on scan {i}.");
            Check(view.Matchup is { } other && (other.At - them).Length < 2.5, $"The matchup was swapped on scan {i}.");
        }
    }

    private static void SitPaint()
    {
        var settings = DefenseOptions.Read(System.Text.Json.JsonSerializer.SerializeToElement(new { sitPaint = true }));
        var paint = new CoordinatedDefense(true, settings);
        Check(paint.Move(0, new(20, 32), null, new(23, 32)) is { X: < 0, Y: > .7, Sprint: true },
            "Sat on the perimeter instead of returning to the paint.");
        Check(paint.Move(2, new(0, 3), new(-18, 10), new(20, 9)) is { X: 0, Y: 0, Target: null },
            "A perimeter assignment pulled the defender out of the paint.");
        Check(paint.Move(3, new(0, 3), new(-6, 5), new(20, 9)) is { X: < 0, Sprint: false },
            "Ignored the driver in favor of the outside assignment.");
        Check(paint.Move(4, new(0, 3), null, new(6, 4)).X > 0, "Did not meet a cut.");
        Check(!paint.Move(4.1, null, null).Tracked, "Paint coverage repeated stale movement.");
        for (int i = -25; i <= 25; i++)
        for (int j = -5; j < 45; j++)
            Check(CoordinatedDefense.PaintTarget(new(i, j)) is { Length: <= 4.51, Out: >= 0 },
                "Paint target left the restricted area.");
    }

    private static void ArrowCoverage()
    {
        var tracking = new CoordinatedDefense(false);
        var defender = new CourtPoint(0, 12);
        for (int i = 0; i <= 20; i++)
            tracking.Move(i / 60.0, defender, null, new(i * .2, 18));
        Check(tracking.PredictedOpponent is { Across: > 6 and < 7 }, "Lost the lead at 60 Hz.");
        tracking.Move(.4, defender, null, new(3, 18));
        Check(tracking.PredictedOpponent is { Across: <= 3 }, "Projected through a direction change.");
        tracking.Move(.5, defender, null, new(2, 18), coasting: true);
        Check(tracking.PredictedOpponent == new CourtPoint(2, 18), "Applied a second lead to a hidden opponent.");
        tracking.Move(.6, defender, null, new(-20, 12));
        Check(tracking.PredictedOpponent == new CourtPoint(-20, 12), "A switch inherited the old velocity.");
        for (int i = 0; i < 10; i++)
            tracking.Move(1 + i * .05, defender, null, new(21 + i * .4, 12));
        Check(tracking.PredictedOpponent is { Across: 25 }, "Led the matchup into the stands.");

        var closing = new CoordinatedDefense(false);
        Check(closing.Move(0, new(0, 50), null, new(0, 65)) is { Y: 1, Sprint: true },
            "Chased the assignment away from the basket in transition.");
        closing.Move(1, new(-6, 16), null, new(0, 18));
        var moving = closing.Move(1.1, new(-4.2, 16), null, new(0, 18));
        var still = new CoordinatedDefense(false).Move(1.1, new(-4.2, 16), null, new(0, 18));
        Check(moving.X >= 0 && moving.X < still.X / 2 && !moving.Sprint,
            "Did not brake while closing across the passing lane.");
        var defense = new CoordinatedDefense(true);
        foreach (var opponent in new CourtPoint[] { new(18, 8), new(-17, 3), new(0, 30), new(1, 1), new(-12, -2) })
        foreach (var player in new CourtPoint[] { new(0, 10), new(16, 20), new(-4, 1), new(0, 0) })
        {
            var target = CoordinatedDefense.GuardPoint(player, opponent);
            Check(target.Length < opponent.Length && target.Dot(opponent) > 0 &&
                Math.Abs(target.Length + (opponent - target).Length - opponent.Length) < .001,
                "Guard point left the line from the opponent to the hoop.");
        }
        Check(defense.Move(1, new(0, 10), new(-17, 15), new(17, 15)).X > 0,
            "Followed the ball away from the assigned player.");
        Check(defense.Move(1.1, new(0, 14.5), null, new(0, 16)) is { X: 0, Y: 0 },
            "Backed away from an already covered opponent.");
        Check(defense.Move(1.2, new(0, 18), null, new(0, 16)).Y > 0, "Failed to recover basket-side.");
        Check(defense.Move(1.3, new(0, 4), null) is { X: 0, Y: 0 },
            "Losing the arrow under the rim pulled the defender away.");
        Check(defense.Move(1.4, new(0, 14.5), new(0, 16)) is { X: 0, Y: 0 },
            "Handler fallback backed off a covered opponent.");

        var retention = new CoordinatedDefense(true);
        retention.Move(5, new(0, 13), null, new(14, 18));
        Check(retention.Move(5.1, new(0, 13), new(-16, 15)).X > 0, "Chased the dribbler through a brief occlusion.");
        Check(retention.Move(6.5, new(0, 13), new(-16, 15)).X < 0, "Explicit fallback never resumed.");
        var arrows = new MatchupArrows();
        var frame = Blank();
        var court = ProjectedCourt.From(Hoop, Aspect)!.Value;
        var foot = new VisionPoint(.5, .46);
        VisionPersonPose Player(double x) => new(new(x - .025, .30, .05, .16), .9, []);
        var rival = Player(.63);
        var nearer = Player(.42);
        CourtPoint? Read(double now)
        {
            VisionSceneInput scene = new(new(0, 0, (long)(now * Stopwatch.Frequency), [nearer, rival], 0, "test"),
                new(0, 0, 1, 1), W, H);
            return arrows.Observe(now, scene, frame, W * 4, court, foot, null);
        }
        void Arrow(double x, int side)
        {
            for (int i = 0; i < 48; i++)
            foreach (var dy in new[] { i / 3, -i / 3 })
                Fill(frame, (int)(x * W) + side * (116 - i), (int)(foot.Y * H) + dy, 3, 4, (50, 40, 100));
        }
        Check(Read(.8) == null, "Invented a matchup without an arrow.");
        Arrow(.5, 1);
        Arrow(.63, -1);
        var match = Read(1);
        Check(match is { } found && (found - court.OnFloor(.63, .46)).Length < .01,
            $"Failed to pick the paired blue arrows over the nearer body. Actual {match}, expected {court.OnFloor(.63, .46)}.");
        var noPoseScene = new VisionSceneInput(new(0, 0, Stopwatch.Frequency, [], 0, "test"),
            new(0, 0, 1, 1), W, H);
        var inferred = new MatchupArrows().Observe(1, noPoseScene, frame, W * 4, court, foot, null);
        Check(inferred is { Across: > 0 }, "Missing pose hid a clear pair of floor arrows.");
        Array.Clear(frame);
        Check(Read(1.1) == match, "Dropping the arrows lost a visible assignment.");
        Check(Read(2) == null, "Kept a stale assignment.");
        Arrow(.63, -1);
        Check(Read(3) == null && Read(3.1) == match, "Single pointer must persist across frames.");
        arrows.Reset();
        Array.Clear(frame);
        Fill(frame, (int)(.63 * W) - 116, (int)(.46 * H) - 14, 48, 28, (50, 40, 100));
        Check(Read(4) == null && Read(4.1) == null, "A blue rectangle became a matchup.");

        Array.Clear(frame);
        Arrow(.5, 1);
        Arrow(.63, -1);
        Check(Read(5) == match, "Failed to acquire a new possession.");
        Array.Clear(frame);
        for (int i = 1; i <= 30; i++)
        {
            double x = .63 + .002 * i;
            rival = Player(x);
            Check(Read(5 + i * .1) is { } current && (current - court.OnFloor(x, foot.Y)).Length < .01,
                "Arrow timeout dropped a continuously visible moving opponent.");
        }

        arrows.Reset();
        void Shirt(double x, (int R, int G, int B) color)
        {
            Fill(frame, (int)(W * x) - 20, (int)(H * foot.Y) - 158, 40, 90, color);
        }
        CourtPoint? Image(double time) => arrows.Observe(time,
            new VisionSceneInput(new(0, 0, (long)(time * Stopwatch.Frequency), [], 0, "test"),
                new(0, 0, 1, 1), W, H), frame, W * 4, court, null, null);
        rival = Player(.63);
        Shirt(.63, (200, 45, 30));
        Arrow(.5, 1);
        Arrow(.63, -1);
        Check(Read(9) == match, "Missing initial uniform lock.");
        for (int i = 1; i <= 25; i++)
        {
            Array.Clear(frame);
            double x = .63 + .004 * i;
            Shirt(x, (200, 45, 30));
            Shirt(x - .023, (30, 165, 60));
            Check(Image(9 + .1 * i) is { } at && Math.Abs(court.OnScreen(at).X - x) < .01,
                $"Failed to follow the moving shirt without poses or markers at frame {i}.");
        }
        Array.Clear(frame);
        Check(Image(12) == null, "Steered on a stale prediction with no opponent visible.");
        Shirt(.734, (200, 45, 30));
        Check(Image(12.1) is { } visible && Math.Abs(court.OnScreen(visible).X - .734) < .01,
            "Failed to reacquire after a brief obstruction.");
        Array.Clear(frame);
        Arrow(.5, -1);
        Arrow(.35, 1);
        nearer = Player(.35);
        Check(Read(12.2) is not { Across: < 0 }, "One stray arrow pair stole a tracked assignment.");
        Check(Read(12.3) is { Across: < 0 }, "A confirmed switch kept the old matchup.");
        arrows.Reset();
        Array.Clear(frame);
        Shirt(.734, (200, 45, 30));
        Check(Image(12.3) == null, "Carried an opponent's appearance into another possession.");
    }

    private static void BaselineRecovery()
    {
        var defense = new CoordinatedDefense(false);
        var pixels = Blank();
        Fill(pixels, 1266, 196, 28, 6, (210, 60, 50));
        Fill(pixels, 1268, 202, 24, 20, (210, 210, 210));
        VisionSceneInput Scene(double s) => new(new(0, 0, (long)(s * Stopwatch.Frequency), [], 0, "test"),
            new(0, 0, 1, 1), W, H);
        defense.ObserveSubject(Scene(1), new(.51, .86), true);
        defense.Reset();
        var move = defense.Analyze(Scene(2), pixels, W * 4);
        Check(move is { Sprint: true, Y: 1, X: 0 } && defense.WorldPosition is null,
            "Expected a bounded defensive recovery without fabricating a position.");
        Check(!defense.Analyze(Scene(3), pixels, W * 4).Sprint, "Return sprint exceeded its limit.");
        defense.Reset();
        Check(!defense.Analyze(Scene(3.1), pixels, W * 4).Sprint, "Reused the previous inbound.");
        defense.ObserveSubject(Scene(4), new(.51, .86), true);
        defense.Reset();
        Array.Clear(pixels);
        Check(!defense.Analyze(Scene(5), pixels, W * 4).Sprint, "Sprinted without the far basket.");
    }

    private static void SubjectLock()
    {
        var lockOn = new ControlledPlayer();
        var mine = Pose(new(0, 15));
        var other = Pose(new(9, 15));
        var pixels = Blank();
        var marker = new VisionPoint(mine.Bounds.Left + mine.Bounds.Width / 2, mine.Bounds.Top + mine.Bounds.Height + .025);
        VisionPersonPose? Observe(double seconds, VisionPoint? bar, params VisionPersonPose[] people) =>
            lockOn.Observe(new(new(0, 0, (long)(seconds * Stopwatch.Frequency), people, 0, "test"), new(0, 0, 1, 1), W, H)
                { Pixels = pixels, Width = W, Height = H, Stride = W * 4 }, bar);
        Observe(0, marker, mine);
        Observe(.1, marker, mine);
        Check(Observe(.2, null, mine) is null, "Trusted a weak identity.");
        Observe(.3, marker, mine);
        lockOn.ResetMotion();
        Check(lockOn.Observe(new(new(0, 0, (long)(.45 * Stopwatch.Frequency), [mine], 0, "test"),
            new(0, 0, 1, 1), W, H) { Pixels = pixels, Width = W, Height = H, Stride = W * 4 },
            null, marker.X - .22) is null, "Jumped to a distant player during baseline recovery.");
        Check(Observe(.5, null, mine, other) is null, "Selected a lookalike after a camera cut.");
        Check(Observe(.6, null, mine) == mine, "Failed to retain a confirmed player.");
        Fill(pixels, 0, 0, W, H, (230, 25, 10));
        Check(Observe(5, marker, mine) is null, "One conflicting observation replaced the lock.");
        Fill(pixels, 0, 0, W, H, (130, 120, 90));
        Check(Observe(6, null, mine) == mine, "Lost confirmed identity after a camera cut.");
        Check(Observe(20, null, mine) is null, "Used an expired appearance.");
    }

    private static void Live()
    {
        var tracker = new LiveDefense(new());
        var pixels = Blank();
        Fill(pixels, 1200, 280, 44, 10, (210, 60, 50));
        Fill(pixels, 1204, 290, 36, 36, (210, 210, 210));
        var me = Pose(new(0, 15));
        int x = (int)((me.Bounds.Left + me.Bounds.Width / 2) * W);
        int y = (int)((me.Bounds.Top + me.Bounds.Height * 1.21) * H);
        Fill(pixels, x-75, y, 120, 6, (220, 190, 40));
        Fill(pixels, x+45, y, 30, 6, (60, 170, 180));
        VisionMovementDecision Step(int i, bool visible)
        {
            var sample = new VisionPoseSample(0, 0, (long)((5 + i * .08) * Stopwatch.Frequency),
                visible ? [me, Pose(new(4, 18)), Pose(new(14, 20))] : [], 0, "test");
            return tracker.Analyze(new(sample, new(0, 0, 1, 1), W, H)
                { Pixels = pixels, Width = W, Height = H, Stride = W * 4 }, pixels, W * 4);
        }
        VisionMovementDecision move = default;
        for (int i = 0; i < 6; i++) move = Step(i, true);
        Check(move.Tracked && move.X > 0 && Math.Abs(move.X) <= .85, $"Live defense did not follow its matchup: {move}");
        Fill(pixels, x+45, y, 30, 6, (0, 0, 0));
        Check(Step(6, true) is { Tracked: false, X: 0, Y: 0, ReleaseRequired: false },
            "Brief cap occlusion should pause movement while the matchup is still visible.");
        Fill(pixels, x+45, y, 30, 6, (60, 170, 180));
        Check(Step(7, true).Tracked, "Did not recover the visible matchup.");
        Check(!Step(8, false).Tracked && !Step(9, true).Tracked, "Lost players moved the stick again without a new hold.");
        Console.WriteLine("SUCCESS live HUD, pose consumption, stick direction and lock loss.");
    }

    // An orange patch lies beside the wrist of the left player. The detector sees the ball at the right player.
    private static void DetectedHandler()
    {
        var pixels = Blank();
        Fill(pixels, 1200, 280, 44, 10, (210, 60, 50));
        Fill(pixels, 1204, 290, 36, 36, (210, 210, 210));
        var me = Pose(new(0, 12));
        VisionPersonPose left = Pose(new(-12, 18)), right = Pose(new(12, 18));
        int x = (int)((me.Bounds.Left + me.Bounds.Width / 2) * W), y = (int)((me.Bounds.Top + me.Bounds.Height * 1.21) * H);
        Fill(pixels, x - 75, y, 120, 6, (220, 190, 40));
        Fill(pixels, x + 45, y, 30, 6, (60, 170, 180));
        var wrist = left.Keypoints[9];
        Fill(pixels, (int)(wrist.X * W) - 9, (int)(wrist.Y * H) - 9, 18, 18, (200, 102, 32));
        VisionPersonPose[] people = [me, left, right];
        var hand = right.Keypoints[10];
        (VisionMovementDecision[] Moves, VisionObjectComparison? Counts) Play(VisionObjectState state, VisionObjectMode mode, bool ball)
        {
            var comparison = new BallComparison();
            var defense = new CoordinatedDefense(true, comparison: comparison);
            var moves = Enumerable.Range(0, 6).Select(i =>
            {
                long tick = (long)((5 + i * .08) * Stopwatch.Frequency);
                var objects = state == VisionObjectState.Current ? new VisionObjectDetections("test@1", tick, 1, i + 1,
                    ball ? [new(0, "ball", .9, new(hand.X - .004, hand.Y - .007, .008, .014))] : []) : null;
                return defense.Analyze(new(new(0, 0, tick, people, 0, "test"), new(0, 0, 1, 1), W, H)
                    { Pixels = pixels, Width = W, Height = H, Stride = W * 4, Objects = new(state, mode, objects) }, pixels, W * 4);
            }).ToArray();
            return (moves, comparison.Result);
        }
        var color = Play(VisionObjectState.Off, VisionObjectMode.Heuristics, false);
        // Every move carries its own list of people, so compare the printed values.
        bool Same(VisionMovementDecision[] moves) => moves.Select(m => m.ToString()).SequenceEqual(color.Moves.Select(m => m.ToString()));
        Check(color.Moves[^1] is { Tracked: true, X: < 0 } && color.Counts is null, $"The color search did not follow its patch: {color.Moves[^1]}");
        Check(Play(VisionObjectState.Current, VisionObjectMode.Auto, true).Moves[^1] is { Tracked: true, X: > 0 }, "Auto did not follow the detected ball handler.");
        Check(Play(VisionObjectState.Current, VisionObjectMode.Auto, false).Moves[^1].Status.Contains("Protecting the paint"),
            "A result without a ball fell back to the orange patch.");
        foreach (var state in new[] { VisionObjectState.Missing, VisionObjectState.Loading, VisionObjectState.Late, VisionObjectState.Failed })
            Check(Same(Play(state, VisionObjectMode.Auto, false).Moves), $"The fallback changed while the detector was {state}.");
        var shadow = Play(VisionObjectState.Current, VisionObjectMode.Compare, true);
        Check(Same(shadow.Moves), "Shadow compare moved the defender.");
        // The first look only proposes a handler. The five others name the other player.
        Check(shadow.Counts is { Compared: 6, Agreed: 0, FallbackOnly: 1, DetectorOnly: 0 }, $"Wrong shadow counts: {shadow.Counts}");
        Console.WriteLine("SUCCESS detected ball handler, fallback states and shadow comparison.");
    }

    private static bool Guards(NbaDefenseView view, CourtPoint who) => view is { State: "guarding", Matchup: { } m } && (m.At - who).Length < 1.5;

    private static void ClosestOpponent()
    {
        var defender = new NbaLockdownDefender();
        CourtPoint first = new(4, 18), second = new(14, 20);
        Player[] Players(CourtPoint me) => [new(me, Red), new(first, White), new(second, Teal)];
        NbaDefenseView view = null!;
        CourtPoint me = new(0, 15);
        for (int i = 0; i < 6; i++) view = Scan(defender, i * .08, Players(me), me);
        Check(view is { State: "off", Wish: null, Matchup: null }, "It chose a matchup before it was switched on.");
        defender.Toggle();
        for (int i = 6; i < 9; i++) view = Scan(defender, i * .08, Players(me), me);
        Check(Guards(view, first), "Switching on did not choose the closest opponent.");
        Check(defender.Region((long)(5.7 * Stopwatch.Frequency)) is { Width: < .8 }, "The next scan did not focus on the two players.");
        // Running next to someone else must not change the matchup.
        for (int i = 9; i < 40; i++)
        {
            me = new(Math.Min(12, (i - 9) * .6), 15);
            view = Scan(defender, i * .08, Players(me), me);
            Check(Guards(view, first), "The matchup changed without a button press.");
        }
        defender.Toggle();
        view = Scan(defender, 3.2, Players(me), me);
        Check(view is { State: "off", Wish: null }, "It kept guarding after it was switched off.");
        defender.Toggle();
        for (int i = 41; i < 44; i++) view = Scan(defender, i * .08, Players(me), me);
        Check(Guards(view, second), "Switching on again did not choose the new closest opponent.");

        // Nobody within reach, and a spectator outside the lines: it must not lock on to someone later.
        defender.Reset();
        defender.Toggle();
        for (int i = 0; i < 30; i++) view = Scan(defender, 10 + i * .08, i < 20 ? [new(me, Red), new(new(30, 15), White)] : Players(me), me);
        Check(view is { State: "nobodyClose", Wish: null }, "It chose someone long after the button press.");
    }

    // The closest person wears the user's uniform.
    private static void Teammates()
    {
        CourtPoint me = new(0, 18), near = new(3, 18), rival = new(-7, 21);
        foreach (bool uniforms in new[] { true, false })
        {
            var defender = new NbaLockdownDefender();
            Player[] seen = [new(me, Red), new(near, Red), new(new(14, 10), Red), new(rival, White), new(new(16, 25), uniforms ? White : Teal), new(new(-16, 8), uniforms ? White : (40, 60, 160))];
            NbaDefenseView view = null!;
            for (int i = 0; i < 12; i++) { if (i == 9) defender.Toggle(); view = Scan(defender, i * .08, seen, me); }
            Check(Guards(view, uniforms ? rival : near), uniforms ? "A teammate in the same uniform was guarded." : "Street clothes hid the closest opponent.");
        }
    }

    private static void KeepsLock()
    {
        CourtPoint me = new(0, 15), them = new(3, 21), back = new(-12, 24);
        NbaDefenseView view = null!;
        var defender = new NbaLockdownDefender();
        defender.Toggle();
        for (int i = 0; i < 8; i++) view = Scan(defender, i * .08, [new(me, Red), new(them, Teal)], me);
        Check(Guards(view, them) && view.Wish is not null, "The matchup was not guarded.");
        // Hidden for four seconds while someone else stands near.
        for (int i = 8; i < 58; i++)
        {
            view = Scan(defender, i * .08, [new(me, Red), new(new(8, 24), White)], me);
            Check(view.Matchup is not { } other || (other.At - them).Length < 2, "It switched to someone else after losing the matchup.");
        }
        Check(view is { State: "matchupHidden", Wish: null }, "The plan kept steering after losing the matchup.");
        for (int i = 58; i < 64; i++) view = Scan(defender, i * .08, [new(me, Red), new(back, Teal), new(new(8, 24), White)], me);
        Check(Guards(view, back), "The same matchup was not recognized again.");
        for (int i = 64; i < 68; i++) view = Scan(defender, i * .08, [new(me, Red), new(back, Teal)], me, hoop: false);
        Check(view is { State: "noHoop", Wish: null }, "The plan steered without knowing where the basket is.");

        // Two people dressed alike: nobody can tell which one it was.
        defender = new NbaLockdownDefender();
        defender.Toggle();
        for (int i = 0; i < 8; i++) Scan(defender, i * .08, [new(me, Red), new(them, Teal)], me);
        for (int i = 8; i < 30; i++) Scan(defender, i * .08, [new(me, Red)], me);
        for (int i = 30; i < 45; i++) view = Scan(defender, i * .08, [new(me, Red), new(back, Teal), new(new(8, 24), Teal)], me);
        Check(view.State == "matchupHidden", "It guessed between two players dressed alike.");
    }
}
