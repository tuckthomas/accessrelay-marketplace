using System.Numerics;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Street Kings' two clock slots. Sample the digits on the pose frame,
/// without waiting for the background text reader to finish the floor crop.</summary>
internal readonly record struct NbaFrameClock(bool Ours, int Seconds)
{
    // 7 x 9 occupancy masks for 0..9 at the two scoreboard alignments.
    private static ReadOnlySpan<ulong> Left =>
    [
        0x1efddf3e3c7dffbe, 0x183060c183478f1c, 0x7ffffce38e1dffbe, 0x1effdf83ce9cffbe, 0x3871fffff6cf1e38,
        0x3effdf87f7e1df3e, 0x3efddfbff7e1ffbe, 0x1c3870e1c70e3fff, 0x3effdf1ffffdffbe, 0x1e7fdfe7fe7dffbe
    ];
    private static ReadOnlySpan<ulong> Right =>
    [
        0x3cfddf3e7cf9ff3e, 0x183060c183078f1c, 0x7ffffce38c99ff3e, 0x3effdf87ce1cffbe, 0x3061fffff6cf1c38,
        0x3effdf07e7c1bf7e, 0x3cfd9f3ff7e9ff7c, 0x1c3870e1c71c3fff, 0x3eff9f3fefd9ff3e, 0x3effdb67eef9ffbe
    ];

    internal static NbaFrameClock? Read(ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        if (w < 640 || h < 360 || stride < w * 4 || pixels.Length < (long)stride * h) return null;
        int home = ReadSlot(pixels, w, h, stride, true), away = ReadSlot(pixels, w, h, stride, false);
        if ((home < 0) == (away < 0)) return null;
        return home >= 0 ? new(true, home) : new(false, away);
    }

    // The old clock can stay visible for over a second after the whistle.
    // Sample two rows through the white VIOLATION glyphs above the score.
    // Yellow offender text can otherwise look like a second stamina bar.
    internal static bool Violation(ReadOnlySpan<byte> pixels, int w, int h, int stride)
    {
        if (w < 640 || h < 360 || stride < w * 4 || pixels.Length < (long)stride * h) return false;
        for (int row = 0; row < 2; row++)
        {
            int y = (1265 + row * 8) * h / 1440;
            ulong bits = 0;
            for (int k = 0; k < 64; k++)
            {
                int i = y * stride + (1024 + k * 3) * w / 2560 * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int low = Math.Min(r, Math.Min(g, b));
                if (low > 153 && Math.Max(r, Math.Max(g, b)) - low < 32) bits |= 1UL << k;
            }
            ulong word = row == 0 ? 0x16d0684360d86c98UL : 0x18dcc84630cccc70UL;
            if (BitOperations.PopCount(bits ^ word) > 14) return false;
        }
        return true;
    }

    private static int ReadSlot(ReadOnlySpan<byte> pixels, int w, int h, int stride, bool ours)
    {
        int left = ours ? 886 : 1631;
        int panel = 0;
        for (int i = 0; i < 10; i++)
        {
            int x = (left - 3 + i * 4) * w / 2560;
            int at = (1310 * h / 1440) * stride + x * 4;
            int b = pixels[at], g = pixels[at + 1], r = pixels[at + 2];
            if (ours ? r > 110 && r > g + 44 && r > b + 44
                : g is >= 54 and <= 96 && Math.Abs(r - b) < 20) panel++;
        }
        if (panel < 7) return -1;
        // Under five seconds the slots spread apart around a decimal.
        // Check the gap above the dot as well to reject a normal two-digit score.
        int center = (left + 17) * w / 2560 * 4 + 1;
        if (pixels[(1332 * h / 1440) * stride + center] > 140 &&
            pixels[(1320 * h / 1440) * stride + center] < 110)
        {
            int whole = Digit(pixels, w, h, stride, left - 4, false, ours);
            int fraction = Digit(pixels, w, h, stride, left + 22, false, ours);
            if (whole is >= 0 and < 5 && fraction >= 0) return whole + (fraction > 0 ? 1 : 0);
        }
        int tens = Digit(pixels, w, h, stride, left, true, ours);
        int ones = Digit(pixels, w, h, stride, left + 18, false, ours);
        if (tens < 0 || ones < 0) return -1;
        int value = tens * 10 + ones;
        return value <= 24 ? value : -1;
    }

    private static int Digit(ReadOnlySpan<byte> pixels, int w, int h, int stride, int x, bool tens, bool ours)
    {
        ulong mask = 0;
        for (int j = 0; j < 9; j++)
        {
            int row = (1316 + (2 * j + 1) * 20 / 18) * h / 1440 * stride;
            for (int i = 0; i < 7; i++)
            {
                int at = row + (x + (2 * i + 1) * 17 / 14) * w / 2560 * 4;
                if (pixels[at + 1] >= 129 && pixels[at] >= 117) mask |= 1UL << (7 * j + i);
            }
        }
        int best = 64, second = 64, digit = -1;
        for (int i = 0; i < (tens ? 3 : 10); i++)
        {
            ulong prototype = ours ? Left[i] : Right[i];
            if (ours && tens) prototype = i switch
            {
                0 => 0x1e7fdf9f3e7ddfbe, 1 => 0x1c3870e1c3878f9c, _ => 0x7ffffcf38e1dffbe
            };
            int diff = BitOperations.PopCount(mask ^ prototype);
            if (diff < best) (second, best, digit) = (best, diff, i);
            else second = Math.Min(second, diff);
        }
        return best <= 10 && second > best ? digit : -1;
    }
}
