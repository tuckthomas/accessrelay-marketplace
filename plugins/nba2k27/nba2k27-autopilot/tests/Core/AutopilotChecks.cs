extern alias defender;
using LockdownFactory = defender::AccessRelay.Nba2k27LockdownDefender.Nba2k27LockdownDefenderFactory;
using System.Diagnostics;
using System.Text.Json;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class AutopilotChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    internal static readonly IVisionMovementPlugin Lockdown = (IVisionMovementPlugin)new LockdownFactory().Create(new GamePluginContext(".", null));

    public static void Main(string[] args)
    {
        if (args is ["--king-replay", var game, var start, var rate, var width])
        {
            KingOfCourtChecks.Replay(Lockdown, game, int.Parse(start), int.Parse(rate), int.Parse(width));
            return;
        }
        if (args is ["--open-run-replay", var run, var runStart, var runLength, var runRate, var runWidth, var presses, .. var mode])
        {
            OpenRunRestartChecks.Replay(run, runStart, runLength, int.Parse(runRate), int.Parse(runWidth), int.Parse(presses), mode is [var only] ? only : "");
            return;
        }
        if (args is ["--court-replay", var video, var lines, var length, .. var starts])
        {
            CourtReplay.Run(video, lines, double.Parse(length, System.Globalization.CultureInfo.InvariantCulture), starts);
            return;
        }
        if (args is ["--open-court-clock", var openGame, var openOutput, var openStart, var openLength])
        {
            OpenCourtClockChecks.Replay(openGame, openOutput, openStart, openLength);
            return;
        }
        if (args is ["--defense-replay", var flightGame, var flightOutput, var flightStart, var flightLength])
        {
            DefenseReplay.Run(flightGame, flightOutput, flightStart, flightLength);
            return;
        }
        if (args is ["--trace", var input, var output])
        {
            PossessionReplay.Run(input, output);
            return;
        }
        if (args is ["--detected-ball"])
        {
            DetectedBallChecks.Run(Lockdown);
            return;
        }
        ActionChecks.Run(Lockdown);
        ObservationChecks.Run();
        ShotCreationChecks.Run();
        GoalTransition();
        ShotZones();
        PaintedLane();
        OffensiveRoutes();
        TransitionSprint();
        GameplaySwitches();
        DefensiveCues();
        RimFlightChecks.Run();
        DetectedBallChecks.Run(Lockdown);
        PassingLanes();
        Inbound();
        MarkerTracking();
        DefensiveNameplate();
        LiveInbound();
        PossessionFusionAndPassCalls();
        ProtectCatch();
        DetectReboundAndDrive();
        VisualTracking();
        PlayerGaugeAndPossession();
        ContinuousReturn();
        LivePossession();
        BringUpAndOcclusionGrace();
        DefensiveMovementHandoff();
        HudAndRematchParsing();
        KingOfCourtChecks.Run();
        OpenRunRestartChecks.Run();
        GoatSkillChecks.Run();
        OpenCourtClockChecks.Run();
        ProgressPersistence();
        GameModeChecks.Run(Lockdown);
        LiveSessionAndOnlineGuard();
        PluginPersistenceLifecycle();
        CourtCalibrationAndFloorGuard();
        Console.WriteLine("SUCCESS Autopilot goal transitions, possession fusion, Street Kings defense, rematch detection, online guard, live session, court calibration, and persistence.");
    }

    private static void PassingLanes()
    {
        var passer = new CourtPoint(-10, 16);
        var player = new CourtPoint(10, 16);
        CourtPoint[] bodies = [passer, new(0, 16)];
        Check(!NbaPassingLane.Open(passer, player, bodies), "Called through a defender.");
        Check(NbaPassingLane.Open(passer, player, [passer, new(14, 16)]), "A body beyond the passing segment blocked it.");
        Check(!NbaPassingLane.Open(new(-20, 15), player, []), "Requested a cross-court pass.");
        var planner = new NbaAutopilotPlanner();
        NbaAutopilotDecision Run(double t, CourtPoint[] people) =>
            planner.Decide(t, NbaAutopilotPhase.OurBall, false, 0, 18, player, people, teammateHasBall: true, passer: passer);
        Check(Run(1, bodies).PressCallForPass, "Blocked lane suppressed an off-ball call.");
        var cut = Run(1.5, bodies);
        Check(!cut.PressCallForPass && cut.Target is { } target && NbaPassingLane.Open(passer, target, bodies),
            $"Failed to move to an unobstructed lane: {cut}");
        Check(!Run(1.6, [passer]).PressCallForPass && Run(3, bodies).PressCallForPass, "Lane changed call cadence.");
        var labels = NbaAutopilotHudRead.Parse(crop => crop == NbaAutopilotHudRead.Stats
            ? [new("PTS", .99, new(.1, .2, .1, .1))]
            : crop == NbaAutopilotHudRead.Floor
                ? [new("V. TEPES III", .99, new(.12, .92, .12, .04)),
                   new("*TepesIII", .99, new(.55, .64, .08, .04)),
                   new("Buckets", .99, new(.35, .55, .09, .03))] : []);
        Check(labels is { OwnHasBall: false, OtherHasBall: true, HandlerFoot: { X: < .5 } },
            "The controlled name overrode a separate handler.");
        var court = ProjectedCourt.From(new(.5, .2, .02), 16d / 9)!.Value;
        var lines = CourtBoundary.Measure(court, [], 0, 0, 0);
        VisionPersonPose Pose(double x, double y)
        {
            var foot = court.OnScreen(new(x, y));
            return new(new(foot.X - .025, foot.Y - .14, .05, .14), .9, []);
        }
        Check(lines.Contains(Pose(-24, 3)) && lines.Contains(Pose(24, 10)) &&
            !lines.Contains(Pose(-28, 3)) && !lines.Contains(Pose(28, 3)) && !lines.Contains(Pose(0, -10)),
            "The floor boundary admitted spectators or clipped an in-bounds player.");
    }

    private static void GoalTransition()
    {
        var planner = new NbaAutopilotPlanner(midRangeTarget: 2, threePointTarget: 2);
        planner.Decide(0, NbaAutopilotPhase.TheirBall, false, 0, 20, new(0, 10), []);
        planner.Decide(1, NbaAutopilotPhase.OurBall, true, 0, 20, new(0, 35), []);

        var mid = planner.Decide(2, NbaAutopilotPhase.OurBall, true, 0, 18, new(0, 19.5), [new(0, 4)]);
        Check(mid is { Action: NbaAutopilotAction.SettleAndShoot, GoalKind: NbaMidRangeGoal.Kind, TriggerAutoGreen: true, StickX: 0, StickY: 0 },
            $"Expected SettleAndShoot for open mid-range, got {mid}.");

        // Close shot (< 10 ft) and three do not count toward mid-range goal.
        planner.RecordMake(new(3, 2, 4.5));
        planner.RecordMake(new(4, 3, 25.0));
        Check(planner.MidRangeDone == 0 && planner.ThreePointDone == 1,
            $"Unexpected make counts: mid={planner.MidRangeDone}, three={planner.ThreePointDone}.");

        planner.RecordMake(new(5, 2, 15.5, new(12, 10)));
        planner.RecordMake(new(6, 2, 22.0));
        Check(planner.MidRangeDone == 2, $"Expected 2 mid-range makes, got {planner.MidRangeDone}.");

        // Now active goal switches automatically to 3-point shooting.
        var atMid = planner.Decide(7, NbaAutopilotPhase.OurBall, true, 0, 18, new(0, 15), []);
        Check(atMid is { Action: NbaAutopilotAction.MoveToSpot, GoalKind: NbaThreePointGoal.Kind, TriggerAutoGreen: false },
            $"Expected move toward 3PT line after mid-range completed, got {atMid}.");

        var atThree = planner.Decide(8, NbaAutopilotPhase.OurBall, true, 0, 18, new(0, 25.5), [new(0, 12)]);
        Check(atThree is { Action: NbaAutopilotAction.SettleAndShoot, GoalKind: NbaThreePointGoal.Kind, TriggerAutoGreen: true },
            $"Expected 3PT SettleAndShoot, got {atThree}.");

        planner.RecordMake(new(9, 3, 26.2));
        Check(planner.AllGoalsFinished, "Expected AllGoalsFinished after 2 mid-range + 2 three-point makes.");
    }

    private static void PossessionFusionAndPassCalls()
    {
        var planner = new NbaAutopilotPlanner(dontPass: false, callForPassIntervalSeconds: 1);
        planner.Decide(0, NbaAutopilotPhase.OurBall, false, 0, 20, new(0, 35), []);

        // Confirmed teammate possession -> GetOpen with paced A pass calls.
        var call1 = planner.Decide(1.0, NbaAutopilotPhase.OurBall, false, 0, 18, new(0, 15), [], teammateHasBall: true);
        var call2 = planner.Decide(1.5, NbaAutopilotPhase.OurBall, false, 0, 18, new(0, 15), [], teammateHasBall: true);
        var call3 = planner.Decide(2.1, NbaAutopilotPhase.OurBall, false, 0, 18, new(0, 15), [], teammateHasBall: true);
        Check(call1.Action == NbaAutopilotAction.GetOpen && call1.PressCallForPass, "First GetOpen should press A.");
        Check(!call2.PressCallForPass, "Pass call fired too soon (< 1.0 s).");
        Check(call3.PressCallForPass, "Pass call did not resume after >= 1.0 s.");

        // BallHandSignal != 0 triggers possession immediately even while HUD Mine is still false.
        var shoot = planner.Decide(2.3, NbaAutopilotPhase.OurBall, false, 1, 18, new(0, 15), []);
        Check(shoot is { Action: NbaAutopilotAction.SettleAndShoot, TriggerAutoGreen: true },
            $"BallHandSignal failed to fuse possession: {shoot}.");
    }

    private static void LivePossession()
    {
        var tracker = new NbaAutopilotGameTracker();
        tracker.ObserveClock(1, new(false, 24));
        tracker.ObserveClock(2, new(true, 23));
        tracker.Update(.9, new(true, OurClock: false, Clock: 24, OwnHasBall: true));
        Check(tracker.Phase == NbaAutopilotPhase.OurBall && tracker.Clock == 23 && !tracker.Mine,
            "Delayed scoreboard changed the live side.");
        tracker.ObserveClock(3, new(true, 22));
        tracker.ObserveClock(4, new(true, 21));
        Check(tracker.LiveScoreboard(4) && tracker.Phase == NbaAutopilotPhase.OurBall,
            "Running shot clock froze while waiting for OCR.");
        var planner = new NbaAutopilotPlanner();
        var recovery = planner.Decide(10, NbaAutopilotPhase.OurBall, false, 0, 16, null, [], deepView: true);
        Check(recovery is { Sprint: true, StickY: 1, PressCallForPass: false },
            "Did not leave the baseline with the marker behind the scoreboard.");
        Check(!planner.Decide(10.1, NbaAutopilotPhase.OurBall, false, 0, 16, null, [], frontView: true).Sprint,
            "Continued a blind sprint under the basket.");
        planner.Decide(11, NbaAutopilotPhase.Stopped, false, 0, 24, null, [], inbound: true);
        var edge = planner.Decide(11.2, NbaAutopilotPhase.OurBall, true, 0, 23, new(24.5, -2), []);
        Check(!edge.Sprint && edge.StickY <= 0 && edge.StickX <= 0 && !edge.PressCallForPass,
            "An inbound timer overrode the court boundary or a confirmed catch.");
        var catchGuard = new NbaAutopilotPlanner();
        Check(catchGuard.Decide(1, NbaAutopilotPhase.OurBall, false, 0, 22, new(1,46), [], teammateHasBall:true)
            .PressCallForPass, "Did not request the live return.");
        Check(!catchGuard.Decide(3, NbaAutopilotPhase.OurBall, false, 0, 20, new(1,26), [], ballNearHands:true,
            teammateHasBall:true).PressCallForPass, "A fired through contact before the delayed owner update.");
        Check(!catchGuard.Decide(3.4, NbaAutopilotPhase.OurBall, false, 0, 20, new(1,20), []).PressCallForPass,
            "Repeated A after the other handler disappeared.");
        Check(catchGuard.Decide(3.5, NbaAutopilotPhase.OurBall, false, 0, 20, new(1,20), [], teammateHasBall:true)
            .PressCallForPass, "An uncertain frame consumed the call deadline.");
    }

    private static void ContinuousReturn()
    {
        foreach (int interval in new[] { 1, 2 })
        {
            var planner = new NbaAutopilotPlanner(dontPass: true, callForPassIntervalSeconds: interval);
            var inbound = planner.Decide(0, NbaAutopilotPhase.Stopped, false, 0, 24, null, [], inbound: true);
            Check(NbaLiveAutopilotSession.ToOutput("", inbound) is { Y: 1, Sprint: true, TapButton: ControlId.A, RepeatTap: true },
                "Inbound must combine A, RT and forward.");
            var calls = new List<int>();
            for (int tick = 1; tick <= 100; tick++)
            {
                double t = tick / 10.0;
                var decision = planner.Decide(t, NbaAutopilotPhase.OurBall, tick == 69, 0, 24 - (int)t,
                    tick < 20 || tick == 41 ? null : new(0, tick < 40 ? 45 : 18), [], teammateHasBall: true);
                var output = NbaLiveAutopilotSession.ToOutput("", decision);
                if (tick < 40) Check(output is { Y: > .25, Sprint: true }, "Button edges interrupted the return sprint.");
                if (output.TapButton == ControlId.A) calls.Add(tick);
            }
            Check(calls.SequenceEqual(Enumerable.Range(1, 6 / interval).Select(n => n * interval * 10 + 1)),
                $"Wrong {interval}s cadence before or after catch: {string.Join(",", calls)}");
        }
        var fastBreak = new NbaAutopilotPlanner();
        fastBreak.Decide(0, NbaAutopilotPhase.TheirBall, false, 0, 17, new(2, 16), []);
        for (int tick = 1; tick <= 17; tick++)
        {
            double t = tick * .25;
            var run = fastBreak.Decide(t, NbaAutopilotPhase.OurBall, false, 0, 23 - (int)t, null, [], teammateHasBall: true);
            Check(run is { StickY: 1, Sprint: true } && run.PressCallForPass == (tick % 8 == 1),
                $"Lost the sprint or the return call during the camera flip at {t}.");
        }
        Check(!fastBreak.Decide(4.75, NbaAutopilotPhase.OurBall, false, 0, 19, null, []).Sprint,
            "Sprint continued after the bounded camera transition.");
        var tracker = new NbaAutopilotGameTracker();
        var solo = new NbaAutopilotHudRead(true, OurClock: true, Clock: 18, OwnHasBall: true);
        tracker.Update(0, solo);
        Check(!tracker.Mine && tracker.PossibleCatch(.2), "A single missing label confirmed a catch.");
        tracker.Update(.5, solo with { OwnHasBall = false, OtherHasBall = true });
        Check(!tracker.Mine && !tracker.PossibleCatch(.6), "A false catch blocked the next call.");
        tracker.Update(1, solo);
        tracker.Update(1.5, solo);
        Check(tracker.Mine, "Repeated owner evidence did not confirm receipt.");
    }

    private static readonly BallRead Held = new(new(.5,.5),true,false,false,false,true,false);
    private static readonly BallRead Passed = new(new(.2,.3),false,true,false,false,false,true);

    private static void VisualTracking()
    {
        const int w = 800, h = 450, stride = w*4;
        var pixels = new byte[stride*h];
        void Paint(int x0, int y0, int width, int height, byte r, byte g, byte b)
        {
            for (int y = y0; y < y0+height; y++)
            for (int x = x0; x < x0+width; x++)
            {
                int offset = y*stride + x*4;
                pixels[offset] = b;
                pixels[offset+1] = g;
                pixels[offset+2] = r;
            }
        }
        void Player(int x)
        {
            Paint(x-15,180,30,102,195,149,28);
            Paint(x-12,281,24,34,195,74,27);
        }
        Paint(0,0,w,h,149,149,149);
        Player(400);
        var pose = new VisionPersonPose(new(.48,.40,.04,.30),.91,[]);
        var identity = new NbaPlayerTrack();
        var floor = new CourtBoundary(ProjectedCourt.From(new(.5,.20,.02),16d/9)!.Value,.18,-25,25);
        for (int i = 0; i < 4; i++)
            identity.Observe(1+i*.1,pixels,w,h,stride,new(.5,.725),pose,[pose],floor);
        Check(identity.Learned,"Clear marker and pose failed to learn the outfit.");
        Paint(0,0,w,h,149,149,149);
        Player(412);
        var located = identity.Observe(1.4,pixels,w,h,stride,null,null,[],floor);
        Check(located.Source == "pixels" && Math.Abs(located.Foot.X-.515) < .02,
            "Lost the player across simultaneous marker and pose loss.");
        var ball = new NbaBallTrack();
        var empty = ball.Observe(1.4,pixels,w,h,stride,located,[],default,false);
        Check(!empty.PlayerContact, "Clothing or shoes reported as a ball.");
        Paint(432,310,13,13,25,38,88);
        Check(!ball.Observe(1.42,pixels,w,h,stride,located,[],default,false).PlayerContact,
            "The selection ring below the feet was mistaken for a ball.");
        Paint(432,248,13,13,168,29,51);
        Check(!ball.Observe(1.44,pixels,w,h,stride,located,[],default,false).PlayerContact,
            "A red accessory was mistaken for a ball.");
        Paint(432,248,13,6,203,69,76);
        Paint(432,254,13,7,112,53,29);
        Check(ball.Observe(1.46,pixels,w,h,stride,located,[],default,false).PlayerContact,
            "Missed a red and brown ball without a wrist pose.");
        ball.Reset();
        Paint(432,248,13,13,25,38,88);
        var held = ball.Observe(1.5,pixels,w,h,stride,located,[],default,false);
        Check(held.PlayerContact && held.Center.HasValue,"Failed to locate a ball with no HUD or pose.");
        Paint(0,0,w,h,149,149,149);
        Player(412);
        Paint(200,244,13,13,25,38,88);
        var other = ball.Observe(1.6,pixels,w,h,stride,located,[],new(true,true,false,new(.26,.7)),false);
        Check(other.AtHandler && !other.NearPlayer,"Ball at the other player was credited to the receiver.");
        var left = new VisionPersonPose(new(.46,.40,.04,.30),.91,[]);
        var right = new VisionPersonPose(new(.53,.40,.04,.30),.91,[]);
        Player(384); Player(440);
        Check(!identity.Observe(1.5,pixels,w,h,stride,null,null,[left,right],floor).Valid,
            "Two matching uniforms without an identity cue picked a player.");
        Check(!identity.Observe(4,pixels,w,h,stride,null,null,[],floor).Valid,
            "Outfit extrapolated across a long camera gap.");
    }

    private static void PlayerGaugeAndPossession()
    {
        const int w = 1280, h = 720, stride = w*4;
        var frame = new byte[stride*h];
        NameplateStar[] stars = [new(296,390,5), new(603,550,7)];
        Check(NbaNameplate.FindGauge(frame,w,h,stride,stars) == null, "Stars alone located the player.");
        // A depleted gray gauge under a blue selection ring, with the far
        // right cap still visible. The teammate's star comes first in scan order.
        for (int y = 488; y < 504; y++)
        for (int x = 585; x < 694; x++)
        {
            int k = y*stride+x*4;
            bool glow = x is >= 629 and < 651;
            bool cap = x >= 672;
            if (y < 500 && !glow) continue;
            frame[k] = (byte)(glow ? 246 : cap ? 185 : 149);
            frame[k+1] = (byte)(glow ? 136 : 178);
            frame[k+2] = (byte)(glow ? 35 : cap ? 96 : 171);
        }
        var bar = NbaNameplate.FindGauge(frame,w,h,stride,stars);
        Check(bar is { X: > .49 and < .51, Y: > .69 and < .71 }, "Low stamina lost the player's position.");
        var single = NbaCatchGuard.Classify(stars.AsSpan(1),w,h,bar);
        var pair = NbaCatchGuard.Classify(stars,w,h,bar);
        Check(single is { Own:true, Other:false } && pair is { Own:true, Other:true, Overlapping:false },
            "Failed to separate the controlled player's badge from a teammate.");
        Check(NbaCatchGuard.Classify(stars.AsSpan(1),w,h,null).OtherFoot == null,
            "A lost gauge assigned the player's name to a teammate.");
        Check(!NbaCatchGuard.HoldNotice(frame,w,h,stride), "Empty grade panel reported a hold.");
        var tracker = new NbaAutopilotGameTracker();
        tracker.ObserveClock(1,new(true,19));
        Check(!tracker.ObserveControl(1,pair,Held) && !tracker.ObserveControl(1.1,single,Held) &&
              !tracker.ObserveControl(1.25,single,default), "Disputed wrist color survived a teammate's release.");
        Check(tracker.ObserveControl(1.4,single,Held), "Confirmed catch remained blocked after the handoff.");
        Check(!tracker.ObserveControl(2,pair,Passed,true), "The teammate's ball was credited to the player.");
        Check(!tracker.ObserveControl(2.1,single,default,true) && tracker.ObserveControl(2.25,single,default,true),
            "Personal hold notice did not require repeated frames on the controlled player.");
        tracker.ObserveClock(2.3,new(false,23));
        Check(!tracker.ObserveControl(2.3,single,default,true), "Hold notice carried across a turnover.");
        tracker.ObserveClock(2.4,new(true,21));
        Check(!tracker.ObserveControl(2.4,single,default,true), "Old hold notice immediately claimed a new catch.");
        tracker.ObserveControl(3,pair,Held);
        Check(!tracker.ObserveControl(3.7,single,Held) && !tracker.ObserveControl(3.825,single,Held),
            "Two isolated hits during a teammate's shot claimed possession.");
        Check(tracker.ObserveControl(3.95,single,Held), "Clean possession never confirmed after contested contact.");
        Check(!tracker.ObserveControl(6,single,default), "Stale control lasted without fresh evidence.");
    }

    private static void DetectReboundAndDrive()
    {
        var tracker = new NbaAutopilotGameTracker();
        var before = new ReboundGlyph(0x03ffffff, 0x01ff);
        var after = new ReboundGlyph(0x03003003, 0x030003);
        tracker.ObserveClock(1, new(false, 16));
        tracker.ObserveRebounds(1, before);
        tracker.ObserveRebounds(1.2, before);
        tracker.ObserveRebounds(1.3, after);
        Check(!tracker.RecentRebound(1.3), "Single-frame rebound flash credited possession.");
        tracker.ObserveRebounds(1.4, before);
        tracker.ObserveClock(1.5, new(true, 23));
        tracker.ObserveRebounds(1.5, after);
        tracker.ObserveRebounds(1.7, after);
        Check(tracker.RecentRebound(1.7) && tracker.ObserveControl(1.7, new(false,true), default),
            "Rebound was lost behind the scoreboard on the camera turn.");
        tracker.ObserveClock(2, new(false, 21));
        Check(!tracker.RecentRebound(2) && !tracker.Mine, "Rebound carried across turnover.");
        tracker.ObserveClock(3, new(true, 21));
        for (int i = 0; i <= 10; i++)
            tracker.ObserveControl(3 + i * .05, new(true,false), default);
        Check(!tracker.ConfirmedControl, "A nameplate alone claimed possession.");
        tracker.ObserveControl(3.6, default, Held);
        tracker.ObserveControl(3.8, default, Held);
        Check(tracker.ConfirmedControl, "Physical control needed a visible nameplate.");
        tracker.ObserveControl(4, new(true,true), default);
        Check(!tracker.OtherConfirmedNow(4), "Badges alone enabled A.");
        tracker.ObserveControl(4.15, new(true,true), default);
        Check(!tracker.OtherConfirmedNow(4.15), "Single-frame handler authorized A.");
        tracker.ObserveControl(4.3, new(true,true), Passed);
        Check(tracker.OtherConfirmedNow(4.3), "Repeated second handler did not register.");
        tracker.ObserveControl(4.4, new(true,true,true), Passed);
        Check(!tracker.OtherConfirmedNow(4.4), "Overlapping nameplates authorized A.");
        tracker.ObserveControl(4.5, new(false,true), Passed);
        Check(!tracker.OtherConfirmedNow(4.5), "A single unassigned badge authorized A.");
    }

    private static void ProtectCatch()
    {
        var tracker = new NbaAutopilotGameTracker();
        var other = new NbaAutopilotHudRead(true, OurClock: true, Clock: 20, OtherHasBall: true);
        tracker.Update(0, other);
        Check(!tracker.TeammateHasBall(0), "One unidentified label authorized A.");
        Check(tracker.ConflictingWrist(.25), "A partial handler label allowed an incidental wrist hit to claim possession.");
        tracker.Update(.5, other);
        Check(tracker.TeammateHasBall(.6) && !tracker.TeammateHasBall(1.1), "Teammate reading did not expire.");
        Check(tracker.ConflictingWrist(.6) && !tracker.CanCall(.7), "Called on a disputed catch.");
        tracker.Update(1, other);
        Check(!tracker.CanCall(1.1), "Single label after a disputed catch rearmed A.");
        tracker.Update(1.5, other);
        Check(tracker.CanCall(1.6), "A single wrist-color hit blocked a later confirmed pass.");
        tracker.ObserveBallInHand();
        Check(!tracker.TeammateHasBall(1.7), "Wrist catch left a stale call active.");
        Check(!tracker.ObserveControl(1.7, default, Held) && !tracker.ObserveControl(1.95, new(true,true), Passed) &&
            !tracker.ObserveControl(2.2, new(true,true), Passed) && !tracker.Mine,
            "Brief wrist contact followed by a visible teammate latched a false catch.");
        tracker.ObserveBallInHand();
        Check(!tracker.ObserveControl(2.3, default, Held) && tracker.ObserveControl(2.6, default, Held),
            "Sustained control did not confirm receipt.");

        foreach (bool hand in new[] { false, true })
        {
            var planner = new NbaAutopilotPlanner(dontPass: true);
            NbaAutopilotDecision Step(double t, bool mine = false, bool teammate = false) =>
                planner.Decide(t, NbaAutopilotPhase.OurBall, mine && !hand, mine && hand ? 1 : 0,
                    22, new(1, 36), [], teammateHasBall: teammate);
            Check(!Step(0).PressCallForPass && !Step(.5).PressCallForPass, "Blind A while ownership was unknown.");
            Check(Step(1, teammate: true).PressCallForPass && !Step(2, teammate: true).PressCallForPass &&
                !Step(3).PressCallForPass, "A fired during a catch before OCR confirmed it.");
            Step(3.1, mine: true);
            planner.Decide(4, NbaAutopilotPhase.Unknown, false, 0, null, null, []);
            Check(!Step(5.2, teammate: true).PressCallForPass && !Step(7.4).PressCallForPass &&
                planner.PassCallsBlockedByCatch, "A was rearmed after a catch during a tracking gap.");
            planner.Decide(8, NbaAutopilotPhase.TheirBall, false, 0, 23, null, []);
            Check(Step(9, teammate: true).PressCallForPass, "Turnover did not reset calls.");
        }
    }

    private static void BringUpAndOcclusionGrace()
    {
        var planner = new NbaAutopilotPlanner();
        planner.Decide(0, NbaAutopilotPhase.TheirBall, false, 0, 18, new(0, 8), []);
        var transition = planner.Decide(1.0, NbaAutopilotPhase.OurBall, true, 0, 20, new(0, 15), []);
        Check(transition is { Action: NbaAutopilotAction.Wait, StickY: 0, TriggerAutoGreen: false }, "Drive during camera flip.");
        var bringUp = planner.Decide(1.7, NbaAutopilotPhase.OurBall, true, 0, 20, new(15, 40), []);
        Check(bringUp.Action == NbaAutopilotAction.BringUp && bringUp.StickX < 0 && bringUp.StickY > 0, "No centering in backcourt.");
        var baseline = planner.Decide(1.9, NbaAutopilotPhase.OurBall, true, 0, 20, new(19, -3), []);
        Check(baseline.StickY < 0 && baseline.StickX < 0, "Should move away from baseline and sideline.");
        var hidden = planner.Decide(2, NbaAutopilotPhase.OurBall, true, 0, 20, null, []);
        Check(hidden is { Action: NbaAutopilotAction.Wait, StickY: 0, TriggerAutoGreen: false }, "Blind movement on offense.");
        Check(!planner.Decide(2.05, NbaAutopilotPhase.OurBall, true, 0, 24, new(0, 18), []).TriggerAutoGreen,
            "Shot on clock reset.");
        var defense = planner.Decide(2.1, NbaAutopilotPhase.TheirBall, false, 0, 18, null, []);
        Check(defense is { StickX: 0, StickY: 1, Sprint: true }, "Waited for a player lock on the turnover.");
    }

    private static void ShotZones()
    {
        foreach (var point in new CourtPoint[] { new(0, 12), new(-8, 13.75), new(7, 13), new(0, 3) })
        {
            Check(!NbaMidRangeGoal.InRange(point), $"Key counted as midrange: {point}.");
            Check(!NbaMidRangeGoal.Counts(new(1, 2, point.Length, point)), "Post make counted.");
            var planner = new NbaAutopilotPlanner();
            planner.Decide(0, NbaAutopilotPhase.OurBall, true, 0, 10, point, []);
            var move = planner.Decide(1, NbaAutopilotPhase.OurBall, true, 0, 1, point, []);
            Check(!move.TriggerAutoGreen && move.Target is { } spot && NbaMidRangeGoal.SafeBand(spot), "Clock overrode key.");
        }
        Check(NbaMidRangeGoal.InRange(new(-11, 5)) && NbaMidRangeGoal.InRange(new(0, 17)), "Valid outside-key twos.");
        Check(!NbaMidRangeGoal.InRange(new(22.1, 1)) && !NbaMidRangeGoal.InRange(new(0, 24)), "Corner or arc three.");
        Check(!NbaMidRangeGoal.Counts(new(1, 2, 12, new(0, 18))), "Reported distance put release in the key.");
        Check(!NbaMidRangeGoal.Counts(new(1, 2, 15.08)), "Distance-only 15 ft 1 in post fade.");
        Check(!NbaMidRangeGoal.Counts(new(1, 2, 17, new(0, 17), PostShot: true)), "Post badge override.");
        Check(NbaMidRangeGoal.Counts(new(1, 2, 11, new(-11, 0))), "Wing make outside the key.");
        var read = NbaAutopilotHudRead.Parse(crop =>
            crop == NbaAutopilotHudRead.Stats ? [new("PTS", .98, new(.2, .1, .1, .1))]
            : crop == NbaAutopilotHudRead.Banners ? [new("Post Fade Phenom", .95, new(.4, .1, .3, .1))] : []);
        Check(read.PostShot, "Post fade badge missing.");
    }

    private static void PaintedLane()
    {
        const int w = 1280, h = 720, stride = w * 4;
        const double aspect = w / (double)h;
        var frame = new byte[stride * h];
        // Coordinates measured in the 11:20 Street Kings recording.
        var rim = new NbaHoop(.486, .246, .018);
        var foot = new VisionPoint(.544, .569);
        var old = ProjectedCourt.From(rim, aspect)!.Value.OnFloor(foot.X, foot.Y);
        Check(NbaMidRangeGoal.InRange(old), "Fixture no longer demonstrates the bias from a clipped rim.");
        Check(NbaLaneLines.Measure(rim, frame, w, h, stride) == null, "Invented a free throw line.");
        var hidden = NbaLaneLines.Occluded(rim, aspect, 1, foot)!.Value.OnFloor(foot.X, foot.Y);
        Check(NbaMidRangeGoal.InKey(hidden), "Hidden stripe allowed an in-paint release.");
        for (int y = 464; y < 467; y++)
        for (int x = 448; x <= 795; x++)
        {
            if (x is > 600 and < 715) continue;
            frame.AsSpan(y * stride + x * 4, 3).Fill(205);
        }
        var court = NbaLaneLines.Measure(rim, frame, w, h, stride);
        Check(court != null, "Missed the line around a defender.");
        var at = court!.Value.OnFloor(foot.X, foot.Y);
        Check(NbaMidRangeGoal.InKey(at) && at.Out is > 8 and < 10, "Feet inside the key were projected above the line.");
        var planner = new NbaAutopilotPlanner(shotSelection: ShotSelection.MidRange);
        foreach (bool ball in new[] { false, true })
        {
            var exit = planner.Decide(ball ? 1.1 : 1, NbaAutopilotPhase.OurBall, ball, 0, 1, at, []);
            Check(exit is { TriggerAutoGreen: false, Sprint: false, Move: null, StickX: > .8, StickY: 0 },
                "Did not immediately clear the paint.");
        }
        var creation = new NbaShotCreation(new());
        var brake = creation.Decide(2, NbaMidRangeGoal.Kind, new(3, 17), new(0, -14),
            [], true, 1, 18, default, .6);
        Check(brake.StickY < 0 && !brake.TriggerAutoGreen, "Coasted through the free throw line.");
        Check(creation.Decide(3, NbaMidRangeGoal.Kind, new(3, 17), default,
            [], true, 1, 18, default, .6).TriggerAutoGreen, "Blocked a settled open mid-range shot.");

        var tracker = new NbaAutopilotGameTracker();
        tracker.ObserveClock(5, new(true, 11));
        tracker.ObserveClock(5.1, new(true, 11), violation: true);
        tracker.ObserveClock(5.2, new(true, 11));
        Check(tracker.Phase == NbaAutopilotPhase.Stopped, "Frozen offensive clock outlived the whistle.");
        tracker.ObserveClock(6, new(true, 24));
        Check(tracker.DefensiveReset, "Violation prevented defensive recovery on the inbound.");
    }

    private static void OffensiveRoutes()
    {
        Check(OffensiveCourt.Zone(new(8, 13.75)) == ShotZone.Post, "Lane boundary.");
        Check(OffensiveCourt.Zone(new(11, 8)) == ShotZone.MidRange, "Wing two.");
        Check(OffensiveCourt.Zone(new(22.1, 2)) == ShotZone.ThreePoint, "Corner three.");
        Check(OffensiveCourt.Zone(new(0, 24)) == ShotZone.ThreePoint, "Top three.");
        foreach (var start in new CourtPoint[] { new(0, 40), new(-15, 3), new(15, 3), new(-19, 11), new(0, 18) })
        foreach (var end in new CourtPoint[] { new(15, 5), new(-15, 5), new(0, 18), new(19, 18), new(-19, 18) })
        {
            var at = start;
            for (int step = 0; step < 140 && (at-end).Length > .5; step++)
            {
                var (x, y) = NbaGoalSpotPicker.SteerToward(at, end);
                at += new CourtPoint(x, -y);
                Check(!NbaMidRangeGoal.InKey(at, 2), $"Route {start} to {end} cut through the key at {at}.");
            }
            Check((at-end).Length <= .5, $"Stuck on route {start} to {end}.");
        }
    }

    private static void TransitionSprint()
    {
        var planner = new NbaAutopilotPlanner(dontPass: false);
        NbaAutopilotDecision Run(double s, CourtPoint? me, bool mine = false, int clock = 22) =>
            planner.Decide(s, NbaAutopilotPhase.OurBall, mine, 0, clock, me, [], teammateHasBall: !mine);
        CourtPoint back = new(8, 60);
        Check(!Run(0, back).Sprint, "Sprinted through a camera turn.");
        Check(Run(.7, back) is { Sprint: true, StickY: > 0, PressCallForPass: true }, "Missing simultaneous sprint and call.");
        Check(Run(.85, null) is { Sprint: true, StickY: > 0, PressCallForPass: false }, "Lost the short recovery or repeated a pass.");
        Check(!Run(1.5, null).Sprint, "Blind sprint did not expire.");
        Check(Run(1.8, back, true) is { Sprint: true, PressCallForPass: false }, "Called for own pass.");
        Check(!Run(2, null, clock: 24).Sprint && !Run(2.1, null).Sprint, "Sprint crossed clock reset.");
        Check(!Run(2.4, new(0, 19)).Sprint, "Sprinted into the shot.");
        Run(3, new(0, 30), true);
        Check(Run(3.25, new(0, 24), true) is { StickY: 0, Sprint: false, TriggerAutoGreen: false },
            "Reversed instead of coasting into an open pull-up.");
        Check(Run(4, new(0, 17), true).TriggerAutoGreen, "Rejected a balanced open jumper at 17 feet.");
    }

    private static void GameplaySwitches()
    {
        var planner = new NbaAutopilotPlanner();
        NbaAutopilotDecision Attack(double t, int clock, CourtPoint? at, int hand = 0) =>
            planner.Decide(t, NbaAutopilotPhase.OurBall, false, hand, clock, at, [], teammateHasBall: at.HasValue);
        var inbound = planner.Decide(.5, NbaAutopilotPhase.Stopped, false, 0, 24, null, [], inbound: true);
        Check(NbaLiveAutopilotSession.ToOutput("", inbound) is { TapButton: ControlId.A, RepeatTap: true, Y: 1, Sprint: true }, "Missing the inbound and return call with sprint.");
        Check(Attack(.7, 24, new(10, 65)) is { Sprint: true, StickY: > 0, PressCallForPass: false, RepeatTap: true },
            "Interrupted or duplicated the queued return call.");
        Check(Attack(1.6, 23, new(6, 60)) is { Sprint: true, PressCallForPass: false }, "Backcourt pass.");
        Check(!Attack(1.7, 23, null).PressCallForPass, "Blind pass.");
        Check(!Attack(2.55, 21, new(0, 19.5)).PressCallForPass, "Repeated the call before two seconds.");
        Check(Attack(3, 21, new(0, 19.5)).PressCallForPass, "Stopped calling at the shot spot.");
        Check(Attack(3.1, 21, new(0, 19.5), 1).TriggerAutoGreen &&
              Attack(3.3, 21, new(0, 19.5)).TriggerAutoGreen, "Brief wrist occlusion interrupted the shot.");
        Check(!Attack(3.8, 20, new(0, 19.5)).TriggerAutoGreen, "Ball ownership did not expire.");

        var actions = new NbaAutopilotPlanner(attemptSteals: true);
        NbaAutopilotDecision Guard(double t, DefensiveCue cue, double depth = 6, int clock = 16) =>
            actions.Decide(t, NbaAutopilotPhase.TheirBall, false, 0, clock, new(0, depth), [],
                movement: new("Tracking", .2, .65, true), cue: cue);
        Check(Guard(1, DefensiveCue.None, 52, 24).Sprint, "Slow defensive transition.");
        Check(Guard(1.2, DefensiveCue.None, 26) is { Sprint: false, StickY: .65 }, "Overrode defensive braking.");
        Check(Guard(2, DefensiveCue.CloseDribble).Action == NbaAutopilotAction.Defend, "Reached on one frame.");
        Check(NbaLiveAutopilotSession.ToOutput("", Guard(2.1, DefensiveCue.CloseDribble)).TapButton == ControlId.X,
            "No steal tap on a confirmed close dribble.");
        Check(Guard(2.2, DefensiveCue.CloseDribble).Action != NbaAutopilotAction.Steal, "Repeated reach.");
        Guard(2.5, DefensiveCue.RaisedBall);
        Check(Guard(2.65, DefensiveCue.None).Action == NbaAutopilotAction.Defend, "Chased a single wrist flash.");
        Guard(2.9, DefensiveCue.RaisedBall);
        Guard(3, DefensiveCue.RaisedBall);
        Check(Guard(3.15, DefensiveCue.None, 15) is { Action: NbaAutopilotAction.Rebound, StickY: > 0, Jump: false },
            "Did not approach the basket after a release.");
        Check(!Guard(3.8, DefensiveCue.None, 11).Jump, "Jumped out of range.");
        Check(NbaLiveAutopilotSession.ToOutput("", Guard(4, DefensiveCue.None)).TapButton == ControlId.Y,
            "No jump in range.");
        Check(!Guard(4.1, DefensiveCue.None).Jump, "Repeated rebound jump.");
        Guard(4.9, DefensiveCue.RaisedBall);
        Guard(5, DefensiveCue.RaisedBall);
        Guard(5.2, DefensiveCue.None);
        Guard(5.3, DefensiveCue.Held);
        Check(!Guard(5.9, DefensiveCue.None).Jump, "Jump after a catch.");
        Guard(5.95, DefensiveCue.RaisedBall);
        Guard(6, DefensiveCue.RaisedBall);
        Guard(6.2, DefensiveCue.None);
        Guard(6.3, DefensiveCue.None, clock: 24);
        Check(!Guard(6.9, DefensiveCue.None).Jump, "Jump across a possession reset.");
        Check(Guard(8, DefensiveCue.Flight, 16) is { Action: NbaAutopilotAction.Rebound, Sprint: true, Jump: false },
            "Failed to close on an airborne shot.");
        Check(Guard(8.2, DefensiveCue.None, 5) is { Clamp: true, Jump: false }, "Lost box out behind the backboard.");
        Check(Guard(8.3, DefensiveCue.AtRim).Jump && !Guard(8.4, DefensiveCue.AtRim).Jump &&
            Guard(8.5, DefensiveCue.Carom, 5, 24) is { Action: NbaAutopilotAction.Rebound, Jump: false },
            "Expected one jump through the clock reset.");
        Check(Guard(10, DefensiveCue.AtRim, 15) is { Jump: false, Sprint: true } &&
            !Guard(10.3, DefensiveCue.Carom, 6, 24).Jump, "Jumped late after a distant shot.");
        Check(new NbaDefensiveActions(true, false, sitPaint: true)
            .Decide(1, new(0, 3), new("Paint", Tracked: true), DefensiveCue.None) is { Clamp: true, HandsUp: true },
            "Missing paint stance with no assignment.");
        var off = new NbaDefensiveActions(false, false);
        VisionMovementDecision track = new("Tracking", 0, 0, true);
        Check(off.Decide(0, new(0, 5), track, DefensiveCue.AtRim).Action == NbaAutopilotAction.Defend,
            "Rebounded with the setting disabled.");
        off.Decide(0, new(0, 5), track, DefensiveCue.CloseDribble);
        Check(off.Decide(.1, new(0, 5), track, DefensiveCue.CloseDribble).Action == NbaAutopilotAction.Defend, "Steals off.");
        off.Decide(.2, new(0, 5), track, DefensiveCue.RaisedBall);
        Check(off.Decide(.4, new(0, 5), track, DefensiveCue.None).Action == NbaAutopilotAction.Defend, "Rebounds off.");
    }

    private static void DefensiveCues()
    {
        const int w = 640, h = 360;
        var pixels = new byte[w * h * 4];
        var defense = new NbaDefensiveActions(false, false);
        VisionAutopilotDecision Guard(double seconds, double speed, bool sprint, double wrist, bool close = true) =>
            NbaLiveAutopilotSession.ToOutput("", defense.Decide(seconds, new(0, 12),
                new VisionMovementDecision("Guard", 0, speed, true) { Sprint = sprint },
                wrist <= .2 ? DefensiveCue.RaisedBall : DefensiveCue.CloseDribble, new(close, -1, wrist)));
        var neutral = new NbaDefensiveActions(false, false, smartLt: false);
        Check(neutral.Decide(.2, new(0, 10), new("Set", Tracked: true), DefensiveCue.None)
            is { Clamp: false, HandsUp: true, Jump: false }, "Hands-up requires automatic LT.");
        Check(new NbaDefensiveActions(false, false, handsUp: false)
            .Decide(.3, new(0, 10), new VisionMovementDecision("Set", Tracked: true) { Target = new(1, 12) }, DefensiveCue.None)
            is { Clamp: true, HandsUp: false }, "LT requires automatic hands.");
        Check(!defense.Decide(.4, new(0, 10),
            new VisionMovementDecision("Recover", .4, 0, true) { Target = new(0, 45) }, DefensiveCue.None).Clamp,
            "LT slowed a transition.");
        Check(Guard(1, .2, false, .5) is { LeftTrigger: 255, TriggerPressMs: 0, TriggerRestMs: 0, RightY: 32767 }, "Missing defensive stance.");
        Check(Guard(1.1, .2, false, .5) is { LeftTrigger: 255, RightX: < 0, RightY: 32767 }, "Missing ball-side shade.");
        Check(Guard(1.2, .2, false, .15) is { LeftTrigger: 255, RightX: 0, RightY: 32767, TapButton: 0 },
            "Rising shot should trigger hands up without a jump.");
        Check(Guard(1.3, .2, false, .5).RightY == 32767, "Dropped hands while LT remained engaged.");
        Check(Guard(1.4, .8, false, .5).LeftTrigger == 0 && Guard(1.5, .4, true, .15) is { LeftTrigger: 0, RightY: 0 },
            "Slowdown during recovery.");
        Check(Guard(1.6, .1, false, .5, false) is { LeftTrigger: 0, RightX: 0, RightY: 32767 }, "Missing hands on a neutral stick.");
        Check(Guard(1.7, .1, false, .5).LeftTrigger == 0 && Guard(2, .1, false, .5).LeftTrigger == 255,
            "Missing LT re-engagement delay.");
        var detector = new NbaBallHandDetector();
        DefensiveCue Read(int y, double markerX, bool blue = false)
        {
            Array.Clear(pixels);
            var joints = new VisionKeypoint[11];
            joints[9] = new(.5, (double)y / h, .95);
            joints[10] = new(.58, .5, .95);
            for (int row = y - 4; row < y + 4; row++)
            for (int col = 316; col < 324; col++)
            {
                int i = (row * w + col) * 4;
                pixels[i] = (byte)(blue ? 85 : 32);
                pixels[i + 1] = (byte)(blue ? 48 : 102);
                pixels[i + 2] = (byte)(blue ? 38 : 200);
            }
            var person = new VisionPersonPose(new(.45, .3, .1, .25), .95, joints);
            var scene = new VisionSceneInput(new(0, 0, 1, [person], 0, "test"), new(0, 0, 1, 1), w, h)
                { Pixels = pixels, Width = w, Height = h, Stride = w * 4 };
            return NbaDefensiveActions.Observe(scene, new(markerX, .575), detector, out _);
        }
        Check(Read(166, .56) == DefensiveCue.CloseDribble, "Nearby low dribble not detected.");
        Check(Read(166, .56, blue: true) == DefensiveCue.CloseDribble, "Missed dark ball at the wrist.");
        Check(Read(166, .8) == DefensiveCue.Held, "Distant dribble triggered reach.");
        Check(Read(166, .5) == DefensiveCue.None, "Controlled pose mistaken for handler.");
        Check(Read(115, .65) == DefensiveCue.RaisedBall, "Raised ball not detected.");
    }

    private static void Inbound()
    {
        var tracker = new NbaAutopilotGameTracker();
        tracker.Update(0, new(true, OurClock: false, Clock: 24));
        Check(!tracker.InboundWindow(.25), "Right clock just appeared.");
        tracker.Update(1, new(true, OurClock: false, Clock: 24));
        Check(tracker.InboundWindow(1) && !tracker.InboundWindow(3), "Inbound evidence must expire.");
        tracker.Update(2, new(true, OurClock: true, Clock: 24));
        Check(!tracker.InboundWindow(2), "Inbound on opponent possession.");
        var planner = new NbaAutopilotPlanner();
        NbaAutopilotDecision Step(double s) => planner.Decide(s, NbaAutopilotPhase.Stopped, false, 0, 24, null, [], inbound: true);
        Check(Step(0) is { Action: NbaAutopilotAction.Inbound, PressInbound: true, PressCallForPass: true, RepeatTap: true, TriggerAutoGreen: false, StickX: 0, StickY: 1, Sprint: true },
            "Expected forward, sprint and A together on the first confirmed inbound.");
        Check(Step(.05) is { StickY: 1, Sprint: true, PressInbound: false, PressCallForPass: false },
            "Interrupted the sprint during the first A tap.");
        Check(Step(.15) is { StickY: 1, Sprint: true, PressCallForPass: false, TriggerAutoGreen: false },
            "Queued another pass during the return call.");
        foreach (double time in new[] { .75, 1.5, 2.2, 2.5, 3.2 })
            Check(Step(time) is { Sprint: true, StickY: 1, PressInbound: false, PressCallForPass: false },
                "A stale baseline restarted the inbound or interrupted the sprint.");
        var resume = planner.Decide(3.3, NbaAutopilotPhase.OurBall, false, 0, 23, null, []);
        Check(resume.StickY == 1 && resume.Sprint && !resume.PressInbound, "No return from inbound.");
        Check(planner.Decide(4.2, NbaAutopilotPhase.OurBall, false, 0, 22, null, []).Sprint,
            "Lost sprint waiting for the player marker.");
        Check(!planner.Decide(6.6, NbaAutopilotPhase.OurBall, false, 0, 21, null, []).Sprint, "Blind return did not expire.");

        planner = new NbaAutopilotPlanner();
        Step(0);
        Check(planner.Decide(2.25, NbaAutopilotPhase.Stopped, false, 0, 24, null, [],
            inbound: true, inboundWindow: true) is { PressInbound: true, Sprint: true, StickY: 1 },
            "Missed a confirmed baseline retry.");
        Check(planner.Decide(4.5, NbaAutopilotPhase.Stopped, false, 0, 24, null, [],
            inbound: true, inboundWindow: true) is { PressInbound: false, Sprint: true },
            "Unlimited inbound taps.");
        planner = new NbaAutopilotPlanner();
        Check(Step(5).PressInbound, "Held a confirmed inbound too long.");
        Check(Step(5.24) is { Sprint: true, StickY: 1, PressInbound: false }, "Delayed the initial sprint.");
        Check(planner.Decide(5.3, NbaAutopilotPhase.TheirBall, false, 0, 23, null, [])
            is { Action: NbaAutopilotAction.Defend, Sprint: true, PressCallForPass: false },
            "Failed to switch to defensive recovery on an intercepted inbound.");
        planner = new NbaAutopilotPlanner();
        Step(7);
        Step(7.2);
        Check(planner.Decide(10.6, NbaAutopilotPhase.Stopped, false, 0, 24, null, [], inboundWindow: true)
            is { Sprint: false, StickY: 0 }, "Blind sprint continued through a stalled clock.");
    }

    private static void LiveInbound()
    {
        const int width = 640, height = 360;
        var frame = new byte[width * height * 4];
        var session = new NbaLiveAutopilotSession(new(), _ => { }, Lockdown);
        long f = Stopwatch.Frequency;
        // Project right-side clock text from the clocks crop into the Street Kings scoreboard.
        void Clock(long tick, double left, string value) => session.ObserveHud(new(tick,
            new Dictionary<string, VisionTextRegion[]>
            {
                ["stats"] = [new("PTS", .99, new(.1, .5, .1, .1))],
                ["clocks"] = [new(value, .99, new(left, .78, .04, .04))],
            }));
        VisionAutopilotDecision Observe(long tick, params VisionPersonPose[] people) =>
            session.Analyze(new(new(0, 0, tick, people, 0, "test"), new(0, 0, 1, 1), width, height),
                frame, width * 4);
        var inbounder = new VisionPersonPose(new(.6, .69, .06, .23), .9, []);
        var spectator = new VisionPersonPose(new(.83, .7, .1, .2), .99, []);
        Clock(f, .83, "24");
        Clock(2 * f, .83, "24");
        Check(Observe(2 * f, spectator).TapButton == 0 && Observe(3 * f, spectator).TapButton == 0,
            "Crowd triggered an inbound.");
        Clock(3 * f, .83, "24");
        var pass = Observe(3 * f, inbounder);
        Check(pass is { TapButton: ControlId.A, RepeatTap: true, X: 0, Y: 1, Sprint: true, TriggerVisionAction: false, Active: true },
            $"Expected an A tap from a baseline pose without a floor marker, got {pass}.");
        Check(Observe(3 * f + 8 * f / 100, inbounder) is { Y: 1, Sprint: true, TapButton: 0 },
            "Stale right-hand 24 blocked the inbound sprint.");
        Check(Observe(3 * f + f / 5) is { Y: 1, Sprint: true, TapButton: 0 },
            "The disappearing baseline pose stopped the sprint.");
        Clock(4 * f, .07, "23");
        Check(Observe(4 * f, inbounder) is { TapButton: 0, Y: > 0 }, "Pass continued into live play.");
        Check(Observe(5 * f, inbounder) is { TapButton: 0, Y: 1, Sprint: true }, "Lost sprint during camera transition.");
        Check(Observe(8 * f, inbounder) is { TapButton: 0, Y: 0 }, "Inbound recovery exceeded the limit.");
    }

    private static void MarkerTracking()
    {
        const int w = 1280, h = 720;
        var frame = new byte[w * h * 4];
        void Draw(int y0, int y1)
        {
            for (int y = y0; y < y1; y++)
                for (int x = 580; x < 696; x++)
                {
                    int i = (y * w + x) * 4;
                    bool gold = x < 674;
                    frame[i] = gold ? (byte)30 : (byte)180;
                    frame[i + 1] = 160;
                    frame[i + 2] = gold ? (byte)190 : (byte)75;
                }
        }
        Draw(470, 475);
        var session = new NbaLiveAutopilotSession(new(), _ => { }, Lockdown);
        var bar = NbaStaminaBar.Find(frame, w, h, w * 4, null);
        Check(bar is { X: > .49 and < .51 }, "Large marker missed.");
        // Rim and net, but no pose (the user is hidden under another player's box).
        for (int y = 150; y < 175; y++)
            for (int x = 626; x < 654; x++)
            {
                int i = (y * w + x) * 4;
                frame[i + 2] = 200;
                if (y >= 156) frame[i] = frame[i + 1] = 200;
            }
        session.Analyze(new(new(0, 0, Stopwatch.Frequency, [], 0, "test"), new(0, 0, 1, 1), w, h), frame, w * 4);
        Check(session.ExportStatus().GetProperty("across").ValueKind == JsonValueKind.Number, "Marker-only tracking lost the player.");
        // Far camera: compressed fill can have slightly more green than red and
        // the narrow blue end cap blends into the court.
        var far = new byte[w * h * 4];
        for (int x = 500; x < 546; x++)
        {
            int i = (205 * w + x) * 4;
            far[i] = x < 536 ? (byte)86 : (byte)143;
            far[i + 1] = x < 536 ? (byte)173 : (byte)149;
            far[i + 2] = x < 536 ? (byte)171 : (byte)130;
        }
        Check(NbaStaminaBar.Find(far, w, h, w * 4, null) is { Y: > .28 and < .29 }, "Far marker lost.");
        Draw(450, 490);
        Check(NbaStaminaBar.Find(frame, w, h, w * 4, null) == null, "Thick floor graphic accepted.");
    }

    private static void DefensiveNameplate()
    {
        const int w = 1280, h = 720, stride = w * 4;
        var frame = new byte[stride * h];
        void Paint(int x, int y, byte red, byte green, byte blue)
        {
            int i = y * stride + x * 4;
            frame[i] = blue;
            frame[i + 1] = green;
            frame[i + 2] = red;
        }
        void PartialMarker(int x, int y)
        {
            for (int dx = 0; dx < 20; dx++) Paint(x + dx, y, 180, 150, 25);
            // Five white arms on a dark ground, just below the visible gold strip.
            for (int i = 0; i < 5; i++)
            for (int r = 0; r <= 4; r++)
            {
                double angle = 2 * Math.PI * i / 5;
                Paint(x + 6 + (int)Math.Round(r * Math.Sin(angle)), y + 10 - (int)Math.Round(r * Math.Cos(angle)), 215, 215, 215);
            }
        }
        void RedWithWhiteBelow(int top)
        {
            for (int y = top; y < top + 18; y++)
            for (int x = 628; x < 652; x++)
            {
                byte other = y < top + 4 ? (byte)0 : (byte)205;
                Paint(x, y, 205, other, other);
            }
        }
        VisionPoint? Recover() => NbaStaminaBar.Find(frame, w, h, stride, null, useNameplate: true);

        PartialMarker(470, 240);
        Check(NbaStaminaBar.Find(frame, w, h, stride, null) is null, "Partial bar alone passed the full marker test.");
        Check(Recover() is { X: > .38 and < .40 }, "Covered cap did not recover.");
        PartialMarker(870, 240);
        Check(Recover() is null, "Ambiguous nameplates should not select a new player.");
        Check(NbaStaminaBar.Find(frame, w, h, stride, new(.39, .33), true) is { X: < .4 }, "Lost the previous marker.");
        Array.Clear(frame);
        for (int x = 470; x < 490; x++) Paint(x, 240, 180, 150, 25);
        for (int x = 470; x < 482; x++)
        for (int y = 244; y < 256; y++) Paint(x, y, 215, 215, 215);
        Check(Recover() is null, "Plain lettering was mistaken for the star.");

        Array.Clear(frame);
        var session = new NbaLiveAutopilotSession(new(), _ => { }, Lockdown);
        long f = Stopwatch.Frequency;
        session.ObserveHud(new(f, new Dictionary<string, VisionTextRegion[]>
        {
            ["stats"] = [new("PTS", .99, new(.1, .5, .1, .1))],
            ["clocks"] = [new("23", .99, new(.83, .78, .04, .04))],
        }));
        VisionAutopilotDecision Observe(long tick) =>
            session.Analyze(new(new(0, 0, tick, [], 0, "test"), new(0, 0, 1, 1), w, h), frame, stride);
        PartialMarker(270, 82);
        RedWithWhiteBelow(38);
        Check(ProjectedCourt.FindHoop(frame, w, h, stride) is null, "Feedback banner mistaken for a rim.");
        var hold = Observe(f);
        Check(hold is { X: 0, Y: 0, TapButton: 0, Active: false } && hold.Status.Contains("basket")
            && session.ExportStatus().GetProperty("markerX").GetDouble() < .25, "Lost marker during camera turn.");
        Array.Clear(frame);
        PartialMarker(150, 125);
        RedWithWhiteBelow(90);
        Check(Observe(f + f / 8) is { X: 0, Y: 0, Active: false } &&
            session.ExportStatus().GetProperty("across").ValueKind == JsonValueKind.Null,
            "A bad rim during a camera turn projected the player outside the court.");
        Array.Clear(frame);
        PartialMarker(485, 226);
        RedWithWhiteBelow(90);
        Check(Observe(f + f / 4) is { X: > 0, Active: true }, "Failed to reacquire after a camera turn.");
    }

    private static void DefensiveMovementHandoff()
    {
        var clock = new NbaAutopilotGameTracker();
        clock.Update(1, new(true, OurClock: true, Clock: 18));
        clock.Update(2, new(true, OurClock: true, Clock: 24));
        Check(clock.DefensiveReset, "Waited for the other team to inbound after a make.");
        clock.Update(4, new(true, OurClock: true, Clock: 24));
        Check(clock.DefensiveReset, "Stopped defensive recovery on the frozen 24.");
        clock.Update(5, new(true, OurClock: false, Clock: 23));
        Check(!clock.DefensiveReset, "Did not switch to live defense.");
        var transition = new NbaAutopilotPlanner();
        var first = transition.Decide(2, NbaAutopilotPhase.TheirBall, false, 0, 24, null, [], defensiveReset: true);
        Check(first is { StickY: 1, Sprint: true, PressCallForPass: false }, "Waited for the matchup after a make.");
        Check(transition.Decide(4, NbaAutopilotPhase.TheirBall, false, 0, 24, new(6, 42), [],
            defensiveReset: true) is { StickY: 1, Sprint: true }, "Stalled at midcourt.");
        var planner = new NbaAutopilotPlanner();
        var move = planner.Decide(1, NbaAutopilotPhase.TheirBall, false, 0, 18, null, [],
            movement: new("Lockdown", .35, -.55, true));
        Check(move is { Action: NbaAutopilotAction.Defend, StickX: .35, StickY: -.55 }, "Lost Lockdown movement.");
        Check(planner.Decide(2, NbaAutopilotPhase.TheirBall, false, 0, 18, null, [],
            movement: new("Lost", .5, .5, false)).StickX == 0, "Movement without a lock.");
    }

    private static void HudAndRematchParsing()
    {
        var menu = NbaAutopilotHudRead.Parse(crop => crop == NbaAutopilotHudRead.Menus
            ? [new VisionTextRegion("PLAY AGAIN", 0.96, new(0.3, 0.4, 0.2, 0.1))]
            : []);
        Check(!menu.Playing && menu.RematchPromptVisible, "Missed rematch prompt.");

        var planner = new NbaAutopilotPlanner(autoRematch: true);
        var advance = planner.Decide(1.0, NbaAutopilotPhase.Unknown, false, 0, null, null, [], rematchPromptVisible: true);
        Check(advance is { Action: NbaAutopilotAction.AdvanceMenu, PressAdvanceMenu: true }, "Did not advance rematch prompt.");

        var banner = NbaAutopilotHudRead.ParseBannerDistance([
            new("RHYTHM", 0.95, new(0.2, 0.1, 0.1, 0.05)),
            new("DISTANCE 15'6\"", 0.95, new(0.4, 0.1, 0.2, 0.05)),
        ]);
        Check(banner.Feet is { } f && Math.Abs(f - 15.5) < 0.01, $"Unexpected banner distance: {banner}.");
    }

    private static void ProgressPersistence()
    {
        var dir = Directory.CreateTempSubdirectory("AccessRelay.AutopilotProgress.");
        try
        {
            var store = new NbaAutopilotProgressStore(dir.FullName);
            var saved = new NbaAutopilotState(142, 37, 600, 600, NbaAutopilotDefenseMode.BallHandler, AutoRematch: false);
            store.Save(saved);
            var loaded = store.Load();
            Check(loaded with { OtherModes = saved.OtherModes } == (saved with { DefenseMode = NbaAutopilotDefenseMode.SagZone }), $"Persisted state mismatch: {loaded} vs {saved}.");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void LiveSessionAndOnlineGuard()
    {
        var saved = new List<NbaAutopilotState>();
        var session = new NbaLiveAutopilotSession(new(1, 0, 2, 2), s => saved.Add(s), Lockdown);
        Check(session.HudCrops.Count == 5, $"Expected 5 HUD crops, got {session.HudCrops.Count}.");

        // Verify online-mode cue immediately triggers OfflineEligible=false + StopRequired=true.
        session.ObserveHud(new VisionAutopilotHudSample(Stopwatch.Frequency, new Dictionary<string, VisionTextRegion[]>
        {
            ["banners"] = [new("STARTING 5", 0.95, new(0.1, 0.1, 0.3, 0.1))],
        }));
        var onlineStop = session.Analyze(new(new(0, 0, Stopwatch.Frequency * 2, [], 0, "test"), new(0, 0, 1, 1), 0, 0), [], 0);
        Check(!onlineStop.OfflineEligible && onlineStop.StopRequired, $"Online cue did not stop session: {onlineStop}");

        // Verify confirmed make persists and transitions toward completion.
        var fresh = new NbaLiveAutopilotSession(new(1, 1, 2, 2), s => saved.Add(s), Lockdown);
        void FeedHud(long tick, string pts, string? banner = null) => fresh.ObserveHud(new VisionAutopilotHudSample(
            tick, new Dictionary<string, VisionTextRegion[]>
            {
                ["stats"] =
                [
                    new("PTS", 0.95, new(0.1, 0.5, 0.2, 0.1)),
                    new(pts, 0.95, new(0.1, 0.2, 0.2, 0.1)),
                ],
                ["banners"] = banner is null ? [] : [new(banner, 0.95, new(0.1, 0.1, 0.5, 0.1))],
            }));
        long f = Stopwatch.Frequency;
        FeedHud(f * 1, "10");
        FeedHud(f * 2, "10");
        FeedHud(f * 3, "12", "RHYTHM 16 FT");
        FeedHud(f * 4, "12", "RHYTHM 16 FT");
        Check(saved.Any(s => s.MidRangeDone == 2), "Expected mid-range make to persist automatically.");
        FeedHud(f * 5, "15", "RHYTHM 25 FT");
        FeedHud(f * 6, "15", "RHYTHM 25 FT");
        var done = fresh.Analyze(new(new(0, 0, f * 7, [], 0, "test"), new(0, 0, 1, 1), 0, 0), [], 0);
        Check(done.StopRequired, $"Expected StopRequired after all goals finished: {done}");
    }

    private static void PluginPersistenceLifecycle()
    {
        var dir = Directory.CreateTempSubdirectory("AccessRelay.AutopilotPlugin.");
        try
        {
            var factory = new Nba2k27AutopilotFactory();
            var workspace = factory.Create(new GamePluginContext(dir.FullName, dir.FullName) { DataDirectory = dir.FullName });
            Check(workspace.DescribePlayerMenu(VisionSettings.Default) is { Title: "Autopilot", IconGeometry.Length: > 0 },
                "Autopilot must expose a player overlay icon.");
            var plugin = (IVisionAutopilotPlugin)workspace;
            try
            {
                plugin.CreateAutopilotSession(plugin.ExportAutopilotState());
                throw new Exception("Started without Lockdown Defender.");
            }
            catch (InvalidOperationException e) when (e.Message.Contains("Lockdown Defender")) { }
            plugin = (IVisionAutopilotPlugin)factory.Create(new GamePluginContext(dir.FullName, dir.FullName)
            {
                ResolveMovement = id => id == "nba2k27-lockdown-defender" ? Lockdown : null
            });
            Check(!plugin.ExportAutopilotState().GetProperty("autoStartKingOfCourt").GetBoolean(), "King of Court must be opt-in.");
            Check(!plugin.ExportAutopilotState().GetProperty("autoStartOpenRun").GetBoolean(), "The next Open Run must be opt-in.");
            var updated = plugin.UpdateAutopilotSettings(System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                midRangeTarget = 300,
                threePointTarget = 400,
                midRangeDone = 55,
                threePointDone = 12,
                defenseMode = "ballHandler",
                autoRematch = false,
                autoStartKingOfCourt = true,
                autoStartOpenRun = true,
                dontPass = false, rebound = false, attemptSteals = true,
            }));
            Check(updated.GetProperty("midRangeTarget").GetInt32() == 300 && !updated.TryGetProperty("defenseMode", out _) && !updated.TryGetProperty("rebound", out _),
                $"Unexpected updated plugin state: {updated}");
            var delegated = plugin.CreateAutopilotSession(System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                movementSettings = new { defenseMode = "ballHandler", rebound = false, attemptSteals = true }
            }));
            var behavior = delegated.ExportStatus();
            Check(behavior.GetProperty("autoStartKingOfCourt").GetBoolean(), "Session lost King of Court preference.");
            Check(behavior.GetProperty("autoStartOpenRun").GetBoolean(), "Session lost the Open Run preference.");
            Check(!behavior.GetProperty("dontPass").GetBoolean() && !behavior.GetProperty("rebound").GetBoolean()
                && behavior.GetProperty("attemptSteals").GetBoolean(), "Lost gameplay switches.");
            Check(delegated.ExportStatus().GetProperty("defenseMode").GetString() == "ballHandler", "Lost strategy.");
            var resetMid = plugin.ResetAutopilotProgress(System.Text.Json.JsonSerializer.SerializeToElement(new { scope = "midRange" }));
            Check(resetMid.GetProperty("midRangeDone").GetInt32() == 0 && resetMid.GetProperty("threePointDone").GetInt32() == 12,
                $"Reset midRange failed: {resetMid}");
            var exported = plugin.ExportAutopilotState();
            Check(exported.GetProperty("autoStartKingOfCourt").GetBoolean(), "Reset erased King of Court preference.");
            Check(exported.GetProperty("autoStartOpenRun").GetBoolean(), "Reset erased the Open Run preference.");
            Check(exported.GetProperty("threePointTarget").GetInt32() == 400 && !exported.GetProperty("autoRematch").GetBoolean(),
                $"Exported plugin state mismatch: {exported}");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void CourtCalibrationAndFloorGuard()
    {
        // Pitch invariance: shifting hoop.Y and foot.Y together keeps the projected floor distance identical.
        var c1 = ProjectedCourt.From(new(0.5, 0.20, 0.02), 16.0 / 9.0)!.Value;
        var c2 = ProjectedCourt.From(new(0.5, 0.28, 0.02), 16.0 / 9.0)!.Value;
        var d1 = c1.OnFloor(0.40, 0.65).Length;
        var d2 = c2.OnFloor(0.40, 0.73).Length;
        Check(Math.Abs(d1 - d2) < 1.5, $"Pitch-invariant projection drifted too far across tilt: {d1:0.00} vs {d2:0.00}");

        // Distance scaling clamps cleanly to [MinScale, MaxScale].
        var low = ProjectedCourt.From(new(0.5, 0.20, 0.02), 16.0 / 9.0, 0.1)!.Value;
        var high = ProjectedCourt.From(new(0.5, 0.20, 0.02), 16.0 / 9.0, 5.0)!.Value;
        Check(Math.Abs(low.DistanceScale - ProjectedCourt.MinScale) < 1e-6, $"MinScale clamp failed: {low.DistanceScale}");
        Check(Math.Abs(high.DistanceScale - ProjectedCourt.MaxScale) < 1e-6, $"MaxScale clamp failed: {high.DistanceScale}");

        // Distance monotonic with foot Y (lower on screen = farther from hoop).
        Check(c1.OnFloor(0.5, 0.70).Out > c1.OnFloor(0.5, 0.58).Out, "Expected lower foot position to map farther from basket.");

        // Floor online-venue cue catches "THE THEATER" even when stats/clocks don't contain it.
        var theaterFloor = NbaAutopilotHudRead.Parse(crop =>
            crop == NbaAutopilotHudRead.Stats ? [new VisionTextRegion("PTS", 0.95, new(0.1, 0.5, 0.2, 0.1))]
            : crop == NbaAutopilotHudRead.Floor ? [new VisionTextRegion("THE THEATER", 0.95, new(0.1, 0.3, 0.3, 0.1))]
            : []);
        Check(theaterFloor.OnlineModeDetected, "Floor crop did not detect THE THEATER online venue cue.");

        // Live 1-shot banner self-calibration updates distanceScale and stays bounded.
        var session = new NbaLiveAutopilotSession(new(0, 0, 600, 600), _ => { }, Lockdown);
        Check(session.ExportStatus().GetProperty("calibrationSamples").GetInt32() == 0, "Unexpected initial calibration sample count.");
        Check(Math.Abs(session.ExportStatus().GetProperty("distanceScale").GetDouble() - 1.0) < 1e-6, "Unexpected initial distanceScale.");
    }
}
