using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// Runs the real detector, predictor and controller timing on the shots in a
// saved game recording. Output is simulated and never reaches a console.
internal static class GameMeterReplay
{
    private const double Before = 700, After = 1500;
    private sealed record Row(double FromPressMs, string? Message, bool Acquired, double Progress, double? X, double? Y,
        double? RawFill, double? RawX, double? RawY, bool Ambiguous, bool Forecast, double Ms);

    internal static void Run(string recording, string settingsFile, string profileFile, string output, string[] times)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(recording, "recording.json")));
        var segment = manifest.RootElement.GetProperty("segments")[0];
        int width = segment.GetProperty("width").GetInt32(), height = segment.GetProperty("height").GetInt32();
        long startTicks = segment.GetProperty("startTicks").GetInt64();
        var frames = Table(Path.Combine(recording, "frames.csv")).Select(r => (Ms: Number(r["video_ms"]), Ticks: long.Parse(r["pc_ticks"]))).ToArray();
        var inputs = Table(Path.Combine(recording, "controller.csv")).Select(r => (Ticks: long.Parse(r["pc_ticks"]),
            Paddles: (PaddleButtons)int.Parse(r["paddles"]), State: new ControllerState(ushort.Parse(r["buttons"]), byte.Parse(r["left_trigger"]),
                byte.Parse(r["right_trigger"]), short.Parse(r["left_x"]), short.Parse(r["left_y"]), short.Parse(r["right_x"]), short.Parse(r["right_y"])))).ToArray();
        // Older recordings lack paddles. The stick that Studio pulled down for
        // the shot starts with the same press. Keep it held through the stroke.
        if (inputs.All(i => i.Paddles == 0))
        {
            long held = 0;
            int row = 0;
            foreach (var sent in Table(Path.Combine(recording, "controller.csv")))
            {
                if (short.Parse(sent["sent_right_y"]) < -28000 && inputs[row].State.RightY > -8000) held = inputs[row].Ticks;
                if (held > 0 && inputs[row].Ticks - held < 4000000) inputs[row] = inputs[row] with { Paddles = PaddleButtons.LargeRight };
                row++;
            }
        }
        var presses = new List<long>();
        for (int i = 1; i < inputs.Length; i++)
            if (inputs[i].Paddles.HasFlag(PaddleButtons.LargeRight) && !inputs[i - 1].Paddles.HasFlag(PaddleButtons.LargeRight)) presses.Add(inputs[i].Ticks);
        if (times.Length > 0) presses = presses.Where(p => times.Any(t => Math.Abs(Number(t) - (p - startTicks) / 1e7) < .5)).ToList();

        using var saved = JsonDocument.Parse(File.ReadAllBytes(settingsFile));
        var settings = saved.RootElement.GetProperty("settings").Deserialize<VisionSettings>(NbaMeterSettings.Json)!;
        var shots = new List<object>();
        foreach (long press in presses)
        {
            // Every shot starts from the same saved timing. Learning stays in a copy.
            string timing = Path.GetFullPath(output) + ".timing";
            if (Directory.Exists(timing)) Directory.Delete(timing, true);
            Directory.CreateDirectory(Path.Combine(timing, "MeterTiming"));
            foreach (string file in Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profileFile))!, "MeterTiming")))
                File.Copy(file, Path.Combine(timing, "MeterTiming", Path.GetFileName(file)));
            using var stored = JsonDocument.Parse(File.ReadAllBytes(profileFile));
            var profile = stored.RootElement.GetProperty("profile").Deserialize<Nba2K27ShotProfile>(NbaMeterSettings.Json)! with { MeterTimingDirectory = timing };
            var config = NbaMeterSettings.Read(settings);
            using var predictor = new NbaMeterPredictor(profile, config, settings);
            var raw = NbaMeterDetectorFactory.Create(config);
            var arbiter = new ControllerOutputArbiter(Stopwatch.Frequency);
            arbiter.Configure(settings, predictor.Action with { TriggerControlsMask = (uint)ControlId.LargeRight });
            arbiter.BeginSession();
            double pressMs = (press - startTicks) / 1e4;
            int first = Array.FindIndex(frames, f => f.Ms >= pressMs - Before), last = Array.FindLastIndex(frames, f => f.Ms <= pressMs + After);
            long poll = frames[first].Ticks;
            int input = Array.FindLastIndex(inputs, i => i.Ticks <= poll);
            arbiter.Sample(default, default, true, true, false, poll);
            if (!arbiter.SetArmed(true)) throw new InvalidOperationException(arbiter.Status.Message);
            var rows = new List<Row>();
            byte[] pixels = new byte[width * height * 4];
            double from = first == 0 ? 0 : (frames[first - 1].Ms + frames[first].Ms) / 2000;
            using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { "-nostdin", "-v", "error", "-threads", "2", "-protocol_whitelist", "file", "-ss", from.ToString("0.00000", CultureInfo.InvariantCulture),
                    "-i", Path.GetFullPath(Path.Combine(recording, "game.mp4")), "-map", "0:v:0", "-frames:v", (last - first + 1).ToString(),
                    "-vf", "scale=in_color_matrix=bt709:in_range=tv", "-fps_mode", "passthrough", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }
            })!;
            for (int n = first; n <= last; n++)
            {
                if (decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) != pixels.Length) break;
                long ticks = frames[n].Ticks, now = ticks + 40000;
                for (; poll <= now; poll += Stopwatch.Frequency / 500)
                {
                    while (input + 1 < inputs.Length && inputs[input + 1].Ticks <= poll) input++;
                    arbiter.Sample(inputs[input].State, inputs[input].State, true, true, false, poll, poll, inputs[input].Paddles);
                    arbiter.RecordOutputSubmitted(arbiter.Output, poll);
                }
                var before = arbiter.Status;
                var context = new VisionSignalContext(inputs[input].State, now, before.SessionGeneration, before.ShotToken, before.ShotStartedTimestamp, true)
                {
                    HeldPaddles = inputs[input].Paddles, HoldStartedTimestamp = arbiter.HoldStartedTimestamp, StrokeAnchorTimestamp = arbiter.StrokeAnchorTimestamp,
                    AssignedTriggerMask = (uint)ControlId.LargeRight, TriggerSample = arbiter.TriggerSample, MinimumStrokeLeadMs = arbiter.MinimumStrokeLeadMs
                };
                long began = Stopwatch.GetTimestamp();
                var signal = predictor.Observe(pixels, width, height, width * 4, n, 1, ticks, context);
                double cost = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                if (signal.HasDecision && before.ShotToken != 0)
                    arbiter.Submit(new(before.SessionGeneration, before.ShotToken, n, ticks, now, signal.TimeToTargetMs ?? 0, signal.Confidence,
                        signal.UncertaintyMs, signal.Acquired && !signal.InvalidateAttempt)
                        { BackupAnchorTimestamp = signal.BackupAnchorTimestamp, WithdrawPendingForecast = signal.WithdrawPendingForecast,
                          ContinueCommittedAction = signal.ContinueCommittedAction && !signal.InvalidateAttempt, StrokeDurationMs = signal.StrokeDurationMs,
                          TrackingFailure = signal.InvalidateAttempt ? signal.Message : null }, now);
                if (ticks < press) continue;
                var seen = raw.Detect(pixels, width, height, width * 4, ticks);
                rows.Add(new((ticks - press) / 1e4, signal.Message, signal.Acquired, signal.Progress, signal.Region?.Left, signal.Region?.Top,
                    seen is { MeasuredFill: true } m ? m.Progress : null, seen?.TargetX, seen?.TargetY, raw.Ambiguous, signal.TimeToTargetMs.HasValue, cost));
            }
            if (!decoder.HasExited) decoder.Kill();
            var receipt = arbiter.LastAttempt;
            shots.Add(new { seconds = (press - startTicks) / 1e7, outcome = receipt?.Outcome.ToString(), receipt?.CancellationReason,
                strokeMs = receipt is { ActualAnchorTimestamp: > 0 } r ? (r.ActualAnchorTimestamp - press) / 1e4 : (double?)null,
                finish = receipt is null ? null : profile.MeterEvidence.Match(receipt), rows });
            Console.WriteLine($"{(press - startTicks) / 1e7:F2}s {receipt?.Outcome} {receipt?.CancellationReason} raw fill {rows.Count(r => r.RawFill.HasValue)}/{rows.Count} tracked {rows.Count(r => r.Acquired)}");
        }
        if (Directory.Exists(Path.GetFullPath(output) + ".timing")) Directory.Delete(Path.GetFullPath(output) + ".timing", true);
        File.WriteAllText(output, JsonSerializer.Serialize(shots, new JsonSerializerOptions(NbaMeterSettings.Json) { WriteIndented = false }));

        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        static IEnumerable<Dictionary<string, string>> Table(string path)
        {
            using var reader = new StreamReader(path);
            var names = reader.ReadLine()!.Split(',');
            while (reader.ReadLine() is { } line) yield return names.Zip(line.Split(',')).ToDictionary(p => p.First, p => p.Second);
        }
    }
}
