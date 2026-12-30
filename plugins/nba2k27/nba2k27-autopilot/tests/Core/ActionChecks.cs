using System.Text.Json;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class ActionChecks
{
    internal static void Run(IVisionMovementPlugin lockdown)
    {
        static void Check(bool pass, string message) { if (!pass) throw new Exception(message); }
        var dir = Directory.CreateTempSubdirectory("autopilot-actions");
        try
        {
            var context = new GamePluginContext(dir.FullName, null) { ResolveMovement = _ => lockdown };
            var id = Guid.NewGuid();
            var workspace = new AutopilotWorkspace(context);
            workspace.SelectControllerProfile(id);
            workspace.UpdateAutopilotSettings(JsonSerializer.SerializeToElement(new
            {
                shotSelection = ShotSelection.MidRange, rebound = false, midRangeDone = 7,
                creation = new { quickStop = false, maxMoves = 2, separationFt = 5.25,
                    useScreens = false, maxThreePointShotFt = 24.75, maxMidRangeShotFt = 18.25 }
            }));
            workspace.UpdateAutopilotSettings(JsonSerializer.SerializeToElement(new { creation = new { allowCounters = false } }));
            var restarted = new AutopilotWorkspace(context);
            restarted.SelectControllerProfile(id);
            var saved = restarted.ExportAutopilotState();
            var settings = saved.GetProperty("creation").Deserialize<ShotCreationSettings>(JsonSerializerOptions.Web);
            Check(settings is { MaxMoves: 2, QuickStop: false, SeparationFt: 5.25, AllowCounters: false, CreateSpace: true,
                    UseScreens: false, MaxThreePointShotFt: 24.75, MaxMidRangeShotFt: 18.25 } &&
                saved.GetProperty("shotSelection").GetString() == ShotSelection.MidRange &&
                saved.GetProperty("midRangeDone").GetInt32() == 7 && !saved.TryGetProperty("rebound", out _), "Lost settings.");
            restarted.SelectControllerProfile(Guid.NewGuid());
            Check(restarted.ExportAutopilotState().GetProperty("creation").Deserialize<ShotCreationSettings>(JsonSerializerOptions.Web)
                == new ShotCreationSettings(), "Controller profile settings leaked.");
            var session = (NbaLiveAutopilotSession)restarted.CreateAutopilotSession(default);
            var menu = restarted.DescribePlayerMenu(VisionSettings.Default);
            Check(menu.Controls.Count == 3 && menu.Controls.All(c => !c.BoolValue && c.Kind == VisionPlayerControlKind.Toggle),
                "Court guides must be independent opt-in player switches.");
            var progressFile = Path.Combine(dir.FullName, "data", "autopilot-progress.json");
            var progress = File.ReadAllBytes(progressFile);
            restarted.UpdateAutopilotSettings(JsonSerializer.SerializeToElement(new { showThreePoint = true, showPaint = true }));
            restarted.UpdateAutopilotSettings(JsonSerializer.SerializeToElement(new { showMidRange = true, showPaint = false }));
            Check(session.Overlay?.Current is { ShowThreePoint: true, ShowPaint: false, ShowMidRange: true },
                "Player switches did not reach the active session.");
            var restored = new AutopilotWorkspace(context);
            Check(restored.GuideControls.Select(c => c.BoolValue).SequenceEqual([false, true, true]) &&
                restored.ExportAutopilotState().GetProperty("showMidRange").GetBoolean() &&
                File.ReadAllBytes(progressFile).SequenceEqual(progress), "Overlay switches lost settings or rewrote goal progress.");
            Check(restored.MeasureGuides(new byte[640 * 360 * 4], 640, 360, 2560, 1) == null,
                "A missing basket produced a manual overlay.");
            Check(session.RequestedActions.Count(x => x.PluginId == "nba2k27-dribble-moves" && x.ActionId != "auto-quick-stop") == 16,
                "Expected eight Dribble Moves actions for both hands.");
            var footwork = (NbaLiveAutopilotSession)restarted.CreateAutopilotSession(JsonSerializer.SerializeToElement(
                new { creation = new { useDribbleMoves = false } }));
            // Quick Stop is part of the Dribble Moves add-on, but not one of the dribbles that this setting turns off.
            Check(footwork.RequestedActions.All(x => x is { PluginId: "nba2k27-dribble-moves", ActionId: "auto-quick-stop" })
                && footwork.RequestedActions.Select(x => x.Parameters["ball-hand"]).Order().SequenceEqual([-1.0, 1.0]),
                "With dribbles off, Quick Stop for each hand must be the only request.");
            session.SetAvailableActions(new HashSet<string>());
            Check(session.ExportStatus().GetProperty("actionNotice").GetString()!.Contains("Dribble Moves"), "Missing fallback notice.");
            var path = Path.Combine(dir.FullName, "learning.json");
            var stats = new MovePerformance(path);
            const string goal = NbaMidRangeGoal.Kind;
            for (int i = 1; i < MovePerformance.MinimumSamples; i++) stats.Record(goal, "escape", -1, true, 3);
            Check(stats.Bonus(goal, "escape", -1) == 0, "Premature move bias.");
            stats.Record(goal, "escape", -1, true, 2);
            stats.Snapshot()!();
            stats = new(path);
            Check(stats.Bonus(goal, "escape", -1) is > 0 and <= .4 && stats.Bonus(goal, "escape", 1) == 0 &&
                stats.Bonus(NbaThreePointGoal.Kind, "escape", -1) == 0, "Preferences leaked between hands or goals.");
            foreach (var (at, defender, speed) in new (CourtPoint, CourtPoint, CourtPoint)[]
                { (new(21, 2), new(20, 2), default), (new(10, 15), new(9, 14), default), (new(0, 22), new(0, 20), new(0, -4)) })
            {
                var planner = new NbaShotCreation(new()) { Performance = stats };
                for (int i = 0; i < 5; i++)
                {
                    var d = planner.Decide(i * .08, goal, at, speed, [defender + speed * (.08 * i)], true, -1, 12, new(true, true), .6);
                    Check(!d.TriggerAutoGreen && (d.Move == null || OffensiveCourt.Eligible(goal, d.Move.Landing, .6)),
                        $"Invalid contested finish at {at}.");
                }
            }
        }
        finally { dir.Delete(true); }
    }
}
