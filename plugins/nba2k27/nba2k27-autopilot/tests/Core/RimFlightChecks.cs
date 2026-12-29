namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>A shot has to stand out from a painted wall behind the basket.</summary>
internal static class RimFlightChecks
{
    private const int W = 2560, H = 1440, RimX = 1254, RimY = 256;
    private const double Rim = .155 * RimY;
    private static readonly (int, int, int) Orange = (150, 90, 50), Navy = (30, 40, 90);
    // Ball-sized patches of the mural, in rim diameters from the basket.
    private static readonly (double X, double Y)[] Mural =
        [(-.8, -4.2), (.9, -3.6), (3.4, -3.8), (0, -3), (3.9, -1.7), (-1.5, -1.5), (2.2, -1.7), (1.4, -.8)];

    internal static void Run()
    {
        // Compression hides a different patch in every picture.
        Check(Play(i => Mural.Where((_, n) => n != i % Mural.Length), _ => null) == DefensiveCue.None, "Took a painted wall for a shot.");
        Check(Play(_ => Mural, Shot) == DefensiveCue.AtRim, "Lost the dark ball in front of a painted wall.");
        Check(Play(_ => [], i => Shot(i) is { } b ? b with { Color = Orange } : null) == DefensiveCue.AtRim, "Lost an orange ball in front of a plain wall.");
    }

    // The path steps over the backboard frame, which the basket finder needs whole.
    private static (double X, double Y, (int, int, int) Color)? Shot(int i) =>
        i is >= 4 and <= 9 ? (4.2 - (i - 4) * .75, -3.6 + (i - 4) * (i - 4) * .125, Navy) : null;

    // Returns the strongest cue in twelve pictures.
    private static DefensiveCue Play(Func<int, IEnumerable<(double X, double Y)>> wall, Func<int, (double X, double Y, (int, int, int) Color)?> ball)
    {
        var tracker = new NbaRimFlight();
        var best = DefensiveCue.None;
        for (int i = 0; i < 12; i++)
        {
            var pixels = new byte[W * H * 4];
            Fill(pixels, 0, 0, W, H, (18, 18, 16));
            Fill(pixels, 1184, 177, 140, 86, (205, 206, 200));
            Fill(pixels, 1190, 183, 128, 74, (40, 38, 32));
            Fill(pixels, 1234, 252, 40, 8, (238, 66, 78));
            foreach (var (x, y) in wall(i)) Spot(pixels, x, y, Orange);
            if (ball(i) is { } b) Spot(pixels, b.X, b.Y, b.Color);
            var cue = tracker.Observe(10 + i / 12.0, pixels, W, H, W * 4, false);
            if (cue > best) best = cue;
        }
        return best;
    }

    private static void Spot(byte[] pixels, double x, double y, (int, int, int) color) =>
        Fill(pixels, RimX + (int)(x * Rim) - 9, RimY + (int)(y * Rim) - 9, 18, 18, color);

    private static void Fill(byte[] pixels, int x, int y, int width, int height, (int R, int G, int B) color)
    {
        for (int row = y; row < y + height; row++)
        for (int col = x; col < x + width; col++)
        {
            int k = (row * W + col) * 4;
            (pixels[k], pixels[k + 1], pixels[k + 2]) = ((byte)color.B, (byte)color.G, (byte)color.R);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
