using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// A small shirt / shorts template anchored to the player's projected feet.
// Only an arrow observation can teach it new colors. Following our own matches
// would gradually teach it the floor or a player crossing the assignment.
internal sealed class AssignmentAppearance
{
    private readonly record struct Color(int R, int G, int B)
    {
        public static Color operator +(Color a, Color b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
        public static Color operator /(Color a, int n) => new(a.R / n, a.G / n, a.B / n);
        public double Difference(Color other)
        {
            int r = R - other.R, g = G - other.G, b = B - other.B;
            return (Math.Abs(r) + Math.Abs(g) + Math.Abs(b) + Math.Abs(r - g) + Math.Abs(g - b)) / 3.0;
        }
    }

    private const int Samples = 12;
    private readonly Color[] _kit = new Color[Samples];
    internal bool Known { get; private set; }
    private VisionPoint _last;
    private double _speedX, _speedY, _time;

    internal void Reset()
    {
        Known = false;
        _speedX = _speedY = 0;
    }

    private static Color Pixel(ReadOnlySpan<byte> frame, int stride, int x, int y)
    {
        int i = y * stride + 4 * x;
        return new(frame[i + 2], frame[i + 1], frame[i]);
    }

    private static double Sample(ReadOnlySpan<byte> frame, int stride, int w, int h, double horizon,
        double x, double y, Span<Color> colors)
    {
        double height = (y - horizon) * .32;
        if (height < 16 || x < .3 * height || x >= w - .3 * height || y < height || y >= h) return 0;
        int radius = Math.Max(1, (int)(height * .018));
        double contrast = 0;
        for (int row = 0; row < 4; row++)
        {
            int cy = (int)(y - height * (.73 - .12 * row));
            for (int col = -1; col <= 1; col++)
            {
                int cx = (int)(x + col * height * .06);
                colors[3 * row + col + 1] =
                    (Pixel(frame, stride, cx - radius, cy) + Pixel(frame, stride, cx + radius, cy) +
                     Pixel(frame, stride, cx, cy - radius) + Pixel(frame, stride, cx, cy + radius)) / 4;
            }
            var center = colors[3 * row + 1];
            double left = center.Difference(Pixel(frame, stride, (int)(x - .23 * height), cy));
            double right = center.Difference(Pixel(frame, stride, (int)(x + .23 * height), cy));
            double spread = center.Difference(colors[3 * row]) + center.Difference(colors[3 * row + 2]);
            contrast += Math.Min(90, Math.Min(left, right)) - .25 * spread;
        }
        return contrast / 4;
    }

    internal CourtPoint? Find(ReadOnlySpan<byte> frame, int stride, int w, int h, ProjectedCourt court,
        CourtPoint expected, double now, bool learn)
    {
        var foot = court.OnScreen(expected);
        double height = (foot.Y - court.Horizon) * h * .32;
        if ((!learn && !Known) || !double.IsFinite(height) || height < 16 || height > h) return null;
        double elapsed = now - _time;
        double cx = foot.X * w, cy = foot.Y * h;
        // A moving camera changes the floor projection, especially near the rim.
        // Use short-term screen motion when it agrees with the projected location.
        if (Known && elapsed is > 0 and <= .25)
        {
            double px = (_last.X + _speedX * elapsed) * w, py = (_last.Y + _speedY * elapsed) * h;
            if (Math.Abs(px - cx) < height * .6 && Math.Abs(py - cy) < height * .6)
            {
                cx += (px - cx) * .8;
                cy += (py - cy) * .8;
            }
        }
        Span<Color> colors = stackalloc Color[Samples];
        Span<Color> selected = stackalloc Color[Samples];
        double best = Known ? 38 : -12;
        CourtPoint? match = null;
        // Camera pitch changes the projected depth quickly on drives. Search in
        // screen space, then return the matched feet in the current court view.
        int range = learn ? 6 : (int)Math.Clamp(6 + 24 * elapsed, 7, 13);
        for (int dy = -range; dy <= range; dy++)
        for (int dx = -range; dx <= range; dx++)
        {
            double x = cx + dx * height * .055, y = cy + dy * height * .07;
            double contrast = Sample(frame, stride, w, h, court.Horizon * h, x, y, colors);
            if (contrast < 10) continue;
            double error = 0;
            if (Known)
                for (int i = 0; i < Samples; i++)
                    error += Math.Min(85, _kit[i].Difference(colors[i]));
            double score = error / Samples + 1.25 * Math.Sqrt(dx * dx + dy * dy)
                - contrast * (Known ? .16 : 1);
            if (score >= best) continue;
            var at = court.OnFloor(x / w, y / h);
            if (Math.Abs(at.Across) > 27 || at.Out is < -7 or > 85) continue;
            best = score;
            match = at;
            colors.CopyTo(selected);
        }
        if (match is { } point)
        {
            var current = court.OnScreen(point);
            if (Known && elapsed is > .01 and <= .25)
            {
                _speedX = .45 * _speedX + .55 * (current.X - _last.X) / elapsed;
                _speedY = .45 * _speedY + .55 * (current.Y - _last.Y) / elapsed;
            }
            else _speedX = _speedY = 0;
            _time = now;
            _last = current;
        }
        if (match.HasValue && learn)
        {
            for (int i = 0; i < Samples; i++)
                _kit[i] = Known ? (_kit[i] + _kit[i] + selected[i]) / 3 : selected[i];
            Known = true;
        }
        return match;
    }
}
