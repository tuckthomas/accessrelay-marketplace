using System.Diagnostics;
using System.Globalization;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// The next Open Run after a finished one: Continue, Continue, Open Court Menu, Start Game.
internal static class OpenRunRestartChecks
{
    private static readonly ControlId[] Expected = [ControlId.A, ControlId.A, ControlId.A, ControlId.Menu];

    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    internal static void Run()
    {
        PressesInOrder();
        PressesNothingElse();
        TriesAgain();
        ReadsScreens();
        HistoryBoundary();
    }

    private sealed class Game
    {
        private readonly OpenRunRestart _restart = new();
        private double _now = 1;
        internal bool Stopped { get; private set; }

        internal List<ControlId> See(OpenRunScreen screen, double seconds)
        {
            var taps = new List<ControlId>();
            for (double end = _now + seconds; _now < end - 1e-6;)
            {
                var result = _restart.Update(_now += .08, screen);
                Check(result is not ({ TriggerVisionAction: true } or { ActionRequest: not null } or { RepeatTap: true } or { Sprint: true }),
                    "A menu produced gameplay input.");
                Stopped |= result is { StopRequired: true };
                if (result is { TapButton: not 0 } tap) taps.Add(tap.TapButton);
            }
            return taps;
        }
        internal void Play()
        {
            _restart.Update(_now += .08, OpenRunScreen.None, 18);
            _restart.Update(_now += .08, OpenRunScreen.None, 17);
        }
        internal void Skip(double seconds) => _now += seconds;
    }

    private static void PressesInOrder()
    {
        var game = new Game();
        // Twice in a row, so the second game also leads to a third.
        for (int round = 0; round < 2; round++)
        {
            game.Play();
            var taps = new List<ControlId>();
            taps.AddRange(game.See(OpenRunScreen.None, 5));
            taps.AddRange(game.See(OpenRunScreen.FirstPage, 3));
            taps.AddRange(game.See(OpenRunScreen.SecondPage, 3));
            taps.AddRange(game.See(OpenRunScreen.None, 9));
            taps.AddRange(game.See(OpenRunScreen.Board, 3));
            taps.AddRange(game.See(OpenRunScreen.Matchup, 3));
            taps.AddRange(game.See(OpenRunScreen.None, 20));
            Check(taps.SequenceEqual(Expected), $"Expected A, A, A and Start, got {string.Join(", ", taps)}.");
        }
        // The recap can move on by itself.
        game.Play();
        Check(game.See(OpenRunScreen.SecondPage, 2).SequenceEqual([ControlId.A]), "Missed the second page.");
        Check(game.See(OpenRunScreen.Board, 2).SequenceEqual([ControlId.A]), "Missed the blackboard.");
    }

    private static void PressesNothingElse()
    {
        var game = new Game();
        foreach (var screen in Enum.GetValues<OpenRunScreen>())
            Check(game.See(screen, 2).Count == 0, $"Pressed on {screen} without a finished game.");
        game.Play();
        Check(game.See(OpenRunScreen.Board, 2).Count == 0, "Opened the menu without a recap.");
        Check(game.See(OpenRunScreen.Matchup, 2).Count == 0, "Pressed Start without a recap.");
        game.Skip(46);
        Check(game.See(OpenRunScreen.FirstPage, 2).Count == 0, "Used a recap long after the game.");
        game.Play();
        Check(game.See(OpenRunScreen.FirstPage, .16).Count == 0, "Pressed before the prompt settled.");
        game.See(OpenRunScreen.None, .5);
        game.See(OpenRunScreen.FirstPage, 1);
        // Start needs the visible result of the A press on the blackboard.
        Check(game.See(OpenRunScreen.Matchup, 2).Count == 0, "Pressed Start without opening the menu first.");
        Check(game.See(OpenRunScreen.FirstPage, 12).Count == 0, "Pressed twice on one recap page.");
    }

    private static void TriesAgain()
    {
        var game = new Game();
        game.Play();
        game.See(OpenRunScreen.FirstPage, 1);
        game.See(OpenRunScreen.SecondPage, 1);
        // A press can get lost, as one Start did in the recording.
        Check(game.See(OpenRunScreen.Board, 3.8).Count == 1 && game.See(OpenRunScreen.Board, 1).Count == 1, "Did not repeat a lost A.");
        Check(game.See(OpenRunScreen.Matchup, 3.8).SequenceEqual([ControlId.Menu]) &&
            game.See(OpenRunScreen.Matchup, 1).SequenceEqual([ControlId.Menu]), "Did not repeat a lost Start.");
        Check(!game.Stopped && game.See(OpenRunScreen.Matchup, 30).Count == 1 && game.Stopped, "Kept pressing Start on a stuck menu.");
        game = new Game();
        game.Play();
        game.See(OpenRunScreen.FirstPage, 1);
        game.See(OpenRunScreen.None, 121);
        Check(game.Stopped, "Waited forever for the blackboard.");
    }

    private static void ReadsScreens()
    {
        foreach (int w in new[] { 2560, 1920, 1280 })
            foreach (var screen in Enum.GetValues<OpenRunScreen>())
            {
                var frame = Draw(screen, w);
                var read = new KingOfCourtScreens(frame, w, w * 9 / 16, w * 4).ReadOpenRun();
                Check(read == screen, $"Read {read} instead of {screen} at {w}.");
            }
        // The same blackboard prompt exists in Street Kings. Without an Open Run before it, the session stays quiet.
        var session = Session(true);
        double now = 50;
        foreach (var screen in new[] { OpenRunScreen.FirstPage, OpenRunScreen.SecondPage, OpenRunScreen.Board, OpenRunScreen.Matchup })
            for (int i = 0; i < 12; i++)
                Check(Show(session, Draw(screen, 1280), 1280, now += .08).TapButton == 0, "The session pressed a menu button without a game.");
        foreach (bool enabled in new[] { true, false })
        {
            session = Session(enabled);
            for (int i = 0; i < 12; i++)
                Show(session, OpenCourtClockChecks.Draw(2, 18, i < 6 ? 18 : 17, true), 2560, now += .08);
            int taps = 0;
            foreach (var screen in new[] { OpenRunScreen.FirstPage, OpenRunScreen.SecondPage, OpenRunScreen.Board, OpenRunScreen.Matchup })
                for (int i = 0; i < 12; i++)
                    if (Show(session, Draw(screen, 1280), 1280, now += .08).TapButton != 0) taps++;
            Check(taps == (enabled ? 4 : 0), $"Expected {(enabled ? 4 : 0)} presses with the switch {(enabled ? "on" : "off")}, got {taps}.");
        }
    }

    private static void HistoryBoundary()
    {
        var sink = new ObservationChecks();
        var session = Session(true, true, sink);
        double now = 10;
        void Picture(byte[] frame, int w) => Show(session, frame, w, now += .1);
        void Clock(int points)
        {
            foreach (int c in new[] { 18, 17 })
            {
                var frame = OpenCourtClockChecks.Draw(10, points, c, true);
                for (int i=0; i<5; i++) Picture(frame,2560);
            }
        }
        ObservationChecks.Hud(session, 1, "18"); ObservationChecks.Hud(session, 2, "18");
        Clock(18);
        ObservationChecks.Hud(session, now, "21", true);
        ObservationChecks.Hud(session, now+.1, "21", true);
        now += 2;
        foreach (var screen in new[] { OpenRunScreen.FirstPage, OpenRunScreen.SecondPage, OpenRunScreen.Board, OpenRunScreen.Matchup })
        {
            var frame = Draw(screen, 1280);
            for (int j=0; j<48; j++) Picture(frame,1280);
            ObservationChecks.Hud(session, now, null);
        }
        if (sink.Rows("gameStart").Length != 1 || sink.Rows("gameEnd").Length != 1)
            throw new Exception("Menu retries created a phantom game.");
        Clock(3);
        for (int i=0; i<6; i++) ObservationChecks.Hud(session, now + i, "3");
        sink.CheckBoundary("openRunRecap");
        if (sink.Rows("make").Length != 1 || sink.Rows("make")[0].GetProperty("gameId").GetString() !=
            sink.Rows("gameEnd")[0].GetProperty("gameId").GetString() ||
            sink.Rows("gameEnd")[0].GetProperty("spanSeconds").GetDouble() > 11)
            throw new Exception("Last three did not stay with the completed Open Run.");
    }

    private static NbaLiveAutopilotSession Session(bool enabled, bool king = true, ObservationChecks? sink = null) =>
        new(new() { AutoStartOpenRun = enabled, AutoStartKingOfCourt = king, ShotSelection = ShotSelection.MidRange },
            _ => { }, AutopilotChecks.Lockdown)
        { Observations = sink == null ? null : new(sink, Guid.NewGuid(), AutopilotGameMode.OpenCourtAthletics) };

    private static VisionAutopilotDecision Show(NbaLiveAutopilotSession session, byte[] frame, int w, double now) =>
        session.Analyze(new(new(0, 0, (long)(now * Stopwatch.Frequency), [], 0, "test"), new(0, 0, 1, 1), w, w * 9 / 16), frame, w * 4);

    // Paints the prompts in the 800 x 450 layout: a dark screen with the words as blocks.
    private static byte[] Draw(OpenRunScreen screen, int w)
    {
        int h = w * 9 / 16;
        var f = new byte[w * h * 4];
        Array.Fill(f, (byte)20);
        void Box(double x, double y, double width, double height, byte shade)
        {
            for (int j = (int)(y * h / 450); j < (int)((y + height) * h / 450); j++)
                f.AsSpan((j * w + (int)(x * w / 800)) * 4, (int)(width * w / 800) * 4).Fill(shade);
        }
        foreach (var word in KingOfCourtScreens.OpenRunWords(screen))
            for (int i = 0; i < 60; i++)
                if ((word.Mask >> i & 1) != 0)
                    Box(word.X + i % 12 * word.Width / 12.0, word.Y + i / 12 * word.Height / 5.0, word.Width / 12.0 + .5, word.Height / 5.0 + .3, 230);
        if (screen == OpenRunScreen.FirstPage) Box(244, 30, 40, 4, 230);
        if (screen == OpenRunScreen.SecondPage) Box(325, 30, 40, 4, 230);
        return f;
    }

    // Usage: --open-run-replay <game.mp4> <start> <seconds> <rate> <width> <expected presses> [responds | king]
    // With "responds" the recording jumps ahead after a press, as the game does. "king" turns on only
    // the Street Kings switch; without it only the Open Run switch is on. Never connects to a controller.
    internal static void Replay(string game, string start, string length, int rate, int width, int expected, string mode)
    {
        int height = width * 9 / 16;
        var info = new ProcessStartInfo("ffmpeg") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in new[] { "-nostdin", "-v", "error", "-threads", "2", "-ss", start, "-t", length, "-i", game,
            "-vf", $"fps={rate},scale={width}:{height}", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) info.ArgumentList.Add(a);
        using var decoder = Process.Start(info)!;
        bool responds = mode == "responds", king = mode == "king";
        // "history" checks the two games around a recorded automated restart. Supply only
        // HUD presence, so neither text matching nor a personal score reset can mask a miss.
        var sink = mode == "history" ? new ObservationChecks() : null;
        var session = Session(!king, king || sink != null, sink);
        var frame = new byte[width * height * 4];
        double from = double.Parse(start, CultureInfo.InvariantCulture);
        var taps = new List<ControlId>();
        var last = OpenRunScreen.None;
        var pressed = OpenRunScreen.None;
        int shown = 0, since = 0;
        for (int i = 0; decoder.StandardOutput.BaseStream.ReadAtLeast(frame, frame.Length, false) == frame.Length; i++)
        {
            double time = from + i / (double)rate;
            var screen = new KingOfCourtScreens(frame, width, height, width * 4).ReadOpenRun();
            if (screen != last) Console.WriteLine($"{time:F2} screen {last = screen}");
            if (responds && screen != OpenRunScreen.None && screen == pressed && ++since > rate / 2) continue;
            double now = 100 + shown++ / (double)rate;
            var d = Show(session, frame, width, now);
            if (sink != null && i % Math.Max(1, rate / 2) == 0)
                ObservationChecks.Hud(session, now, OpenCourtBoard.Read(frame, width, height, width * 4) != null ? "0" : null);
            Check(!d.StopRequired, d.Status);
            if (d.TapButton == 0) continue;
            if (session.ExportStatus().GetProperty("action").GetString() != "AdvanceMenu")
            {
                Console.WriteLine($"{time:F2} play {d.TapButton} {d.Status}");
                Check(taps.Count is 0 or 4, "A gameplay press reached the menus.");
                continue;
            }
            taps.Add(d.TapButton);
            (pressed, since) = (screen, 0);
            Console.WriteLine($"{time:F2} press {d.TapButton} {d.Status}");
        }
        decoder.WaitForExit();
        Check(decoder.ExitCode == 0 && shown > 0, "The recording did not play.");
        if (sink != null)
        {
            sink.CheckBoundary("openRunRecap");
            Console.WriteLine("PASS Open Run history: two game IDs, one recap end, no inferred reward.");
        }
        Check(expected == 0 ? taps.Count == 0 : taps.SequenceEqual(Expected), $"Expected {expected} presses, got {string.Join(", ", taps)}.");
        Console.WriteLine($"SUCCESS {shown} pictures, {taps.Count} presses.");
    }
}
