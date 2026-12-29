using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Turns picture positions into floor positions around the basket. The basket does not move,
/// so these positions stay put while the camera follows the ball.</summary>
internal readonly struct NbaCourtView
{
    // Measured from the painted lane (16 by 19 ft) in saved games. The lens and tilt stay the
    // same while the camera travels. Only its height changes, and the players reveal that.
    internal const double Horizon = -.10;
    private const double Focal = 1.457, Rim = 10, PlayerFeet = 6.1;
    private static readonly double Sin = (.5 - Horizon) / Math.Sqrt(Focal * Focal + (.5 - Horizon) * (.5 - Horizon));
    private static readonly double Cos = Focal / Math.Sqrt(Focal * Focal + (.5 - Horizon) * (.5 - Horizon));
    private readonly double _aspect, _camera, _across, _out;

    private NbaCourtView(double aspect, double camera, NbaHoop hoop)
    {
        (_aspect, _camera) = (aspect, camera);
        // The rim hangs above the floor, so place it at its own height.
        double depth = Focal * (camera - Rim) / (Cos * (hoop.Y - Horizon));
        _across = (hoop.X - .5) * aspect * depth / Focal;
        _out = (depth - (camera - Rim) * Sin) / Cos;
    }

    internal double CameraHeight => _camera;

    internal static NbaCourtView? From(NbaHoop hoop, double cameraHeight, double aspect) =>
        cameraHeight is < 14 or > 45 || hoop.Y - Horizon < .05 ? null : new NbaCourtView(aspect, cameraHeight, hoop);

    /// <summary>Camera height in feet that makes a standing person at this spot a normal size.</summary>
    internal static double HeightFrom(double foot, double personHeight) =>
        PlayerFeet * Cos * Cos * (foot - Horizon) / Math.Max(1e-3, personHeight);

    internal CourtPoint OnFloor(double x, double foot)
    {
        double depth = Focal * _camera / (Cos * Math.Max(.02, foot - Horizon));
        return new((x - .5) * _aspect * depth / Focal - _across, _out - (depth - _camera * Sin) / Cos);
    }

    internal VisionPoint OnScreen(CourtPoint p)
    {
        double depth = (_out - p.Out) * Cos + _camera * Sin;
        return new(.5 + (p.Across + _across) * Focal / (depth * _aspect), Horizon + Focal * _camera / (Cos * depth));
    }

    /// <summary>Finds the red ring with the white net below it, or the red square of a street backboard.
    /// The last hoop breaks ties, because the camera moves smoothly between scans.</summary>
    internal static NbaHoop? FindHoop(ReadOnlySpan<byte> bgra, int width, int height, int stride, NbaHoop? last = null) =>
        ProjectedCourt.FindHoop(bgra, width, height, stride, last);
}
