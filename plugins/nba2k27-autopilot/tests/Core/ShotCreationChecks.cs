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
        Pressure();
        MoveLifecycle();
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
