using System.Collections.Immutable;
using System.Text.Json;
using AccessRelay.QuickStop;
using AccessRelayStudio.Core;

/// <summary>Plays both Quick Stop scripts through Studio's real engine at its 4 ms input rate.
/// This checks what Studio sends. It cannot show how the game responds.</summary>
internal static class QuickStopChecks
{
    public static async Task Main(string[] args)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "catalog.json"))) root = root.Parent;
        if (root is null) throw new Exception("Cannot locate the Marketplace folder.");
        if (args is ["--packages"]) { await PackageChecks.Run(root.FullName); return; }

        var plugin = new QuickStopFactory().Create(default!);
        Check(plugin.Id == "nba2k27-quick-stop", "Unexpected plugin Id: " + plugin.Id);
        Check(plugin.Name == "Quick Stop", "Unexpected plugin Name: " + plugin.Name);
        Check(plugin.OutputContract == "none", "Unexpected OutputContract: " + plugin.OutputContract);
        Check(plugin.TrainingWorkflowFile == "Check-QuickStop.py", "Unexpected TrainingWorkflowFile: " + plugin.TrainingWorkflowFile);

        // Verify plugin exposes ONLY the two quick stops to Studio's Controller page.
        var exposed = plugin.ControllerActions;
        Check(exposed.Count == 2, $"Expected 2 ControllerActions, got {exposed.Count}.");
        Check(exposed.Select(a => a.Id).SequenceEqual(["auto-quick-stop", "l2-quick-stop"]),
            "Unexpected ControllerActions IDs: " + string.Join(", ", exposed.Select(a => a.Id)));
        foreach (var action in exposed)
        {
            Check(action.Kind == PluginControllerActionKind.LuaScript, $"{action.Id} should be LuaScript.");
            Check(action.Script is not null && !string.IsNullOrWhiteSpace(action.Script.Source), $"{action.Id} missing script source.");
            action.Script!.Validate();
        }

        string folder = Path.Combine(root.FullName, "plugins/nba2k27-quick-stop/quick-stop");
        var page = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "moves.json"))).RootElement;
        var sources = page.GetProperty("moves").EnumerateArray().ToDictionary(
            move => move.GetProperty("file").GetString()!,
            move => new LuaControllerScript(
                move.GetProperty("id").GetGuid(),
                move.GetProperty("label").GetString()!,
                File.ReadAllText(Path.Combine(folder, move.GetProperty("file").GetString() + ".lua"))));
        var defaults = page.GetProperty("settings").EnumerateArray().ToImmutableDictionary(
            setting => setting.GetProperty("id").GetString()!,
            setting => setting.GetProperty("default").GetDouble());

        Check(Directory.GetFiles(folder, "*.lua").Length == sources.Count, "A Lua file is not listed in moves.json.");
        Check(sources.Count == 2, "Expected 2 quick-stop scripts.");

        // 1. Auto Quick Stop: steering vs fixed ball hand, flick lengths, and settle pauses.
        foreach (int steer in new[] { 1, -1 })
        foreach (int flick in new[] { 20, 40, 120 })
        foreach (int settle in new[] { 0, 45 })
        {
            var trace = Play("auto-quick-stop", new() { ["flick-ms"] = flick, ["settle-ms"] = settle, ["ball-hand"] = -steer, ["use-left-stick"] = 1 }, steer: steer);
            AssertMomentumKilled(trace, "auto-quick-stop");
            AssertUntouched(trace, checkLeftTrigger: true, checkButtons: true, "auto-quick-stop");
            var flickFrames = trace.Running.Where(o => Math.Sign(o.State.RightX) == -steer).ToList();
            Check(flickFrames.Count > 0, $"auto-quick-stop steer {steer} did not flick opposite.");
            Check(flickFrames.All(o => o.State.RightX == -steer * 32767 && o.State.RightY == 0), "auto-quick-stop flick magnitude mismatch.");
            int flickMs = flickFrames.Count * 4;
            Check(flickMs >= flick && flickMs <= flick + 8, $"auto-quick-stop flick {flick} ran {flickMs} ms.");
            if (settle > 0)
            {
                var settleFrames = trace.Running.Skip(flickFrames.Count).ToList();
                Check(settleFrames.Count > 0 && settleFrames.All(o => o.State.RightX == 0 && o.State.RightY == 0), "auto-quick-stop did not settle cleanly.");
            }
        }
        foreach (int hand in new[] { 1, -1 })
        {
            var ignored = Play("auto-quick-stop", new() { ["ball-hand"] = hand, ["use-left-stick"] = 0 }, steer: -hand);
            Check(ignored.Running.Any(o => o.State.RightX == -hand * 32767), "auto-quick-stop ignored ball-hand when use-left-stick=0.");
        }

        // 2. L2 / LT Quick Stop: kills sprint/LS, pulses LT to 255, settles with LT=0.
        foreach (int tap in new[] { 20, 45, 120 })
        foreach (int settle in new[] { 0, 45 })
        {
            var trace = Play("l2-quick-stop", new() { ["l2-tap-ms"] = tap, ["settle-ms"] = settle });
            AssertMomentumKilled(trace, "l2-quick-stop");
            AssertUntouched(trace, checkLeftTrigger: false, checkButtons: true, "l2-quick-stop");
            Check(trace.Running.All(o => o.State.RightX == 0 && o.State.RightY == 0), "l2-quick-stop moved right stick.");
            var tapFrames = trace.Running.Where(o => o.State.LeftTrigger == 255).ToList();
            Check(tapFrames.Count > 0, $"l2-quick-stop tap {tap} did not press LT.");
            int tapMs = tapFrames.Count * 4;
            Check(tapMs >= tap && tapMs <= tap + 8, $"l2-quick-stop tap {tap} ran {tapMs} ms.");
            if (settle > 0)
            {
                var settleFrames = trace.Running.Skip(tapFrames.Count).ToList();
                Check(settleFrames.Count > 0 && settleFrames.All(o => o.State.LeftTrigger == 0), "l2-quick-stop did not release LT during settle.");
            }
        }

        // Early cancellation restores exact player inputs at any tick.
        foreach (string name in sources.Keys)
            for (int stop = 8; stop < 260; stop += 20)
                Play(name, [], heldFor: 300, stopAt: stop);

        Console.WriteLine("SUCCESS quick stop: ControllerActions (2 Lua scripts), Auto RS flick, L2/LT brake, and early cancellation.");

        Trace Play(string name, Dictionary<string, double> tuning, int steer = 1, int heldFor = 8, int? stopAt = null, int until = 2000)
        {
            var script = sources[name] with { Tuning = defaults.SetItems(tuning) };
            var profile = StudioProfile.CreateDefault().WithLuaScript(script).WithBinding(ControlId.LargeLeft, new(ScriptKind.Lua, Consume: true, LuaScriptId: script.Id));
            var engine = new MacroEngine(); engine.Apply(profile); engine.SetEnabled(true);
            var player = new ControllerState { LeftX = (short)(steer * 24000), LeftY = 18000, LeftTrigger = 40, RightTrigger = 255, Buttons = (ushort)ControlId.B };
            engine.Tick(player, PaddleButtons.None, true, 0);
            var outputs = new List<(int At, ControllerState State, bool Running)>();
            int ended = -1;
            for (int at = 0; at <= until; at += 4)
            {
                if (stopAt is { } stop && at >= stop) engine.Stop();
                var state = engine.Tick(player, at < heldFor ? PaddleButtons.LargeLeft : PaddleButtons.None, true, 10 + at);
                var status = engine.Status;
                Check(status.Error is null, $"{name}: {status.Error}");
                outputs.Add((at, state, status.IsActive));
                if (status.IsActive) continue;
                Check(state == player, $"{name} kept an override after ending at {at} ms.");
                if (ended < 0) ended = at;
                if (at > ended + 40 && at >= heldFor) break;
            }
            Check(ended >= 0, name + " did not end.");
            return new(outputs, player, ended);
        }

        static void AssertMomentumKilled(Trace trace, string name) =>
            Check(trace.Running.All(o => o.State.RightTrigger == 0 && o.State.LeftX == 0 && o.State.LeftY == 0),
                $"{name} did not kill RightTrigger/LeftX/LeftY while running.");

        static void AssertUntouched(Trace trace, bool checkLeftTrigger, bool checkButtons, string name) =>
            Check(trace.Running.All(o => (!checkLeftTrigger || o.State.LeftTrigger == trace.Player.LeftTrigger)
                && (!checkButtons || o.State.Buttons == trace.Player.Buttons)),
                $"{name} modified an input it should leave alone.");

        static void Check(bool pass, string message) { if (!pass) throw new Exception(message); }
    }

    private sealed record Trace(List<(int At, ControllerState State, bool Running)> Outputs, ControllerState Player, int EndedAt)
    {
        public IEnumerable<(int At, ControllerState State, bool Running)> Running => Outputs.Where(o => o.Running);
    }
}
