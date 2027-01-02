using System.Diagnostics;
using System.Text.Json;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class GameModeChecks
{
    private const string Street = AutopilotGameMode.StreetKings, OpenCourt = AutopilotGameMode.OpenCourtAthletics;

    internal static void Run(IVisionMovementPlugin lockdown)
    {
        static void Check(bool pass, string message) { if (!pass) throw new Exception(message); }
        static JsonElement Patch(object value) => JsonSerializer.SerializeToElement(value);
        var dir = Directory.CreateTempSubdirectory("autopilot-modes");
        try
        {
            string data = Path.Combine(dir.FullName, "data"), progress = Path.Combine(data, "autopilot-progress.json");
            var profile = Guid.NewGuid();
            AutopilotWorkspace Open()
            {
                var opened = new AutopilotWorkspace(new GamePluginContext(dir.FullName, null) { ResolveMovement = _ => lockdown });
                opened.SelectControllerProfile(profile);
                return opened;
            }
            static ShotCreationSettings Creation(JsonElement state) =>
                state.GetProperty("creation").Deserialize<ShotCreationSettings>(JsonSerializerOptions.Web)!;

            // The files 0.3.24 left behind, from before the modes had their own settings.
            Directory.CreateDirectory(data);
            File.WriteAllText(progress, """
                {"midRangeDone":212,"threePointDone":31,"midRangeTarget":650,"threePointTarget":500,"autoRematch":false,"dontPass":false,
                 "autoStartKingOfCourt":true,"autoStartOpenRun":true,"callForPassIntervalSeconds":3.5,"shotSelection":"threePointOnly"}
                """);
            string shared = Path.Combine(data, $"shot-creation-{profile:N}.json");
            File.WriteAllText(shared, """{"maxMoves":2,"separationFt":5.25,"quickStop":false,"cornerThreePreference":40}""");
            byte[] before = File.ReadAllBytes(shared);

            void Kept(JsonElement state, string mode)
            {
                Check(state.GetProperty("gameMode").GetString() == mode, $"Expected {mode}: {state}");
                Check(state.GetProperty("midRangeDone").GetInt32() == 212 && state.GetProperty("threePointDone").GetInt32() == 31 &&
                    state.GetProperty("midRangeTarget").GetInt32() == 650 && state.GetProperty("threePointTarget").GetInt32() == 500 &&
                    !state.GetProperty("autoRematch").GetBoolean() && state.GetProperty("autoStartKingOfCourt").GetBoolean() &&
                    state.GetProperty("autoStartOpenRun").GetBoolean(), $"Goals or restarts changed with the mode: {state}");
            }
            void Original(JsonElement state, string mode)
            {
                Kept(state, mode);
                Check(!state.GetProperty("dontPass").GetBoolean() && state.GetProperty("callForPassIntervalSeconds").GetDouble() == 3.5 &&
                    state.GetProperty("shotSelection").GetString() == ShotSelection.ThreePoint &&
                    Creation(state) == new ShotCreationSettings { MaxMoves = 2, SeparationFt = 5.25, QuickStop = false, CornerThreePreference = 40 },
                    $"{mode} did not start from the saved settings: {state}");
            }
            var workspace = Open();
            Original(workspace.ExportAutopilotState(), Street);

            // Edits before the other tab was ever opened must stay out of it.
            workspace.UpdateAutopilotSettings(Patch(new { dontPass = true }));
            workspace.UpdateAutopilotSettings(Patch(new { shotSelection = ShotSelection.MidRange, callForPassIntervalSeconds = 1 }));
            workspace.UpdateAutopilotSettings(Patch(new { creation = new { maxMoves = 5 } }));
            Original(workspace.UpdateAutopilotSettings(Patch(new { gameMode = OpenCourt })), OpenCourt);
            Original(Open().ExportAutopilotState(), OpenCourt);

            workspace.UpdateAutopilotSettings(Patch(new { callForPassIntervalSeconds = 6, creation = new { separationFt = 7 } }));
            void Edited(JsonElement state)
            {
                Kept(state, Street);
                Check(state.GetProperty("dontPass").GetBoolean() && state.GetProperty("callForPassIntervalSeconds").GetDouble() == 1 &&
                    state.GetProperty("shotSelection").GetString() == ShotSelection.MidRange &&
                    Creation(state) is { MaxMoves: 5, SeparationFt: 5.25, QuickStop: false, CornerThreePreference: 40 },
                    $"Street Kings lost its own settings: {state}");
            }
            Edited(workspace.UpdateAutopilotSettings(Patch(new { gameMode = Street })));
            Edited(Open().ExportAutopilotState());
            Check(File.ReadAllBytes(shared).SequenceEqual(before), "The settings both modes started from were rewritten.");

            // Autopilot plays the selected mode, and a made shot saves the count without touching either mode.
            workspace.UpdateAutopilotSettings(Patch(new { gameMode = OpenCourt, shotSelection = ShotSelection.Sequential }));
            var session = (NbaLiveAutopilotSession)workspace.CreateAutopilotSession(workspace.ExportAutopilotState());
            var status = session.ExportStatus();
            Check(!status.GetProperty("dontPass").GetBoolean() && status.GetProperty("callForPassIntervalSeconds").GetDouble() == 6 &&
                status.GetProperty("shotSelection").GetString() == ShotSelection.Sequential, $"Autopilot started with another mode's settings: {status}");
            void Hud(int second, string points, string? banner = null) => session.ObserveHud(new(Stopwatch.Frequency * second,
                new Dictionary<string, VisionTextRegion[]>
                {
                    ["stats"] = [new("PTS", .95, new(.1, .5, .2, .1)), new(points, .95, new(.1, .2, .2, .1))],
                    ["banners"] = banner is null ? [] : [new(banner, .95, new(.1, .1, .5, .1))],
                }));
            Hud(1, "10"); Hud(2, "10"); Hud(3, "12", "RHYTHM 16 FT"); Hud(4, "12", "RHYTHM 16 FT");
            var scored = Open().ExportAutopilotState();
            Check(scored.GetProperty("midRangeDone").GetInt32() == 213 && scored.GetProperty("gameMode").GetString() == OpenCourt &&
                scored.GetProperty("callForPassIntervalSeconds").GetDouble() == 6 && Creation(scored).SeparationFt == 7,
                $"A made shot lost the mode's settings: {scored}");
            var street = Open().UpdateAutopilotSettings(Patch(new { gameMode = Street }));
            Check(street.GetProperty("midRangeDone").GetInt32() == 213 && street.GetProperty("callForPassIntervalSeconds").GetDouble() == 1 &&
                Creation(street).MaxMoves == 5, $"A made shot changed the other mode: {street}");
            var reset = Open().ResetAutopilotProgress(Patch(new { scope = "all" }));
            Check(reset.GetProperty("midRangeDone").GetInt32() == 0 && reset.GetProperty("callForPassIntervalSeconds").GetDouble() == 1 &&
                Open().UpdateAutopilotSettings(Patch(new { gameMode = OpenCourt })).GetProperty("callForPassIntervalSeconds").GetDouble() == 6,
                "Resetting the goals lost a mode's settings.");

            byte[] saved = File.ReadAllBytes(progress);
            foreach (object? mode in new object?[] { "rec", "", null, 3 })
                try
                {
                    workspace.UpdateAutopilotSettings(Patch(new { gameMode = mode, dontPass = true }));
                    throw new Exception($"Accepted the game mode {mode}.");
                }
                catch (InvalidDataException) { }
            Check(File.ReadAllBytes(progress).SequenceEqual(saved), "A rejected game mode changed the saved settings.");

            // Damaged entries fall back without losing the goals.
            File.WriteAllText(progress, """
                {"midRangeDone":9,"dontPass":false,"gameMode":"rec","otherModes":{"open-court-athletics":{"dontPass":true,"callForPassIntervalSeconds":90,"shotSelection":"dunks"}}}
                """);
            Check(Open().ExportAutopilotState().GetProperty("midRangeDone").GetInt32() == 9, "An unknown mode erased the goals.");
            var repaired = Open().UpdateAutopilotSettings(Patch(new { gameMode = OpenCourt }));
            Check(repaired.GetProperty("dontPass").GetBoolean() && repaired.GetProperty("callForPassIntervalSeconds").GetDouble() == 10 &&
                repaired.GetProperty("shotSelection").GetString() == ShotSelection.MidRange, $"Kept unusable mode settings: {repaired}");

            // ignoreControllerInput defaults to false, persists across reloads, mode switches and progress resets.
            var fresh = Open().ExportAutopilotState();
            Check(!fresh.GetProperty("ignoreControllerInput").GetBoolean(), $"Expected ignoreControllerInput default false: {fresh}");
            var locked = Open().UpdateAutopilotSettings(Patch(new { ignoreControllerInput = true }));
            Check(locked.GetProperty("ignoreControllerInput").GetBoolean(), $"Failed to enable ignoreControllerInput: {locked}");
            Check(Open().ExportAutopilotState().GetProperty("ignoreControllerInput").GetBoolean(),
                "ignoreControllerInput did not persist across reload.");
            Check(Open().UpdateAutopilotSettings(Patch(new { gameMode = Street })).GetProperty("ignoreControllerInput").GetBoolean(),
                "ignoreControllerInput was lost when switching modes.");
            Check(Open().ResetAutopilotProgress(Patch(new { scope = "all" })).GetProperty("ignoreControllerInput").GetBoolean(),
                "ignoreControllerInput was lost when resetting goal progress.");
        }
        finally { dir.Delete(true); }
    }
}
