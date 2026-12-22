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
        FindsMarks();
        Choices();
        double drive = Guard(Drive, 1.8), cross = Guard(Crossover, 2.4);
        Check(drive > .95, $"A straight drive got past the plan ({drive:P0}).");
        // A hard change of direction still wins some ground. This only guards against getting worse.
        Check(cross > .5, $"A crossover got past the plan ({cross:P0}).");
        Overlap();
        Arrow();
        Lost();
        Console.WriteLine($"SUCCESS defense plan, court positions, floor markers and overlapping players. In front: drive {drive:P0}, crossover {cross:P0}.");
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

    private static void FindsMarks()
    {
        var pixels = Blank();
        Fill(pixels, 1000, 800, 120, 6, (220, 190, 40)); Fill(pixels, 1120, 800, 30, 6, (60, 170, 180));
        // A gold shirt is not a bar.
        Fill(pixels, 400, 700, 90, 120, (220, 190, 40));
        for (int i = 0; i < 40; i++) { Fill(pixels, 1500 + i, 900 + i / 2, 6, 5, (40, 35, 140)); Fill(pixels, 1500 + i, 930 - i / 4, 6, 5, (40, 35, 140)); }
        // Navy clothing is not an arrow.
        Fill(pixels, 300, 900, 80, 160, (40, 35, 140));
        var marks = NbaDefenseMarks.Find(pixels, W, H, W * 4, null);
        Check(marks.Bar is { } bar && Math.Abs(bar.X * W - 1075) < 20 && Math.Abs(bar.Y * H - 802) < 6, "The stamina bar was missed.");
        Check(marks.Arrows is [var arrow] && Math.Abs(arrow.X * W - 1523) < 20, $"The matchup arrow was missed or clothing replaced it ({marks.Arrows.Length}).");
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
    private static NbaDefenseView Scan(NbaLockdownDefender defender, double seconds, Player[] seen, CourtPoint? bar, CourtPoint? arrow = null, bool hoop = true)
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
            hoop ? Hoop : null, new(mark, arrow is { } a ? [Court.OnScreen(a)] : []));
    }

    // The matchup drives past. For five scans only one body is found.
    private static void Overlap()
    {
        var defender = new NbaLockdownDefender();
        for (int i = 0; i < 24; i++)
        {
            CourtPoint me = new(0, 20), them = new(-7 + .6 * i, 23 - .1 * i);
            Player[] seen = i is >= 10 and < 14 ? [new(them, Teal)] : [new(them, Teal), new(me, Red), new(new(14, 8), White)];
            var view = Scan(defender, i * .08, seen, i is >= 9 and < 15 ? null : me, i < 6 ? them : null);
            if (i < 4) continue;
            Check(view.Me is { } own && (own.At - me).Length < 2.5, $"The user's player moved to someone else on scan {i}.");
            Check(view.Matchup is { } other && (other.At - them).Length < 2.5, $"The matchup was swapped on scan {i}.");
        }
    }

    private static void Arrow()
    {
        var defender = new NbaLockdownDefender();
        CourtPoint me = new(0, 15), near = new(4, 15), assigned = new(12, 25);
        for (int i = 0; i < 12; i++)
        {
            var view = Scan(defender, i * .08, [new(me, Red), new(near, White), new(assigned, Teal)], me, assigned + new CourtPoint(-2, 0));
            if (i > 4) Check(view.Matchup is { } m && (m.At - assigned).Length < 1.5, "The nearest player replaced the game's assignment.");
        }
        Check(defender.Region((long)(5.9 * Stopwatch.Frequency)) is { } region && region.Width < .8, "The next scan did not focus on the two players.");
        // Someone outside the lines is never a matchup.
        defender.Reset();
        for (int i = 0; i < 40; i++)
            Check(Scan(defender, 10 + i * .08, [new(me, Red), new(new(30, 15), White)], me, new CourtPoint(29, 15)).State != "guarding", "A spectator was guarded.");
    }

    private static void Lost()
    {
        var defender = new NbaLockdownDefender();
        CourtPoint me = new(0, 15), them = new(3, 21);
        NbaDefenseView view = null!;
        for (int i = 0; i < 6; i++) view = Scan(defender, i * .08, [new(me, Red), new(them, Teal)], me, them);
        Check(view.State == "guarding" && view.Wish is not null, "The matchup was not guarded.");
        for (int i = 6; i < 14; i++) view = Scan(defender, i * .08, [new(me, Red)], me);
        Check(view is { State: "matchupHidden", Wish: null }, "The plan kept steering after losing the matchup.");
        for (int i = 14; i < 18; i++) view = Scan(defender, i * .08, [new(me, Red), new(them, Teal)], me, them, hoop: false);
        Check(view is { State: "noHoop", Wish: null }, "The plan steered without knowing where the basket is.");
    }
}
