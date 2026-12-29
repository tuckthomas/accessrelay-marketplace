using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record CourtLayers(bool ShowPaint = false, bool ShowThreePoint = false, bool ShowMidRange = false)
{
    internal bool Enabled => ShowPaint || ShowThreePoint || ShowMidRange;
    internal IReadOnlyList<VisionPlayerControl> Controls { get; } =
    [
        new("showPaint", "Paint boundary", VisionPlayerControlKind.Toggle, BoolValue: ShowPaint),
        new("showThreePoint", "Three-point line", VisionPlayerControlKind.Toggle, BoolValue: ShowThreePoint),
        new("showMidRange", "Mid-range area", VisionPlayerControlKind.Toggle, BoolValue: ShowMidRange),
    ];

    internal VisionGuideFrame? Draw(ProjectedCourt court, NbaCourtLines lines, int w, int h, long ticks)
    {
        if (!Enabled) return null;
        var paths = new List<VisionGuidePath>();
        bool Estimated(int i) => ((lines.Visible | lines.Held) & (1 << i)) == 0;
        VisionPoint Point(double x, double y) => court.OnScreen(new(x, y));
        const double baseline = -5.25;
        var left = Point(-lines.Lane(-1), baseline);
        var leftTop = Point(-lines.Lane(-1), lines.Top);
        var rightTop = Point(lines.Lane(1), lines.Top);
        var right = Point(lines.Lane(1), baseline);
        if (ShowThreePoint || ShowMidRange)
        {
            // The two straight corner lines meet the curve where the sideline
            // limit first becomes closer to the basket than the measured arc.
            var outline = new List<VisionPoint>(64) { Point(-lines.Corner(-1), baseline) };
            double from = -lines.Join(-1);
            outline.Add(court.OnScreen(NbaCourtLines.Direction(from) * lines.Radius(from)));
            if (ShowThreePoint)
                paths.Add(new(VisionGuideInk.Primary, [outline[0], outline[1]], Estimated(NbaCourtLines.LeftCorner)));
            for (int i = 0; i < NbaCourtLines.Sectors; i++)
            {
                int start = outline.Count - 1;
                double to = i == NbaCourtLines.Sectors - 1 ? lines.Join(1) : (i - 1.5) * NbaCourtLines.SectorAngle;
                const int steps = 10;
                for (int j = 1; j <= steps; j++)
                {
                    double angle = from + (to - from) * j / steps;
                    var unit = NbaCourtLines.Direction(angle);
                    outline.Add(court.OnScreen(unit * lines.Outer(unit)));
                }
                if (ShowThreePoint)
                    paths.Add(new(VisionGuideInk.Primary, outline.GetRange(start, steps + 1).ToArray(), Estimated(NbaCourtLines.Arc + i)));
                from = to;
            }
            var end = Point(lines.Corner(1), baseline);
            if (ShowThreePoint)
                paths.Add(new(VisionGuideInk.Primary, [outline[^1], end], Estimated(NbaCourtLines.RightCorner)));
            if (ShowMidRange)
            {
                outline.AddRange([end, right, rightTop, leftTop, left]);
                paths.Insert(0, new(VisionGuideInk.Accent, outline.ToArray(), (lines.Visible | lines.Held) == 0, Fill: true));
            }
        }
        if (ShowPaint)
        {
            paths.Add(new(VisionGuideInk.Secondary, [left, leftTop], Estimated(NbaCourtLines.Left)));
            paths.Add(new(VisionGuideInk.Secondary, [leftTop, rightTop], Estimated(NbaCourtLines.Stripe)));
            paths.Add(new(VisionGuideInk.Secondary, [rightTop, right], Estimated(NbaCourtLines.Right)));
            paths.Add(new(VisionGuideInk.Secondary, [right, left], Estimated: true));
        }
        return new(w, h, ticks, paths.ToArray());
    }
}

// Separate from progress and controller settings so a live toggle never
// overwrites a made shot, changes a goal or starts controller output.
internal sealed class NbaCourtOverlay
{
    private readonly string _path;
    private volatile CourtLayers _current = new();
    internal CourtLayers Current => _current;

    internal NbaCourtOverlay(string directory)
    {
        _path = Path.Combine(directory, "court-guides.json");
        if (!File.Exists(_path)) return;
        try { _current = JsonSerializer.Deserialize<CourtLayers>(File.ReadAllBytes(_path), JsonSerializerOptions.Web) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException) { }
    }

    internal bool Configure(JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object) return false;
        lock (this)
        {
            var current = Current;
            bool Read(string key, bool fallback) => patch.TryGetProperty(key, out var flag)
                && flag.ValueKind is JsonValueKind.True or JsonValueKind.False ? flag.GetBoolean() : fallback;
            var next = new CourtLayers(Read("showPaint", current.ShowPaint),
                Read("showThreePoint", current.ShowThreePoint), Read("showMidRange", current.ShowMidRange));
            if (next.ShowPaint != current.ShowPaint || next.ShowThreePoint != current.ShowThreePoint ||
                next.ShowMidRange != current.ShowMidRange)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllBytes(_path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(next, JsonSerializerOptions.Web));
                File.Move(_path + ".tmp", _path, true);
                _current = next;
            }
            return patch.EnumerateObject().All(p => current.Controls.Any(c => c.Id == p.Name));
        }
    }

    // Manual play and defensive frames have no attacking projection. A frame
    // without a usable basket returns nothing, and the last view stays up briefly.
    private readonly NbaRimHold _rim = new();
    private readonly NbaCourtMotion _motion = new();
    private NbaCourtView? _view;
    internal NbaCourtView? Measure(NbaLineTracker tracker, ReadOnlySpan<byte> pixels, int w, int h, int stride, long ticks)
    {
        if (!Current.Enabled) return _view = null;
        double now = ticks / (double)Stopwatch.Frequency;
        if (Look(tracker, now, pixels, w, h, stride, ticks) is { } seen) return _view = seen;
        if (_view is { } last && now - last.CaptureTicks / (double)Stopwatch.Frequency is >= 0 and <= .25) return last;
        tracker.Reset();
        return _view = null;
    }

    private NbaCourtView? Look(NbaLineTracker tracker, double now, ReadOnlySpan<byte> pixels, int w, int h, int stride, long ticks)
    {
        if (StreetBasket.Find(pixels, w, h, stride, null) is not { Y: >= .10 and <= .33 } rim || !_rim.Accept(now, rim)) return null;
        double expected = rim.Y * .155 * h / w;
        var fit = tracker.Locate(now, rim, pixels, w, h, stride);
        var view = fit.Court.HasValue ? fit.Rim : rim with { Width = Math.Clamp(rim.Width, expected * .85, expected * 1.1) };
        if ((fit.Court ?? ProjectedCourt.From(view, (double)w / h)) is not { } floor) return null;
        var lines = tracker.Observe(now, floor, pixels, w, h, stride, fit.Confirmed);
        // On zoomed-out transitions both baskets can be in view. Never project
        // a full-court guess from a tiny red mark alone.
        if (rim.Y < .17 && ((lines.Visible & 7) == 0 || (lines.Visible >> NbaCourtLines.Arc) == 0)) return null;
        if (!fit.Confirmed && lines.Visible == 0 && !CourtBoundary.Scoreboard(pixels, w, h, stride)) return null;
        return _motion.Observe(now, view, lines, w, h, ticks);
    }
}
