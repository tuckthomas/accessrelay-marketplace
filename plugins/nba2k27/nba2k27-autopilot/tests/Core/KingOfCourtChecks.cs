using System.Diagnostics;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class KingOfCourtChecks
{
    // Three recap prompts, then the 17 recorded controls from Open Court
    // Menu through Walls, followed by the missing Xbox Menu press.
    private static readonly ControlId[] Expected =
    [
        ControlId.A, ControlId.A, ControlId.A,
        ControlId.A, ControlId.DPadUp, ControlId.DPadLeft, ControlId.A,
        ControlId.A, ControlId.DPadDown, ControlId.A, ControlId.DPadUp,
        ControlId.A, ControlId.DPadRight, ControlId.A, ControlId.DPadDown, ControlId.DPadDown,
        ControlId.A, ControlId.DPadRight, ControlId.DPadRight, ControlId.A, ControlId.Menu
    ];

    internal static void Run()
    {
        var restart = new KingOfCourtRestart();
        double t = 1;
        ControlId See(KingScreen screen, int? live = null, double dt = .1)
        {
            var result = restart.Update(t += dt, screen, live);
            if (result is { TriggerVisionAction: true } or { ActionRequest: not null } or { RepeatTap: true })
                throw new Exception("Menu generated gameplay input.");
            return result?.TapButton ?? 0;
        }
        void Quiet(KingScreen screen, int count = 4)
        {
            for (int i = 0; i < count; i++)
                if (See(screen) != 0) throw new Exception($"Unexpected input on {screen}.");
        }
        void Play()
        {
            See(KingScreen.None, 18);
            See(KingScreen.None, 17);
        }
        Quiet(KingScreen.Loss);
        Play();
        // No loss, stale recap, partial lineup and a single bad frame.
        Quiet(KingScreen.Experience);
        Quiet(KingScreen.CourtBoard);
        Quiet(KingScreen.Loss, 1);
        Quiet(KingScreen.None);
        Quiet(KingScreen.StartGame);
        t += 46;
        Quiet(KingScreen.Loss);
        Play();
        int index = 0;
        foreach (KingScreen screen in Enum.GetValues<KingScreen>().Skip(1))
        {
            if (screen == KingScreen.CourtBoard) Quiet(KingScreen.None, 130);
            if (screen == KingScreen.TopPlayer) Quiet(KingScreen.StartGame);
            bool swap = screen is KingScreen.MoveTop or KingScreen.MoveMiddle;
            if ((!swap && See(screen) != 0) || See(screen) != Expected[index++])
                throw new Exception($"Wrong single input for {screen}.");
            Quiet(screen, screen == KingScreen.StartGame ? 90 : 31);
        }
        Play();
        Quiet(KingScreen.StartGame);
        // The recap can auto-advance and the board can remember its selection.
        foreach (var screen in new[] { KingScreen.Loss, KingScreen.CourtBoard, KingScreen.King })
        {
            Quiet(screen, 1);
            if (See(screen) != ControlId.A) throw new Exception("Failed to resume on the visible tile.");
            Quiet(KingScreen.None);
        }
        Play();
        Quiet(KingScreen.TopPlayer);
    }

    // Replay the saved loss, court board and manual lineup sequence without
    // connecting to the controller. Include live play before the loss recap.
    internal static void Replay(IVisionMovementPlugin movement, string game, int start, int rate, int width)
    {
        int height = width * 9 / 16;
        using var decoder = Process.Start(new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-v", "error", "-threads", "3", "-protocol_whitelist", "file",
                "-ss", start.ToString(), "-i", Path.GetFullPath(game), "-vf", $"fps={rate},scale={width}:{height}",
                "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }
        })!;
        var session = new NbaLiveAutopilotSession(new() { AutoStartKingOfCourt = true, AutoStartOpenRun = true, ShotSelection = ShotSelection.MidRange },
            _ => { }, movement);
        var frame = new byte[width * height * 4];
        int i = 0;
        var inputs = new List<ControlId>();
        while (decoder.StandardOutput.BaseStream.ReadAtLeast(frame, frame.Length, false) == frame.Length)
        {
            double time = start + (i++ + .5) / rate;
            long ticks = (long)((time + 1) * Stopwatch.Frequency);
            var scene = new VisionSceneInput(new(0, 0, ticks, [], 0, "replay"), new(0, 0, 1, 1), width, height);
            var d = session.Analyze(scene, frame, width * 4);
            if (d.StopRequired) throw new Exception(d.Status);
            if (d.TapButton == 0 || session.ExportStatus().GetProperty("action").GetString() != "AdvanceMenu") continue;
            inputs.Add(d.TapButton);
            Console.WriteLine($"{time:F3} {d.TapButton} {d.Status}");
        }
        decoder.WaitForExit();
        if (decoder.ExitCode != 0 || !inputs.SequenceEqual(Expected))
            throw new Exception("Expected three recap taps, the recorded lineup controls and one Start.");
        Console.WriteLine($"SUCCESS {i} frames, {inputs.Count} simulated inputs.");
    }
}
