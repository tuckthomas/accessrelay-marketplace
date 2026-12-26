using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class AutopilotChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    public static void Main()
    {
        GoalTransition();
        PossessionFusionAndPassCalls();
        BringUpAndOcclusionGrace();
        DefenseModesWithoutJerseysOrArrow();
        HudAndRematchParsing();
        ProgressPersistence();
        Console.WriteLine("SUCCESS Autopilot goal transitions, possession fusion, Street Kings defense, rematch detection, and persistence.");
    }

    private static void GoalTransition()
    {
        var planner = new NbaAutopilotPlanner(midRangeTarget: 2, threePointTarget: 2);
        planner.Decide(0, NbaAutopilotPhase.TheirBall, false, 0, 20, new(0, 10), []);
        planner.Decide(1, NbaAutopilotPhase.OurBall, true, 0, 20, new(0, 35), []);

        var mid = planner.Decide(2, NbaAutopilotPhase.OurBall, true, 0, 18, new(0, 15), [new(0, 4)]);
        Check(mid is { Action: NbaAutopilotAction.SettleAndShoot, GoalKind: NbaMidRangeGoal.Kind, TriggerAutoGreen: true, StickX: 0, StickY: 0 },
            $"Expected SettleAndShoot for open mid-range, got {mid}.");

        // Close shot (< 10 ft) and three do not count toward mid-range goal.
        planner.RecordMake(new(3, 2, 4.5));
        planner.RecordMake(new(4, 3, 25.0));
        Check(planner.MidRangeDone == 0 && planner.ThreePointDone == 1,
            $"Unexpected make counts: mid={planner.MidRangeDone}, three={planner.ThreePointDone}.");

        planner.RecordMake(new(5, 2, 15.5));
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
        var planner = new NbaAutopilotPlanner();
        planner.Decide(0, NbaAutopilotPhase.OurBall, false, 0, 20, new(0, 35), []);

        // Without HUD Mine or BallHandSignal -> GetOpen with paced A pass calls.
        var call1 = planner.Decide(1.0, NbaAutopilotPhase.OurBall, false, 0, 18, new(0, 15), []);
        var call2 = planner.Decide(1.5, NbaAutopilotPhase.OurBall, false, 0, 18, new(0, 15), []);
        var call3 = planner.Decide(2.1, NbaAutopilotPhase.OurBall, false, 0, 18, new(0, 15), []);
        Check(call1.Action == NbaAutopilotAction.GetOpen && call1.PressCallForPass, "First GetOpen should press A.");
        Check(!call2.PressCallForPass, "Pass call fired too soon (< 1.0 s).");
        Check(call3.PressCallForPass, "Pass call did not resume after >= 1.0 s.");

        // BallHandSignal != 0 triggers possession immediately even while HUD Mine is still false.
        var shoot = planner.Decide(2.3, NbaAutopilotPhase.OurBall, false, 1, 18, new(0, 15), []);
        Check(shoot is { Action: NbaAutopilotAction.SettleAndShoot, TriggerAutoGreen: true },
            $"BallHandSignal failed to fuse possession: {shoot}.");
    }

    private static void BringUpAndOcclusionGrace()
    {
        var planner = new NbaAutopilotPlanner();
        planner.Decide(0, NbaAutopilotPhase.TheirBall, false, 0, 18, new(0, 8), []);
        var bringUp = planner.Decide(1.0, NbaAutopilotPhase.OurBall, true, 0, 20, new(0, 15), []);
        Check(bringUp.Action == NbaAutopilotAction.BringUp && !bringUp.TriggerAutoGreen, "Shot before camera flip.");

        // Brief occlusion (<= 0.4 s) preserves last position instead of oscillating to Wait.
        var occluded = planner.Decide(1.2, NbaAutopilotPhase.OurBall, true, 0, 20, null, []);
        Check(occluded.Action == NbaAutopilotAction.BringUp, $"Occlusion grace failed: {occluded}.");

        // Long occlusion (> 0.4 s) safely falls back to Wait.
        var expired = planner.Decide(2.0, NbaAutopilotPhase.OurBall, true, 0, 20, null, []);
        Check(expired.Action == NbaAutopilotAction.Wait, $"Expired occlusion should Wait: {expired}.");
    }

    private static void DefenseModesWithoutJerseysOrArrow()
    {
        var sag = new NbaAutopilotPlanner(defenseMode: NbaAutopilotDefenseMode.SagZone);
        var sagMove = sag.Decide(1.0, NbaAutopilotPhase.TheirBall, false, 0, 18, new(10, 22), []);
        Check(sagMove.Action == NbaAutopilotAction.Defend && sagMove.Target == new CourtPoint(0, 10) && sagMove.StickX < 0,
            $"SagZone did not steer toward paint/high-post anchor: {sagMove}.");

        var onBall = new NbaAutopilotPlanner(defenseMode: NbaAutopilotDefenseMode.BallHandler);
        var ballMove = onBall.Decide(1.0, NbaAutopilotPhase.TheirBall, false, 0, 18, new(0, 10), [], ballHandler: new(12, 16));
        Check(ballMove.Action == NbaAutopilotAction.Defend && ballMove.Target!.Value.Across > 5 && ballMove.StickX > 0,
            $"BallHandler defense did not shade toward ball-handler: {ballMove}.");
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
            Check(loaded == saved, $"Persisted state mismatch: {loaded} vs {saved}.");
        }
        finally { dir.Delete(recursive: true); }
    }
}
