namespace AccessRelayStudio.Packs.Nba2K27;

// An unlocked GOAT Skill adds a tab with its icon to the left end of the player bar at the
// top right. The tab and the icon change color with the skill. The right-stick symbol below
// the icon is always white on black, so only that symbol is read.
internal sealed class NbaGoatSkill
{
    private const double Settle = .4, Repeat = 3, Gone = 2;
    private const int Tries = 3;
    private double _first = double.NaN, _seen = double.NegativeInfinity, _pressedAt = double.NegativeInfinity;
    private int _presses;

    // Points inside the white arrow and letter, and in the black gaps, of a 2560 x 1440 picture.
    private static ReadOnlySpan<short> White => [1621, 91, 1624, 91, 1627, 91, 1621, 94, 1624, 94, 1627, 94,
        1618, 95, 1630, 95, 1621, 97, 1624, 97, 1627, 97, 1621, 110, 1627, 110];
    private static ReadOnlySpan<short> Black => [1618, 100, 1630, 100, 1616, 104, 1631, 104, 1624, 107,
        1615, 108, 1631, 108, 1617, 112, 1624, 112, 1631, 112, 1624, 116];

    internal static bool Unlocked(ReadOnlySpan<byte> pixels, int width, int height, int stride) =>
        Misses(pixels, width, height, stride, White, true) <= 1 && Misses(pixels, width, height, stride, Black, false) <= 1;

    private static int Misses(ReadOnlySpan<byte> pixels, int width, int height, int stride, ReadOnlySpan<short> points, bool white)
    {
        int misses = 0;
        for (int i = 0; i < points.Length; i += 2)
        {
            var p = pixels.Slice((2 * points[i + 1] + 1) * height / 2880 * stride + (2 * points[i] + 1) * width / 5120 * 4, 3);
            if (white ? Math.Min(p[0], Math.Min(p[1], p[2])) <= 115 : Math.Max(p[0], Math.Max(p[1], p[2])) >= 85) misses++;
        }
        return misses;
    }

    // True when the right stick should be pressed on this picture. "free" means that no shot, move,
    // stick or other button needs the controller. A skill that stays unlocked gets at most three tries.
    internal bool Press(double now, bool unlocked, bool free)
    {
        if (now < _seen || now - _seen > Gone) (_first, _presses, _pressedAt) = (double.NaN, 0, double.NegativeInfinity);
        if (!unlocked)
        {
            if (_presses == 0) _first = double.NaN;
            return false;
        }
        _seen = now;
        if (double.IsNaN(_first)) _first = now;
        if (!free || now - _first < Settle || _presses >= Tries || now - _pressedAt < Repeat) return false;
        _presses++;
        _pressedAt = now;
        return true;
    }
}
