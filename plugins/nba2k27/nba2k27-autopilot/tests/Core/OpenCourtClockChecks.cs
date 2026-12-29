extern alias defender;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// MyCAREER Open Run: one shot clock for both teams, so the wall behind the basket tells whose ball it is.
internal static class OpenCourtClockChecks
{
    private const int W = 2560, H = 1440, Stride = W * 4;

    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private static void Box(byte[] f, int w, int x0, int y0, int x1, int y1, (int R, int G, int B) c)
    {
        int h = f.Length / 4 / w;
        for (int y = y0 * h / 1440; y < y1 * h / 1440; y++)
        for (int x = x0 * w / 2560; x < x1 * w / 2560; x++)
            (f[(y * w + x) * 4], f[(y * w + x) * 4 + 1], f[(y * w + x) * 4 + 2]) = ((byte)c.B, (byte)c.G, (byte)c.R);
    }

    private static void Number(byte[] f, int w, int value, int x, int y, int width, int height, int narrow, int gap)
    {
        foreach (int digit in new[] { value / 10, value % 10 })
        {
            int wide = digit == 1 ? narrow : width;
            ulong mask = digit == 1 ? 0x38e38e38e3fffcUL : OpenCourtBoard.Digits[digit];
            for (int j = 0; j < 9; j++)
            for (int i = 0; i < 6; i++)
                if ((mask >> (j * 6 + i) & 1) != 0)
                    Box(f, w, x + i * wide / 6, y + j * height / 9, x + (i + 1) * wide / 6, y + (j + 1) * height / 9, (190, 188, 190));
            x += wide + gap;
        }
    }

    internal enum Strip { Season, Violation, OutOfBounds }

    internal static byte[] Draw(int opponent, int ours, int clock, bool graffiti, Strip strip = Strip.Season, int w = W)
    {
        var f = new byte[w * (w * 9 / 16) * 4];
        Box(f, w, 0, 0, 2560, 1440, (214, 216, 190));
        Box(f, w, 0, 0, 2560, 200, graffiti ? (120, 24, 30) : (18, 18, 16));
        // Black outlines run through the graffiti.
        if (graffiti) for (int x = 60; x < 2560; x += 200) Box(f, w, x, 0, x + 80, 200, (20, 16, 18));
        Box(f, w, 1975, 1222, 2461, 1410, (38, 38, 40));
        Box(f, w, 1975, 1222, 2461, 1268, strip switch
        {
            Strip.Violation => (186, 178, 36), Strip.OutOfBounds => (28, 28, 28), _ => (176, 108, 120)
        });
        Box(f, w, 2020, 1314, 2168, 1395, (150, 26, 46));
        Box(f, w, 2268, 1314, 2420, 1395, (22, 82, 146));
        Box(f, w, 2186, 1351, 2253, 1394, (86, 85, 88));
        Box(f, w, 2189, 1354, 2250, 1391, (14, 14, 16));
        Number(f, w, opponent, 2057, 1333, 36, 47, 21, 8);
        Number(f, w, ours, 2296, 1333, 36, 47, 21, 8);
        Number(f, w, clock, 2197, 1362, 21, 25, 13, 3);
        return f;
    }

    internal static void Run()
    {
        ReadsBoard();
        FollowsTheBasket();
        CorrectsTheEnds();
        DrivesTheSession();
        ThrowsTheBallIn();
    }

    private static void ReadsBoard()
    {
        foreach (int w in new[] { 2560, 1920, 1280 })
            for (int n = 0; n <= 24; n++)
            {
                var read = OpenCourtBoard.Read(Draw(n, 24 - n, n, true, w: w), w, w * 9 / 16, w * 4);
                Check(read == new OpenCourtBoard(n, 24 - n, n, false, false), $"Misread {n} at {w}: {read}.");
            }
        for (int n = 25; n < 100; n++)
            Check(OpenCourtBoard.Read(Draw(n, 99 - n, 9, true), W, H, Stride) is { } b && (b.Opponent, b.Ours) == (n, 99 - n), $"Misread the score {n}.");
        Check(OpenCourtBoard.Read(Draw(0, 0, 13, true, Strip.Violation), W, H, Stride) is { Stopped: true, OutOfBounds: false }, "Missed a violation.");
        Check(OpenCourtBoard.Read(Draw(0, 0, 24, true, Strip.OutOfBounds), W, H, Stride) is { Stopped: true, OutOfBounds: true }, "Missed out of bounds.");
        var floor = new byte[H * Stride];
        Box(floor, W, 0, 0, W, H, (214, 216, 190));
        Check(OpenCourtBoard.Read(floor, W, H, Stride) is null, "Read a scoreboard from the floor.");
        Check(NbaFrameClock.Read(Draw(2, 6, 17, false), W, H, Stride) is null, "The Street Kings reader answered for this board.");
    }

    private sealed class Game
    {
        private readonly NbaOpenCourtClock _clock = new();
        private double _now = 100;
        internal NbaFrameClock? Show(byte[] frame, double seconds = .4)
        {
            NbaFrameClock? last = null;
            for (double end = _now + seconds; _now < end; _now += .08) last = _clock.Observe(_now, frame, W, H, Stride);
            return last;
        }
        internal bool Stopped => _clock.Stopped;
        internal void Skip(double seconds) => _now += seconds;
    }

    private static void FollowsTheBasket()
    {
        var game = new Game();
        Check(game.Show(Draw(0, 0, 24, true)) is null, "Guessed a team before the clock ran.");
        Check(game.Show(Draw(0, 0, 23, true)) == new NbaFrameClock(false, 23), "Lost the opponent's ball.");
        Check(game.Show(Draw(0, 0, 13, true, Strip.Violation)) == new NbaFrameClock(false, 13), "A violation changed the team.");
        game.Show(Draw(0, 0, 24, false, Strip.OutOfBounds));
        Check(game.Stopped, "Played on during the out of bounds message.");
        Check(game.Show(Draw(0, 0, 23, false)) == new NbaFrameClock(true, 23) && !game.Stopped, "Missed our ball after the turnover.");
        // Our basket: the clock waits on 24 while the camera turns.
        Check(game.Show(Draw(0, 0, 24, false)) == new NbaFrameClock(true, 24), "Lost the team at the basket.");
        Check(game.Show(Draw(0, 3, 24, true)) == new NbaFrameClock(true, 24), "The camera turn alone moved the ball.");
        // The first live picture must already show the new team, or Autopilot calls for a pass on defense.
        Check(game.Show(Draw(0, 3, 23, true), .08) == new NbaFrameClock(false, 23), "Changed teams late after the camera had turned.");
        // A single picture from the other side is a cut, not a turnover.
        Check(game.Show(Draw(0, 3, 20, false), .08) == new NbaFrameClock(false, 20), "One picture moved the ball.");
        Check(game.Show(Draw(0, 3, 19, true)) == new NbaFrameClock(false, 19), "Did not settle after a cut.");
    }

    private static void CorrectsTheEnds()
    {
        var game = new Game();
        game.Show(Draw(0, 0, 20, true));
        game.Show(Draw(0, 0, 24, true));
        game.Show(Draw(0, 2, 24, true), .6);
        Check(game.Show(Draw(0, 2, 22, true)) is { Ours: true }, "Our own basket did not correct the ends.");
        Check(game.Show(Draw(0, 2, 20, false)) is { Ours: false }, "The other end kept the wrong team.");
        // One contradicting basket is not enough once the ends are known.
        game.Show(Draw(0, 4, 24, false), .6);
        Check(game.Show(Draw(0, 4, 20, false)) is { Ours: false }, "One odd basket swapped the teams.");
        // A new game after the menus starts over.
        game.Skip(30);
        Check(game.Show(Draw(0, 0, 21, true)) is { Ours: false }, "Kept the ends of the last game.");
    }

    private static void DrivesTheSession()
    {
        var defense = (IVisionMovementPlugin)new defender::AccessRelay.Nba2k27LockdownDefender.Nba2k27LockdownDefenderFactory()
            .Create(new GamePluginContext(".", null));
        var session = new NbaLiveAutopilotSession(new() { AutoStartKingOfCourt = true }, _ => { }, defense);
        double now = 50;
        string Phase(byte[] frame, double seconds = .4)
        {
            for (double end = now + seconds; now < end; now += .08)
                session.Analyze(new(new(0, 0, (long)(now * Stopwatch.Frequency), [], 0, "test"), new(0, 0, 1, 1), W, H), frame, Stride);
            return session.ExportStatus().GetProperty("phase").GetString()!;
        }
        Check(Phase(Draw(2, 3, 18, true)) == "TheirBall", "Autopilot did not see the opponent's ball on this scoreboard.");
        Check(Phase(Draw(2, 3, 23, false)) == "OurBall", "Autopilot did not see our ball on this scoreboard.");
        Check(session.ExportStatus().GetProperty("clock").GetInt32() == 23, "Autopilot missed the shot clock.");
        Check(Phase(Draw(2, 3, 14, false, Strip.Violation)) == "Stopped", "Autopilot played through a violation.");
        Phase(Draw(2, 3, 22, false));
        Check(Phase(Draw(2, 6, 24, true)) == "TheirBall", "Autopilot did not get back after our basket.");
    }

    // The star beside the name of the player holding the ball.
    private static void Tag(byte[] f, int x, int y)
    {
        for (int dy = -13; dy <= 13; dy++)
        for (int dx = -13; dx <= 13; dx++)
        {
            double r = Math.Sqrt(dx * dx + dy * dy), turn = Math.Atan2(dx, -dy) / Math.PI * 180 + 360;
            if (r > 13) continue;
            double a = Math.Abs((turn + 36) % 72 - 36) / 180 * Math.PI, tip = Math.PI / 5;
            byte shade = (byte)(r <= 42 * Math.Sin(tip) / (10 * Math.Sin(a) + 4.2 * Math.Sin(tip - a)) ? 235 : 6);
            int i = ((y + dy) * W + x + dx) * 4;
            f[i] = f[i + 1] = f[i + 2] = shade;
        }
    }

    private static void ThrowsTheBallIn()
    {
        var body = new VisionPersonPose(new(.45, .66, .06, .24), .9, []);
        var empty = Draw(4, 3, 24, false);
        var named = Draw(4, 3, 24, false);
        Tag(named, 742, 1310);
        // Plays an opponent's basket, the camera turn and the throw-in, then the running clock.
        (List<VisionAutopilotDecision> Waiting, VisionAutopilotDecision Live) Play(params byte[][] waiting)
        {
            var defense = (IVisionMovementPlugin)new defender::AccessRelay.Nba2k27LockdownDefender.Nba2k27LockdownDefenderFactory()
                .Create(new GamePluginContext(".", null));
            var session = new NbaLiveAutopilotSession(new(), _ => { }, defense);
            double now = 50;
            VisionAutopilotDecision Show(byte[] frame)
            {
                now += .08;
                return session.Analyze(new(new(0, 0, (long)(now * Stopwatch.Frequency), [body], 0, "test"), new(0, 0, 1, 1), W, H), frame, Stride);
            }
            var running = Draw(2, 3, 18, true);
            var scored = Draw(4, 3, 24, true);
            for (int i = 0; i < 6; i++) Show(running);
            for (int i = 0; i < 6; i++) Show(scored);
            var seen = waiting.Select(Show).ToList();
            var live = Draw(4, 3, 23, false);
            Show(live);
            return (seen, Show(live));
        }
        byte[][] Repeat(byte[] frame, int count) => Enumerable.Repeat(frame, count).ToArray();

        // Nobody else is named: the player at the baseline is ours and throws the ball in.
        var own = Play(Repeat(empty, 14));
        Check(own.Waiting.Count(d => d.TapButton == ControlId.A && d.RepeatTap && d.Sprint && d.Y == 1) == 1, "Did not throw the ball in.");
        Check(own.Waiting[^1] is { Sprint: true, Y: 1 }, "Stopped running after our own throw-in.");

        // A teammate holds the ball. The name leaves the picture before the throw.
        var mate = Play([.. Repeat(empty, 1), .. Repeat(named, 6), .. Repeat(empty, 10)]);
        Check(mate.Waiting.All(d => !d.Sprint && d.X == 0 && d.Y == 0 && !d.RepeatTap), "Ran away from a teammate's throw-in.");
        Check(mate.Waiting.Count(d => d.TapButton == ControlId.A) == 1, "Did not call for the ball exactly once on a teammate's throw-in.");
        Check(mate.Live is { Sprint: true, Y: > 0, TapButton: 0 }, "Did not run after the teammate's pass.");

        // One stray spot must not cost the throw-in, and neither may a teammate who never throws.
        var stray = Play([.. Repeat(named, 1), .. Repeat(empty, 14)]);
        Check(stray.Waiting.Any(d => d.TapButton == ControlId.A && d.Sprint), "A stray spot blocked our throw-in.");
        var late = Play([.. Repeat(named, 4), .. Repeat(empty, 40)]);
        Check(late.Waiting.Take(20).All(d => !d.Sprint) && late.Waiting.Any(d => d.RepeatTap && d.Sprint), "Waited forever for a teammate.");
    }

    // Usage: --open-court-clock <game.mp4> <output.jsonl> <start> <seconds>
    internal static void Replay(string video, string output, string start, string length)
    {
        var info = new ProcessStartInfo("ffmpeg") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in new[] { "-nostdin", "-v", "error", "-threads", "2", "-ss", start, "-t", length, "-i", video,
            "-vf", "fps=12.5", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) info.ArgumentList.Add(a);
        using var decoder = Process.Start(info)!;
        using var writer = new StreamWriter(output);
        var pixels = new byte[H * Stride];
        var clock = new NbaOpenCourtClock();
        double from = double.Parse(start, CultureInfo.InvariantCulture);
        for (int i = 0; decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length; i++)
        {
            var watch = Stopwatch.StartNew();
            var read = clock.Observe(100 + i * .08, pixels, W, H, Stride);
            watch.Stop();
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                t = Math.Round(from + i * .08, 2), ours = read?.Ours, clock = read?.Seconds, clock.Stopped,
                board = OpenCourtBoard.Read(pixels, W, H, Stride) is { } b ? new[] { b.Opponent, b.Ours, b.Clock } : null,
                end = NbaOpenCourtClock.Facing(pixels, W, H, Stride).ToString(), street = NbaFrameClock.Read(pixels, W, H, Stride)?.Seconds,
                ms = Math.Round(watch.Elapsed.TotalMilliseconds, 2),
            }));
        }
        decoder.WaitForExit();
    }
}
