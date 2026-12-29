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
        MarkerPosition();
        CornerPreference();
        CornerFootwork();
        Corners();
        CornerRuns();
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

    private static void CornerPreference()
    {
        var settings = new ShotCreationSettings();
        Check(settings.CornerThreePreference == 25, "Existing profiles should default to a lower corner preference.");
        using var patch = System.Text.Json.JsonDocument.Parse("""{"cornerThreePreference":65}""");
        Check(settings.Merge(patch.RootElement).CornerThreePreference == 65, "Corner preference was not saved.");
        foreach (int invalid in new[] { -1, 101 })
        {
            using var bad = System.Text.Json.JsonDocument.Parse($$"""{"cornerThreePreference":{{invalid}}}""");
            try { settings.Merge(bad.RootElement); throw new Exception("Invalid corner preference accepted."); }
            catch (InvalidDataException) { }
        }
        foreach (bool mine in new[] { true, false })
        {
            var play = new NbaShotCreation(settings);
            var top = play.Decide(1, Three, new(0, 25.5), default, [new(0, 23)], mine, 1, 16, default, .6);
            Check(top.Target is { } p && !play.Lines.InCorner(p) && play.Corner is null,
                $"The default still bypassed a nearby perimeter option: {top}.");
            play.Reset();
            var sprint = play.Decide(1, Three, new(0, 28), new(0, -22), [new(0, 22)], mine, 1, 16, default, .6);
            Check(sprint.Target is { } arc && !play.Lines.InCorner(arc) && play.Corner is null,
                "Sprinting eliminated every arc option.");
            var off = new NbaShotCreation(new() { CornerThreePreference = 0 });
            foreach (int clock in new[] { 17, 1 })
            {
                var leave = off.Decide(2, Three, new(-23.8, 3.5), default, [], mine, 1, clock, default, .6);
                Check(!leave.TriggerAutoGreen && leave.Target is { } wing && !off.Lines.InCorner(wing) &&
                    off.Corner is null, $"Disabled corner was selected: {leave}.");
            }
            Check(off.Decide(3, Three, new(0, 25.5), default, [], true, 1, 17, default, .6).TriggerAutoGreen,
                "Disabling corners blocked the top of the arc.");
            Check(off.Decide(4, NbaMidRangeGoal.Kind, new(18, 3), default, [], true, 1, 17, default, .6).TriggerAutoGreen,
                "Corner preference changed a mid-range goal.");
        }
    }

    private static void CornerFootwork()
    {
        foreach (int sign in new[] { -1, 1 })
        {
            CourtPoint At(double x) => new(sign * x, 3.5);
            var court = ProjectedCourt.From(new(.5, .25, .022), 16d / 9)!.Value;
            var gauge = court.OnScreen(new(sign * 23.8, 5.5));
            var joints = new VisionKeypoint[17];
            VisionKeypoint Ankle(double x, double depth)
            {
                var p = court.OnScreen(new(sign * x, depth));
                return new(p.X, p.Y - .08 * .17, .9);
            }
            joints[15] = Ankle(22.4, 2.8);
            joints[16] = Ankle(23.95, 4.2);
            var pose = new VisionPersonPose(new(gauge.X - .04, gauge.Y - .195, .08, .17), .8, joints);
            int edge = sign < 0 ? NbaCourtLines.LeftCorner : NbaCourtLines.RightCorner;
            var lines = new NbaCourtLines(null, 1 << edge, 0);
            var detected = NbaCornerFeet.Observe(court, lines, At(23.8), gauge, pose);
            Check(detected.Left is { } left && Math.Abs(left.Across - sign * 22.4) < .01 &&
                detected.Right is { } right && Math.Abs(right.Out - 4.2) < .01 &&
                !detected.Clear(lines, At(23.8), default), "Projected the inside ankle onto the wrong side.");
            joints[15] = Ankle(23.1, 2.8);
            Check(NbaCornerFeet.Observe(court, lines, At(23.8), gauge, pose).Clear(lines, At(23.8), default) &&
                !NbaCornerFeet.Observe(court, default, At(23.8), gauge, pose).Clear(default, At(23.8), default) &&
                !NbaCornerFeet.Observe(court, lines, At(23.8), null, pose).Clear(lines, At(23.8), default),
                "Release did not require the gauge and evidence on the shooting side.");
            var play = new NbaShotCreation(new() { CornerThreePreference = 100 });
            NbaAutopilotDecision Try(double time, double x, NbaCornerFeet feet = default, int clock = 15,
                double drift = 0) => play.Decide(time, Three, At(x), default, [], true, 1, clock, default, .6,
                    observation: new(Feet: feet), momentum: new CourtPoint(sign * drift, 0));
            // 1:22, 6:06 and 9:15 in the 12/28 Street Kings recording.
            foreach (double x in new[] { 22.59, 22.84, 23.34 })
            {
                var fix = Try(1, x, clock: 1);
                Check(!fix.TriggerAutoGreen && fix.StickX * sign >= .2 && fix.StickY == 0,
                    $"Did not step clear of a recorded corner two at {x}.");
            }
            Check(!Try(1.1, 23.8, new(At(22.1), At(24.1)), 1).TriggerAutoGreen &&
                !Try(1.2, 23.8, new(null, At(22.2))).TriggerAutoGreen &&
                !Try(1.3, 23.8, new(At(23.1), At(24.8))).TriggerAutoGreen,
                "Missed the inside shoe, lone visible ankle or sideline.");
            Check(!Try(1.4, 23.8, drift: -.35).TriggerAutoGreen, "Coasted across the corner safety margin.");
            Check(Try(1.5, 23.8, new(At(23.1), At(24))).TriggerAutoGreen &&
                Try(1.6, 23.8).TriggerAutoGreen, "Rejected a set stance with room for both feet.");
            var obscured = new NbaCornerFeet(null, null, true);
            Check(!Try(1.7, 23.8, obscured).TriggerAutoGreen, "Shot without a reliable stripe.");
            var escape = Try(3.5, 23.8, obscured);
            Check(!escape.TriggerAutoGreen && escape.Target is { } wing && !play.Lines.InCorner(wing),
                "Stuck on a hidden corner line.");
            Check(Try(3.6, 23.8).TriggerAutoGreen, "A clean stance remained locked out after reacquisition.");
            var gate = new NbaReleaseCheck();
            bool Confirm(double t, double x = 23.8) => gate.Confirm(t, Three, At(x), default, .6, 27.5);
            Check(!Confirm(1) && !Confirm(1.08) && Confirm(1.16), "Corner plant was not sustained.");
            gate.Reset();
            Check(!Confirm(2) && !Confirm(2.08, 24.05) && !Confirm(2.17, 23.3) && !Confirm(2.5),
                "Accepted inward drift or stale observations.");
        }
    }

    private static void Corners()
    {
        var settings = new ShotCreationSettings { CornerThreePreference = 100 };
        var creation = new NbaShotCreation(settings);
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
                run.Target is { } dest && sign * dest.Across is > 23.55 and < 24 && dest.Length < 24.2 &&
                sign * run.StickX > .3 && run.StickY > .3 && !run.TriggerAutoGreen && !run.HoldScreen,
                $"Wrong corner or action {run}.");
            var target = run.Target!.Value;
            Check(Frame(3.1, top, mine, [new(0, 23)]).Target == target, "Changed sides on a dropped pose.");
            Check(Frame(4, target, false, [occupied]) is { StickX: 0, StickY: 0, TriggerAutoGreen: false },
                "Left an empty corner while waiting for the catch.");
            Check(Frame(4.1, target, true, [occupied]).TriggerAutoGreen, "Did not take the open corner catch.");
        }
        creation.Reset();
        CourtPoint beside = new(18, 6);
        Check(Frame(4.2, beside, true, [new(14, 6)]).Target is { Across: > 22 } &&
            Frame(4.3, beside, true, [new(14, 6), right]).Target is { Across: > 22 },
            "One misplaced body turned a finished corner run around.");
        Check(Frame(4.4, beside, true, [new(14, 6)], clock: 6).Target is { Across: > 22 },
            "Left the corner because the clock ran low.");
        var covered = Frame(5.1, new(22.7, 3.5), true, [right]);
        Check(covered.Target is not { Across: < -22 }, "Crossed the baseline for the other corner when covered.");
        creation.Reset();
        var route = Frame(4.5, top, true, [left, new(0, 22)]);
        var wing = Frame(4.9, new(19, 17), true, [left]);
        Check(route.Target is { Across: > 22 } && wing.Target == route.Target && !wing.TriggerAutoGreen,
            "Abandoned the corner cut in a brief wing opening.");
        var planner = new NbaAutopilotPlanner(shotSelection: ShotSelection.ThreePoint, options: settings);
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
        Check(adjusted.Target is { Across: > 23.8 and < 24 } point && creation.Lines.Eligible(Three, point, .6),
            "Ignored the measured corner boundary.");
    }

    // The game draws the gauge on the floor about 2.7 ft in front of the shoes.
    // Lifting it straight up the picture moved corner twos outward, and stopping
    // 1.5 ft short of the shoes read every shot at the arc a foot too long.
    private static void MarkerPosition()
    {
        var court = ProjectedCourt.From(new(.5, .2, .02), 16d / 9)!.Value;
        foreach (int side in new[] { -1, 1 })
        foreach (double across in new[] { 21.8, 23.3 })
        foreach (double depth in new[] { 0.0, 4, 8 })
        {
            var gauge = court.OnScreen(new(side * across, depth + 2.7));
            var feet = NbaLiveAutopilotSession.MarkerFeet(court, gauge);
            Check(Math.Abs(feet.Across - side * across) < .05 && Math.Abs(feet.Out - depth) < .05,
                $"Corner feet at {across}, {depth} were read at {feet}.");
            Check(OffensiveCourt.Eligible(Three, feet, .6) == across > 23, $"Wrong side of the corner line at {feet}.");
        }
        // Gauge position at the release, the painted line there and the
        // distance the game reported, from thirteen Street Kings shots.
        (double Across, double Out, double Line, double Feet)[] shots =
        [
            (4.3, 27.5, 23.3, 25.17), (-11.7, 23.9, 23.4, 23.92), (-5.9, 27.9, 23.3, 26), (4.3, 24.8, 23.3, 22.5),
            (-10.4, 24.0, 23.4, 23.92), (18.4, 19.6, 23.7, 24.33), (-12.4, 22.8, 23.5, 23.92), (15.0, 20.1, 23.6, 21.83),
            (-.5, 26.5, 23.3, 23.92), (9.0, 26.1, 23.4, 25.08), (-3.4, 26.9, 23.3, 24.58), (9.2, 25.8, 23.4, 24.75),
            (-.7, 26.4, 23.3, 23.92),
        ];
        double error = 0;
        foreach (var shot in shots)
        {
            var feet = NbaLiveAutopilotSession.MarkerFeet(court, court.OnScreen(new(shot.Across, shot.Out)));
            error += (feet.Length - shot.Feet) / shots.Length;
            Check(feet.Length > shot.Line == shot.Feet > 23, $"A {shot.Feet:F1} ft shot was read at {feet.Length:F1}.");
        }
        Check(Math.Abs(error) < .3, $"Shots at the arc were read {error:F2} ft too far from the rim.");
    }

    // Close the loop around a player who answers the stick late and keeps
    // moving for about .3 s after it is released, as measured in Street Kings.
    private static void CornerRuns()
    {
        CourtPoint[] starts = [new(0, 26), new(7, 24), new(12, 18), new(17, 9), new(21, 14), new(19, 1), new(24.6, -3.5), new(26, 1)];
        int runs = 0, shots = 0;
        var corners = new int[101];
        double clocks = 0;
        var problems = new List<string>();
        foreach (int preference in new[] { 0, 25, 100 })
        foreach (int hz in new[] { 12, 30 })
        foreach (int side in new[] { -1, 1 })
        for (int n = 0; n < starts.Length; n++)
        for (int seed = 0; seed < 4; seed++)
        {
            string name = $"{preference}%, {hz} Hz, side {side}, start {starts[n]}, seed {seed}";
            var planner = new NbaAutopilotPlanner(shotSelection: ShotSelection.ThreePoint,
                options: new() { CornerThreePreference = preference });
            var random = new Random(seed * 100 + n);
            double Noise() => (random.NextDouble() - .5) * .7;
            CourtPoint at = new(starts[n].Across * side, starts[n].Out), v = default;
            var guard = at - at.Unit() * 3;
            var sent = new Queue<CourtPoint>(Enumerable.Repeat(default(CourtPoint), 18));
            bool entered = Math.Abs(at.Across) < 25;
            var gate = new NbaReleaseCheck();
            bool shot = false;
            runs++;
            for (int frame = 0; frame < 15 * hz && !shot; frame++)
            {
                double t = 1 + frame / (double)hz;
                var seen = new CourtPoint(at.Across + Noise(), at.Out + Noise());
                var d = planner.Decide(t, NbaAutopilotPhase.OurBall, true, 1, 16 - frame / hz, seen, [guard]);
                if (d.TriggerAutoGreen)
                {
                    if (gate.Confirm(t, Three, seen, default, .6, 27.5))
                    {
                        shot = true;
                        shots++;
                        if (planner.Creation.Lines.InCorner(seen)) corners[preference]++;
                        clocks += 16 - frame / (double)hz;
                        if (OffensiveCourt.Clearance(Three, at) < .1)
                            problems.Add($"Shot on or inside a line at {at}: {name}");
                        if (planner.Creation.Lines.InCorner(seen) &&
                            (preference == 0 || planner.Creation.Lines.ThreeGap(at) < 1.15))
                            problems.Add($"Unsafe or disabled corner at {at}: {name}");
                    }
                }
                else gate.Reset();
                var stick = d.TriggerAutoGreen ? default : new CourtPoint(d.StickX, -d.StickY);
                if (stick.Length < .2) stick = default;
                for (int i = 0; i < 60 / hz; i++)
                {
                    sent.Enqueue(stick);
                    var want = sent.Dequeue() * 13;
                    v += (want - v) * (want.Length < v.Length ? .11 : .045);
                    at += v * (1 / 60.0);
                    var spot = at - at.Unit() * 5;
                    if ((spot - guard).Length > .15) guard += (spot - guard).Unit() * .14;
                    bool inside = Math.Abs(at.Across) < 25 && at.Out > -5.25;
                    if (entered && !inside)
                    {
                        problems.Add($"Ran out of bounds at {at}: {name}");
                        entered = false;
                    }
                    else entered |= inside && frame > 2 * hz;
                }
            }
            if (!shot) problems.Add($"Never found a three: {name}");
        }
        Console.WriteLine($"Corner runs: {shots} of {runs} shot, {clocks / Math.Max(1, shots):0.0} s left on average, {problems.Count} problems.");
        Console.WriteLine($"Corner shots per {runs / 3} runs at 0%, 25%, 100%: {corners[0]}, {corners[25]}, {corners[100]}.");
        Check(corners[0] == 0 && corners[25] > 0 && corners[25] < corners[100], "Corner preference did not change the shot mix.");
        Check(problems.Count == 0, string.Join('\n', problems.Take(12)));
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
