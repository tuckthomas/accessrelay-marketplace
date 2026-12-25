namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>A place on the floor in feet from the basket. Across grows to the right of the picture
/// and Out grows toward the camera, so a defender between a player and the basket has a smaller Out.</summary>
internal readonly record struct CourtPoint(double Across, double Out)
{
    internal double Length => Math.Sqrt(Across * Across + Out * Out);
    public static CourtPoint operator +(CourtPoint a, CourtPoint b) => new(a.Across + b.Across, a.Out + b.Out);
    public static CourtPoint operator -(CourtPoint a, CourtPoint b) => new(a.Across - b.Across, a.Out - b.Out);
    public static CourtPoint operator *(CourtPoint a, double k) => new(a.Across * k, a.Out * k);
    internal double Dot(CourtPoint b) => Across * b.Across + Out * b.Out;
    internal CourtPoint Unit() => Length is > 1e-6 and var n ? this * (1 / n) : default;
}

/// <summary>A movement a behavior would like to make. It is only a wish: nothing here can reach a
/// controller. Stick values run from -1 to 1, right and up the picture.</summary>
internal readonly record struct NbaMoveWish(double StickX, double StickY, CourtPoint Target, CourtPoint Expected, string Reason);
