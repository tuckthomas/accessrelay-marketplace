namespace AccessRelay.GtaVi;

// Sample both possible ammunition rows. The reserve count anchors the right edge.
internal readonly ref partial struct AimHud
{
    internal int? ReadMagazine() => Valid ? ReadRow(141) ?? ReadRow(91) : null;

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

    private bool Ink(int x, int y) => Ink(x, y, 2, 140, 38);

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
