using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>The rim in the picture, as fractions of the frame. Width is the ring's width.</summary>
internal readonly record struct NbaHoop(double X, double Y, double Width);

/// <summary>Pitch-invariant court projection around the basket.
/// Tracks the vanishing line relative to the rim (eliminating camera-tilt drift and noisy player-height swings)
/// and supports live per-court distance scaling from 2K's reported shot banner.</summary>
internal readonly struct ProjectedCourt
{
    // The far rim shrinks to half its frontcourt width as the camera pulls back.
    // A constant horizon offset places midcourt players behind that basket.
    private const double RimSpan = 1.7; // visible outside edges of the red rim, in feet
    internal const double MinScale = 0.75;
    internal const double MaxScale = 1.35;
    private const double Focal = 1.05, Rim = 10.0, DefaultCameraHeight = 20.0;
    private readonly double _aspect, _camera, _horizon, _sin, _cos, _across, _out, _scale;

    private ProjectedCourt(double aspect, NbaHoop hoop, double distanceScale)
    {
        _aspect = aspect;
        _camera = DefaultCameraHeight;
        _scale = Math.Clamp(double.IsFinite(distanceScale) ? distanceScale : 1.0, MinScale, MaxScale);
        // Rim width estimates optical depth. Recover pitch before converting depth to a horizon offset.
        double span = hoop.Width * aspect * (_camera - Rim) / RimSpan;
        double slope = (.5 - hoop.Y + span) / Focal;
        double offset = Math.Clamp(span * Math.Sqrt(1 + slope * slope), .1, .29);
        _horizon = hoop.Y - offset;
        double t = 0.5 - _horizon;
        double hyp = Math.Sqrt(Focal * Focal + t * t);
        _sin = t / hyp;
        _cos = Focal / hyp;
        double depthRim = Focal * (_camera - Rim) / (_cos * offset);
        _across = (hoop.X - 0.5) * aspect * depthRim / Focal;
        _out = (depthRim - (_camera - Rim) * _sin) / _cos;
    }

    internal double CameraHeight => _camera;
    internal double DistanceScale => _scale;
    internal double Horizon => _horizon;

    internal static ProjectedCourt? From(NbaHoop hoop, double aspect, double distanceScale = 1.0) =>
        aspect is < 1.0 or > 3.0 || hoop.Y is < 0.05 or > 0.55 || !double.IsFinite(hoop.X) || !double.IsFinite(hoop.Y) || !double.IsFinite(hoop.Width) || hoop.Width <= 0
            ? null
            : new ProjectedCourt(aspect, hoop, distanceScale);

    internal VisionPoint OnScreen(CourtPoint point)
    {
        double depth = (_out - point.Out / _scale) * _cos + _camera * _sin;
        return new(.5 + (point.Across / _scale + _across) * Focal / (_aspect * depth),
            _horizon + Focal * _camera / (_cos * depth));
    }

    internal CourtPoint OnFloor(double x, double foot)
    {
        double depth = Focal * _camera / (_cos * Math.Max(0.03, foot - _horizon));
        double across = ((x - 0.5) * _aspect * depth / Focal - _across) * _scale;
        double outFt = (_out - (depth - _camera * _sin) / _cos) * _scale;
        return new(across, outFt);
    }

    /// <summary>Finds the red ring with the white net below it, or the red square of a street backboard.
    /// The last hoop breaks ties, because the camera moves smoothly between scans.</summary>
    internal static NbaHoop? FindHoop(ReadOnlySpan<byte> bgra, int width, int height, int stride, NbaHoop? last = null)
    {
        const int Cell = 2;
        int left = (int)(width * .28), top = (int)(height * .05), columns = (int)(width * .44) / Cell, rows = (int)(height * .36) / Cell;
        if (columns <= 0 || rows <= 0 || FrameTooSmall(bgra, stride, top + rows * Cell)) return null;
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
            double net = White(bgra, stride, width, height, left + x0 * Cell + w * .2, w * .6, top + (y1 + 1) * Cell, w * .7);
            if (net < .3) continue;
            bool square = h > w * .55 && count * Cell * Cell < w * h * .5 &&
                White(bgra, stride, width, height, left + x0 * Cell + w * .2, w * .6, top + y0 * Cell + h * .3, h * .4) > .8;
            double x = (left + x0 * Cell + w / 2) / width, y = (top + (square ? y1 * Cell + h * .25 : y0 * Cell + Math.Min(h, w * .3) / 2)) / height;
            if (!square && h > w * .55) y = (top + y1 * Cell - w * .15) / height;
            // Top-center shot feedback draws red text over a bright court, which
            // can win the net test while the basket is off screen.
            if (y < .07 && x is > .35 and < .65) continue;
            // Reject small red patches near midcourt when the far basket is visible.
            if (w < y * height * .075) continue;
            double rank = net - 2.4 * Math.Abs(x - .5) - y + (square ? .3 : 0) + Math.Min(.3, w / height * 6);
            if (last is { } old) rank += Math.Abs(x - old.X) < .04 && Math.Abs(y - old.Y) < .04 ? .6 : 0;
            if (rank > score) (score, best) = (rank, new(x, y, (square ? w * .75 : w) / width));
        }
        return best;
    }

    private static bool FrameTooSmall(ReadOnlySpan<byte> bgra, int stride, int neededRows) =>
        stride <= 0 || bgra.Length < (long)stride * neededRows;

    private static double White(ReadOnlySpan<byte> bgra, int stride, int frameWidth, int height, double left, double width, double top, double tall)
    {
        int white = 0, all = 0;
        for (int y = Math.Max(0, (int)top); y < top + tall && y < height; y += 2)
            for (int x = Math.Max(0, (int)left); x < left + width && x < frameWidth; x += 2)
            {
                int i = y * stride + x * 4;
                if (i + 3 >= bgra.Length) continue;
                int low = Math.Min(bgra[i], Math.Min(bgra[i + 1], bgra[i + 2]));
                int high = Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2]));
                all++;
                if (low > 110 && high - low < 60) white++;
            }
        return all == 0 ? 0 : white / (double)all;
    }
}

// The far baseline and both sidelines form a trapezoid in the game camera.
// Start from the rim projection, then align each edge with sustained image
// contrast. Isolated shoes, jerseys and court art cannot move a whole line.
internal readonly record struct CourtBoundary(ProjectedCourt Court, double Top, double Left, double Right)
{
    internal static CourtBoundary Measure(ProjectedCourt court, ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        double top = court.OnScreen(new(0, -5.25)).Y;
        if (w < 320 || h < 180 || stride < w * 4 || pixels.Length < (long)stride * h || top is < .12 or > .75)
            return new(court, top, -25, 25);
        double Align(ReadOnlySpan<byte> bgra, int side)
        {
            double best = 0, score = 22;
            int step = Math.Max(1, h / 360);
            for (int shift = -6; shift <= 6; shift++)
            {
                double sum = 0;
                int count = 0, strong = 0;
                for (int i = 0; i < 42; i++)
                {
                    // Sample uniformly over the visible edge, excluding corners.
                    double y = top + (.88 - top) * (i + 2) / 46;
                    double depth = court.OnFloor(.5, y).Out;
                    VisionPoint point = side == 0
                        ? court.OnScreen(new(i - 20.5, -5.25 + shift * .4))
                        : court.OnScreen(new(side * 25 + shift * .4, depth));
                    int x0 = (int)Math.Round(point.X * w), y0 = (int)Math.Round(point.Y * h);
                    if (x0 < step || x0 >= w - step || y0 < step || y0 >= h - step) continue;
                    int at = y0 * stride + x0 * 4, delta = step * (side == 0 ? stride : 4);
                    int contrast = 0;
                    for (int c = 0; c < 3; c++) contrast += Math.Abs(bgra[at - delta + c] - bgra[at + delta + c]);
                    sum += Math.Min(65, contrast / 3);
                    if (contrast > 60) strong++;
                    count++;
                }
                if (count < 14 || strong < count * .48) continue;
                double quality = sum / count - Math.Abs(shift);
                if (quality > score) { score = quality; best = shift * .4; }
            }
            return best;
        }
        top = court.OnScreen(new(0, -5.25 + Align(pixels, 0))).Y;
        return new(court, top, -25 + Align(pixels, -1), 25 + Align(pixels, 1));
    }

    // The bottom overlay hides the feet of spectators directly behind
    // the near baseline. Their clipped boxes otherwise project inside the key.
    internal static bool Scoreboard(ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        if (w < 300 || h < 170 || stride < w * 4 || pixels.Length < (long)stride * h) return false;
        int blue = 0, panel = 0;
        for (int line = 0; line < 6; line++)
        {
            int y = (int)((.932 + line * .007) * h) * stride;
            int at = y + (int)(.215 * w) * 4;
            if (pixels[at] > pixels[at + 2] + 55 && pixels[at] > 95) blue++;
            int dark = y + (int)(.32 * w) * 4;
            if (pixels[dark] is > 40 and < 100 && pixels[dark] > pixels[dark + 2] + 15) panel++;
        }
        return blue >= 3 && panel >= 3;
    }

    internal bool Contains(VisionPersonPose person)
    {
        var b = person.Bounds;
        double x = b.Left + b.Width * .5, y = b.Top + b.Height;
        if (person.Keypoints.Length >= 17)
        {
            var l = person.Keypoints[15];
            var r = person.Keypoints[16];
            if (l.Confidence >= .45 && r.Confidence >= .45 && Math.Abs((l.X + r.X) * .5 - x) < b.Width * .45)
                x = (l.X + r.X) * .5;
        }
        if (y < Top || y >= .89 || (y > .78 && (x < .08 || x > .92))) return false;
        var at = Court.OnFloor(x, y);
        return at.Across >= Left && at.Across <= Right && at.Out <= 88.75;
    }

    internal VisionSceneInput Filter(VisionSceneInput input, VisionPoint? marker = null)
    {
        var bounds = this;
        var people = input.Sample.People.Where(p => bounds.Contains(p) || IsSubject(p, marker)).ToArray();
        return WithPeople(input, people);
    }

    // A missing basket cannot turn all detections into court players.
    internal static VisionSceneInput SubjectOnly(VisionSceneInput input, VisionPoint? marker) =>
        WithPeople(input, marker.HasValue ? input.Sample.People.Where(p => IsSubject(p, marker)).ToArray() : []);

    private static bool IsSubject(VisionPersonPose p, VisionPoint? marker) =>
        marker is { } bar && Math.Abs(p.Bounds.Left + p.Bounds.Width * .5 - bar.X) < .025 &&
        Math.Abs(p.Bounds.Top + p.Bounds.Height - bar.Y + .025) < .035;

    private static VisionSceneInput WithPeople(VisionSceneInput input, VisionPersonPose[] people)
    {
        return new VisionSceneInput(input.Sample with { People = people }, input.Region, input.SourceWidth, input.SourceHeight)
            { Subject = input.Subject, Pixels = input.Pixels, Width = input.Width, Height = input.Height, Stride = input.Stride };
    }
}
