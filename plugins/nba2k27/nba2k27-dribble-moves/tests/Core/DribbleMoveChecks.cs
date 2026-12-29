using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;

/// <summary>Plays the dribble moves through Studio's real engine at its 4 ms input rate.
/// This checks what Studio sends. It cannot show how the game responds.</summary>
internal static class DribbleMoveChecks
{
    public static async Task Main(string[] args)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "catalog.json"))) root = root.Parent;
        if (root is null) throw new Exception("Cannot locate the Marketplace folder.");
        if (args is ["--packages"]) { await PackageChecks.Run(root.FullName); return; }
        string folder = Path.Combine(root.FullName, "plugins/nba2k27-dribble-moves/dribble-moves");
        var page = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "moves.json"))).RootElement;
        var sources = page.GetProperty("moves").EnumerateArray().ToDictionary(move => move.GetProperty("file").GetString()!, move =>
            new LuaControllerScript(move.GetProperty("id").GetGuid(), move.GetProperty("label").GetString()!, File.ReadAllText(Path.Combine(folder, move.GetProperty("file").GetString() + ".lua"))));
        var defaults = page.GetProperty("settings").EnumerateArray().ToImmutableDictionary(setting => setting.GetProperty("id").GetString()!, setting => setting.GetProperty("default").GetDouble());
        Check(Directory.GetFiles(folder, "*.lua").Length == sources.Count, "A Lua file is not listed in moves.json.");
        // Studio 1.9.0-beta.62 gave the separate pack's scripts these IDs. Sharing them lets the page manage moves added there.
        foreach (var (file, script) in sources)
            Check(script.Id == new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"nba2k27-dribble-moves:1.0.0:scripts/{file}.lua")).AsSpan(0, 16)), file + " has a different ID.");

        var plugin = new AccessRelay.Dribble.DribbleFactory().Create(new GamePluginContext(".", null));
        Check(plugin.ControllerActions.Count == sources.Count - 1, "Every individual move must be installed.");
        foreach (var (name, expected) in sources.Where(kv => kv.Key != "combo"))
        {
            var action = plugin.ControllerActions.Single(a => a.Id == name);
            Check(action.Script is { } actual && actual.Id == expected.Id &&
                actual.Source.ReplaceLineEndings() == expected.Source.ReplaceLineEndings() &&
                defaults.All(pair => actual.Tuning[pair.Key] == pair.Value), "Installed action mismatch: " + name);
        }

        // Directions for a ball in the right hand. X mirrors for the left. Moves that change hands go away from the ball.
        var singles = new Dictionary<string, (int X, int Y, bool Switches)[]>
        {
            ["crossover"] = [(-1, 1, true)], ["between-legs"] = [(-1, 0, true)], ["behind-back"] = [(-1, -1, true)],
            ["hesitation"] = [(1, 0, false)], ["in-and-out"] = [(0, 1, false)], ["stepback"] = [(0, -1, false)],
            ["spin"] = [(1, 0, true), (1, -1, true), (0, -1, true), (-1, -1, true), (-1, 0, true)],
            ["half-spin"] = [(1, 0, true), (1, -1, true), (0, -1, true)],
            ["breakdown"] = [(0, 0, false), (0, 1, false)], ["escape"] = [(0, 0, true), (-1, 1, true)]
        };
        string[] triggered = ["breakdown", "escape"];
        Check(sources.Count == singles.Count + 2, "A script has no test.");

        foreach (var (name, path) in singles)
        foreach (int hand in new[] { 1, -1 })
        foreach (int flick in new[] { 20, 60, 200 })
        {
            var trace = Play(name, new() { ["flick-ms"] = flick, ["ball-hand"] = hand });
            Expect(trace, path.Select(step => (step.X * hand, step.Y)), $"{name}, hand {hand}, flick {flick}");
            Check(trace.EndedAt <= 500, $"{name} took {trace.EndedAt} ms.");
            Check(trace.Steps.All(step => step.Duration >= Math.Min(flick, 20)), $"{name} sent a step too short to see.");
            Check(trace.Outputs.Where(o => o.Running).All(o => o.State.RightTrigger == (triggered.Contains(name) ? 255 : 90)), $"{name} trigger");
        }

        // The left stick picks the side to go to, over the starting hand.
        foreach (var (name, path) in singles)
        foreach (int steer in new[] { 1, -1 })
        {
            int hand = path[^1].Switches ? -steer : steer;
            var trace = Play(name, new() { ["ball-hand"] = -hand }, steer: steer);
            Expect(trace, path.Select(step => (step.X * hand, step.Y)), $"{name}, steering {steer}");
            var ignored = Play(name, new() { ["ball-hand"] = -hand, ["use-left-stick"] = 0 }, steer: steer);
            Expect(ignored, path.Select(step => (step.X * -hand, step.Y)), $"{name}, ignoring the left stick");
        }

        Expect(Play("escape", new() { ["escape-move"] = 2 }), [(0, 0), (1, 0)], "escape hesitation");
        Expect(Play("escape", new() { ["escape-move"] = 3 }), [(0, 0), (-1, -1)], "escape behind the back");

        // A combo follows the ball: crossover, behind the back from the other hand, hesitation, stepback.
        foreach (int hand in new[] { 1, -1 })
        {
            var combo = Play("combo", new() { ["ball-hand"] = hand, ["combo-1"] = 1, ["combo-2"] = 3, ["combo-3"] = 4, ["combo-4"] = 6 });
            Expect(combo, [(-hand, 1), (0, 0), (hand, -1), (0, 0), (hand, 0), (0, 0), (0, -1)], "combo hand " + hand);
        }
        var skipped = Play("combo", new() { ["combo-1"] = 0, ["combo-2"] = 2, ["combo-3"] = 0, ["combo-4"] = 2 });
        Expect(skipped, [(-1, 0), (0, 0), (1, 0)], "combo with empty places");
        var slowest = Play("combo", new() { ["flick-ms"] = 200, ["gap-ms"] = 500, ["combo-3"] = 1, ["combo-4"] = 1 });
        Check(slowest.EndedAt <= 2500, $"The longest combo took {slowest.EndedAt} ms.");
        var empty = Play("combo", new() { ["combo-1"] = 0, ["combo-2"] = 0 });
        Check(empty.Outputs.All(o => o.State.RightX == 0 && o.State.RightY == 0), "An empty combo moved the stick.");

        // The page replaces only the step list of this file, so test it with every move and with a long combo.
        string builder = File.ReadAllText(Path.Combine(folder, "builder/combo.lua")).ReplaceLineEndings("\n");
        var steppable = page.GetProperty("moves").EnumerateArray().Where(move => move.TryGetProperty("combo", out var combo) && combo.GetBoolean())
            .Select(move => move.GetProperty("file").GetString()!).ToArray();
        Check(steppable.Length == 8, "The page offers a different set of combo moves.");
        foreach (string name in steppable)
        foreach (int hand in new[] { 1, -1 })
        foreach (int steer in new[] { 0, 1, -1 })
            Expect(Play(Built((name, 0)), new() { ["ball-hand"] = hand }, steer: steer),
                Play(name, new() { ["ball-hand"] = hand }, steer: steer).Steps.Select(step => (step.X, step.Y)), $"built {name}, hand {hand}, steering {steer}");
        foreach (int hand in new[] { 1, -1 })
        {
            var built = Play(Built(("hesitation", 60), ("crossover", 200), ("stepback", 40), ("crossover", 0)), new() { ["ball-hand"] = hand, ["gap-ms"] = 500 });
            Expect(built, [(hand, 0), (0, 0), (-hand, 1), (0, 0), (0, -1), (0, 0), (hand, 1)], "built combo hand " + hand);
            Check(built.Steps[1].Duration is >= 60 and <= 68 && built.Steps[3].Duration is >= 200 and <= 208 && built.Steps[5].Duration is >= 40 and <= 48,
                "A built combo did not keep its own waits: " + string.Join(" ", built.Steps));
        }
        var full = Play(Built(Enumerable.Repeat(("spin", 1000), 12).ToArray()), new() { ["flick-ms"] = 200 }, until: 20000);
        Check(full.EndedAt < 20000, "The longest built combo did not end.");
        for (int stop = 14; stop < 400; stop += 24) Play(Built(("crossover", 60), ("spin", 60)), [], stopAt: stop);

        string Built(params (string Move, int Wait)[] steps)
        {
            int start = builder.IndexOf("local steps = {\n", StringComparison.Ordinal), end = builder.IndexOf("\n}\n", start, StringComparison.Ordinal);
            string source = builder[..start] + "local steps = {\n" + string.Join("\n", steps.Select(step => $"    {{ \"{step.Move}\", {step.Wait} }},")) + builder[end..];
            string name = "built " + string.Join(", ", steps);
            sources[name] = new(Guid.NewGuid(), "Built combo", source);
            return name;
        }

        // The size-up repeats while held and stops at once on release.
        foreach (int hand in new[] { 1, -1 })
        {
            var held = Play("size-up", new() { ["ball-hand"] = hand }, heldFor: 600);
            Expect(held, [(-hand, 0), (0, 0), (hand, 0), (0, 0), (-hand, 0), (0, 0), (hand, 0)], "size-up hand " + hand);
            Check(held.EndedAt is >= 600 and <= 608, $"The size-up stopped at {held.EndedAt} ms.");
        }
        var longHold = Play("size-up", [], heldFor: 58000, until: 58000);
        Check(longHold.EndedAt is > 54000 and < 56000, "A long size-up did not end cleanly.");

        // Stopping at any point gives every input back.
        foreach (string name in singles.Keys.Append("combo").Append("size-up"))
            for (int stop = 14; stop < 400; stop += 24) Play(name, [], heldFor: 400, stopAt: stop);

        Console.WriteLine($"SUCCESS dribble moves: directions for both hands, steering, timing limits, combos, built combos, held size-up, untouched inputs and stopping.");

        Trace Play(string name, Dictionary<string, double> tuning, int steer = 0, int heldFor = 8, int? stopAt = null, int until = 3000)
        {
            var script = sources[name] with { Tuning = defaults.SetItems(tuning) };
            var profile = StudioProfile.CreateDefault().WithLuaScript(script).WithBinding(ControlId.LargeLeft, new(ScriptKind.Lua, Consume: true, LuaScriptId: script.Id));
            var engine = new MacroEngine(); engine.Apply(profile); engine.SetEnabled(true);
            // The player keeps steering, holds a button and part of a trigger.
            var player = new ControllerState { LeftX = (short)(steer * 24000), LeftY = 15000, LeftTrigger = 40, RightTrigger = 90, Buttons = (ushort)ControlId.B };
            engine.Tick(player, PaddleButtons.None, true, 0);
            var outputs = new List<(int At, ControllerState State, bool Running)>();
            int ended = -1;
            for (int at = 0; at <= until; at += 4)
            {
                if (stopAt is { } stop && at >= stop) { engine.Stop(); }
                var state = engine.Tick(player, at < heldFor ? PaddleButtons.LargeLeft : PaddleButtons.None, true, 10 + at);
                var status = engine.Status;
                Check(status.Error is null, $"{name}: {status.Error}");
                Check(state.LeftX == player.LeftX && state.LeftY == player.LeftY && state.LeftTrigger == player.LeftTrigger && state.Buttons == player.Buttons,
                    $"{name} changed an input it does not use.");
                outputs.Add((at, state, status.IsActive));
                if (status.IsActive) continue;
                Check(state == player, $"{name} kept an input after it ended.");
                if (ended < 0) ended = at;
                if (at > ended + 40 && at >= heldFor) break;
            }
            Check(ended >= 0, name + " did not end.");
            var steps = new List<(int X, int Y, int Duration)>();
            foreach (var (_, state, _) in outputs.Where(o => o.Running))
            {
                var point = (Math.Sign(state.RightX), Math.Sign(state.RightY));
                if (steps.Count > 0 && (steps[^1].X, steps[^1].Y) == point) steps[^1] = (point.Item1, point.Item2, steps[^1].Duration + 4);
                else steps.Add((point.Item1, point.Item2, 4));
            }
            return new(outputs, steps, ended);
        }

        static void Expect(Trace trace, IEnumerable<(int X, int Y)> path, string name)
        {
            var actual = trace.Steps.Select(step => (step.X, step.Y)).ToArray();
            Check(actual.SequenceEqual(path), $"{name}: sent {string.Join(" ", actual)}");
        }
        static void Check(bool pass, string message) { if (!pass) throw new Exception(message); }
    }

    private sealed record Trace(List<(int At, ControllerState State, bool Running)> Outputs, List<(int X, int Y, int Duration)> Steps, int EndedAt);
}
