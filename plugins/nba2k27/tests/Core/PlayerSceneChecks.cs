using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class PlayerSceneChecks
{
    private const int W = 416, H = 234;
    private static readonly VisionCrop Whole = new(0, 0, 1, 1);
    private static readonly (int R, int G, int B) Red = (190, 30, 40), White = (235, 235, 235), Green = (20, 140, 60), Purple = (110, 40, 160);
    private static long At(double ms) => Stopwatch.Frequency * 20 + (long)(ms * Stopwatch.Frequency / 1000);

    private sealed record Body(double X, double Foot, (int R, int G, int B) Shirt, double Height = .24, bool Feet = true, double Lift = 0);

    private static VisionPersonPose Pose(Body b)
    {
        double foot = b.Foot - b.Lift, top = foot - b.Height, h = b.Height;
        var k = new VisionKeypoint[17];
        for (int i = 0; i < 5; i++) k[i] = new(b.X, top + .06 * h, .9);
        for (int side = 0; side < 2; side++)
        {
            double d = side * 2 - 1;
            k[5 + side] = new(b.X + d * .07 * h, top + .2 * h, .95);
            k[7 + side] = new(b.X + d * .09 * h, top + .35 * h, .9);
            k[9 + side] = new(b.X + d * .09 * h, top + .48 * h, .9);
            k[11 + side] = new(b.X + d * .05 * h, top + .52 * h, .95);
            k[13 + side] = new(b.X + d * .05 * h, top + .75 * h, .9);
            k[15 + side] = new(b.X + d * .05 * h, foot, b.Feet ? .9 : .05);
        }
        return new(new(b.X - .1 * h, top, .2 * h, h), .9, k);
    }

    // A dark stand above y=.35 and a light floor below it.
    private static byte[] Picture(Body[] bodies, bool floor = true, double border = 1)
    {
        var pixels = new byte[W * H * 4];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) Set(x, y, !floor || y < .35 * H ? (15, 15, 15) : x > border * W ? (140, 30, 45) : (170, 140, 100));
        foreach (var body in bodies)
        {
            var k = Pose(body).Keypoints;
            for (int y = (int)(k[5].Y * H); y <= k[11].Y * H; y++)
                for (int x = (int)(k[5].X * W); x <= k[6].X * W; x++) Set(x, y, body.Shirt);
        }
        return pixels;
        void Set(int x, int y, (int R, int G, int B) c)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            int i = (y * W + x) * 4;
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)c.B, (byte)c.G, (byte)c.R, 255);
        }
    }

    private static VisionSceneView Scan(NbaPlayerScene scene, double ms, Body[] bodies, bool mark = false, bool floor = true, VisionCrop? zoom = null, double border = 1)
    {
        var region = zoom ?? Whole;
        var people = bodies.Select(Pose).Where(p => zoom is null || p.Bounds.Left >= region.Left && p.Bounds.Left + p.Bounds.Width <= region.Left + region.Width).ToArray();
        var sample = new VisionPoseSample(0, 0, At(ms), people, 15, "synthetic");
        VisionPoint? subject = mark ? new(bodies[0].X, bodies[0].Foot + .21 * bodies[0].Height) : null;
        return (zoom is null
            ? scene.Analyze(new(sample, region, 2560, 1440) { Subject = subject, Pixels = Picture(bodies, floor, border), Width = W, Height = H, Stride = W * 4 })
            : scene.Analyze(new(sample, region, 2560, 1440) { Subject = subject })) ?? throw new Exception("A new sample returned no scene.");
    }

    private static VisionScenePerson? Near(VisionSceneView view, Body body) =>
        view.People.Where(p => Math.Abs(p.Bounds.Left + p.Bounds.Width / 2 - body.X) < .02 && Math.Abs(p.Bounds.Top + p.Bounds.Height - body.Foot + body.Lift) < .02)
            .Cast<VisionScenePerson?>().FirstOrDefault();
    private static NbaSceneAssessment Assess(VisionSceneView view) => (NbaSceneAssessment)view.Assessment!;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    internal static void Run()
    {
        Crowd();
        Cross();
        Jump();
        MissingFloor();
        Closeout();
        Zoom();
        Teams();
        Order();
        Console.WriteLine("SUCCESS crowd removal, corner defenders, crossing players, jumps, missing floor, closeouts, zoomed samples, team colors and stable player identities.");
    }

    // Spectators stand behind the floor and on a colored border beside it, like the park courts.
    private static void Crowd()
    {
        var scene = new NbaPlayerScene();
        Body seated = new(.7, .22, Purple, .12, Feet: false);
        for (int i = 0; i < 45; i++)
        {
            double pan = .03 * Math.Sin(i * .15), run = .07 * Math.Sin(i * .35);
            Body shooter = new(.5 + pan + run, .75, Red), guard = new(.57 + pan + run, .74, White);
            // Waits in the corner without moving for the whole possession.
            Body corner = new(.72 + pan, .62, White, .2);
            var stands = Enumerable.Range(0, 7).Select(n => new Body(.12 + n * .07 + pan, .26, n % 2 == 0 ? Green : Purple, .13)).ToArray();
            var side = Enumerable.Range(0, 4).Select(n => new Body(.86 + n * .03 + pan, .6 + n * .07, Green, .2)).ToArray();
            var view = Scan(scene, i * 80, [shooter, guard, corner, .. stands, .. side, seated with { X = seated.X + pan }], mark: true, border: .82 + pan);
            Check(i == 0 || Near(view, shooter)?.Role == VisionSceneRole.Subject && Near(view, guard) is { Relevant: true }, "A player on the floor was dropped.");
            Check(Near(view, corner) is not { Role: VisionSceneRole.Outside }, "A defender waiting in the corner was mistaken for a spectator.");
            if (i < 35) continue;
            Check(stands.All(p => Near(view, p)?.Role == VisionSceneRole.Outside), "Spectators behind the floor were kept.");
            Check(side.All(p => p.X > .97 || Near(view, p)?.Role == VisionSceneRole.Outside), "Spectators beside the floor were kept.");
        }
        // Seats hide the feet. The far edge of a level floor decides instead.
        scene = new NbaPlayerScene();
        Body player = new(.5, .75, Red);
        for (int i = 0; i < 6; i++)
        {
            var view = Scan(scene, i * 80, [player, seated]);
            Check(Near(view, seated) is not { Relevant: true } && (i == 0 || Assess(view).Court == "found"), "A seated spectator was drawn.");
        }
    }

    // Two similar bodies cross. Clothing, not the shorter jump on screen, decides who is who.
    private static void Cross()
    {
        var scene = new NbaPlayerScene();
        int shooterId = 0;
        for (int i = 0; i < 16; i++)
        {
            Body shooter = new(.5, .75, Red), guard = new(.4 + i * .0125, .755, White);
            var view = Scan(scene, i * 80, [shooter, guard], mark: true);
            if (i == 3) shooterId = Near(view, shooter)!.Id;
            if (i is 15) Check(Near(view, shooter) is { Role: VisionSceneRole.Subject } p && p.Id == shooterId, "The shooter and a crossing defender swapped.");
        }
    }

    private static void Jump()
    {
        var scene = new NbaPlayerScene();
        Body shooter = new(.5, .75, Red), far = new(.6, .38, White, .16);
        for (int i = 0; i < 5; i++) Scan(scene, i * 80, [shooter, far]);
        // A defender at the far edge rises above the detected floor for 0.8 seconds.
        for (int i = 5; i < 15; i++)
            Check(Near(Scan(scene, i * 80, [shooter, far with { Lift = .08 }]), far with { Lift = .08 }) is { Relevant: true },
                "A jumping defender was mistaken for a spectator.");
    }

    private static void MissingFloor()
    {
        var scene = new NbaPlayerScene();
        Body shooter = new(.5, .75, Red), other = new(.3, .25, Green, .14);
        for (int i = 0; i < 6; i++)
        {
            var view = Scan(scene, i * 80, [shooter, other], floor: false);
            Check(Assess(view).Court != "found" && (i == 0 || Near(view, other) is { Relevant: true }), "Someone was dropped without a floor estimate.");
        }
    }

    private static void Closeout()
    {
        var scene = new NbaPlayerScene();
        Body shooter = new(.4, .75, Red), resting = new(.9, .75, White);
        int? id = null;
        double? noticed = null;
        for (int i = 0; i < 12; i++)
        {
            // Starts about 2.6 body heights away and closes 3 per second.
            Body defender = new(Math.Max(.45, .75 - 3 * .24 * 9 / 16 * i * .08), .75, White);
            var view = Scan(scene, i * 80, [shooter, defender, resting], mark: true);
            var person = Near(view, defender)!;
            Check(id is null || id == person.Id, "The closing defender changed identity.");
            id = person.Id;
            Check(Near(view, shooter)?.Role == VisionSceneRole.Subject, "The marked shooter was lost.");
            if (person.Relevant) noticed ??= person.Separation;
            if (i > 0) Check(Near(view, resting) is { Relevant: false, Role: not VisionSceneRole.Outside }, "A distant, standing defender was not ignored.");
            if (person.Separation > .8) Check(!Assess(view).ProposedContest, "A distant defender counted as a contest.");
        }
        Check(noticed is > 1.3, "A fast closeout was noticed only after entering the zoomed view.");
    }

    private static void Zoom()
    {
        var scene = new NbaPlayerScene();
        Body shooter = new(.5, .75, Red), guard = new(.55, .75, White), wide = new(.8, .75, White);
        int before = 0, shooterId = 0;
        for (int i = 0; i < 4; i++)
        {
            var view = Scan(scene, i * 80, [shooter, guard, wide]);
            (before, shooterId) = (Near(view, wide)!.Id, Near(view, shooter)!.Id);
        }
        for (int i = 0; i < 9; i++)
        {
            var view = Scan(scene, 280 + i * 40, [shooter, guard, wide], mark: true, zoom: new(.3, .19, .4, .64));
            Check(Near(view, shooter) is { Role: VisionSceneRole.Subject } p && p.Id == shooterId, "The zoomed sample started a new shooter.");
            Check(Assess(view).Court == "notChecked", "A zoomed sample changed the floor.");
        }
        Check(Near(Scan(scene, 640, [shooter, guard, wide]), wide)?.Id == before, "A player outside the zoom lost their identity.");
    }

    private static void Teams()
    {
        Body[] rec = [new(.4, .75, Red), new(.45, .75, Red), new(.6, .6, Red), new(.36, .75, White), new(.7, .7, White), new(.8, .6, White)];
        var view = Repeat(rec);
        Check(Near(view, rec[1])?.Role == VisionSceneRole.Teammate && Near(view, rec[3])?.Role == VisionSceneRole.Opponent, "Clear uniforms were not separated.");
        view = Repeat([rec[0], rec[1], rec[2], rec[4], rec[5], new(.9, .7, White)]);
        Check(Assess(view) is { UnfilteredContest: true, ProposedContest: false }, "A nearby teammate still counted as a contest.");
        Body[] park = [new(.4, .75, Red), new(.45, .75, Red), new(.6, .6, Green), new(.36, .75, White), new(.7, .7, Purple), new(.8, .6, (20, 20, 20))];
        view = Repeat(park);
        Check(view.People.All(p => p.Role is VisionSceneRole.Subject or VisionSceneRole.Unknown) && Assess(view).ProposedContest,
            "Mixed park outfits were treated as teams.");

        // Two similar shirts in a park game do not make a team.
        view = Repeat([new(.4, .75, Red), new(.45, .75, (180, 40, 45)), new(.36, .75, White), new(.7, .7, White), new(.8, .6, (225, 225, 230))]);
        Check(Near(view, new(.45, .75, Red))?.Role == VisionSceneRole.Unknown, "A nearby defender in a similar shirt was called a teammate.");

        static VisionSceneView Repeat(Body[] bodies)
        {
            var scene = new NbaPlayerScene();
            VisionSceneView view = null!;
            for (int i = 0; i < 14; i++) view = Scan(scene, i * 80, bodies, mark: true);
            return view;
        }
    }

    private static void Order()
    {
        var scene = new NbaPlayerScene();
        Body shooter = new(.5, .75, Red);
        Scan(scene, 100, [shooter]);
        var late = new VisionPoseSample(0, 0, At(60), [Pose(shooter)], 15, "synthetic");
        Check(scene.Analyze(new(late, Whole, 2560, 1440)) is null, "An older sample moved the scene backwards.");
        int id = Scan(scene, 180, [shooter]).People[0].Id;
        Check(Scan(scene, 3000, [shooter]).People[0].Id != id, "An identity survived a long gap.");
        var clock = Stopwatch.StartNew();
        var crowd = Enumerable.Range(0, 40).Select(i => new Body(.03 + i * .024, i % 4 == 0 ? .75 : .25, White, .14)).ToArray();
        var pixels = Picture(crowd);
        var people = crowd.Select(Pose).ToArray();
        for (int i = 0; i < 200; i++)
            scene.Analyze(new(new(0, 0, At(4000 + i * 80), people, 15, "synthetic"), Whole, 2560, 1440)
                { Pixels = pixels, Width = W, Height = H, Stride = W * 4 });
        Console.WriteLine($"40 people: {clock.Elapsed.TotalMilliseconds / 200:0.00} ms per full scan.");
    }
}
