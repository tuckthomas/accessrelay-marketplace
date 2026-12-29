using AccessRelayStudio.Packs.Nba2K27;

internal static class ShotCreationChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static void Run()
    {
        Selection();
        Geometry();
        MeasuredCourt();
        SteadyCourt();
        CourtMotion();
        Pressure();
        LiveSpacing();
        RingCoverage();
        MoveLifecycle();
        PerimeterChecks.Run();
        IndoorCourtChecks.Run();
    }

    private static void MeasuredCourt()
    {
        const int w = 1280, h = 720, stride = w * 4;
        var court = ProjectedCourt.From(new(.535, .245, .0215), w / (double)h)!.Value;
        byte[] frame = new byte[h * stride];
        // Deliberately asymmetric lane, shorter arc and different corner offsets.
        // Render the white pixels independently of the code under test.
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var p = court.OnFloor((double)x / w, (double)y / h);
            double side = p.Across < 0 ? 8.8 : 7.4;
            double corner = p.Across < 0 ? 21.2 : 21.5;
            double key = Math.Max(Math.Abs(p.Across) - side, p.Out - 14.45);
            double perimeter = Math.Max(Math.Abs(p.Across) - corner, p.Length - 22.9);
            if (p.Out >= -5.25 && (Math.Abs(key) < .14 || Math.Abs(perimeter) < .14))
                frame.AsSpan(y * stride + x * 4, 4).Fill(235);
        }
        var tracker = new NbaLineTracker();
        var lines = tracker.Observe(1, court, frame, w, h, stride);
        Check(lines.Visible == 1023 && lines.Held == 0, $"Missed court sections {lines.Visible}.");
        Check(Math.Abs(lines.Lane(-1) - 8.8) < .15 && Math.Abs(lines.Lane(1) - 7.4) < .15 &&
            Math.Abs(lines.Top - 14.45) < .15 && Math.Abs(lines.Corner(-1) - 21.2) < .15 &&
            Math.Abs(lines.Corner(1) - 21.5) < .15 && Math.Abs(lines.Radius(0) - 22.9) < .15, "Lost measured boundaries.");
        Check(lines.Zone(new(-8.45, 3)) == ShotZone.Post && lines.Zone(new(7.75, 3)) == ShotZone.MidRange &&
            lines.Zone(new(0, 14.2)) == ShotZone.Post && lines.Zone(new(0, 23.4)) == ShotZone.ThreePoint &&
            lines.Zone(new(-21.75, 0)) == ShotZone.ThreePoint, "Zone labels ignored visual evidence.");
        Check(!lines.Eligible(NbaMidRangeGoal.Kind, new(0, 23.4), .1) &&
            lines.Eligible(NbaThreePointGoal.Kind, new(0, 23.4), .1), "Release guard disagrees with observed line.");
        var spot = lines.ShootingSpot(new(0, 1), true);
        Check(Math.Abs(spot.Out - (14.45 + 22.9) / 2) < .15 &&
            Math.Abs(lines.ShootingSpot(new(-1, 0), true).Across + 15) < .15, "Lost midpoints.");
        for (int i = -90; i <= 90; i++)
        {
            var ray = NbaCourtLines.Direction(i * Math.PI / 180);
            Check(lines.Eligible(NbaMidRangeGoal.Kind, lines.ShootingSpot(ray, true), .6) &&
                lines.Eligible(NbaThreePointGoal.Kind, lines.ShootingSpot(ray, false), .6), "Invalid shooting spot.");
        }

        var layers = new CourtLayers(true, true, true);
        var guides = layers.Draw(court, lines, w, h, 42)!;
        Check(guides.CaptureTicks == 42 && guides.Paths.Length == 12 && guides.Paths.Count(path => path.Fill) == 1,
            "Expected lane, perimeter and a single mid-range polygon.");
        foreach (var path in guides.Paths.Where(p => p.Ink == AccessRelayStudio.Core.VisionGuideInk.Primary))
        foreach (var p in path.Points)
            Check(Math.Abs(lines.ThreeGap(court.OnFloor(p.X, p.Y))) < .01, "Overlay diverged from the shot boundary.");
        Check(new CourtLayers().Draw(court, lines, w, h, 42) == null &&
            new CourtLayers(ShowMidRange: true).Draw(court, lines, w, h, 42)!.Paths.Single().Fill,
            "Overlay layers aren't independent.");
        Array.Clear(frame);
        var masked = tracker.Observe(1.1, court, frame, w, h, stride);
        Check(masked.Visible == 0 && masked.Held == 1023 && masked.Radius(0) == lines.Radius(0) &&
            layers.Draw(court, masked, w, h, 43)!.Paths.Count(p => p.Estimated) == 1, "A crossing body changed the lines.");
        var hidden = tracker.Observe(2.4, court, frame, w, h, stride);
        Check(hidden.Held == 0 && hidden.Visible == 0 && hidden.Radius(0) == lines.Radius(0) &&
            hidden.Top == lines.Top && hidden.Lane(-1) == lines.Lane(-1) && hidden.Corner(1) == lines.Corner(1) &&
            layers.Draw(court, hidden, w, h, 44)!.Paths.All(p => p.Estimated), "Hidden lines moved or were drawn as seen.");
    }

    internal static byte[] Paint(ProjectedCourt court, int w, int h, double arc = 23.75, bool stripe = true)
    {
        var frame = new byte[h * w * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var p = court.OnFloor((double)x / w, (double)y / h);
            double key = Math.Max(Math.Abs(p.Across) - 8, p.Out - 13.75);
            double perimeter = Math.Max(Math.Abs(p.Across) - 22, p.Length - arc);
            if (p.Out >= -5.25 && (Math.Abs(key) < .14 && (stripe || p.Out < 13.4) || Math.Abs(perimeter) < .14))
                frame.AsSpan((y * w + x) * 4, 4).Fill(235);
        }
        return frame;
    }

    // The painted lines never move on the floor, so neither may the court.
    private static void SteadyCourt()
    {
        const int w = 1280, h = 720, stride = w * 4;
        var rim = new NbaHoop(.52, .23, .23 * .15 * h / w);
        var court = ProjectedCourt.From(rim, w / (double)h)!.Value;
        byte[] frame = Paint(court, w, h), other = Paint(court, w, h, 24.6);
        var tracker = new NbaLineTracker();
        double now = 1;
        NbaCourtLines Look(byte[] f) => tracker.Observe(now += .05, court, f, w, h, stride);
        for (int i = 0; i < 20; i++) Look(frame);
        double line = Look(frame).Radius(0);
        for (int i = 0; i < 5; i++)
            Check(Math.Abs(Look(other).Radius(0) - line) < .02, "A brief wrong stripe moved the three-point line.");
        for (int i = 0; i < 60; i++) Look(other);
        Check(Math.Abs(Look(other).Radius(0) - 24.6) < .15, "A different court was never learned.");

        // A body on the free throw line used to switch the depth of the whole
        // court to the width of the red ring, several feet away at the arc.
        tracker = new();
        for (int i = 0; i < 20; i++)
        {
            Check(tracker.Locate(now += .05, rim, frame, w, h, stride) is { Confirmed: true, Court: { } seen } &&
                Math.Abs(seen.OnFloor(.5, .62).Out - court.OnFloor(.5, .62).Out) < .3, "Missed the painted lane.");
            tracker.Observe(now, court, frame, w, h, stride);
        }
        var blocked = Paint(court, w, h, stripe: false);
        var ring = rim with { Width = rim.Width * .88 };
        for (int i = 0; i < 100; i++)
        {
            Check(tracker.Locate(now += .05, ring, blocked, w, h, stride) is { Confirmed: true, Court: { } found } &&
                Math.Abs(found.OnFloor(.5, .62).Out - court.OnFloor(.5, .62).Out) < .4,
                $"Hiding the free throw line moved the court at {now}.");
            tracker.Observe(now, court, blocked, w, h, stride);
        }
        var empty = new byte[frame.Length];
        Check(tracker.Locate(now += .05, ring, empty, w, h, stride) is { Confirmed: false, Court: { } held } &&
            Math.Abs(held.OnFloor(.5, .62).Out - court.OnFloor(.5, .62).Out) < .5, "Lost the court with every line covered.");
        Check(tracker.Locate(now += 5, ring, empty, w, h, stride).Court == null, "Held an old camera position.");

        // After a shot a red patch below the net can pass for the basket.
        var hold = new NbaRimHold();
        Check(hold.Accept(1, rim) && hold.Accept(1.05, rim with { X = .53 }), "Rejected the basket.");
        Check(!hold.Accept(1.1, new(.36, .35, .02)) && !hold.Accept(1.4, new(.37, .35, .02)) && hold.Accept(1.45, rim),
            "Jumped to a different red patch.");
        Check(!hold.Accept(1.5, new(.7, .3, .02)) && hold.Accept(2.2, new(.7, .3, .02)), "Ignored a camera cut.");
    }

    // Analysis finishes after the picture has moved on. Draw where the camera is now.
    private static void CourtMotion()
    {
        const int w = 1280, h = 720;
        const double aspect = w / (double)h;
        var layers = new CourtLayers(ShowThreePoint: true);
        var random = new Random(4);
        var motion = new NbaCourtMotion();
        NbaHoop At(double t) => new(.5 + .06 * t, .23 + .02 * t, (.23 + .02 * t) * .15 / aspect);
        double Second(double t) => t * System.Diagnostics.Stopwatch.Frequency;
        double Error(NbaCourtView view, double drawn, double shown)
        {
            var guide = view.Draw(layers, (long)Second(drawn))!;
            var real = layers.Draw(ProjectedCourt.From(At(shown), aspect)!.Value, view.Lines, w, h, 0)!;
            return guide.Paths.Zip(real.Paths).Max(pair => pair.First.Points.Zip(pair.Second.Points)
                .Max(p => Math.Max(Math.Abs(p.First.X - p.Second.X) * w, Math.Abs(p.First.Y - p.Second.Y) * h)));
        }
        NbaCourtView? last = null;
        double worst = 0, still = 0;
        for (int i = 0; i < 40; i++)
        {
            double t = 1 + i * .06, jitter = (random.NextDouble() - .5) / h;
            var seen = At(t) with { Y = At(t).Y + jitter };
            last = motion.Observe(t, seen, default, w, h, (long)Second(t));
            if (i > 10) worst = Math.Max(worst, Error(last, t + .1, t + .1));
            if (i > 10) still = Math.Max(still, Error(last, t, t + .1));
        }
        Check(worst < still / 2, $"The overlay trailed the camera by {worst:F1} px, against {still:F1} px without prediction.");
        Check(last!.Draw(new(), 0) == null && last.Draw(layers, 0)!.CaptureTicks == (long)Second(1 + 39 * .06),
            "Prediction hid the age of the picture.");
    }

    private static void Selection()
    {
        var dir = Directory.CreateTempSubdirectory("ShotSelection");
        try
        {
            var store = new NbaAutopilotProgressStore(dir.FullName);
            Check(store.Load().ShotSelection == ShotSelection.MidRange, "New profile needs mid-range only.");
            File.WriteAllText(Path.Combine(dir.FullName, "autopilot-progress.json"),
                """{"midRangeDone":4,"threePointDone":5}""");
            var legacy = store.Load();
            Check(legacy.ShotSelection == ShotSelection.Sequential, "Lost legacy goal order.");
            store.Save(legacy with { ShotSelection = ShotSelection.ThreePoint });
            Check(store.Load() is { ShotSelection: ShotSelection.ThreePoint, MidRangeDone: 4, ThreePointDone: 5 },
                "Changing selection erased progress.");
        }
        finally { dir.Delete(true); }

        var mid = new NbaAutopilotPlanner(1, 10, 0, 3, shotSelection: ShotSelection.MidRange);
        mid.RecordMake(new(0, 3, 25, new(0, 25)));
        mid.RecordMake(new(1, 2, 10, new(0, 10)));
        Check(mid.PlanningErrors == 2 && mid.MidRangeDone == 0 && mid.ThreePointDone == 3, "Wrong-zone credit.");
        Check(!mid.CheckRelease(new(0, 18), 25, false) && mid.PlanningErrors == 3,
            "Missed an out-of-range shot banner before the score changed.");
        mid.RecordMake(new(2, 2, 16, new(0, 16)));
        Check(mid.AllGoalsFinished && mid.Decide(3, NbaAutopilotPhase.Stopped, false, 0, null, null, [],
            rematchPromptVisible: true).Action == NbaAutopilotAction.Wait, "Single goal started another game.");
        var three = new NbaAutopilotPlanner(10, 1, shotSelection: ShotSelection.ThreePoint);
        three.RecordMake(new(0, 2, 17, new(0, 17)));
        three.RecordMake(new(1, 3, 25, new(0, 17)));
        Check(three.MidRangeDone == 0 && !three.AllGoalsFinished, "Three-only accepted a two.");
        three.RecordMake(new(2, 3, 23.5, new(23.5, 0)));
        Check(three.AllGoalsFinished, "Legal corner three failed.");
    }

    private static void Geometry()
    {
        foreach (var mode in new[] { ShotSelection.MidRange, ShotSelection.ThreePoint })
        foreach (int clock in new[] { 1, 16 })
        for (int x = -26; x <= 26; x += 2)
        for (int y = -6; y <= 30; y += 2)
        {
            var at = new CourtPoint(x, y);
            var planner = new NbaAutopilotPlanner(shotSelection: mode);
            var goal = mode == ShotSelection.MidRange ? NbaMidRangeGoal.Kind : NbaThreePointGoal.Kind;
            planner.Decide(0, NbaAutopilotPhase.OurBall, true, 1, clock, at, []);
            var d = planner.Decide(.6, NbaAutopilotPhase.OurBall, true, 1, clock, at, []);
            Check(d.GoalKind == goal && (!d.TriggerAutoGreen || OffensiveCourt.Eligible(goal, at, .6)),
                $"Illegal release at {at} in {mode}");
            Check(d.Target is not { } target || OffensiveCourt.Eligible(goal, target, .6), $"Bad route {d}");
        }
        var creation = new NbaShotCreation(new());
        NbaAutopilotDecision At(double t, CourtPoint p, double error = .6) =>
            creation.Decide(t, NbaMidRangeGoal.Kind, p, default, [], true, 1, 12, default, error);
        Check(At(1, new(11, 2)).TriggerAutoGreen, "Rejected a legal short wing.");
        Check(!At(2, new(21, 0), 1.4).TriggerAutoGreen, "Ignored projection uncertainty.");
        Check(!At(3, new(22.5, 1)).TriggerAutoGreen, "Shot a corner three.");
        Check(At(4, new(0, 26)).Target == At(4.1, new(.05, 26)).Target, "Route changed on jitter.");
    }

    private static void Pressure()
    {
        var read = new NbaCourtRead();
        for (int i = 0; i < 3; i++)
            read.Observe(i * .1, new(0, 18), default, [new(0, 11 + i), new(0, 20)]);
        Check(read.Defender is { Position.Out: 13 }, "Selected the closest trail player over the closing defender.");
        var creation = new NbaShotCreation(new());
        var quick = creation.Decide(1, NbaMidRangeGoal.Kind, new(0, 18), new(0, -14),
            [], true, 1, 12, new(false, true), .6);
        Check(quick.Move is { QuickStop: true } && !quick.TriggerAutoGreen, "Missed Quick Stop.");
        creation.Reset();
        var drift = creation.Decide(2, NbaMidRangeGoal.Kind, new(0, 18), new(0, -14),
            [], true, 1, 12, default, .6);
        Check(drift.Move == null && !drift.TriggerAutoGreen, "Assumed a missing Quick Stop ran.");
    }

    private static void LiveSpacing()
    {
        var creation = new NbaShotCreation(new()) { VerifyCoverage = true };
        NbaAutopilotDecision Read(double time, CourtPoint at, int clock = 15, params CourtPoint[] bodies) =>
            creation.Decide(time, NbaMidRangeGoal.Kind, at, default, bodies, true, 0, clock, default, .6);
        foreach (var origin in new CourtPoint[] { new(-5.6, 21.8), new(-3.9, 16.6), new(8.4, 18.8),
            new(4.8, 19.1), new(-17, 1.2), new(-18.5, 9.1) })
        {
            creation.Reset();
            var move = Read(1, origin);
            Check(move is { Action: NbaAutopilotAction.MoveToSpot, TriggerAutoGreen: false, Target: not null } &&
                Math.Abs(move.StickX) + Math.Abs(move.StickY) > .3, "Missing coverage counted as a clear shot.");
            var target = move.Target!.Value;
            Check(OffensiveCourt.Eligible(move.GoalKind, target, .6) &&
                !NbaMidRangeGoal.InKey((origin + target) * .5, .6), "Cut through the paint or outside the arc.");
            Check(!Read(1.25, origin).TriggerAutoGreen, "Issued movement counted as separation.");
            Check(Read(1.5, target).TriggerAutoGreen, "Did not shoot on the observed open landing.");
        }
        creation.Reset();
        CourtPoint spot = new(0, 18);
        Read(2, spot);
        Check(Read(3.7, spot).TriggerAutoGreen, "Missing coverage stalled a legal shot.");
        creation.Reset();
        Check(Read(4, spot, 3).TriggerAutoGreen, "Took a blind cut on a short clock.");
        creation.Reset();
        Check(!Read(5, spot, 14, new CourtPoint(0, 16)).TriggerAutoGreen &&
            !Read(5.2, spot).TriggerAutoGreen, "Lost a defender through a brief overlap.");
        Check(!Read(6, new(0, 7), 1).TriggerAutoGreen, "Shot in the paint on a short clock.");
        creation.Reset();
        Check(Read(7, spot, 15, new CourtPoint(6, 16)).TriggerAutoGreen, "Ignored a visible opening.");
    }

    private static void RingCoverage()
    {
        const int w = 1280, h = 720;
        var court = ProjectedCourt.From(new(.5, .25, .024), w / (double)h)!.Value;
        CourtPoint at = new(2, 18), defender = new(2, 15);
        var center = court.OnScreen(defender);
        var radius = (court.OnScreen(defender + new CourtPoint(2.4, 0)).X - center.X) * w;
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double dx = (x - center.X * w) / radius, dy = (y - center.Y * h) / (radius * .48);
            if (Math.Abs(dx * dx + dy * dy - 1) < .26) pixels[(y * w + x) * 4 + 2] = 230;
        }
        Check(NbaPressureRing.Find(pixels, w, h, w * 4, court, at) is { } location &&
            (location - defender).Length < 1, "Did not locate a defender behind the shooter.");
        Array.Clear(pixels);
        Check(NbaPressureRing.Find(pixels, w, h, w * 4, court, at) == null, "Invented a nearby ring.");
    }

    private static void MoveLifecycle()
    {
        var c = new NbaShotCreation(new());
        NbaAutopilotDecision Frame(double t, double x, int hand = 1, int clock = 13, long done = 0,
            double y = 18, bool available = true) =>
            c.Decide(t, NbaMidRangeGoal.Kind, new(0, y), default, [new(x, 15)], true, hand, clock,
                new(available, false, done), .6);
        Frame(1, -1.4);
        Frame(1.1, -.7);
        Check(Frame(1.2, 0, hand: 0).Move == null, "Guessed a ball hand.");
        var d = Frame(1.3, .7);
        Check(d.Move is { File: "crossover", Direction: -1, BallHand: 1 } &&
            OffensiveCourt.Eligible(d.GoalKind, d.Move.Landing, .6), $"Bad counter to a side commitment {d}");
        long seq = d.Move!.Sequence;
        Check(Frame(1.4, 8) is { Action: NbaAutopilotAction.Wait, Move: null, TriggerAutoGreen: false },
            "Overlapped a move and shot.");
        Check(!Frame(1.5, 8, done: seq, y: 24).TriggerAutoGreen &&
            !Frame(1.6, 8, done: seq, y: 24, clock: 1).TriggerAutoGreen, "Shot from a bad landing.");
        Check(Frame(1.7, 8, done: seq).TriggerAutoGreen, "Skipped an open shot after rechecking.");
        c.Reset();
        Frame(2, 0);
        Frame(2.1, 0);
        Check(Frame(2.2, 0, available: false) is { Move: null, TriggerAutoGreen: false, Action: NbaAutopilotAction.MoveToSpot },
            "Missing Dribble Moves blocked movement.");
        Check(Frame(2.3, 0, clock: 2) is { Move: null, TriggerAutoGreen: true }, "Late clock added a move.");

        c = new(new() { MaxMoves = 2 });
        Frame(3, 0);
        Frame(3.1, 0);
        var first = Frame(3.2, 0).Move;
        Check(first is { File: "size-up" }, "Missed a balanced defender.");
        Frame(3.3, 0, done: first!.Sequence);
        Check(Frame(3.4, 0, done: first.Sequence).Move == null, "Chained before a fresh gap reading.");
        var counter = Frame(3.5, 0, done: first.Sequence).Move;
        Check(counter != null && counter.Sequence > first.Sequence &&
            (counter.Landing - new CourtPoint(0, 15)).Length > 4, "Counter did not improve separation.");
        Frame(3.6, 0, done: counter!.Sequence);
        Check(Frame(3.8, 0, done: counter.Sequence).Move == null, "Exceeded move budget.");

        foreach (int depth in new[] { 17, 21 })
        {
            c.Reset();
            NbaAutopilotDecision Drive(double t, double defenderOut) =>
                c.Decide(t, NbaMidRangeGoal.Kind, new(0, depth), new(0, -5),
                    [new(0, defenderOut)], true, 1, 12, new(true), .6);
            Drive(4, depth - 1);
            Drive(4.1, depth - 1.5);
            var move = Drive(4.2, depth - 2).Move;
            Check((move?.File == "stepback") == (depth == 17), $"Stepback at {depth} feet failed its landing check.");
        }
    }
}
