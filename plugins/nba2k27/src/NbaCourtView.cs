using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>The rim in the picture, as fractions of the frame. Width is the ring's width.</summary>
internal readonly record struct NbaHoop(double X, double Y, double Width);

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
    internal static NbaHoop? FindHoop(ReadOnlySpan<byte> bgra, int width, int height, int stride, NbaHoop? last = null)
    {
        const int Cell = 2;
        int left = (int)(width * .28), top = (int)(height * .05), columns = (int)(width * .44) / Cell, rows = (int)(height * .36) / Cell;
        var red = new bool[columns * rows];
        for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
        {
            int i = (top + y * Cell) * stride + (left + x * Cell) * 4;
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            red[y * columns + x] = r > 120 && r - b > 45 && g * 5 < r * 3 && r - g > 60;
        }
        NbaHoop? best = null;
        double score = double.NegativeInfinity;
        var queue = new Queue<int>();
        for (int seed = 0; seed < red.Length; seed++)
        {
            if (!red[seed]) continue;
            int x0 = columns, x1 = 0, y0 = rows, y1 = 0, count = 0;
            red[seed] = false;
            queue.Enqueue(seed);
            while (queue.TryDequeue(out int at))
            {
                int cx = at % columns, cy = at / columns;
                (x0, x1, y0, y1) = (Math.Min(x0, cx), Math.Max(x1, cx), Math.Min(y0, cy), Math.Max(y1, cy));
                count++;
                // Net strands and glare break the ring into pieces.
                for (int dy = -1; dy <= 1; dy++) for (int dx = -2; dx <= 2; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= columns || ny >= rows || !red[ny * columns + nx]) continue;
                    red[ny * columns + nx] = false;
                    queue.Enqueue(ny * columns + nx);
                }
            }
            double w = (x1 - x0 + 1) * Cell, h = (y1 - y0 + 1) * Cell;
            if (w < height * .012 || w > height * .062 || h > w || h < 3) continue;
            double net = White(bgra, stride, height, left + x0 * Cell + w * .2, w * .6, top + (y1 + 1) * Cell, w * .7);
            if (net < .3) continue;
            bool square = h > w * .55 && count * Cell * Cell < w * h * .5 &&
                White(bgra, stride, height, left + x0 * Cell + w * .2, w * .6, top + y0 * Cell + h * .3, h * .4) > .8;
            double x = (left + x0 * Cell + w / 2) / width, y = (top + (square ? y1 * Cell + h * .25 : y0 * Cell + Math.Min(h, w * .3) / 2)) / height;
            if (!square && h > w * .55) y = (top + y1 * Cell - w * .15) / height;
            double rank = net - 1.2 * Math.Abs(x - .5) - y + (square ? .3 : 0) + Math.Min(.3, w / height * 6);
            if (last is { } old) rank += Math.Abs(x - old.X) < .04 && Math.Abs(y - old.Y) < .04 ? .6 : 0;
            if (rank > score) (score, best) = (rank, new(x, y, (square ? w * .75 : w) / width));
        }
        return best;
    }

    private static double White(ReadOnlySpan<byte> bgra, int stride, int height, double left, double width, double top, double tall)
    {
        int white = 0, all = 0;
        for (int y = (int)top; y < top + tall && y < height; y += 2) for (int x = (int)left; x < left + width; x += 2)
        {
            int i = y * stride + x * 4, low = Math.Min(bgra[i], Math.Min(bgra[i + 1], bgra[i + 2])), high = Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2]));
            all++;
            if (low > 110 && high - low < 60) white++;
        }
        return all == 0 ? 0 : white / (double)all;
    }
}
