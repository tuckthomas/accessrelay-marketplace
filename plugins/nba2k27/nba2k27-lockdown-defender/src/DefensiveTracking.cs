using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Shared by the manual hold and the offline coordinator. Never reuse a rim across a camera cut.
internal sealed class DefensiveTracking
{
    private readonly NbaBasket _basket = new();
    private NbaHoop? _hoop;
    private VisionPoint? _bar;
    private double _barSeen = double.NegativeInfinity, _hoopSeen = double.NegativeInfinity;

    internal (NbaHoop? Hoop, VisionPoint? Marker, VisionPoint? Recent) Observe(
        double seconds, ReadOnlySpan<byte> frame, int w, int h, int stride)
    {
        if (seconds - _barSeen > .3) _bar = null;
        if (seconds - _hoopSeen > .25) _hoop = null;
        var marker = NbaStaminaBar.Find(frame, w, h, stride, _bar);
        if (!marker.HasValue)
        {
            Span<NameplateStar> stars = stackalloc NameplateStar[6];
            marker = NbaNameplate.FindGauge(frame, w, h, stride, stars[..NbaNameplate.FindStars(frame, w, h, stride, stars)])
                ?? NbaStaminaBar.Find(frame, w, h, stride, _bar, useNameplate: true);
        }
        if (marker.HasValue && _bar is null) _hoop = null;
        if (_basket.Find(seconds, frame, w, h, stride, _hoop) is { } rim)
        {
            // Compressing a thin rim by one pixel can move the projected baseline several feet.
            // Bound the apparent width against the camera zoom before smoothing consecutive views.
            double expected = rim.Y * .155 * h / w;
            rim = rim with { Width = Math.Clamp(rim.Width, expected * .85, expected * 1.1) };
            if (_hoop is { } prior && Math.Abs(prior.X - rim.X) < .04 && Math.Abs(prior.Y - rim.Y) < .04)
                rim = rim with { Width = .6 * prior.Width + .4 * rim.Width };
            _hoop = rim;
            _hoopSeen = seconds;
        }
        if (marker is { } found)
        {
            // Without a basket the next frame may be on the other side of a camera cut.
            _bar = _hoop.HasValue ? found : null;
            _barSeen = seconds;
        }
        return (_hoop, marker, _bar);
    }
}
