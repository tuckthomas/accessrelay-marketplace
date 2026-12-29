using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Packs.Nba2K27;

// Open Court Athletics: dark red lines on a bright floor, a second narrower
// lane, a white-framed backboard and red paint behind the baseline.
internal static class IndoorCourtChecks
{
    private const int W = 1280, H = 720, Stride = W * 4;
    private const double Aspect = W / (double)H;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static void Run()
    {
        Basket();
        foreach (double y in new[] { .15, .178, .21, .25, .29 }) DarkLines(y);
        StyleIsHeld();
        NothingIsGuessed();
    }

    private static NbaHoop Rim(double y, double x = .49) => new(x, y, y * .152 / Aspect);

    private static void Set(byte[] f, int x, int y, (int R, int G, int B) c)
    {
        if (x < 0 || y < 0 || x >= W || y >= H) return;
        int i = y * Stride + x * 4;
        (f[i], f[i + 1], f[i + 2], f[i + 3]) = ((byte)c.B, (byte)c.G, (byte)c.R, 255);
    }

    private static void Box(byte[] f, double x0, double y0, double x1, double y1, (int, int, int) c)
    {
        for (int y = (int)y0; y < y1; y++) for (int x = (int)x0; x < x1; x++) Set(f, x, y, c);
    }

    // Colors read from the recorded court.
    internal static byte[] Indoor(NbaHoop rim, bool lines = true, bool board = true)
    {
        var court = ProjectedCourt.From(rim, Aspect)!.Value;
        var f = new byte[H * Stride];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            var p = court.OnFloor((double)x / W, (double)y / H);
            bool floor = (double)y / H > rim.Y + .06 && p.Out >= -5.25;
            if (!floor)
            {
                Set(f, x, y, p.Out is < -5.25 and > -14 && (double)y / H > rim.Y + .06 ? (104, 12, 24) : (18, 18, 16));
                continue;
            }
            bool strip = Math.Abs(p.Across) is > 6 and < 8 && p.Out < 13.75, key = Math.Abs(p.Across) <= 6 && p.Out < 13.75;
            Set(f, x, y, strip ? (232, 200, 50) : key ? (240, 170, 160) : p.Out < 20 ? (225, 226, 90) : (212, 216, 214));
            double outer = Math.Max(Math.Abs(p.Across) - 8, p.Out - 13.75);
            bool inner = Math.Abs(Math.Abs(p.Across) - 6) < .1 && p.Out < 13.75;
            double perimeter = Math.Max(Math.Abs(p.Across) - 22, p.Length - 23.75);
            if (lines && (inner || Math.Abs(outer) < .12 || Math.Abs(perimeter) < .12)) Set(f, x, y, (190, 31, 61));
        }
        // Red lettering and a pale shoe behind the baseline pass for a ring with a net.
        var bait = court.OnScreen(new(3.2, -5.6));
        double size = rim.Width * W * 1.6;
        Box(f, bait.X * W, bait.Y * H - 8, bait.X * W + size, bait.Y * H - 2, (225, 40, 50));
        Box(f, bait.X * W, bait.Y * H - 2, bait.X * W + size, bait.Y * H + size, (214, 212, 216));
        if (!board) return f;
        double wide = rim.Width * W * 3.6, cx = rim.X * W, top = rim.Y * H - .567 * wide;
        Box(f, cx - wide / 2, top, cx + wide / 2, top + .62 * wide, (205, 206, 200));
        Box(f, cx - wide / 2 + 3, top + 3, cx + wide / 2 - 3, top + .62 * wide - 3, (40, 38, 32));
        Box(f, cx - rim.Width * W / 2, rim.Y * H - 2, cx + rim.Width * W / 2, rim.Y * H + 2, (238, 66, 78));
        return f;
    }

    private static void Basket()
    {
        foreach (double y in new[] { .15, .178, .24 })
        {
            var rim = Rim(y);
            var frame = Indoor(rim);
            var seen = new NbaBasket().Find(1, frame, W, H, Stride, null);
            Check(seen is { } s && Math.Abs(s.X - rim.X) < .003 && Math.Abs(s.Y - rim.Y) < .006,
                $"Took red paint for the basket at {y}: {seen}.");
        }
        // Something covers the board for a moment. The paint still isn't a basket.
        var finder = new NbaBasket();
        Check(finder.Find(1, Indoor(Rim(.178)), W, H, Stride, null) != null, "Lost the framed board.");
        var covered = Indoor(Rim(.178), board: false);
        Check(StreetBasket.Find(covered, W, H, Stride, null) is { Y: > .22 }, "Fixture no longer shows the false basket.");
        for (double now = 1.08; now < 4; now += .08)
            Check(finder.Find(now, covered, W, H, Stride, null) == null, "Jumped to the paint behind a covered board.");
    }

    private static void DarkLines(double y)
    {
        var rim = Rim(y);
        var court = ProjectedCourt.From(rim, Aspect)!.Value;
        var frame = Indoor(rim);
        var tracker = new NbaLineTracker();
        NbaCourtLines lines = default;
        NbaCourtFit fit = default;
        for (int i = 0; i < 12; i++)
        {
            fit = tracker.Locate(1 + i * .08, rim with { Width = rim.Width * 1.05 }, frame, W, H, Stride);
            if (fit.Court is { } found) lines = tracker.Observe(1 + i * .08, found, frame, W, H, Stride, fit.Confirmed);
        }
        Check(fit is { Confirmed: true, Court: not null }, $"Missed dark lines at {y}.");
        foreach (var spot in new CourtPoint[] { new(0, 23.75), new(-8, 13.75), new(8, 13.75), new(-22, 4), new(22, 4) })
        {
            var a = fit.Court!.Value.OnScreen(spot);
            var b = court.OnScreen(spot);
            Check(Math.Abs(a.X - b.X) * W < 4 && Math.Abs(a.Y - b.Y) * H < 4, $"Court is off at {y}, {spot}: {(a.X - b.X) * W:F1}, {(a.Y - b.Y) * H:F1} px.");
        }
        Check(Math.Abs(lines.Lane(-1) - 8) < .35 && Math.Abs(lines.Lane(1) - 8) < .35, $"Used the narrow lane: {lines.Lane(-1):F2}, {lines.Lane(1):F2}.");
        Check(Math.Abs(lines.Top - 13.75) < .35 && Math.Abs(lines.Radius(0) - 23.75) < .6, $"Wrong lines at {y}: {lines.Top:F2}, {lines.Radius(0):F2}.");
    }

    // One court has one kind of line. A single odd picture can't change it.
    private static void StyleIsHeld()
    {
        var rim = Rim(.23, .52);
        var court = ProjectedCourt.From(rim, Aspect)!.Value;
        byte[] dark = Indoor(rim), bright = ShotCreationChecks.Paint(court, W, H);
        var tracker = new NbaLineTracker();
        double now = 1;
        bool Confirmed(byte[] f) => tracker.Locate(now += .08, rim, f, W, H, Stride).Confirmed;
        for (int i = 0; i < 10; i++) Confirmed(bright);
        Check(!tracker.Dark, "Bright lines were read as dark.");
        Confirmed(dark);
        Check(!tracker.Dark && Confirmed(bright), "One picture changed the kind of line.");
        for (int i = 0; i < 6; i++) Confirmed(dark);
        Check(tracker.Dark && Confirmed(dark), "Never learned the new court.");
        Confirmed(bright);
        Check(tracker.Dark && Confirmed(dark), "One bright picture changed a dark court.");
        for (int i = 0; i < 6; i++) Confirmed(bright);
        Check(!tracker.Dark && Confirmed(bright), "Never returned to bright lines.");
    }

    // A basket alone doesn't show where the floor is.
    private static void NothingIsGuessed()
    {
        var folder = Directory.CreateTempSubdirectory("IndoorCourt");
        try
        {
            var overlay = new NbaCourtOverlay(folder.FullName);
            overlay.Configure(JsonSerializer.Deserialize<JsonElement>("""{"showPaint":true,"showThreePoint":true}"""));
            var tracker = new NbaLineTracker();
            NbaCourtView? See(double now, byte[] f) => overlay.Measure(tracker, f, W, H, Stride, (long)(now * Stopwatch.Frequency));
            var rim = Rim(.2);
            byte[] plain = Indoor(rim, lines: false), painted = Indoor(rim);
            for (int i = 0; i < 10; i++) Check(See(1 + i * .08, plain) == null, "Drew a court without seeing a line.");
            NbaCourtView? view = null;
            for (int i = 0; i < 10; i++) view = See(3 + i * .08, painted);
            Check(view is not null, "Never drew the painted court.");
            for (int i = 0; i < 40; i++) view = See(3.8 + i * .08, plain);
            Check(view is null, "Kept drawing after the lines were gone.");
        }
        finally { folder.Delete(true); }
    }
}
