using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal static class PlayerAppearance
{
    internal const double SameJersey = 22, SameTeam = 30;
    internal static (double Y, double B, double R)? Jersey(VisionPersonPose person, in VisionSceneInput input)
    {
        var k = person.Keypoints;
        if (input.Pixels.IsEmpty || !Valid(k[5]) || !Valid(k[6]) || !Valid(k[11]) || !Valid(k[12])) return null;
        double height = ((k[11].Y + k[12].Y) - (k[5].Y + k[6].Y)) / 2 * input.Height / input.Region.Height;
        double width = Math.Max(Math.Abs(k[5].X - k[6].X), Math.Abs(k[11].X - k[12].X)) * input.Width / input.Region.Width;
        return height < 6 || width < 3 ? null : Patch(k[5], k[6], k[11], k[12], input);
    }

    // The color of the middle of a body part with these four corners.
    internal static (double Y, double B, double R) Patch(VisionKeypoint topA, VisionKeypoint topB, VisionKeypoint endA, VisionKeypoint endB, in VisionSceneInput input)
    {
        Span<int> red = stackalloc int[25], green = stackalloc int[25], blue = stackalloc int[25];
        int count = 0;
        for (int row = 0; row < 5; row++) for (int column = 0; column < 5; column++)
        {
            double v = .15 + row * .15, u = .25 + column * .125;
            double x = Lerp(Lerp(topA.X, topB.X, u), Lerp(endA.X, endB.X, u), v);
            double y = Lerp(Lerp(topA.Y, topB.Y, u), Lerp(endA.Y, endB.Y, u), v);
            int i = Math.Clamp((int)((y - input.Region.Top) / input.Region.Height * input.Height), 0, input.Height - 1) * input.Stride +
                Math.Clamp((int)((x - input.Region.Left) / input.Region.Width * input.Width), 0, input.Width - 1) * 4;
            blue[count] = input.Pixels[i]; green[count] = input.Pixels[i + 1]; red[count++] = input.Pixels[i + 2];
        }
        // The median ignores a number, an arm or the ball covering part of the shirt.
        red.Sort(); green.Sort(); blue.Sort();
        double r = red[12], g = green[12], b = blue[12], luma = .299 * r + .587 * g + .114 * b;
        return (.7 * luma, .564 * (b - luma), .713 * (r - luma));
    }

    // Name teams only when two uniforms are plainly visible: two others dressed like the
    // player and three alike opponents, allowing one exception such as a referee. Street
    // clothes stay unknown, because calling a defender a teammate is the worse mistake.
    internal static (double Y, double B, double R)? RivalUniform((double Y, double B, double R) mine, (double Y, double B, double R)[] others)
    {
        var different = others.Where(c => Difference(c, mine) >= SameJersey).ToArray();
        if (others.Length - different.Length < 2 || different.Length < 3) return null;
        (double Y, double B, double R) center = (Median(different, c => c.Y), Median(different, c => c.B), Median(different, c => c.R));
        int uniform = different.Count(c => Difference(c, center) < SameTeam);
        return Difference(center, mine) > 1.5 * SameTeam && uniform >= 3 && uniform >= different.Length - 1 ? center : null;
    }

    internal static bool Valid(VisionKeypoint p) => p.Confidence is >= .38 and <= 1 && p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;
    internal static double Median<T>(T[] items, Func<T, double> read) => items.Select(read).Order().ElementAt(items.Length / 2);
    internal static double Difference((double Y, double B, double R) a, (double Y, double B, double R) b) =>
        Math.Sqrt(Square(a.Y - b.Y) + Square(a.B - b.B) + Square(a.R - b.R));
    internal static double Lerp(double a, double b, double t) => a + (b - a) * t;
    internal static double Square(double value) => value * value;
}
