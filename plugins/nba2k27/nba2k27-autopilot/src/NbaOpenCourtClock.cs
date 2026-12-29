using System.Numerics;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>The MyCAREER Open Run scoreboard: both scores around one shared shot clock.</summary>
internal readonly record struct OpenCourtBoard(int Opponent, int Ours, int Clock, bool Stopped, bool OutOfBounds)
{
    // 6 x 9 shapes for 0, 2..9. A 1 is the only narrow digit.
    internal static ReadOnlySpan<ulong> Digits =>
    [
        0x1efbfcf3cff79e, 0, 0x3ffce738cbff9e, 0x1eff3f1ce33fde, 0x1863ffdb79c718,
        0x1eff3c3e7befbe, 0x1efb7dff6d7f9e, 0xe38c31c638fff, 0x1eff3cdedb3f9e, 0x1e7fadbfefb7de
    ];

    internal static OpenCourtBoard? Read(ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        if (w < 640 || h < 360 || stride < w * 4 || pixels.Length < (long)stride * h) return null;
        int red = 0, blue = 0, dark = 0;
        for (int i = 0; i < 10; i++)
        {
            var (r, g, b) = At(pixels, w, h, stride, 2052 + i * 9, 1326);
            if (r > 90 && r > g + 60 && r > b + 50) red++;
            (r, g, b) = At(pixels, w, h, stride, 2294 + i * 9, 1326);
            if (b > 90 && b > r + 50 && b > g + 25) blue++;
            (r, g, b) = At(pixels, w, h, stride, 2176 + i * 9, 1345);
            if (Math.Max(r, Math.Max(g, b)) < 80) dark++;
        }
        if (red < 8 || blue < 8 || dark < 8) return null;
        // The strip on top is colorful during play, yellow for a violation and
        // black while it names the team that inbounds.
        int yellow = 0, black = 0;
        for (int i = 0; i < 40; i++)
        {
            var (r, g, b) = At(pixels, w, h, stride, 2030 + i * 9, 1230);
            if (r > 130 && g > 120 && b < 100) yellow++;
            if (Math.Max(r, Math.Max(g, b)) < 80) black++;
        }
        int clock = Number(pixels, w, h, stride, 2190, 2250, 1358, 1391);
        return new(Number(pixels, w, h, stride, 2045, 2150, 1329, 1386), Number(pixels, w, h, stride, 2285, 2385, 1329, 1386),
            clock is >= 0 and <= 24 ? clock : -1, yellow >= 28 || black >= 32, black >= 32);
    }

    private static (int R, int G, int B) At(ReadOnlySpan<byte> pixels, int w, int h, int stride, int x, int y)
    {
        int i = y * h / 1440 * stride + x * w / 2560 * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i]);
    }

    // The digits are spaced by their own width, so find them by the gaps.
    private static int Number(ReadOnlySpan<byte> pixels, int w, int h, int stride, int left, int right, int top, int bottom)
    {
        (left, right, top, bottom) = (left * w / 2560, right * w / 2560, top * h / 1440, bottom * h / 1440);
        int value = 0, count = 0, start = -1, high = 0, low = 0;
        for (int x = left; x <= right; x++)
        {
            int first = -1, last = -1;
            if (x < right)
                for (int y = top; y < bottom; y++)
                    if (White(pixels, y * stride + x * 4)) { if (first < 0) first = y; last = y; }
            if (first >= 0)
            {
                (high, low) = start < 0 ? (first, last) : (Math.Min(high, first), Math.Max(low, last));
                if (start < 0) start = x;
            }
            else if (start >= 0)
            {
                int digit = Digit(pixels, stride, start, x - start, high, low - high + 1, bottom - top);
                if (digit < 0 || ++count > 2) return -1;
                value = value * 10 + digit;
                start = -1;
            }
        }
        return count == 2 ? value : -1;
    }

    private static bool White(ReadOnlySpan<byte> pixels, int i) =>
        Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) > 140;

    private static int Digit(ReadOnlySpan<byte> pixels, int stride, int left, int width, int top, int height, int room)
    {
        if (height < room * .6 || width < height * .3) return -1;
        ulong mask = 0;
        for (int j = 0; j < 9; j++)
        for (int i = 0; i < 6; i++)
            if (White(pixels, (top + (2 * j + 1) * height / 18) * stride + (left + (2 * i + 1) * width / 12) * 4))
                mask |= 1UL << (j * 6 + i);
        if (width < height * .66) return BitOperations.PopCount(mask ^ 0x38e38e38e3fffcUL) <= 14 ? 1 : -1;
        int best = 64, second = 64, digit = -1;
        for (int i = 0; i < 10; i++)
        {
            if (i == 1) continue;
            int difference = BitOperations.PopCount(mask ^ Digits[i]);
            if (difference < best) (second, best, digit) = (best, difference, i);
            else second = Math.Min(second, difference);
        }
        return best <= 12 && second > best ? digit : -1;
    }
}

/// <summary>Adds the team to the Open Run clock. The board does not show who has the
/// ball, but the camera always faces the basket under attack, and the walls behind
/// the two baskets differ. Every basket scored shows whose end it was.</summary>
internal sealed class NbaOpenCourtClock
{
    internal enum End { Unknown, Curtain, Graffiti }

    private double _seen = double.NegativeInfinity, _since, _scoreSince;
    private End _live, _candidate;
    // Every recorded game starts with our team attacking the black curtain.
    private bool _curtainIsOurs = true, _proven;
    private int _conflicts;
    private (int Opponent, int Ours)? _score, _pending;

    internal bool Stopped { get; private set; }
    internal bool OutOfBounds { get; private set; }

    internal NbaFrameClock? Observe(double seconds, ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        Stopped = OutOfBounds = false;
        if (OpenCourtBoard.Read(pixels, w, h, stride) is not { } board) return null;
        if (seconds - _seen is < 0 or > 20)
        {
            _live = _candidate = End.Unknown;
            (_curtainIsOurs, _proven, _conflicts, _score, _pending) = (true, false, 0, null, null);
        }
        _seen = seconds;
        (Stopped, OutOfBounds) = (board.Stopped, board.OutOfBounds);
        Learn(seconds, board);
        // The camera turns around while the clock waits on 24. Keep the last team
        // until it runs again, which is how the Street Kings board behaves too.
        if (board is { Clock: > 0 and < 24, Stopped: false })
        {
            var end = Facing(pixels, w, h, stride);
            if (end != _candidate) (_candidate, _since) = (end, seconds);
            else if (end != End.Unknown && seconds - _since >= .12) _live = end;
        }
        else _candidate = End.Unknown;
        return _live == End.Unknown || board.Clock < 0 ? null
            : new((_live == End.Curtain) == _curtainIsOurs, board.Clock);
    }

    private void Learn(double seconds, OpenCourtBoard board)
    {
        // The digits slide during a change. Wait until both scores hold still.
        if (board.Opponent < 0 || board.Ours < 0) { _pending = null; return; }
        var now = (board.Opponent, board.Ours);
        if (_pending != now) { (_pending, _scoreSince) = (now, seconds); return; }
        if (seconds - _scoreSince < .3 || _score == now) return;
        var before = _score;
        _score = now;
        if (before is not { } old || _live == End.Unknown) return;
        int ours = now.Ours - old.Ours, theirs = now.Opponent - old.Opponent;
        if ((ours, theirs) is not ((>= 1 and <= 4, 0) or (0, >= 1 and <= 4))) return;
        bool curtain = (_live == End.Curtain) == (ours > 0);
        // One odd camera angle must not swap the teams once a basket confirmed them.
        _conflicts = curtain == _curtainIsOurs ? 0 : _conflicts + 1;
        if (_conflicts > (_proven ? 1 : 0)) (_curtainIsOurs, _conflicts) = (curtain, 0);
        _proven = true;
    }

    // Look above the crowd: red graffiti behind one basket, a black curtain behind the other.
    internal static End Facing(ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        int red = 0, redHigh = 0, black = 0;
        for (int j = 0; j < 12; j++)
        for (int i = 0; i < 64; i++)
        {
            int k = (2 * j + 1) * h / 180 * stride + (int)((.3 + .4 * (i + .5) / 64) * w) * 4;
            int b = pixels[k], g = pixels[k + 1], r = pixels[k + 2];
            if (r > 70 && r > g + 45 && r > b + 30) { red++; if (j < 6) redHigh++; }
            if (j < 6 && Math.Max(r, Math.Max(g, b)) < 60) black++;
        }
        return red >= 77 && black < 250 ? End.Graffiti
            : redHigh <= 27 && black >= 250 ? End.Curtain : End.Unknown;
    }
}
