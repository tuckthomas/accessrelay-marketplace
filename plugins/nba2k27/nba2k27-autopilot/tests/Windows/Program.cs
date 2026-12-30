extern alias dribble;
extern alias defender;
using LockdownFactory = defender::AccessRelay.Nba2k27LockdownDefender.Nba2k27LockdownDefenderFactory;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using AccessRelayStudio.Vision;
using Microsoft.ML.OnnxRuntime;

internal static class Program
{
    private const int Width = 2560, Height = 1440, Stride = Width * 4;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static int Main(string[] args)
    {
        if (args is ["--actions"])
        {
            VerifyInstalledActions();
            return 0;
        }
        if (args.Length >= 5 && args[0] == "--calibrate-shots")
        {
            CalibrateShots(args[1], args[2], args[3], args[4..]);
            return 0;
        }
        if (args.Length == 7 && args[0] is "--replay-game" or "--replay-threes")
        {
            ReplayGame(args[1], args[2], args[3],
                double.Parse(args[4], CultureInfo.InvariantCulture),
                double.Parse(args[5], CultureInfo.InvariantCulture),
                args[6], args[0] == "--replay-threes");
            return 0;
        }
        if (args.Length is 9 or 10 && args[0] == "--ball-log")
        {
            LoadOnnxRuntime(args[1]);
            BallLog.Run(args[2], args[3], double.Parse(args[4], CultureInfo.InvariantCulture), double.Parse(args[5], CultureInfo.InvariantCulture),
                args[6], int.Parse(args[7], CultureInfo.InvariantCulture), int.Parse(args[8], CultureInfo.InvariantCulture),
                args.Length == 10 ? args[9] : null);
            return 0;
        }
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  --calibrate-shots <runtimeRoot> <modelsDir> <outputJson> <diagDir1> [diagDir2 ...]");
        Console.Error.WriteLine("  --replay-game | --replay-threes <runtimeRoot> <modelsDir> <gameMp4> <fromSec> <lengthSec> <outputJson>");
        Console.Error.WriteLine("  --ball-log <runtimeRoot> <modelsDir> <gameMp4> <fromSec> <lengthSec> <output.jsonl> <width> <height> [detector-manifest.json]");
        return 1;
    }

    private static void LoadOnnxRuntime(string runtimeRoot)
    {
        runtimeRoot = Path.GetFullPath(runtimeRoot);
        var paths = new List<string> { runtimeRoot };
        var cuda = Path.Combine(runtimeRoot, "CudaRuntime");
        if (Directory.Exists(cuda))
            paths.AddRange(Directory.EnumerateFiles(cuda, "*.dll", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName).OfType<string>().Distinct());
        Environment.SetEnvironmentVariable("PATH",
            string.Join(Path.PathSeparator, paths) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        OrtEnv.DisableDllImportResolver = true;
        NativeLibrary.SetDllImportResolver(typeof(OrtEnv).Assembly, (name, _, _) =>
            name is "onnxruntime" or "onnxruntime.dll"
                ? NativeLibrary.Load(Path.Combine(runtimeRoot, "onnxruntime.dll"))
                : 0);
    }

    private static void CalibrateShots(string runtimeRoot, string modelsDir, string outputJson, string[] diagDirs)
    {
        LoadOnnxRuntime(runtimeRoot);
        using var models = new VisionAnalysisModels(NbaCaptureModels.Models, VisionExecutionProvider.Cpu, modelsDir, poseOnly: true);

        var pixels = new byte[Width * Height * 4];
        var thumb = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
        var results = new List<ShotCalibrationRow>();

        foreach (var dir in diagDirs)
        {
            if (!Directory.Exists(dir)) continue;
            string sessionName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var jsonFiles = Directory.EnumerateFiles(dir, "shot-*.json").Order().ToArray();
            Console.WriteLine($"Scanning {sessionName} ({jsonFiles.Length} shot files)...");

            foreach (var jf in jsonFiles)
            {
                string mp4 = Path.ChangeExtension(jf, ".mp4");
                if (!File.Exists(mp4)) continue;

                using var doc = JsonDocument.Parse(File.ReadAllBytes(jf));
                var root = doc.RootElement;
                if (!TryReadFeedbackDistance(root, out double reportedFt, out string rawDist, out string timing))
                    continue;
                if (reportedFt < 10.0 || reportedFt > 40.0) continue;

                double freq = root.TryGetProperty("stopwatchFrequency", out var fProp) ? fProp.GetDouble() : Stopwatch.Frequency;
                long videoStart = root.TryGetProperty("videoStartTicks", out var vsProp) && vsProp.ValueKind == JsonValueKind.Number
                    ? vsProp.GetInt64() : 0;
                long pressTicks = FindPressTicks(root);
                double pressSec = videoStart > 0 && pressTicks > videoStart
                    ? (pressTicks - videoStart) / freq
                    : 1.5;

                double clipDur = ProbeDuration(mp4);
                if (clipDur <= 0.4) continue;
                double winStart = Math.Clamp(pressSec - 0.70, 0.1, Math.Max(0.1, clipDur - 0.85));
                double winLen = Math.Min(0.85, clipDur - winStart - 0.05);
                if (winLen < 0.25) continue;

                NbaHoop? lastHoop = null;
                VisionPoint? lastBar = null;
                var samples = new List<FrameSample>();

                using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    ArgumentList =
                    {
                        "-nostdin", "-v", "error", "-threads", "2", "-protocol_whitelist", "file",
                        "-ss", winStart.ToString("0.000", CultureInfo.InvariantCulture),
                        "-t", winLen.ToString("0.000", CultureInfo.InvariantCulture),
                        "-i", Path.GetFullPath(mp4),
                        "-vf", FormattableString.Invariant($"fps=4,scale={Width}:{Height}"),
                        "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
                    }
                })!;

                int frameIdx = 0;
                while (frameIdx < 4 && decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length)
                {
                    double sampleSec = winStart + frameIdx / 4.0;
                    frameIdx++;
                    var hoop = ProjectedCourt.FindHoop(pixels, Width, Height, Stride, lastHoop);
                    if (hoop is not null) lastHoop = hoop;
                    var bar = NbaStaminaBar.Find(pixels, Width, Height, Stride, lastBar);
                    if (bar is not null) lastBar = bar;

                    using var frame = new CapturedVisionFrame(pixels, Width, Height, frameIdx, frameIdx, 1, static () => { });
                    var region = new VisionCrop(0, 0, 1, 1);
                    var (tw, th) = VisionPoseWorker.Prepare(frame, region, thumb);
                    var people = VisionPoseWorker.Analyze(models, thumb, tw, th, region, default);

                    if (hoop is not { } h || people.Length == 0) continue;

                    if (ProjectedCourt.From(h, Width / (double)Height) is not { } court) continue;

                    VisionPersonPose? myPose = null;
                    if (bar is { } b)
                    {
                        myPose = people
                            .Where(p => p.Confidence >= .35)
                            .Select(p => (Pose: p, Dist: Math.Abs(p.Bounds.Left + p.Bounds.Width * .5 - b.X) + Math.Abs(p.Bounds.Top + p.Bounds.Height - b.Y)))
                            .Where(x => x.Dist < .18)
                            .OrderBy(x => x.Dist)
                            .Select(x => x.Pose)
                            .FirstOrDefault();
                    }

                    bool barMatched = myPose is not null;
                    if (myPose is null) continue;
                    double camHeight = court.CameraHeight;

                    double px = myPose.Bounds.Left + myPose.Bounds.Width * .5;
                    double py = myPose.Bounds.Top + myPose.Bounds.Height;
                    var posePt = court.OnFloor(px, py);

                    double? ankleX = null, ankleY = null, ankleDist = null, ankleAcross = null, ankleOut = null;
                    if (myPose.Keypoints.Length >= 17)
                    {
                        var la = myPose.Keypoints[15];
                        var ra = myPose.Keypoints[16];
                        if (la.Confidence >= .35 && ra.Confidence >= .35)
                        {
                            ankleX = (la.X + ra.X) * .5;
                            ankleY = Math.Max(la.Y, ra.Y);
                            var ap = court.OnFloor(ankleX.Value, ankleY.Value);
                            ankleAcross = ap.Across;
                            ankleOut = ap.Out;
                            ankleDist = ap.Length;
                        }
                    }

                    double? barDist = null, barAcross = null, barOut = null;
                    if (bar is { } bv)
                    {
                        var bp = court.OnFloor(bv.X, bv.Y);
                        barAcross = bp.Across;
                        barOut = bp.Out;
                        barDist = bp.Length;
                    }

                    samples.Add(new FrameSample(
                        sampleSec, h.X, h.Y, h.Width, camHeight,
                        bar?.X, bar?.Y, px, py, myPose.Bounds.Height,
                        ankleX, ankleY,
                        posePt.Across, posePt.Out, posePt.Length,
                        ankleAcross, ankleOut, ankleDist,
                        barAcross, barOut, barDist,
                        barMatched, people.Length));
                }
                decoder.Kill(entireProcessTree: true);
                decoder.WaitForExit();

                if (samples.Count == 0)
                {
                    Console.WriteLine($"  SKIP {Path.GetFileNameWithoutExtension(jf)} ({rawDist}): no matched hoop+bar+pose (hoop={lastHoop.HasValue}, bar={lastBar.HasValue})");
                    results.Add(new(sessionName, Path.GetFileNameWithoutExtension(jf), rawDist, reportedFt, timing, pressSec, clipDur, 0, null, null, null, null, null, null, null, null, null, null, null, null, []));
                    continue;
                }

                var med = samples.OrderBy(s => s.PoseDist).ElementAt(samples.Count / 2);
                double? medAnkle = Median(samples.Where(s => s.AnkleDist.HasValue).Select(s => s.AnkleDist!.Value));
                double? medBar = Median(samples.Where(s => s.BarDist.HasValue).Select(s => s.BarDist!.Value));
                results.Add(new(
                    sessionName, Path.GetFileNameWithoutExtension(jf), rawDist, reportedFt, timing, pressSec, clipDur,
                    samples.Count, med.PoseDist, medAnkle, medBar,
                    med.PoseAcross, med.PoseOut, med.HoopX, med.HoopY, med.HoopWidth, med.CameraHeight,
                    med.PoseX, med.PoseBottomY, med.PoseHeight, samples));
                Console.WriteLine(FormattableString.Invariant(
                    $"  {Path.GetFileNameWithoutExtension(jf)}  reported={reportedFt,5:0.0} ({rawDist,-5})  pose={med.PoseDist,5:0.0} (err={med.PoseDist - reportedFt:+0.0;-0.0})  ankle={medAnkle?.ToString("0.0", CultureInfo.InvariantCulture) ?? "-",5}  bar={medBar?.ToString("0.0", CultureInfo.InvariantCulture) ?? "-",5}  cam={med.CameraHeight:0.0}  n={samples.Count}"));
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputJson))!);
        File.WriteAllText(outputJson, JsonSerializer.Serialize(results, JsonOpts));
        PrintSummary("ALL SHOTS (zero-shot calibrated)", results);
        PrintSummary("MID-RANGE (10–23.5 ft)", results.Where(r => r.ReportedFt is >= 10 and < 23.5).ToList());
        PrintSummary("3-POINT (>=23.5 ft)", results.Where(r => r.ReportedFt >= 23.5).ToList());
        PrintSelfCalibratedSummary(results);
    }

    private static void PrintSelfCalibratedSummary(List<ShotCalibrationRow> rows)
    {
        var errs = new List<double>();
        Console.WriteLine("\n=== AFTER 1-SHOT BANNER SELF-CALIBRATION ===");
        foreach (var group in rows.Where(r => r.PoseDist.HasValue).GroupBy(r => r.Session))
        {
            var list = group.ToList();
            if (list.Count < 2) continue;
            double firstRaw = list[0].PoseDist!.Value;
            double scale = firstRaw >= 6.0 ? Math.Clamp(0.35 + 0.65 * (list[0].ReportedFt / firstRaw), ProjectedCourt.MinScale, ProjectedCourt.MaxScale) : 1.0;
            var gErrs = new List<double>();
            for (int i = 1; i < list.Count; i++)
            {
                double raw = list[i].PoseDist!.Value;
                double pred = raw * scale;
                gErrs.Add(pred - list[i].ReportedFt);
                errs.Add(pred - list[i].ReportedFt);
                if (raw >= 6.0)
                {
                    double ratio = list[i].ReportedFt / raw;
                    if (ratio is >= 0.70 and <= 1.45)
                        scale = Math.Clamp(0.70 * scale + 0.30 * ratio, ProjectedCourt.MinScale, ProjectedCourt.MaxScale);
                }
            }
            PrintErr($"  {group.Key}", gErrs);
        }
        if (errs.Count > 0) PrintErr("  ALL HELD-OUT", errs);
    }

    private static void PrintSummary(string label, List<ShotCalibrationRow> rows)
    {
        var matched = rows.Where(r => r.PoseDist.HasValue).ToList();
        Console.WriteLine($"\n=== {label}: {matched.Count}/{rows.Count} matched ===");
        if (matched.Count == 0) return;
        PrintErr("  poseBottom", matched.Select(r => r.PoseDist!.Value - r.ReportedFt).ToList());
        var ankle = matched.Where(r => r.AnkleDist.HasValue).Select(r => r.AnkleDist!.Value - r.ReportedFt).ToList();
        if (ankle.Count > 0) PrintErr("  ankles    ", ankle);
        var bar = matched.Where(r => r.BarDist.HasValue).Select(r => r.BarDist!.Value - r.ReportedFt).ToList();
        if (bar.Count > 0) PrintErr("  staminaBar", bar);
    }

    private static void PrintErr(string name, List<double> errs)
    {
        errs.Sort();
        double p10 = errs[(int)Math.Clamp(errs.Count * 0.10, 0, errs.Count - 1)];
        double med = errs[errs.Count / 2];
        double p90 = errs[(int)Math.Clamp(errs.Count * 0.90, 0, errs.Count - 1)];
        double mean = errs.Average();
        double maxAbs = errs.Max(Math.Abs);
        Console.WriteLine(FormattableString.Invariant(
            $"{name}: n={errs.Count,2}  mean={mean:+0.00;-0.00}  med={med:+0.00;-0.00}  p10={p10:+0.00;-0.00}  p90={p90:+0.00;-0.00}  maxAbs={maxAbs:0.00} ft"));
    }

    private static AutopilotActions Prepare(NbaLiveAutopilotSession session)
    {
        var context = new GamePluginContext(".", null);
        var moves = new dribble::AccessRelay.Dribble.DribbleFactory().Create(context);
        var cross = moves.ControllerActions.Single(a => a.Id == "crossover").Script!;
        var profile = new StudioProfile().WithLuaScript(cross with { Tuning = cross.Tuning.SetItem("flick-ms", 96) });
        return AutopilotActions.Prepare(session, profile, [moves])!;
    }

    private static void VerifyInstalledActions()
    {
        var session = new NbaLiveAutopilotSession(new(), _ => { },
            (IVisionMovementPlugin)new LockdownFactory().Create(new GamePluginContext(".", null)));
        var bank = Prepare(session);
        long seq = 0;
        foreach (var spec in session.RequestedActions)
        {
            int hand = (int)spec.Parameters["ball-hand"];
            var request = new AutopilotActionRequest(++seq, spec.Key, -hand);
            bank.Poll(request, 0, 1000);
            if (!bank.Running || bank.Output.Buttons != 0) throw new Exception(spec.Key + " failed to start.");
            if (spec.ActionId is "auto-quick-stop" or "crossover" && Math.Sign(bank.Output.RightX) != -hand)
                throw new Exception("Hand mismatch " + spec.Key);
            int ms = 0;
            while (bank.Running) bank.Poll(request, ms += 4, 1000);
            if (bank.Output != default || bank.Result?.Outcome != AutopilotActionOutcome.Completed ||
                spec.ActionId == "crossover" && ms != 96) throw new Exception(spec.Key + " timing or cleanup failure.");
        }
        // Drive real installed Lua through the host poller. Every interrupt must neutralize the
        // current sample and no controller state may carry into a subsequent offline start.
        var pilot = new VisionAutopilot();
        var owner = (IVisionAutopilotPlugin)new Nba2k27AutopilotFactory().Create(new GamePluginContext(".", null));
        ControllerState Poll(long time, ControllerState physical = default)
        {
            pilot.Poll(physical, physical, default, default, true, true, false, 0, false, 1000, time, 1000);
            return pilot.Apply(physical, false);
        }
        foreach (var scenario in new[] { "manual", "F9", "online", "stale", "cut", "possession", "handoff" })
        {
            var active = Prepare(session);
            pilot.Start(new("test", owner, default, "", owner.AutopilotModels, Actions: active), session, 1);
            var run = pilot.Active!;
            var escape = new AutopilotActionRequest(1, "escape/1", -1);
            run.Latest = new(2, new("dribble") { ActionRequest = escape });
            if (Poll(2).RightTrigger != 255 || Poll(42).RightX >= 0) throw new Exception("Missing escape output.");
            if (scenario == "handoff")
            {
                if (Poll(102) != default || active.Result?.Outcome != AutopilotActionOutcome.Completed)
                    throw new Exception("Dribble held through Quick Stop.");
                run.Latest = new(110, new("stop") { ActionRequest = new(2, "auto-quick-stop/-1", 1) });
                if (Poll(110).RightX <= 0 || Poll(150) != default || Poll(195) != default)
                    throw new Exception("Stop or settle failed.");
                run.Latest = new(196, new("shoot", TriggerVisionAction: true));
                if (Poll(196) != default || !pilot.VirtualTriggerHeld) throw new Exception("Shot handoff failed.");
                continue;
            }
            if (scenario == "F9") pilot.Stop("Stop all");
            if (scenario == "online") run.AbortReason = "Online";
            if (scenario == "cut") run.Latest = new(43, new("camera cut"));
            if (scenario == "possession") run.CancelPendingAction = true;
            var manual = scenario == "manual" ? default(ControllerState) with { LeftY = 17000 } : default;
            if (Poll(scenario == "stale" ? 205 : 43, manual) != manual || active.Running ||
                active.Result?.Outcome != AutopilotActionOutcome.Cancelled || pilot.VirtualTriggerHeld)
                throw new Exception($"Failed to cancel escape on {scenario}.");
        }
        pilot.Start(new("test", owner, default, "", owner.AutopilotModels), session, 1);
        var hold = NbaLiveAutopilotSession.ToOutput("pick",
            new(NbaAutopilotAction.MoveToSpot, NbaThreePointGoal.Kind, "pick", HoldScreen: true));
        for (int t = 2; t < 1002; t++)
        {
            if ((t - 2) % 83 == 0) pilot.Active!.Latest = new(t, hold);
            if (Poll(t).Buttons != (ushort)ControlId.LeftBumper)
                throw new Exception($"LB dropped during an active pick at {t}.");
        }
        if (Poll(1200) != default) throw new Exception("Stale screen held LB.");
        Console.WriteLine($"SUCCESS {seq} installed actions, profile timing, screen hold, interruption and neutral handoff.");
    }

    private static void ReplayGame(string runtimeRoot, string modelsDir, string gameMp4, double fromSec, double lengthSec, string outputJson, bool threes)
    {
        LoadOnnxRuntime(runtimeRoot);
        using var poseModel = new VisionAnalysisModels(NbaCaptureModels.Models, VisionExecutionProvider.Cpu, modelsDir, poseOnly: true);
        using var ocrModel = new VisionAnalysisModels(NbaCaptureModels.Models, VisionExecutionProvider.Cpu, modelsDir, loadPose: false);

        var persisted = new List<NbaAutopilotState>();
        var session = new NbaLiveAutopilotSession(
            new NbaAutopilotState { ShotSelection = threes ? ShotSelection.ThreePoint : ShotSelection.MidRange },
            s => persisted.Add(s), (IVisionMovementPlugin)new LockdownFactory().Create(new GamePluginContext(".", null)));

        var bank = Prepare(session);
        var trace = new List<object>();
        long delivered = 0;
        const int rate = 12;
        var pixels = new byte[Width * Height * 4];
        var thumb = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
        var ticks = new List<ReplayTickRow>();
        int onlineHits = 0;

        Console.WriteLine($"Replaying {Path.GetFileName(gameMp4)} [{fromSec:0.0}s .. {fromSec + lengthSec:0.0}s] at {rate:0} Hz pose / 2 Hz OCR...");
        using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList =
            {
                "-nostdin", "-v", "error", "-threads", "2", "-protocol_whitelist", "file",
                "-ss", fromSec.ToString("0.000", CultureInfo.InvariantCulture),
                "-t", lengthSec.ToString("0.000", CultureInfo.InvariantCulture),
                "-i", Path.GetFullPath(gameMp4),
                "-vf", FormattableString.Invariant($"fps={rate},scale={Width}:{Height}"),
                "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
            }
        })!;

        int i = 0;
        while (decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length)
        {
            double elapsed = i / (double)rate;
            double sec = fromSec + elapsed;
            long capTicks = (long)((1.0 + sec) * Stopwatch.Frequency);
            i++;

            if ((i - 1) % (rate / 2) == 0)
            {
                var regions = new Dictionary<string, VisionTextRegion[]>(session.HudCrops.Count, StringComparer.Ordinal);
                foreach (var item in session.HudCrops)
                {
                    int x = Math.Clamp((int)(item.Crop.Left * Width), 0, Width - 1);
                    int y = Math.Clamp((int)(item.Crop.Top * Height), 0, Height - 1);
                    int w = Math.Clamp((int)(item.Crop.Width * Width), 1, Width - x);
                    int h = Math.Clamp((int)(item.Crop.Height * Height), 1, Height - y);
                    regions[item.Key] = ocrModel.ReadText(pixels.AsSpan((y * Width + x) * 4), w, h, Stride);
                }
                session.ObserveHud(new VisionAutopilotHudSample(capTicks, regions));
            }

            using var frame = new CapturedVisionFrame(pixels, Width, Height, i, i, 1, static () => { });
            var region = new VisionCrop(0, 0, 1, 1);
            var (tw, th) = VisionPoseWorker.Prepare(frame, region, thumb);
            var people = VisionPoseWorker.Analyze(poseModel, thumb, tw, th, region, default);
            var scene = new VisionSceneInput(new(0, 0, capTicks, people, 0, "Cpu"), region, Width, Height)
            {
                Pixels = thumb.AsSpan(0, tw * th * 4),
                Width = tw,
                Height = th,
                Stride = tw * 4,
            };

            if (bank.Result is { } result && result.Sequence > delivered && result.Ticks < capTicks)
            {
                session.ActionFinished(result);
                delivered = result.Sequence;
            }
            var decision = session.Analyze(scene, pixels, Stride);
            if (decision.ActionRequest is { } request && decision.OfflineEligible && !decision.StopRequired && !session.CancelPendingAction)
            {
                for (long t = capTicks; t < capTicks + Stopwatch.Frequency / rate; t += Stopwatch.Frequency / 250)
                    bank.Poll(request, t, Stopwatch.Frequency);
            }
            else bank.Cancel(capTicks);
            var statusJson = session.ExportStatus();
            if (decision.TriggerVisionAction && (bank.Running || !session.ObservedPossession ||
                statusJson.GetProperty("zone").GetString() != (threes ? "ThreePoint" : "MidRange")))
                throw new Exception($"Invalid release at {sec}.");
            if (decision.TapButton == ControlId.LeftBumper && (!session.ObservedPossession ||
                decision.TriggerVisionAction || bank.Running)) throw new Exception($"Invalid screen at {sec}.");
            trace.Add(new
            {
                seconds = sec, me = session.ObservedPosition, others = session.ObservedPlayers,
                mine = session.ObservedPossession, phase = statusJson.GetProperty("phase"),
                clock = statusJson.GetProperty("clock"), ballHand = statusJson.GetProperty("ballHand"),
                completedSequence = session.CompletedSequence, cancelledSequence = session.CancelledSequence,
                details = statusJson, decision.TriggerVisionAction, button = decision.TapButton.ToString()
            });
            string phase = statusJson.GetProperty("phase").GetString() ?? "";
            string action = statusJson.GetProperty("action").GetString() ?? "";
            int midDone = statusJson.GetProperty("midRangeDone").GetInt32();
            int threeDone = statusJson.GetProperty("threePointDone").GetInt32();
            int? pts = statusJson.TryGetProperty("points", out var pEl) && pEl.ValueKind == JsonValueKind.Number ? pEl.GetInt32() : null;
            int? clock = statusJson.TryGetProperty("clock", out var cEl) && cEl.ValueKind == JsonValueKind.Number ? cEl.GetInt32() : null;

            if (!decision.OfflineEligible) onlineHits++;
            if (action == "SettleAndShoot")
                Console.WriteLine(FormattableString.Invariant($"  {sec,6:0.0}s  SHOOT  phase={phase}  pts={pts}  sc={clock}  status={decision.Status}"));
            if (i % 40 == 0)
                Console.WriteLine(FormattableString.Invariant($"  [{sec,6:0.0}s] phase={phase,-9} action={action,-14} mid={midDone} 3pt={threeDone} pts={pts} sc={clock}"));

            ticks.Add(new(sec, phase, action, decision.X, decision.Y, decision.TapButton != 0,
                decision.TriggerVisionAction, decision.OfflineEligible, decision.Status, midDone, threeDone, pts, clock,
                statusJson.GetProperty("across").Deserialize<double?>(), statusJson.GetProperty("outFt").Deserialize<double?>(),
                statusJson.GetProperty("markerX").Deserialize<double?>(), statusJson.GetProperty("markerY").Deserialize<double?>(),
                decision.Sprint, statusJson.GetProperty("zone").GetString()));
        }
        decoder.WaitForExit();

        var final = session.ExportStatus();
        var phaseCounts = ticks.GroupBy(t => t.Phase).ToDictionary(g => g.Key, g => g.Count());
        var actionCounts = ticks.GroupBy(t => t.Action).ToDictionary(g => g.Key, g => g.Count());
        double finalScale = final.GetProperty("distanceScale").GetDouble();
        int finalCalSamples = final.GetProperty("calibrationSamples").GetInt32();
        Console.WriteLine($"\n=== REPLAY SUMMARY: {Path.GetFileName(gameMp4)} ({ticks.Count} ticks) ===");
        Console.WriteLine($"  OnlineModeDetected false positives: {onlineHits}");
        Console.WriteLine($"  Final makes: MidRange={final.GetProperty("midRangeDone").GetInt32()}, ThreePoint={final.GetProperty("threePointDone").GetInt32()} (persisted writes={persisted.Count})");
        Console.WriteLine($"  Self-calibration: scale={finalScale:0.000}, samples={finalCalSamples}");
        Console.WriteLine($"  Phases : {string.Join(", ", phaseCounts.Select(kv => $"{kv.Key}={kv.Value}"))}");
        Console.WriteLine($"  Actions: {string.Join(", ", actionCounts.Select(kv => $"{kv.Key}={kv.Value}"))}");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputJson))!);
        File.WriteAllText(outputJson + ".trace.json", JsonSerializer.Serialize(trace, JsonSerializerOptions.Web));
        File.WriteAllText(outputJson, JsonSerializer.Serialize(new
        {
            gameMp4,
            fromSec,
            lengthSec,
            tickCount = ticks.Count,
            onlineHits,
            persistedWrites = persisted.Count,
            finalMidRange = final.GetProperty("midRangeDone").GetInt32(),
            finalThreePoint = final.GetProperty("threePointDone").GetInt32(),
            finalScale,
            finalCalSamples,
            phaseCounts,
            actionCounts,
            ticks,
        }, JsonOpts));
    }

    private static bool TryReadFeedbackDistance(JsonElement root, out double feet, out string raw, out string timing)
    {
        feet = 0; raw = ""; timing = "";
        if (!root.TryGetProperty("feedback", out var fb) || fb.ValueKind != JsonValueKind.Object) return false;
        string? dist = FindStringProperty(fb, "distance");
        if (string.IsNullOrWhiteSpace(dist)) return false;
        var m = Regex.Match(dist, @"^\s*(\d{1,2})\s*['′]\s*(\d{1,2})?");
        if (!m.Success) return false;
        feet = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
               + (m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 12.0 : 0.0);
        raw = dist;
        timing = FindStringProperty(fb, "timing") ?? "";
        return true;
    }

    private static string? FindStringProperty(JsonElement el, string name)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString();
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    var found = FindStringProperty(p.Value, name);
                    if (found is not null) return found;
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                var found = FindStringProperty(item, name);
                if (found is not null) return found;
            }
        }
        return null;
    }

    private static long FindPressTicks(JsonElement root)
    {
        if (root.TryGetProperty("trigger", out var trig) && trig.ValueKind == JsonValueKind.Object
            && trig.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.Number)
            return ts.GetInt64();
        if (root.TryGetProperty("attempt", out var att) && att.ValueKind == JsonValueKind.Object
            && att.TryGetProperty("startedTimestamp", out var st) && st.ValueKind == JsonValueKind.Number)
            return st.GetInt64();
        if (root.TryGetProperty("frames", out var frames) && frames.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in frames.EnumerateArray())
            {
                if (f.TryGetProperty("physicalContext", out var ctx) && ctx.ValueKind == JsonValueKind.Object
                    && ctx.TryGetProperty("shotToken", out var tok) && tok.ValueKind == JsonValueKind.Number && tok.GetInt64() != 0
                    && f.TryGetProperty("captureTicks", out var ct) && ct.ValueKind == JsonValueKind.Number)
                    return ct.GetInt64();
            }
        }
        return 0;
    }

    private static double ProbeDuration(string mp4)
    {
        using var proc = Process.Start(new ProcessStartInfo("ffprobe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList = { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", mp4 }
        })!;
        string text = proc.StandardOutput.ReadToEnd().Trim();
        proc.WaitForExit();
        return double.TryParse(text, CultureInfo.InvariantCulture, out double d) ? d : 0;
    }

    private static double? Median(IEnumerable<double> values)
    {
        var arr = values.Order().ToArray();
        return arr.Length == 0 ? null : arr[arr.Length / 2];
    }

    private sealed record FrameSample(
        double Sec, double HoopX, double HoopY, double HoopWidth, double CameraHeight,
        double? BarX, double? BarY, double PoseX, double PoseBottomY, double PoseHeight,
        double? AnkleX, double? AnkleY,
        double PoseAcross, double PoseOut, double PoseDist,
        double? AnkleAcross, double? AnkleOut, double? AnkleDist,
        double? BarAcross, double? BarOut, double? BarDist,
        bool BarMatched, int PeopleCount);

    private sealed record ShotCalibrationRow(
        string Session, string Shot, string RawDistance, double ReportedFt, string Timing,
        double PressSec, double ClipDur, int SampleCount,
        double? PoseDist, double? AnkleDist, double? BarDist,
        double? PoseAcross, double? PoseOut, double? HoopX, double? HoopY, double? HoopWidth, double? CameraHeight,
        double? PoseX, double? PoseBottomY, double? PoseHeight, List<FrameSample> Samples);

    private sealed record ReplayTickRow(
        double Sec, string Phase, string Action, double StickX, double StickY,
        bool TapA, bool TriggerAutoGreen, bool OfflineEligible, string Status,
        int MidRangeDone, int ThreePointDone, int? Points, int? Clock, double? Across, double? OutFt,
        double? MarkerX, double? MarkerY, bool Sprint, string? Zone);
}
