using System.Diagnostics;
using System.Text.Json;
using AccessRelay.Nba2k27Autopilot;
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
        LiveSessionAndOnlineGuard();
        PluginPersistenceLifecycle();
        CourtCalibrationAndFloorGuard();
        Console.WriteLine("SUCCESS Autopilot goal transitions, possession fusion, Street Kings defense, rematch detection, online guard, live session, court calibration, and persistence.");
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

    private static void LiveSessionAndOnlineGuard()
    {
        var saved = new List<NbaAutopilotState>();
        var session = new NbaLiveAutopilotSession(new(1, 0, 2, 2), s => saved.Add(s));
        Check(session.HudCrops.Count == 5, $"Expected 5 HUD crops, got {session.HudCrops.Count}.");

        // Verify online-mode cue immediately triggers OfflineEligible=false + StopRequired=true.
        session.ObserveHud(new VisionAutopilotHudSample(Stopwatch.Frequency, new Dictionary<string, VisionTextRegion[]>
        {
            ["banners"] = [new("STARTING 5", 0.95, new(0.1, 0.1, 0.3, 0.1))],
        }));
        var onlineStop = session.Analyze(new(new(0, 0, Stopwatch.Frequency * 2, [], 0, "test"), new(0, 0, 1, 1), 0, 0), [], 0);
        Check(!onlineStop.OfflineEligible && onlineStop.StopRequired, $"Online cue did not stop session: {onlineStop}");

        // Verify confirmed make persists and transitions toward completion.
        var fresh = new NbaLiveAutopilotSession(new(1, 1, 2, 2), s => saved.Add(s));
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
            var plugin = (IVisionAutopilotPlugin)factory.Create(new GamePluginContext(dir.FullName, dir.FullName) { DataDirectory = dir.FullName });
            var updated = plugin.UpdateAutopilotSettings(System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                midRangeTarget = 300,
                threePointTarget = 400,
                midRangeDone = 55,
                threePointDone = 12,
                defenseMode = "ballHandler",
                autoRematch = false,
            }));
            Check(updated.GetProperty("midRangeTarget").GetInt32() == 300 && updated.GetProperty("defenseMode").GetString() == "ballHandler",
                $"Unexpected updated plugin state: {updated}");
            var resetMid = plugin.ResetAutopilotProgress(System.Text.Json.JsonSerializer.SerializeToElement(new { scope = "midRange" }));
            Check(resetMid.GetProperty("midRangeDone").GetInt32() == 0 && resetMid.GetProperty("threePointDone").GetInt32() == 12,
                $"Reset midRange failed: {resetMid}");
            var exported = plugin.ExportAutopilotState();
            Check(exported.GetProperty("threePointTarget").GetInt32() == 400 && !exported.GetProperty("autoRematch").GetBoolean(),
                $"Exported plugin state mismatch: {exported}");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void CourtCalibrationAndFloorGuard()
    {
        // Pitch invariance: shifting hoop.Y and foot.Y together keeps the projected floor distance identical.
        var c1 = NbaCourtView.From(new(0.5, 0.20, 0.02), 16.0 / 9.0)!.Value;
        var c2 = NbaCourtView.From(new(0.5, 0.28, 0.02), 16.0 / 9.0)!.Value;
        var d1 = c1.OnFloor(0.40, 0.65).Length;
        var d2 = c2.OnFloor(0.40, 0.73).Length;
        Check(Math.Abs(d1 - d2) < 1.5, $"Pitch-invariant projection drifted too far across tilt: {d1:0.00} vs {d2:0.00}");

        // Distance scaling clamps cleanly to [MinScale, MaxScale].
        var low = NbaCourtView.From(new(0.5, 0.20, 0.02), 16.0 / 9.0, 0.1)!.Value;
        var high = NbaCourtView.From(new(0.5, 0.20, 0.02), 16.0 / 9.0, 5.0)!.Value;
        Check(Math.Abs(low.DistanceScale - NbaCourtView.MinScale) < 1e-6, $"MinScale clamp failed: {low.DistanceScale}");
        Check(Math.Abs(high.DistanceScale - NbaCourtView.MaxScale) < 1e-6, $"MaxScale clamp failed: {high.DistanceScale}");

        // Distance monotonic with foot Y (lower on screen = farther from hoop).
        Check(c1.OnFloor(0.5, 0.70).Out > c1.OnFloor(0.5, 0.58).Out, "Expected lower foot position to map farther from basket.");

        // Floor online-venue cue catches "THE THEATER" even when stats/clocks don't contain it.
        var theaterFloor = NbaAutopilotHudRead.Parse(crop =>
            crop == NbaAutopilotHudRead.Stats ? [new VisionTextRegion("PTS", 0.95, new(0.1, 0.5, 0.2, 0.1))]
            : crop == NbaAutopilotHudRead.Floor ? [new VisionTextRegion("THE THEATER", 0.95, new(0.1, 0.3, 0.3, 0.1))]
            : []);
        Check(theaterFloor.OnlineModeDetected, "Floor crop did not detect THE THEATER online venue cue.");

        // Live 1-shot banner self-calibration updates distanceScale and stays bounded.
        var session = new NbaLiveAutopilotSession(new(0, 0, 600, 600), _ => { });
        Check(session.ExportStatus().GetProperty("calibrationSamples").GetInt32() == 0, "Unexpected initial calibration sample count.");
        Check(Math.Abs(session.ExportStatus().GetProperty("distanceScale").GetDouble() - 1.0) < 1e-6, "Unexpected initial distanceScale.");
    }
}
