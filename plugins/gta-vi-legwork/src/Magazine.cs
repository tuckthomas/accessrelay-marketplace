namespace AccessRelay.GtaViLegwork;

// Sample the two ammunition fields at the two vertical offsets used by the
// game. The reserve count anchors the right edge even when its length changes.
internal readonly ref struct Magazine(ReadOnlySpan<byte> source, int width, int height, int stride)
{
    private readonly ReadOnlySpan<byte> pixels = source;

    internal int? Read()
    {
        if (width < 640 || height < 360 || stride < width * 4L || (long)stride * height > pixels.Length)
            return null;
        return ReadRow(141) ?? ReadRow(91);
    }

    private int? ReadRow(int top)
    {
        const int right = 2489;
        if (Digit(right, top) < 0) return null;
        int x = right;
        for (int extra = 0; extra < 3 && Digit(x - 23, top) >= 0; extra++) x -= 23;
        // A full blank column separates reserve and magazine.
        if (Digit(x - 23, top) != Blank) return null;
        x -= 45;
        int units = Digit(x, top);
        if (units < 0) return null;
        int tens = Digit(x - 23, top);
        if (tens == Blank) return units;
        if (tens < 0) return null;
        int hundreds = Digit(x - 46, top);
        if (hundreds == Blank) return tens > 0 ? tens * 10 + units : null;
        return hundreds > 0 ? hundreds * 100 + tens * 10 + units : null;
    }

    private bool Ink(int x, int y)
    {
        int i = (int)((y + .5) * height / 1440) * stride + (int)((x + .5) * width / 2560) * 4;
        int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
        int min = Math.Min(b, Math.Min(g, r));
        return min > 140 && Math.Max(b, Math.Max(g, r)) - min < 38;
    }

    private int Row(int x, int y) =>
        (Ink(x + 3, y) ? 4 : 0) | (Ink(x + 10, y) ? 2 : 0) | (Ink(x + 17, y) ? 1 : 0);

    private const int Blank = -2;
    private int Digit(int x, int top)
    {
        var rows = (Row(x, top + 3), Row(x, top + 9), Row(x, top + 14),
                    Row(x, top + 19), Row(x, top + 25));
        return rows switch
        {
            (0, 0, 0, 0, 0) => Blank,
            (7, 5, 5, 5, 7) => 0,
            (2 or 6, 2, 2, 2, 7) => 1,
            (7, 1, 7, 4, 7) => 2,
            (7, 1, 7, 1, 7) => 3,
            (5, 5, 7, 1, 1) => 4,
            (7, 4, 7, 1, 7) => 5,
            (7, 4, 7, 5, 7) => 6,
            (7, 1 or 3, 2 or 3, 2 or 6, 4 or 6) => 7,
            (7, 5, 7, 5, 7) => 8,
            (7, 5, 7, 1, 7) => 9,
            _ => -1
        };
    }
}
