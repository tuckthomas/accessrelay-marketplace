using System.Numerics;

namespace AccessRelayStudio.Packs.Nba2K27;

internal enum KingScreen
{
    None, Loss, Experience, Earnings, CourtBoard, Grid, Champion, King,
    TopPlayer, MoveTop, MoveMiddle, MiddlePlayer, EmptyTop,
    FirstPicker, Buckets, TopFilled, MiddleFilled, EmptyBottom,
    SecondPicker, SecondPlayer, Walls, StartGame
}

// Read the current full-resolution picture. Menu animations are often shorter
// than one background OCR cycle. All rectangles use the same 800 x 450 layout.
internal readonly ref partial struct KingOfCourtScreens(ReadOnlySpan<byte> pixels, int width, int height, int stride)
{
    private readonly ReadOnlySpan<byte> _pixels = pixels;
    private enum Ink { White, Light, Dark, Text, Red, Gold, Mint, Cyan, Blue, Empty }

    private bool Is(int x, int y, Ink ink)
    {
        int i = y * stride + x * 4;
        int b = _pixels[i], g = _pixels[i + 1], r = _pixels[i + 2];
        return ink switch
        {
            Ink.White => r > 135 && g > 135 && b > 135,
            Ink.Light => r > 95 && g > 95 && b > 95,
            Ink.Dark => r < 65 && g < 65 && b < 65,
            Ink.Text => g < 100,
            Ink.Red => r > 95 && r > g + 45 && r > b + 32,
            Ink.Gold => r > 100 && r > b + 50 && g > 70,
            Ink.Mint => g >= 125 && g > b + 13 && g > r + 40,
            Ink.Cyan => g >= 105 && b > g + 8 && g > r + 42,
            Ink.Blue => b > 85 && b > g + 25 && b > r + 44,
            Ink.Empty => r < 110 && Math.Abs(r - b) < 20 && Math.Abs(g - b) < 20,
            _ => false
        };
    }

    private int Percent(Ink ink, int x, int y, int w, int h)
    {
        int hits = 0;
        for (int j = y; j < y + h; j++)
        for (int i = x; i < x + w; i++)
            if (Is((2 * i + 1) * width / 1600, (2 * j + 1) * height / 900, ink)) hits++;
        return 100 * hits / (w * h);
    }

    // Compare a 12 x 5 occupancy mask of the prompt, including blank cells.
    // Each bit needs five supporting subpixels to reject compression noise.
    private bool Word(Ink ink, int x, int y, int w, int h, ulong expected, int tolerance)
    {
        ulong bits = 0;
        for (int row = 0; row < 5; row++)
        for (int col = 0; col < 12; col++)
        {
            int n = 0;
            for (int j = 0; j < 4; j++)
            for (int i = 0; i < 4; i++)
                if (Is((96 * x + (8 * col + 2 * i + 1) * w) * width / (96 * 800),
                       (40 * y + (8 * row + 2 * j + 1) * h) * height / (40 * 450), ink)) n++;
            if (n >= 5) bits |= 1UL << (row * 12 + col);
        }
        return BitOperations.PopCount(bits ^ expected) <= tolerance;
    }

    internal bool Scoreboard => Percent(Ink.Blue, 166, 406, 67, 33) >= 40 &&
        Percent(Ink.Red, 565, 407, 65, 32) >= 8;

    // Street Kings centers each team score. One digit spans about eight columns and
    // two span about sixteen. Missing, clipped and moving glyphs are unknown.
    internal int ScoreDigits(int center)
    {
        int first = -1, last = -1;
        for (int x = center - 11; x <= center + 11; x++)
        {
            if (Percent(Ink.White, x, 415, 1, 20) < 20) continue;
            if (first < 0) first = x;
            last = x;
        }
        if (first < 0 || Math.Abs(first + last - 2 * center) > 3) return 0;
        return (last - first + 1) switch { >= 5 and <= 10 => 1, >= 13 and <= 20 => 2, _ => 0 };
    }

    internal KingScreen Read(KingScreen previous)
    {
        // The Street Kings crown, Recap title and Continue button are common
        // to all three pages. Only a red LOSS on the stats page arms a run.
        if (Percent(Ink.Gold, 732, 0, 40, 18) > 20 && Percent(Ink.White, 57, 9, 63, 14) > 28 &&
            Percent(Ink.Dark, 364, 160, 72, 20) > 62 && Percent(Ink.White, 385, 165, 47, 10) > 8)
        {
            if (Percent(Ink.White, 52, 45, 77, 13) > 15 && Percent(Ink.White, 316, 45, 77, 13) > 15 &&
                Word(Ink.Red, 379, 119, 51, 23, 0x3e069b27bffad92, 10)) return KingScreen.Loss;
            if (Percent(Ink.Gold, 385, 91, 21, 21) > 12 && Percent(Ink.Gold, 682, 91, 21, 21) > 12)
                return KingScreen.Earnings;
            if (Percent(Ink.White, 134, 36, 86, 12) > 8 && Percent(Ink.Mint, 85, 39, 35, 30) > 10)
                return KingScreen.Experience;
        }
        if (previous == KingScreen.None) return KingScreen.None;

        // Open Court Menu. The player and the daily challenges overlay vary.
        if (Percent(Ink.Dark, 364, 428, 72, 14) > 38 && Percent(Ink.Light, 376, 431, 59, 9) > 6 &&
            Word(Ink.Light, 376, 431, 59, 9, 0xa42b42302000, 10)) return KingScreen.CourtBoard;

        // Single Player tab. The King tile is the wide upper-left selection
        // with the win-streak panel, above the regular opponent grid.
        if (Percent(Ink.White, 578, 48, 117, 15) > 11 && Percent(Ink.White, 308, 11, 65, 15) > 5 &&
            Word(Ink.White, 46, 13, 77, 14, 0x400ffffbf1a3000, 11))
        {
            if (Percent(Ink.Mint, 120, 110, 166, 16) > 42 && Percent(Ink.White, 581, 334, 137, 12) > 15)
                return KingScreen.King;
            if (Percent(Ink.Mint, 303, 128, 77, 15) > 50) return KingScreen.Champion;
            for (int column = 0; column < 5; column++)
                if (Percent(Ink.Mint, 150 + 81 * column, 225, 77, 15) > 50) return KingScreen.Grid;
        }

        if (Percent(Ink.White, 69, 10, 50, 14) > 51 && Percent(Ink.White, 535, 47, 121, 16) > 14)
        {
            // The second picker has the first teammate in slot one. Check
            // the name in the details pane before committing either selection.
            bool second = previous >= KingScreen.EmptyBottom;
            if (Selected(65))
                return second ? KingScreen.SecondPicker : KingScreen.FirstPicker;
            if (Selected(151))
            {
                if (second) return KingScreen.SecondPlayer;
                if (Word(Ink.White, 44, 52, 63, 14, 0xdffffffffb63003, 10)) return KingScreen.Buckets;
            }
            if (second && Selected(238) &&
                Word(Ink.White, 44, 52, 46, 14, 0x7b27fe7ff1af18d, 10)) return KingScreen.Walls;
        }
        return Lineup();
    }

    // The rotating XP bonus adds a second line to whichever card earned it.
    private bool Selected(int x) => Percent(Ink.Mint, x, 375, 70, 12) > 60 ||
        Percent(Ink.Mint, x, 385, 70, 19) > 48;

    private KingScreen Lineup()
    {
        // Three blue assignments opposite three red cards. The cyan footer
        // moves with the cursor. A longer CONFIRM RE-ARRANGE label marks a swap.
        foreach (int y in (ReadOnlySpan<int>)[97, 203, 311])
            if (Percent(Ink.Blue, 62, y, 70, 51) < 50 || Percent(Ink.Red, 394, y, 65, 50) < 36)
                return KingScreen.None;
        bool top = Percent(Ink.Cyan, 46, 165, 168, 14) > 55;
        bool middle = Percent(Ink.Cyan, 46, 268, 168, 14) > 55;
        bool bottom = Percent(Ink.Cyan, 46, 380, 168, 14) > 55;
        if ((top ? 1 : 0) + (middle ? 1 : 0) + (bottom ? 1 : 0) != 1) return KingScreen.None;
        bool emptyTop = Percent(Ink.Empty, 156, 97, 30, 38) > 80;
        bool emptyMiddle = Percent(Ink.Empty, 156, 205, 30, 38) > 80;
        bool emptyBottom = Percent(Ink.Empty, 156, 307, 30, 38) > 80;
        if (!emptyBottom)
        {
            if (!emptyTop && !emptyMiddle && bottom && Percent(Ink.Mint, 255, 375, 81, 18) > 55 &&
                Word(Ink.Text, 278, 380, 54, 10, 0x7cf6cf073000, 10)) return KingScreen.StartGame;
            return KingScreen.None;
        }
        if (emptyMiddle && top && !emptyTop)
            return Confirm(170) ? KingScreen.MoveTop : KingScreen.TopPlayer;
        if (!emptyMiddle && emptyTop)
        {
            if (top) return KingScreen.EmptyTop;
            if (middle) return Confirm(273) ? KingScreen.MoveMiddle : KingScreen.MiddlePlayer;
        }
        if (!emptyTop && !emptyMiddle)
            return top ? KingScreen.TopFilled : middle ? KingScreen.MiddleFilled : KingScreen.EmptyBottom;
        return KingScreen.None;
    }

    private bool Confirm(int y) => Percent(Ink.Text, 76, y, 18, 10) > 12 &&
        Percent(Ink.Text, 164, y, 24, 10) > 12;
}
