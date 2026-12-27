namespace AccessRelayStudio.Packs.Nba2K27;

// Dimensions are in capture pixels. The viewport, a search crop and the
// size of Studio's player window are never inputs to the HUD scale.
internal readonly record struct NbaMeterGeometry(double Span, double RailWidth)
{
    internal const double CurveSpan1440 = 171;
    internal const double CurveWidth1440 = 21;
    internal double Scale => Span / CurveSpan1440;
    // The template extends beyond the artwork. Only the locator uses its height.
    private const double RibbonScale = .92 / .90;
    internal double RibbonHeight => Span * RibbonScale;
    internal static double SpanFromRibbon(double height) => height / RibbonScale;
    internal static double FillFraction(double rise, double span) => Math.Clamp(rise / span, 0, 1);
    internal double Bar => RailWidth / 1.2;
    internal NbaMeterRails Rails => new(RibbonHeight, Bar);

    internal static NbaMeterGeometry? Curve(NbaMeterSettings settings, int width, int height)
    {
        if (settings is not { ShotMeterGraphic: "Curve", ShotMeterSize: "Large" } ||
            width <= 0 || height <= 0) return null;
        double scale = Math.Min(width / 2560d, height / 1440d);
        return new(CurveSpan1440 * scale, CurveWidth1440 * scale);
    }

    // Arrow 2 uses the existing 1280x720 preview fixture. Its straight
    // shaft has a separate origin, aspect and travel interval from Curve.
    internal static NbaMeterRails? Arrow2(NbaMeterSettings settings, int width, int height)
    {
        if (settings is not { ShotMeterGraphic: "Arrow 2", ShotMeterSize: "Large" } ||
            width <= 0 || height <= 0) return null;
        double scale = Math.Min(width / 1280d, height / 720d);
        return new(210 * scale, 37 * scale);
    }
}
