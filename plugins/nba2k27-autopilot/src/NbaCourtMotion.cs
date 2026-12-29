using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// One analyzed picture of the court. The overlay reads it later than it was
// captured, so carry the camera forward to the moment the lines are drawn.
internal sealed record NbaCourtView(NbaHoop Rim, NbaHoop Speed, double Scale, NbaCourtLines Lines,
    int Width, int Height, long CaptureTicks)
{
    internal VisionGuideFrame? Draw(CourtLayers layers, long ticks)
    {
        if (!layers.Enabled) return null;
        // Recorded pans were followed best a little short of the full step.
        double ahead = .7 * Math.Clamp((ticks - CaptureTicks) / (double)Stopwatch.Frequency, 0, .16);
        var rim = new NbaHoop(Rim.X + Speed.X * ahead, Rim.Y + Speed.Y * ahead, Rim.Width + Speed.Width * ahead);
        return ProjectedCourt.From(rim, Width / (double)Height, Scale) is { } court
            ? layers.Draw(court, Lines, Width, Height, CaptureTicks) : null;
    }
}

// The camera pans and zooms smoothly. The basket is only located to a whole
// pixel, which would otherwise shake every line that is drawn from it.
internal sealed class NbaCourtMotion
{
    private NbaHoop _at, _speed;
    private double _time = double.NegativeInfinity;

    internal NbaCourtView Observe(double now, NbaHoop rim, NbaCourtLines lines, int w, int h, long ticks, double scale = 1)
    {
        double dt = now - _time;
        double x = rim.X - _at.X - _speed.X * dt, y = rim.Y - _at.Y - _speed.Y * dt,
            width = rim.Width - _at.Width - _speed.Width * dt;
        if (dt is > 0 and <= .3 && Math.Abs(x) < .03 && Math.Abs(y) < .03 && Math.Abs(width) < .12 * rim.Width)
        {
            const double follow = .8, turn = .5;
            _speed = new(_speed.X + turn * x / dt, _speed.Y + turn * y / dt, _speed.Width + turn * width / dt);
            _at = new(rim.X - (1 - follow) * x, rim.Y - (1 - follow) * y, rim.Width - (1 - follow) * width);
        }
        else if (dt != 0) (_at, _speed) = (rim, default);
        _time = now;
        return new(_at, _speed, scale, lines, w, h, ticks);
    }
}

// The ball in the net can hide the basket while another red patch is in view.
// Only a camera cut moves the rim across the picture between two frames.
internal sealed class NbaRimHold
{
    private NbaHoop _rim;
    private double _seen = double.NegativeInfinity;

    internal bool Accept(double now, NbaHoop rim)
    {
        if (now >= _seen && now - _seen <= .6 && (Math.Abs(rim.X - _rim.X) >= .05 || Math.Abs(rim.Y - _rim.Y) >= .05)) return false;
        _rim = rim;
        _seen = now;
        return true;
    }
}
