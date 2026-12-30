using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Follow a shot relative to the ring. Wrist poses are often missing on a
// crowded drive, and the clock can show 24 before anyone has the rebound.
internal sealed class NbaRimFlight
{
    private readonly NbaBasket _basket = new();
    private NbaHoop? _rim;
    private double _seen = double.NegativeInfinity, _contact = double.NegativeInfinity;
    private double _arcAt = double.NegativeInfinity;
    private Disc _arc;
    // When a color last covered the wall behind the basket, by disc color.
    private readonly double[] _painted = [0, double.NegativeInfinity, double.NegativeInfinity];
    private readonly List<Disc> _previous = [], _current = [];
    private byte[] _mask = [];
    private readonly Queue<int> _queue = new();
    private readonly record struct Disc(double X, double Y, byte Color);
    private const byte Detected = 3;
    private long _frame = -1;
    private DefensiveCue _last;
    internal NbaHoop? Hoop => _rim;

    internal void Reset()
    {
        _rim = null;
        _previous.Clear();
        _seen = _contact = _arcAt = _painted[1] = _painted[2] = double.NegativeInfinity;
        _current.Clear();
        _frame = -1;
        _last = DefensiveCue.None;
    }

    /// <summary>Pass a detector result to use its ball in place of the color search. The hoop finder stays
    /// first, because the scale comes from the height of its ring. A detected rim only fills a gap.</summary>
    internal DefensiveCue Observe(double now, ReadOnlySpan<byte> pixels, int w, int h, int stride, bool resetClock,
        VisionObjectDetections? detected = null)
    {
        // A repeated box did not move, so the answer is the same.
        if (detected is not null && detected.FrameSequence == _frame) return _last;
        if (detected is not null) now = NbaDetectedBall.Seconds(detected);
        // An old hoop must not guide the search after a gap.
        if (now - _seen is <= 0 or > .35) Reset();
        return Follow(now, pixels, w, h, stride, resetClock, detected,
            _basket.Find(now, pixels, w, h, stride, _rim) ?? (detected is null ? null : NbaBallSense.Rim(detected)));
    }

    /// <summary>The same decision from a hoop that is already known.</summary>
    internal DefensiveCue Follow(double now, ReadOnlySpan<byte> pixels, int w, int h, int stride, bool resetClock,
        VisionObjectDetections? detected, NbaHoop? rim)
    {
        if (detected is not null) now = NbaDetectedBall.Seconds(detected);
        double dt = now - _seen;
        if (dt is <= 0 or > .35) Reset();
        var cue = Read(now, dt, pixels, w, h, stride, resetClock, detected, rim);
        // A reset inside the read also forgets the frame.
        _frame = detected?.FrameSequence ?? -1;
        return _last = cue;
    }

    private DefensiveCue Read(double now, double dt, ReadOnlySpan<byte> pixels, int w, int h, int stride, bool resetClock,
        VisionObjectDetections? detected, NbaHoop? rim)
    {
        if (rim is not { Y: >= .15 and <= .33 } hoop ||
            (_rim is { } last && (Math.Abs(last.X - hoop.X) > .07 || Math.Abs(last.Y - hoop.Y) > .05)))
        {
            Reset();
            return DefensiveCue.None;
        }
        _rim = hoop;
        _seen = now;
        _current.Clear();
        // A dead clock cannot initiate a chase. Only finish the approach
        // immediately following a verified arrival at this same basket.
        if (resetClock)
        {
            _previous.Clear();
            _arcAt = double.NegativeInfinity;
            return now - _contact is >= 0 and <= .42 ? DefensiveCue.Carom : DefensiveCue.None;
        }
        if (detected is null) Find(pixels, w, h, stride, hoop);
        else if (NbaDetectedBall.Center(detected, null, 1) is { } at)
        {
            double span = .155 * hoop.Y * h;
            var ball = new Disc((at.X - hoop.X) * w / span, (at.Y - hoop.Y) * h / span, Detected);
            if (Math.Abs(ball.X) <= 8 && ball.Y is >= -6 and <= 1.6) _current.Add(ball);
        }
        // Two patches of a mural look like one ball that moved. There is only one
        // ball, so a color with many ball-sized spots cannot show it.
        for (byte color = 1; color <= 2; color++)
        {
            if (_current.Count(ball => ball.Color == color) >= 6) _painted[color] = now;
            if (now - _painted[color] <= 1) _current.RemoveAll(ball => ball.Color == color);
        }
        DefensiveCue cue = DefensiveCue.None;
        // A ball can disappear against the backboard. Bridge that gap only
        // from a confirmed approach of the same color to the same rim.
        if (now - _arcAt is > 0 and <= .52)
            foreach (var ball in _current)
                if (ball.Color == _arc.Color && Math.Abs(ball.X) <= 1.45 &&
                    Math.Abs(ball.X) < Math.Abs(_arc.X) && ball.Y is >= -1.6 and <= .45 && ball.Y > _arc.Y)
                    cue = DefensiveCue.AtRim;
        foreach (var ball in _current)
        foreach (var old in _previous)
        {
            if (ball.Color != old.Color) continue;
            double dx = ball.X - old.X, dy = ball.Y - old.Y;
            double travel = Math.Sqrt(dx * dx + dy * dy);
            double inward = Math.Abs(old.X) - Math.Abs(ball.X);
            if (travel < Math.Max(.12, dt * .8) || travel > .7 + 26 * dt || inward < -.35) continue;
            bool arc = inward > .12 && Math.Min(old.Y, ball.Y) < -1.2 && Math.Abs(ball.X) < 6 &&
                (dy > 0 || old.Y > -3.7);
            bool dropping = dy > .08 && old.Y < -.45;
            bool rising = dy < -.12 && old.Y > 0 && ball.Y < .05;
            if (Math.Abs(ball.X) <= 1.45 && ball.Y is >= -1.6 and <= .45 && (arc || dropping || rising))
            {
                cue = DefensiveCue.AtRim;
            }
            else if (arc && cue == DefensiveCue.None)
            {
                _arcAt = now;
                _arc = ball;
                cue = DefensiveCue.Flight;
            }
        }
        if (cue == DefensiveCue.AtRim)
        {
            _contact = now;
            _arcAt = double.NegativeInfinity;
        }
        _previous.Clear();
        _previous.AddRange(_current);
        return cue;
    }

    private void Find(ReadOnlySpan<byte> pixels, int w, int h, int stride, NbaHoop hoop)
    {
        // Screen coordinates in rim diameters. Ignore the HUD and everything
        // below the backboard except for the last part of a layup.
        double span = .155 * hoop.Y * h;
        int cx = (int)(hoop.X * w), cy = (int)(hoop.Y * h);
        int step = Math.Max(1, h / 720);
        int x0 = Math.Max(0, cx - (int)(span * 8)), y0 = Math.Max(h / 15, cy - (int)(span * 6));
        int cols = (Math.Min(w, cx + (int)(span * 8)) - x0) / step;
        int rows = (Math.Min(h, cy + (int)(span * 1.6)) - y0) / step;
        int size = rows * cols;
        if (_mask.Length < size) _mask = new byte[size];
        for (int y = 0; y < rows; y++)
        {
            int k = (y0 + y * step) * stride + x0 * 4;
            for (int x = 0; x < cols; x++, k += 4 * step)
            {
                int b = pixels[k], g = pixels[k + 1], r = pixels[k + 2];
                _mask[y * cols + x] = b is > 36 and < 165 && b > g + 10 && b > r + 12 && g < 99 && r < 91
                    ? (byte)1 : r is > 83 and < 191 && r > g + 38 && g > b + 11 && g < 108 ? (byte)2 : (byte)0;
            }
        }
        double diameter = span / step;
        for (int seed = 0; seed < size; seed++)
        {
            byte color = _mask[seed];
            if (color == 0) continue;
            _mask[seed] = 0;
            _queue.Enqueue(seed);
            int left = cols, right = 0, top = rows, bottom = 0, count = 0;
            while (_queue.TryDequeue(out int index))
            {
                int x = index % cols, y = index / cols;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                count++;
                for (int yy = Math.Max(0, y - 1); yy <= Math.Min(rows - 1, y + 1); yy++)
                for (int xx = Math.Max(0, x - 1); xx <= Math.Min(cols - 1, x + 1); xx++)
                {
                    int other = yy * cols + xx;
                    if (_mask[other] != color) continue;
                    _mask[other] = 0;
                    _queue.Enqueue(other);
                }
            }
            int width = right - left + 1, height = bottom - top + 1;
            if (Math.Min(width, height) < .15 * diameter || Math.Max(width, height) > .67 * diameter ||
                width < height * .5 || height < width * .5 || count < .28 * width * height) continue;
            var candidate = new Disc((x0 + (left + right) * .5 * step - cx) / span,
                (y0 + (top + bottom) * .5 * step - cy) / span, color);
            // The rim itself can break into ball-sized orange components.
            if (color == 2 && Math.Abs(candidate.X) < .65 && Math.Abs(candidate.Y) < .2) continue;
            _current.Add(candidate);
        }
    }
}
