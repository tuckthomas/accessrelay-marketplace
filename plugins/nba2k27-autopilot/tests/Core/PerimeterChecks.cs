using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class PerimeterChecks
{
    private const string Three = NbaThreePointGoal.Kind;
    private static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception(message);
    }

    internal static void Run()
    {
        Corners();
        Picks();
        Matchups();
        DistanceLimits();
    }

    private static void DistanceLimits()
    {
        var limits = new ShotCreationSettings { MaxThreePointShotFt = 25, MaxMidRangeShotFt = 17 };
        var creation = new NbaShotCreation(limits);
        foreach (var goal in new[] { Three, NbaMidRangeGoal.Kind })
        foreach (int clock in new[] { 1, 4, 15 })
        {
            double max = limits.Limit(goal);
            NbaAutopilotDecision At(double distance, double speed = 0) =>
                creation.Decide(1, goal, new(0, distance), new(0, speed), [], true, 1, clock, default, .6);
            creation.Reset();
            Check(At(max).TriggerAutoGreen, $"Rejected the exact {goal} ceiling.");
            Check(!At(max, 1).TriggerAutoGreen, "Projected drift exceeded the cap.");
            Check(!At(max + .1, -1).TriggerAutoGreen, "Feet outside the cap authorized a shot.");
            var approach = At(max + 1);
            Check(!approach.TriggerAutoGreen && approach.Target is { } p && p.Length <= max && approach.StickY > 0,
                $"No return inside the {goal} cap at clock {clock}: {approach}.");
        }
        creation = new(new() { MaxThreePointShotFt = 23 });
        var corner = creation.Decide(2, Three, new(0, 27), default, [], true, 1, 14, default, .6);
        Check(corner.Target is { } shortThree && shortThree.Length <= 23 && Math.Abs(shortThree.Across) > 22.6,
            "Short limit did not route to a legal corner.");
        creation = new(new() { MaxThreePointShotFt = 30 });
        Check(creation.Decide(3, Three, new(0, 29), default, [], true, 1, 12, default, .6).TriggerAutoGreen,
            "A configured increase still used the default ceiling.");
        foreach (string invalid in new[] { """{"maxThreePointShotFt":22}""", """{"maxMidRangeShotFt":24}""" })
        {
            using var doc = System.Text.Json.JsonDocument.Parse(invalid);
            try { limits.Merge(doc.RootElement); throw new Exception("Invalid limit accepted."); }
            catch (InvalidDataException) { }
        }
    }

    private static void Corners()
    {
        var creation = new NbaShotCreation(new());
        CourtPoint top = new(0, 25.5), left = new(-23, 1), right = new(23, 1);
        NbaAutopilotDecision Frame(double t, CourtPoint p, bool mine, CourtPoint[] others,
            CourtPoint? passer = null, int clock = 17) =>
            creation.Decide(t, Three, p, default, others, mine, 1, clock, new(true, true), .6, passer);
        Check(Frame(1, new(0, 30), true, []) is { TriggerAutoGreen: false, StickY: > 0 },
            "Stopped for an unnecessarily deep three.");
        var stop = creation.Decide(1.1, Three, new(0, 27), new(0, -13), [], true, 1, 16, new(true, true), .6);
        Check(stop.Move is { QuickStop: true } && !stop.TriggerAutoGreen, "Missed the open transition stop.");
        creation.Reset();
        Check(Frame(2, top, true, [left, right]).TriggerAutoGreen, "Passed up an open arc three.");
        foreach (int sign in new[] { -1, 1 })
        foreach (bool mine in new[] { true, false })
        {
            creation.Reset();
            var occupied = sign < 0 ? right : left;
            var run = Frame(3, top, mine, [new(0, 23), occupied]);
            Check(run.Action == (mine ? NbaAutopilotAction.MoveToSpot : NbaAutopilotAction.GetOpen) &&
                run.Target is { } dest && sign * dest.Across > 22 && dest.Length < 23.75 &&
                sign * run.StickX > .3 && run.StickY > .3 && !run.TriggerAutoGreen && !run.HoldScreen,
                $"Wrong corner or action {run}.");
            var target = run.Target!.Value;
            Check(Frame(3.1, top, mine, [new(0, 23)]).Target == target, "Changed sides on a dropped pose.");
            Check(Frame(4, target, false, [occupied]) is { StickX: 0, StickY: 0, TriggerAutoGreen: false },
                "Left an empty corner while waiting for the catch.");
            Check(Frame(4.1, target, true, [occupied]).TriggerAutoGreen, "Did not take the open corner catch.");
        }
        creation.Reset();
        var route = Frame(4.5, top, true, [left, new(0, 22)]);
        var wing = Frame(4.9, new(19, 17), true, [left]);
        Check(route.Target is { Across: > 22 } && wing.Target == route.Target && !wing.TriggerAutoGreen,
            "Abandoned the corner cut in a brief wing opening.");
        var planner = new NbaAutopilotPlanner(shotSelection: ShotSelection.ThreePoint);
        var atWing = new CourtPoint(12, 22);
        planner.Decide(0, NbaAutopilotPhase.OurBall, false, 0, 18, atWing, [left]);
        var offBall = planner.Decide(.5, NbaAutopilotPhase.OurBall, false, 0, 17, atWing, [left]);
        Check(offBall is { Sprint: true, StickX: > 0, StickY: > 0, HoldScreen: false, TriggerAutoGreen: false },
            $"Off-ball corner run lost its frontcourt sprint: {offBall}.");
        creation.Reset();
        Check(Frame(5, top, false, [], new(14, 13)).Target is { Across: > 22 }, "Ignored the passing lane.");
        Check(Frame(5.1, top, false, [right], new(14, 13)).Target is { Across: < -22 },
            "Failed to switch when the receiving corner filled.");
        creation.Reset();
        Frame(6, top, false, [left, right]);
        Check(creation.Corner == null, "Forced a run to an occupied corner.");
        Check(Frame(7, top, true, [new(0, 22)], clock: 1).TriggerAutoGreen, "Ran the clock out on a corner cut.");
        Check(!Frame(8, new(0, 19), true, [], clock: 1).TriggerAutoGreen, "Forced a two with threes selected.");
        creation.Reset();
        var offsets = new double[NbaCourtLines.Count];
        offsets[NbaCourtLines.RightCorner] = .7;
        creation.Lines = new(offsets, 1 << NbaCourtLines.RightCorner, 0);
        var adjusted = Frame(9, top, false, [left]);
        Check(adjusted.Target is { Across: > 23.3 and < 23.5 } point && creation.Lines.Eligible(Three, point, .6),
            "Ignored the measured corner boundary.");
    }

    private static void Picks()
    {
        CourtPoint player = new(0, 18);
        var play = new NbaShotCreation(new());
        NbaAutopilotDecision Frame(int i, double x, int clock = 15, bool mine = true, bool blocked = false) =>
            play.Decide(1 + i * .1, NbaMidRangeGoal.Kind, player, default, [new(0, 15), new(x, 16)],
                mine, 0, clock, default, .6, observation: new(BlockScreen: blocked));
        foreach (int side in new[] { -1, 1 })
        {
            play.Reset();
            for (int i = 0; i < 7; i++)
            {
                var d = Frame(i, side * Math.Max(3, 8 - i));
                if (i >= 2)
                    Check(NbaLiveAutopilotSession.ToOutput("", d) is
                        { TapButton: ControlId.LeftBumper, Active: true, TriggerVisionAction: false, RepeatTap: false },
                        $"Lost the pick or overlapped a shot on frame {i}: {d}");
            }
            var turn = Frame(7, side * 3);
            Check(turn.Target is { } landing && side * turn.StickX > .5 &&
                OffensiveCourt.Eligible(turn.GoalKind, landing, .6), $"Wrong screen side {turn}.");
            Check(!Frame(8, side * 3, mine: false).HoldScreen && !play.ScreenActive, "Kept LB after losing control.");
        }
        play.Reset();
        for (int i = 0; i < 27; i++)
        {
            var d = Frame(i, 3);
            if (i is >= 2 and <= 21) Check(d.HoldScreen && d.StickX == 0, "Turned around a stationary bystander.");
            if (i >= 24) Check(!d.HoldScreen && !play.ScreenActive, "Repeated a failed pick.");
        }
        foreach (var setting in new[] { new ShotCreationSettings(), new() { UseScreens = false }, new() { CreateSpace = false } })
        {
            play = new(setting);
            for (int i = 0; i < 5; i++)
                Check(!Frame(i, 8, setting.UseScreens && setting.CreateSpace ? 4 : 15).HoldScreen,
                    "Called a disabled or short-clock screen.");
        }
        play = new(new());
        for (int i = 0; i < 3; i++) Frame(i, 8);
        Check(play.ScreenActive && !Frame(3, 7, blocked: true).HoldScreen && !play.ScreenActive,
            "Unconfirmed control continued LB.");
        foreach (int sign in new[] { -1, 1 })
        {
            play = new(new() { MaxThreePointShotFt = 25.5 });
            NbaAutopilotDecision ThreeFrame(int i) =>
                play.Decide(3 + i * .1, Three, new(0, 25), default,
                    [new(0, 22), new(sign * Math.Max(3, 8 - i), 23), new(-23, 2), new(23, 2)],
                    true, 1, 17, new(true, true), .6);
            for (int i = 0; i <= 6; i++) ThreeFrame(i);
            var turn = ThreeFrame(7);
            Check(turn.Target is { } landing && sign * turn.StickX > .5 && landing.Length <= 25.5 &&
                OffensiveCourt.Eligible(Three, landing, .6) && !turn.TriggerAutoGreen && turn.Move == null,
                $"Three-point screen came off the wrong shoulder or crossed the limit: {turn}.");
        }
    }

    private static void Matchups()
    {
        var court = ProjectedCourt.From(new(.5, .25, .024), 16d / 9)!.Value;
        VisionPersonPose Pose(double depth, double height)
        {
            double foot = court.OnScreen(new(0, depth)).Y;
            double tilt = Math.Atan((.5 - court.Horizon) / 1.05);
            double z = 1.05 * 20 / (Math.Cos(tilt) * (foot - court.Horizon));
            double Y(double h) => court.Horizon + 1.05 * (20 - h) / (Math.Cos(tilt) * (z - h * Math.Sin(tilt)));
            var joints = new VisionKeypoint[17];
            foreach (var (index, fraction) in new[] { (5, .81), (11, .52), (13, .27), (15, .04) })
                joints[index] = new(.5, Y(height * fraction), .95);
            return new(new(.45, Y(height), .1, foot - Y(height)), .9, joints);
        }
        var near = Pose(22, 6.6);
        var far = Pose(9, 7);
        Check(near.Bounds.Height > far.Bounds.Height &&
            NbaPoseHeight.Estimate(court, near, 16d / 9) is > 6.5 and < 6.7 &&
            NbaPoseHeight.Estimate(court, far, 16d / 9) is > 6.9 and < 7.1, "Confused zoom with height.");
        far.Keypoints[13] = default;
        Check(!NbaPoseHeight.Estimate(court, far, 16d / 9).HasValue, "Measured a missing leg.");
        var read = new NbaCourtRead();
        var p = new CourtPoint(0, 20);
        var guard = new CourtPoint(0, 16);
        for (int i = 0; i < 3; i++)
        {
            read.Observe(i * .1, p, default, [guard], 6.6, new Dictionary<CourtPoint, double> { [guard] = 7 });
            Check(read.TallerDefender == (i == 2), "Matchup requires repeated readings.");
        }
        read.Observe(.4, p, default, [new(6, 18)]);
        Check(!read.TallerDefender, "Height transferred on a switch.");
        foreach (bool taller in new[] { true, false })
        {
            var play = new NbaShotCreation(new());
            NbaAutopilotDecision Approach(int i)
            {
                var foot = new CourtPoint(0, 18 + i * .4);
                return play.Decide(1 + i * .1, Three, new(0, 25), default, [foot], true, 0, 16, default, .6,
                    observation: new(6.6, new Dictionary<CourtPoint, double> { [foot] = taller ? 7 : 6.2 }));
            }
            Approach(0);
            Approach(1);
            var shot = Approach(2);
            Check(shot.TriggerAutoGreen == !taller && shot.HoldScreen == taller,
                $"Failed to account for the closing matchup: {shot}.");
        }
    }
}
