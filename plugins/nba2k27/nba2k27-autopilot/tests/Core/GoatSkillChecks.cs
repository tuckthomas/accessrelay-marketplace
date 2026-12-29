using System.Diagnostics;
using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// An unlocked GOAT Skill shows a tab with a right-stick symbol beside the player bar.
internal static class GoatSkillChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    internal static void Run()
    {
        Presses();
        ReadsSymbol();
        WaitsInSession();
    }

    private sealed class Button
    {
        private readonly NbaGoatSkill _skill = new();
        private double _now = 10;
        internal int See(bool shown, double seconds, bool free = true)
        {
            int presses = 0;
            for (double end = _now + seconds; _now < end - 1e-6;)
                if (_skill.Press(_now += .1, shown, free)) presses++;
            return presses;
        }
    }

    private static void Presses()
    {
        var button = new Button();
        Check(button.See(false, 20) == 0, "Pressed without an unlocked skill.");
        Check(button.See(true, .2) == 0 && button.See(false, 3) == 0, "Pressed on a flash.");
        Check(button.See(true, 1) == 1, "Did not press once for an unlocked skill.");
        Check(button.See(false, 5) == 0, "Pressed after the skill was used.");
        // Busy with a shot, a move or another button: wait, then press on the next free picture.
        Check(button.See(true, 4, free: false) == 0 && button.See(true, .2) == 1, "Did not wait for a free picture.");
        // The tab can blink behind an effect. That is the same unlock.
        Check(button.See(false, .5) == 0 && button.See(true, 1.5) == 0, "Pressed twice for one unlock.");
        Check(button.See(true, 30) == 2, "Expected two more tries on an unchanged tab.");
        Check(button.See(false, 3) == 0 && button.See(true, 1) == 1, "Missed the next unlock.");
    }

    private static void ReadsSymbol()
    {
        // The skill and its tab change color. The stick symbol does not.
        foreach (int w in new[] { 2560, 1920, 1280 })
        foreach (var (tab, skill) in new[] { (0x5A5320, 0x4A10C8), (0x203A5A, 0xC81E28), (0x303030, 0xE0B020), (0x4A1048, 0x20B060), (0x101010, 0xE8E8E8) })
        {
            Check(NbaGoatSkill.Unlocked(Draw(w, tab, skill, true), w, w * 9 / 16, w * 4), $"Missed the symbol at {w} on {tab:X6}/{skill:X6}.");
            Check(!NbaGoatSkill.Unlocked(Draw(w, tab, skill, false), w, w * 9 / 16, w * 4), $"Saw a symbol at {w} on {tab:X6}/{skill:X6}.");
        }
        foreach (byte shade in new byte[] { 0, 60, 128, 255 })
        {
            var flat = new byte[1280 * 720 * 4];
            Array.Fill(flat, shade);
            Check(!NbaGoatSkill.Unlocked(flat, 1280, 720, 5120), "Saw a symbol on a plain picture.");
        }
    }

    private static void WaitsInSession()
    {
        const int w = 2560, h = 1440;
        List<ControlId> Play(bool unlocked, bool clock, bool running = true)
        {
            var session = new NbaLiveAutopilotSession(new() { ShotSelection = ShotSelection.MidRange }, _ => { }, AutopilotChecks.Lockdown);
            var taps = new List<ControlId>();
            for (int i = 0; i < 20; i++)
            {
                // After a basket the clock goes back to 24 and stands there. That is when a skill unlocks.
                var frame = clock ? OpenCourtClockChecks.Draw(2, 18, i < 6 ? 18 : running || i < 10 ? 17 : 24, true) : new byte[w * h * 4];
                if (unlocked && (running || i >= 10)) Paint(frame, w, 0x5A5320, 0x4A10C8, true);
                var d = session.Analyze(new(new(0, 0, (long)((50 + i * .1) * Stopwatch.Frequency), [], 0, "test"), new(0, 0, 1, 1), w, h), frame, w * 4);
                if (d.TapButton != 0) taps.Add(d.TapButton);
            }
            return taps;
        }
        Check(Play(true, true).Count(t => t == ControlId.RightStick) == 1, "Did not press the right stick once in live play.");
        Check(!Play(false, true).Contains(ControlId.RightStick), "Pressed the right stick without a skill.");
        Check(!Play(true, true, running: false).Contains(ControlId.RightStick), "Pressed the right stick while the clock waited on 24.");
        Check(!Play(true, false).Contains(ControlId.RightStick), "Pressed the right stick without a live clock.");
    }

    private static byte[] Draw(int w, int tab, int skill, bool unlocked)
    {
        var f = new byte[w * (w * 9 / 16) * 4];
        Array.Fill(f, (byte)90);
        Paint(f, w, tab, skill, unlocked);
        return f;
    }

    // Geometry measured on the recorded tab, in 2560 x 1440 pixels.
    private static void Paint(byte[] f, int w, int tab, int skill, bool symbol)
    {
        double s = 2560.0 / w;
        for (int y = (int)(36 / s); y < 132 / s; y++)
        for (int x = (int)(1540 / s); x < 1700 / s; x++)
        {
            double px = (x + .5) * s, py = (y + .5) * s;
            int color = Math.Abs(px - 1624.5) + Math.Abs(py - 75) < 33 ? skill : tab;
            int row = (int)py - 86, column = (int)px - 1606;
            if (symbol && row >= 0 && row < Symbol.Length && column >= 0 && column < Symbol[0].Length && Symbol[row][column] != ' ')
                color = Symbol[row][column] == '#' ? 0xC8C8C8 : 0x080808;
            int i = (y * w + x) * 4;
            (f[i], f[i + 1], f[i + 2]) = ((byte)color, (byte)(color >> 8), (byte)(color >> 16));
        }
    }

    // Copied from the recordings: # is white, a dot is black.
    private static readonly string[] Symbol =
    [
        "         ....................          ",
        "         ..################..          ",
        "         ..################..          ",
        "         ..#.............##..          ",
        "         ..#..##########.##..          ",
        "         ..#..##########.##..          ",
        "        ..##..##########..#...         ",
        "       .......##########.......        ",
        "      ..######################..       ",
        "     ....####################....      ",
        "    .##...#################...###.     ",
        "   ..##.....##############.....##..    ",
        "   .##........##########........##.    ",
        "  .##..........#######..........##..   ",
        "  .##............####............##.   ",
        "  ##.............................##.   ",
        " .##..............................##.  ",
        " .##..............................##.  ",
        " ##...........#########...........##.  ",
        " ##...........##########..........###  ",
        " ##...........###....###...........##  ",
        " ##...........###....###...........##  ",
        " ##...........###....###...........##  ",
        " ##...........#########............##  ",
        " ##...........#########...........##.  ",
        " ###..........###...####..........##.  ",
        " .##..........###....###..........##.  ",
        "  ##..........###....###.........###   ",
        "  .##.........###....###.........##.   ",
        "  .##.........###.....##........###.   ",
        "   .##..........................##.    ",
        "   .###........................###.    ",
        "    .###......................###.     ",
        "     .###....................###.      ",
        "      .###..................###.       ",
        "       .####..............####.        ",
        "        .#####..........####..         ",
        "          .###############..           ",
        "            .###########..             ",
        "               ........                ",
    ];
}
