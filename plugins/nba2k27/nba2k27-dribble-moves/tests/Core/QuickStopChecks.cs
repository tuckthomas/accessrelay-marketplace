using System.Collections.Immutable;
using System.Text.Json;
using AccessRelay.Dribble;
using AccessRelayStudio.Core;

/// <summary>Plays all Quick Stop scripts through Studio's real engine at its 4 ms input rate.
/// This checks what Studio sends. It cannot show how the game responds.</summary>
internal static class QuickStopChecks
{
    // The macro uses simulated ticks. Read the real detector at the same
    // simulated instant, independent of the time spent compiling Lua.
    private sealed class FrameClock(IControllerPoseSignal detector, long at) : IControllerPoseSignal
    {
        public long Now { get; set; } = at;
        public double Read(long ticks) => detector.Read(Now);
        public void Observe(in VisionSceneInput frame, VisionScenePerson subject, long source) =>
            detector.Observe(frame, subject, source);
    }

    // A profile saved while Quick Stop was an add-on of its own. Only reads the file.
    internal static void Profile(string path)
    {
        var plugin = new DribbleFactory().Create(new GamePluginContext(".", null));
        var profile = new ProfileStore(Path.GetDirectoryName(path)).Load(Guid.Parse(Path.GetFileNameWithoutExtension(path)));
        var runtime = ControllerActionResolver.Resolve(profile, [plugin]);
        if (runtime.Bindings != profile.Bindings) throw new Exception("The buttons changed.");
        int chains = 0;
        foreach (var (id, saved) in profile.LuaScripts)
        {
            if (!saved.Source.Contains("\"pluginId\":\"nba2k27-quick-stop\"")) continue;
            var live = runtime.LuaScripts[id];
            string action = saved.Source.Contains("\"actionId\":\"auto-quick-stop\"") ? "auto-quick-stop" : "";
            if (action.Length > 0 && !live.PoseSignals!.ContainsKey(plugin.Id)) throw new Exception(saved.Name + " lost its ball hand.");
            if (live.Source == saved.Source || !live.Source.Contains("nba2k27-auto-green") || !live.Tuning.Any()) throw new Exception(saved.Name + " did not resolve.");
            chains++;
        }
        new MacroEngine().Apply(runtime);
        Console.WriteLine($"PASS {chains} saved Quick Stop macros resolve through Dribble Moves with the same buttons.");
    }

    internal static void Run()
    {
        var root = Marketplace.Root;

        var plugin = new DribbleFactory().Create(new GamePluginContext(".", null));
        // Saved macros name the old add-on, these actions and these script IDs.
        var exposed = plugin.ControllerActions.Where(a => a.FormerPluginId == "nba2k27-quick-stop").ToArray();
        Check(exposed.Length == 4, $"Expected 4 quick stops, got {exposed.Length}.");
        Check(exposed.Select(a => a.Script!.Id.ToString()).SequenceEqual(["7a4e1c01-27aa-4c0b-8b1d-000000000001", "7a4e1c03-27aa-4c0b-8b1d-000000000003",
            "7a4e1c04-27aa-4c0b-8b1d-000000000004", "7a4e1c02-27aa-4c0b-8b1d-000000000002"]), "A quick stop has a different script ID.");
        Check(exposed.Select(a => a.Id).SequenceEqual(["auto-quick-stop", "auto-quick-stop-right", "auto-quick-stop-left", "l2-quick-stop"]),
            "Unexpected ControllerActions IDs: " + string.Join(", ", exposed.Select(a => a.Id)));
        foreach (var action in exposed)
        {
            Check(action.Kind == PluginControllerActionKind.LuaScript, $"{action.Id} should be LuaScript.");
            Check(action.Script is not null && !string.IsNullOrWhiteSpace(action.Script.Source), $"{action.Id} missing script source.");
            action.Script!.Validate();
        }

        string folder = Path.Combine(root.FullName, "plugins/nba2k27/nba2k27-dribble-moves/quick-stop");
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
        Check(sources.Count == 4, "Expected 4 quick-stop scripts.");

        // The macro was saved with the standalone add-on.
        var chain = new LuaControllerScript(Guid.NewGuid(), "Combined", """
            -- @accessrelay-chain: [{"kind":"pluginLua","pluginId":"nba2k27-quick-stop","actionId":"auto-quick-stop"},{"kind":"pluginTrigger","pluginId":"nba2k27-auto-green","actionId":"auto-green-shot"}]
            -- Built with AccessRelay Studio Script Builder.

            -- Step 1: Auto Quick Stop
            do
                error('stale script')
            end

            -- Step 2: Auto-Green Shot
            do
                action.trigger("nba2k27-auto-green", "auto-green-shot", true)
                wait(80)
                action.trigger("nba2k27-auto-green", "auto-green-shot", false)
            end
            """);
        var saved = StudioProfile.CreateDefault().WithLuaScript(chain)
            .WithBinding(ControlId.LargeLeft, new(ScriptKind.Lua, LuaScriptId: chain.Id));
        var resolved = ControllerActionResolver.Resolve(saved, [plugin]);
        var live = resolved.LuaScripts[chain.Id];
        Check(!live.Source.Contains("stale script") && live.Source.Contains("auto-green-shot") &&
            saved.LuaScripts[chain.Id] == chain && resolved.Bindings == saved.Bindings, "Chain resolution changed the profile or trigger.");
        var signal = live.PoseSignals![plugin.Id];
        var points = new VisionKeypoint[17];
        points[9] = new(.30, .5, .95);
        points[10] = new(.70, .5, .95);
        var person = new VisionPersonPose(new(.20, .1, .6, .8), .95, points);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long At(int ms) => start + ms * System.Diagnostics.Stopwatch.Frequency / 1000;
        void Frame(int ms, int x, int subject = 1)
        {
            var pixels = new byte[100 * 100 * 4];
            for (int row = 0; row < 100; row++)
            for (int col = 0; col < 100; col++)
                if ((row-55)*(row-55) + (col-x)*(col-x) <= 25)
                {
                    int offset = (100 * row + col) * 4;
                    pixels[offset] = 32; pixels[offset+1] = 95; pixels[offset+2] = 190;
                }
            signal.Observe(new VisionSceneInput(new(1, 0, At(ms), [person], 1, "test"), new(0,0,1,1), 100, 100)
                { Pixels = pixels, Width = 100, Height = 100, Stride = 400 },
                new(subject, VisionSceneRole.Subject, true, person), 1);
        }
        Frame(-100, 30);
        Check(signal.Read(At(-100)) == 0, "Accepted a single frame.");
        Frame(0, 30);
        Check(signal.Read(At(0)) == -1, "Left hand not detected.");
        var playback = new MacroEngine();
        var clock = new FrameClock(signal, At(0));
        playback.Apply(resolved.WithLuaScript(live with
        {
            PoseSignals = new Dictionary<string, IControllerPoseSignal>(live.PoseSignals!) { [plugin.Id] = clock }
        }));
        playback.SetEnabled(true);
        playback.Tick(default, PaddleButtons.None, true, 0);
        clock.Now = At(4);
        Check(playback.Tick(default, PaddleButtons.LargeLeft, true, 4).RightX == 32767, "Live left hand did not override fallback.");
        clock.Now = At(44);
        playback.Tick(default, PaddleButtons.LargeLeft, true, 44);
        clock.Now = At(92);
        playback.Tick(default, PaddleButtons.LargeLeft, true, 92);
        Check(playback.ActivePluginTrigger?.ActionId == "auto-green-shot", "Combined trigger lost.");
        Frame(80, 50);
        Frame(160, 70);
        Check(signal.Read(At(160)) == -1, "Single crossover frame changed direction.");
        Frame(240, 70);
        Check(signal.Read(At(240)) == 1 && signal.Read(At(561)) == 0, "Right hand or expiry failed.");
        Frame(320, 30, 2);
        Check(signal.Read(At(320)) == 0, "Carried possession between players.");

        // 1. Auto Quick Stop: steering vs fixed ball hand, flick lengths, and settle pauses.
        foreach (int steer in new[] { 1, -1 })
        foreach (int flick in new[] { 20, 40, 120 })
        foreach (int settle in new[] { 0, 45 })
        {
            var trace = Play("auto-quick-stop", new() { ["flick-ms"] = flick, ["settle-ms"] = settle, ["ball-hand"] = steer }, steer: -steer);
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
            var ignored = Play(hand == 1 ? "auto-quick-stop-right" : "auto-quick-stop-left", new() { ["ball-hand"] = -hand }, steer: -hand);
            Check(ignored.Running.Any(o => o.State.RightX == -hand * 32767), "Fixed ball hand changed with steering.");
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

        Console.WriteLine("SUCCESS quick stop: ControllerActions (4 Lua scripts), Auto RS flick, L2/LT brake, and early cancellation.");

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
