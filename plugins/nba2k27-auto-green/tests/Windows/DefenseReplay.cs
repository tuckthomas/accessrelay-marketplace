using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using AccessRelayStudio.Vision;

// Tests Lockdown Defender on recorded games. It opens no capture source or controller.
// Scanning runs the pose model once and saves what it saw, so decisions can be replayed in seconds.
internal static class DefenseReplay
{
    private const int Width = 2560, Height = 1440;
    internal sealed record Scan(double Seconds, VisionCrop Region, int W, int H, VisionPersonPose[] People, NbaHoop? Hoop, VisionPoint? Bar);

    internal static void ScanClip(string runtimeRoot, string assets, string clip, string output, string from, string length, string scansPerSecond, string presses)
    {
        AutomaticCaptureModelChecks.LoadRuntime(runtimeRoot);
        using var models = new VisionAnalysisModels(Nba2K27AutomaticCapture.Models, VisionExecutionProvider.Cpu, assets, poseOnly: true);
        double rate = Number(scansPerSecond), start = Number(from);
        using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-v", "error", "-threads", "2", "-protocol_whitelist", "file", "-ss", from, "-t", length, "-i", Path.GetFullPath(clip),
                "-vf", FormattableString.Invariant($"fps={rate},scale={Width}:{Height}"), "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }
        })!;
        Directory.CreateDirectory(output);
        using var images = File.Create(Path.Combine(output, "images.bin"));
        var pixels = new byte[Width * Height * 4];
        var image = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
        double whole = double.NegativeInfinity;
        var defender = new NbaLockdownDefender();
        NbaHoop? hoop = null;
        VisionPoint? bar = null;
        var buttons = new Queue<double>(Presses(presses));
        double barSeen = 0;
        var scans = new List<Scan>();
        for (int i = 0; decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length; i++)
        {
            double now = i / rate;
            hoop = NbaCourtView.FindHoop(pixels, Width, Height, Width * 4, hoop);
            VisionPoint? recent = now - barSeen < 1 ? bar : null;
            var found = NbaStaminaBar.Find(pixels, Width, Height, Width * 4, recent);
            if (found is not null) barSeen = now;
            bar = found ?? recent;
            long ticks = (long)((1 + start + now) * Stopwatch.Frequency);
            while (buttons.TryPeek(out double at) && at <= start + now) { buttons.Dequeue(); defender.Toggle(); }
            // Looks closely at the two players and at the whole floor twice a second.
            var region = defender.Region(ticks) is { } both && now - whole < .45 ? both : new VisionCrop(0, 0, 1, 1);
            if (region.Width > .99) whole = now;
            using var frame = new CapturedVisionFrame(pixels, Width, Height, i + 1, i + 1, 1, static () => { });
            var (w, h) = VisionPoseWorker.Prepare(frame, region, image);
            var scan = new Scan(start + now, region, w, h, VisionPoseWorker.Analyze(models, image, w, h, region, default), hoop, found);
            defender.Analyze(Input(scan, image), hoop, found);
            scans.Add(scan);
            images.Write(image, 0, w * h * 4);
        }
        decoder.WaitForExit();
        if (decoder.ExitCode != 0 || scans.Count == 0) throw new InvalidDataException("The clip could not be read.");
        File.WriteAllText(Path.Combine(output, "scans.json"), JsonSerializer.Serialize(scans));
        Console.WriteLine($"Saved {scans.Count} scans of {Path.GetFileName(clip)}.");
    }

    /// <summary>Replays saved scans through tracking and the defense plan, and reports floor positions in feet.
    /// Each press of the button switches the defender on or off, in seconds of the recording.</summary>
    internal static void Decide(string directory, string report, string presses)
    {
        var scans = JsonSerializer.Deserialize<Scan[]>(File.ReadAllText(Path.Combine(directory, "scans.json")))!;
        using var images = File.OpenRead(Path.Combine(directory, "images.bin"));
        var image = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
        var defender = new NbaLockdownDefender();
        var rows = new List<object>();
        double spent = 0;
        var buttons = new Queue<double>(Presses(presses));
        var views = new List<(double Seconds, NbaDefenseView View)>();
        foreach (var scan in scans)
        {
            images.ReadExactly(image, 0, scan.W * scan.H * 4);
            while (buttons.TryPeek(out double at) && at <= scan.Seconds) { buttons.Dequeue(); defender.Toggle(); }
            long started = Stopwatch.GetTimestamp();
            var view = defender.Analyze(Input(scan, image), scan.Hoop, scan.Bar);
            spent += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var court = defender.Court;
            views.Add((scan.Seconds, view));
            VisionPoint? At(CourtPoint? p) => p is { } q ? court?.OnScreen(q) : null;
            rows.Add(new
            {
                seconds = scan.Seconds, region = scan.Region, hoop = scan.Hoop, bar = scan.Bar, camera = court?.CameraHeight, view,
                myBox = view.MyPose?.Bounds, matchupBox = view.MatchupPose?.Bounds, others = view.Others,
                basket = At(default(CourtPoint)), me = At(view.Me?.At), matchup = At(view.Matchup?.At), target = At(view.Wish?.Target), expected = At(view.Wish?.Expected),
                othersAt = view.Others.Select(o => At(o))
            });
        }
        File.WriteAllText(report, JsonSerializer.Serialize(rows, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var guarded = Ghosts(views, v => v.State == "guarding" ? (v.Me, v.Matchup) : null, "Your matchup, guarded by you and by the plan");
        // The user's own moves with the ball are a second, harder test of the same plan.
        Ghosts(views, v => v.State is "off" ? (null, v.Me) : null, "You while it is off, guarded by the plan");
        File.WriteAllText(Path.ChangeExtension(report, ".ghost.json"), JsonSerializer.Serialize(guarded, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Console.WriteLine($"Replayed {scans.Length} scans, {spent / scans.Length:0.00} ms each.");
    }

    /// <summary>Follows the user's player through saved scans with the defender switched off.</summary>
    internal static IEnumerable<(double Seconds, NbaDefenseView View, NbaCourtView? Court)> Views(string directory)
    {
        var scans = JsonSerializer.Deserialize<Scan[]>(File.ReadAllText(Path.Combine(directory, "scans.json")))!;
        using var images = File.OpenRead(Path.Combine(directory, "images.bin"));
        var image = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
        var defender = new NbaLockdownDefender();
        foreach (var scan in scans)
        {
            images.ReadExactly(image, 0, scan.W * scan.H * 4);
            var view = defender.Analyze(Input(scan, image), scan.Hoop, scan.Bar);
            yield return (scan.Seconds, view, defender.Court);
        }
    }

    private static List<object> Ghosts(List<(double Seconds, NbaDefenseView View)> views, Func<NbaDefenseView, (NbaBody? Me, NbaBody? Them)?> pick, string title)
    {
        var points = new List<object>();
        var stretches = new List<string>();
        int real = 0, ghosts = 0, all = 0;
        List<double> lead = [], still = [];
        for (int i = 0; i < views.Count; i++)
        {
            // One stretch survives a few missed scans.
            var stretch = new List<(double T, NbaDefenseView View, NbaBody? Me, NbaBody Them)>();
            for (; i < views.Count; i++)
            {
                var pair = pick(views[i].View);
                if (pair is { Them: { } them } found) stretch.Add((views[i].Seconds, views[i].View, found.Me, them));
                else if (stretch.Count > 0 && views[i].Seconds - stretch[^1].T > .3) break;
                if (stretch.Count > 1 && ((stretch[^1].Them.At - stretch[^2].Them.At).Length > 7 || stretch[^1].T - stretch[^2].T > .35)) { stretch.RemoveAt(stretch.Count - 1); break; }
            }
            if (stretch.Count < 12) continue;
            var first = stretch[0];
            var ghost = new DefenseGhost(first.Me?.At ?? first.Them.At - first.Them.At.Unit() * Math.Min(4, first.Them.At.Length / 2));
            int you = 0, plan = 0, used = 0;
            foreach (var (t, view, me, them) in stretch)
            {
                ghost.Advance(t);
                var others = me is null ? [] : view.Others;
                var wish = NbaDefensePlan.Decide(ghost.Body, them, others);
                ghost.Send(t, wish);
                foreach (var later in stretch)
                    if (Math.Abs(later.T - t - NbaDefensePlan.Delay) < .045)
                    { lead.Add((later.Them.At - wish.Expected).Length); still.Add((later.Them.At - them.At).Length); break; }
                points.Add(new { seconds = t, ghost = ghost.At, front = NbaDefensePlan.InFront(ghost.At, them.At), reason = wish.Reason });
                // Near the rim there is no line left to protect, far away nobody presses yet,
                // and the first moments only show the start.
                if (them.At.Length is < 6 or > 30 || t - first.T < .5) continue;
                used++;
                if (me is { } body && NbaDefensePlan.InFront(body.At, them.At)) you++;
                if (NbaDefensePlan.InFront(ghost.At, them.At)) plan++;
            }
            if (used == 0) continue;
            (real, ghosts, all) = (real + you, ghosts + plan, all + used);
            stretches.Add(FormattableString.Invariant($"  {first.T:0.0}-{stretch[^1].T:0.0}s: you {(first.Me is null ? "-" : $"{100 * you / used}%")}, plan {100 * plan / used}%"));
        }
        if (all == 0) return points;
        lead.Sort(); still.Sort();
        Console.WriteLine(FormattableString.Invariant($"{title}: {all} scans, in front: you {100.0 * real / all:0}%, plan {100.0 * ghosts / all:0}%. Guess 0.2 s ahead: median {lead[lead.Count / 2]:0.0} ft off, 90th percentile {lead[lead.Count * 9 / 10]:0.0} ft (without predicting {still[still.Count / 2]:0.0} and {still[still.Count * 9 / 10]:0.0})."));
        foreach (string line in stretches) Console.WriteLine(line);
        return points;
    }

    private static VisionSceneInput Input(Scan scan, byte[] image) =>
        new(new(0, 0, (long)((1 + scan.Seconds) * Stopwatch.Frequency), scan.People, 0, "replay"), scan.Region, Width, Height)
        { Pixels = image.AsSpan(0, scan.W * scan.H * 4), Width = scan.W, Height = scan.H, Stride = scan.W * 4 };

    private static double[] Presses(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
    private static double Number(string value) => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
