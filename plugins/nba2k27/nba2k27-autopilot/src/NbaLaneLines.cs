using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// The width of the red part of the ring changes with lighting and compression.
// In the frontcourt, fit the camera to the full 16-foot free throw line instead.
internal static class NbaLaneLines
{
    // When a body hides the stripe, test the near end of the same zoom
    // interval. A clipped red ring alone must not move a player out of the key.
    internal static ProjectedCourt? Occluded(NbaHoop rim, double aspect, double scale, VisionPoint? foot)
    {
        var normal = ProjectedCourt.From(rim, aspect, scale);
        if (normal.HasValue && rim.Y is >= .18 and <= .32 && foot is { } p &&
            ProjectedCourt.From(rim with { Width = .19 * rim.Y / aspect }, aspect) is { } near &&
            NbaMidRangeGoal.InKey(near.OnFloor(p.X, p.Y), 1)) return near;
        return normal;
    }

    internal static ProjectedCourt? Measure(NbaHoop rim, ReadOnlySpan<byte> pixels, int w, int h, int stride) =>
        StreetLane.Measure(rim, pixels, w, h, stride);
}
