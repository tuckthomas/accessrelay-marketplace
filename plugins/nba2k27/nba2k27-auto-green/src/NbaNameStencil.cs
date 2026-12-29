using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>
/// The name under the player as an image: which pixels belong to its white letters and which to
/// their black outline. Everything else is ignored, so the floor behind the name does not matter.
/// Only these marks are kept, never the picture they came from.
/// </summary>
internal sealed class NbaNameStencil
{
    private const uint Magic = 0x314E524E; // "NRN1"
    internal const int MaximumWidth = 1024, MaximumHeight = 160;
    internal const byte Letter = 1, Outline = 2;

    internal int Width { get; }
    internal int Height { get; }
    /// <summary>Height of the full picture this was cut from. Sizes scale with it.</summary>
    internal int FrameHeight { get; }
    internal byte[] Marks { get; }

    private NbaNameStencil(int width, int height, int frameHeight, byte[] marks)
        => (Width, Height, FrameHeight, Marks) = (width, height, frameHeight, marks);

    /// <summary>Cuts the name out of a picture. <paramref name="box"/> is where text recognition read it, in pixels.
    /// Returns null unless the area holds white letters with a dark outline.</summary>
    internal static NbaNameStencil? Cut(ReadOnlySpan<byte> bgra, int width, int height, int stride,
        (double Left, double Top, double Right, double Bottom) box, int frameHeight)
    {
        double tall = box.Bottom - box.Top;
        int left = Math.Max(0, (int)(box.Left - tall * .25)), right = Math.Min(width, (int)Math.Ceiling(box.Right + tall * .35));
        int top = Math.Max(0, (int)(box.Top - tall * .3)), bottom = Math.Min(height, (int)Math.Ceiling(box.Bottom + tall * .3));
        int w = right - left, h = bottom - top;
        if (w < 12 || h < 8 || w > MaximumWidth || h > MaximumHeight || frameHeight < 360) return null;

        var low = new byte[w * h]; var high = new byte[w * h]; var bright = new bool[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int i = (top + y) * stride + (left + x) * 4, at = y * w + x;
            low[at] = Math.Min(bgra[i], Math.Min(bgra[i + 1], bgra[i + 2]));
            high[at] = Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2]));
            bright[at] = MeterPixels.IsNeutralBright(bgra[i], bgra[i + 1], bgra[i + 2]);
        }

        // The outline separates every letter from a bright floor. Whatever reaches the
        // edge of the area is floor, a badge or a court line.
        var parts = new List<(int[] Pixels, double Light)>();
        var queue = new int[w * h];
        for (int start = 0; start < bright.Length; start++)
        {
            if (!bright[start]) continue;
            int head = 0, tail = 1; bool edge = false; long light = 0;
            queue[0] = start; bright[start] = false;
            while (head < tail)
            {
                int p = queue[head++], x = p % w, y = p / w;
                light += low[p];
                edge |= x == 0 || y == 0 || x == w - 1 || y == h - 1;
                Add(x > 0, p - 1); Add(x < w - 1, p + 1); Add(y > 0, p - w); Add(y < h - 1, p + w);
            }
            if (!edge && tail >= 4) parts.Add((queue.AsSpan(0, tail).ToArray(), light / (double)tail));

            void Add(bool inside, int p) { if (inside && bright[p]) { bright[p] = false; queue[tail++] = p; } }
        }
        if (parts.Count == 0) return null;
        // Bits of a gray floor enclosed between two letters are dimmer than the letters.
        double letterLight = parts.OrderByDescending(p => p.Pixels.Length).Take(Math.Max(1, parts.Count / 2)).Max(p => p.Light);
        var marks = new byte[w * h];
        int letters = 0;
        foreach (var part in parts)
        {
            if (part.Light < letterLight - 22) continue;
            foreach (int p in part.Pixels) marks[p] = Letter;
            letters += part.Pixels.Length;
        }
        int reach = Math.Max(1, (int)Math.Round(tall / 12)), outline = 0, around = 0;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int at = y * w + x;
            if (marks[at] == Letter || !NearLetter(x, y)) continue;
            around++;
            if (high[at] < 110) { marks[at] = Outline; outline++; }
        }
        if (letters < 40 || outline < 40 || outline < around * .45 || letters > w * h * .6) return null;

        int l = w, t = h, r = -1, b = -1;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            if (marks[y * w + x] != 0) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y); }
        int cw = r - l + 1, ch = b - t + 1;
        // Letters that cover only part of the recognized text are a partly hidden name.
        if (cw < (box.Right - box.Left) * .75 || ch < tall * .4) return null;
        var kept = new byte[cw * ch];
        for (int y = 0; y < ch; y++) marks.AsSpan((t + y) * w + l, cw).CopyTo(kept.AsSpan(y * cw));
        return new(cw, ch, frameHeight, kept);

        bool NearLetter(int x, int y)
        {
            for (int dy = -reach; dy <= reach; dy++) for (int dx = -reach; dx <= reach; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx >= 0 && ny >= 0 && nx < w && ny < h && marks[ny * w + nx] == Letter) return true;
            }
            return false;
        }
    }

    /// <summary>The same name drawn larger or smaller, for a farther player or another resolution.</summary>
    internal NbaNameLevel? Level(double scale)
    {
        int w = (int)Math.Round(Width * scale), h = (int)Math.Round(Height * scale);
        if (w < 12 || h < 5 || w > MaximumWidth || h > MaximumHeight) return null;
        var marks = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            double top = y * (double)Height / h, bottom = (y + 1) * (double)Height / h;
            for (int x = 0; x < w; x++)
            {
                double left = x * (double)Width / w, right = (x + 1) * (double)Width / w;
                double letter = 0, outline = 0;
                for (int sy = (int)top; sy < bottom && sy < Height; sy++)
                {
                    double cover = Math.Min(bottom, sy + 1) - Math.Max(top, sy);
                    for (int sx = (int)left; sx < right && sx < Width; sx++)
                    {
                        byte mark = Marks[sy * Width + sx];
                        if (mark == 0) continue;
                        double area = cover * (Math.Min(right, sx + 1) - Math.Max(left, sx));
                        if (mark == Letter) letter += area; else outline += area;
                    }
                }
                double all = (bottom - top) * (right - left);
                marks[y * w + x] = letter >= all * .7 ? Letter : outline >= all * .5 && letter < all * .25 ? Outline : (byte)0;
            }
        }
        return NbaNameLevel.Create(marks, w, h, scale);
    }

    internal byte[] ToBytes()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(Magic); writer.Write((ushort)Width); writer.Write((ushort)Height); writer.Write((ushort)FrameHeight);
        for (int i = 0; i < Marks.Length; i += 4)
        {
            int packed = 0;
            for (int k = 0; k < 4 && i + k < Marks.Length; k++) packed |= Marks[i + k] << (k * 2);
            writer.Write((byte)packed);
        }
        writer.Flush();
        return output.ToArray();
    }

    internal static NbaNameStencil? FromBytes(byte[] bytes)
    {
        if (bytes.Length < 10 || BitConverter.ToUInt32(bytes, 0) != Magic) return null;
        int w = BitConverter.ToUInt16(bytes, 4), h = BitConverter.ToUInt16(bytes, 6), frame = BitConverter.ToUInt16(bytes, 8);
        if (w is < 8 or > MaximumWidth || h is < 5 or > MaximumHeight || frame < 360 || bytes.Length != 10 + (w * h + 3) / 4) return null;
        var marks = new byte[w * h];
        for (int i = 0; i < marks.Length; i++)
        {
            marks[i] = (byte)(bytes[10 + i / 4] >> (i % 4 * 2) & 3);
            if (marks[i] > Outline) return null;
        }
        return marks.Contains(Letter) && marks.Contains(Outline) ? new(w, h, frame, marks) : null;
    }
}

/// <summary>One size of the name, stored as bits so that 64 pixels are compared at a time.</summary>
internal sealed class NbaNameLevel
{
    private const int Samples = 15;
    internal int Width { get; private init; }
    internal int Height { get; private init; }
    internal double Scale { get; private init; }
    private int _words, _letters, _outlines;
    private ulong[] _letter = [], _outline = [];
    private (int X, int Y)[] _letterPoints = [], _outlinePoints = [];

    internal static NbaNameLevel? Create(byte[] marks, int width, int height, double scale)
    {
        int words = (width + 63) / 64;
        var level = new NbaNameLevel { Width = width, Height = height, Scale = scale, _words = words,
            _letter = new ulong[words * height], _outline = new ulong[words * height] };
        // Column order spreads the quick-check points over the whole name.
        var letters = new List<(int, int)>(); var outlines = new List<(int, int)>();
        for (int x = 0; x < width; x++) for (int y = 0; y < height; y++)
        {
            byte mark = marks[y * width + x];
            if (mark == 0) continue;
            (mark == NbaNameStencil.Letter ? level._letter : level._outline)[y * words + (x >> 6)] |= 1UL << (x & 63);
            (mark == NbaNameStencil.Letter ? letters : outlines).Add((x, y));
        }
        level._letters = letters.Count; level._outlines = outlines.Count;
        if (letters.Count < 30 || outlines.Count < 20) return null;
        // Inner letter pixels survive a small error in size or position.
        var inner = letters.Where(p => Same(p, 1, 0) && Same(p, -1, 0) && Same(p, 0, 1) && Same(p, 0, -1)).ToList();
        level._letterPoints = Spread(inner.Count >= Samples * 2 ? inner : letters);
        level._outlinePoints = Spread(outlines);
        return level;

        bool Same((int X, int Y) p, int dx, int dy) => p.X + dx >= 0 && p.X + dx < width && p.Y + dy >= 0 && p.Y + dy < height &&
            marks[(p.Y + dy) * width + p.X + dx] == NbaNameStencil.Letter;
        static (int, int)[] Spread(List<(int, int)> all) =>
            Enumerable.Range(0, Samples).Select(i => all[(int)((i + .5) * all.Count / Samples)]).ToArray();
    }

    /// <summary>1 when every letter pixel is white and no outline pixel is. A plain floor of any color scores 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal double Score(NbaNeutralArea area, int x, int y)
    {
        if (x < area.Left || y < area.Top || x + Width > area.Right || y + Height > area.Bottom) return -1;
        int letters = 0, outlines = 0;
        for (int row = 0; row < Height; row++) for (int word = 0; word < _words; word++)
        {
            ulong seen = area.Bits(x + word * 64, y + row);
            letters += BitOperations.PopCount(seen & _letter[row * _words + word]);
            outlines += BitOperations.PopCount(seen & _outline[row * _words + word]);
        }
        return letters / (double)_letters - outlines / (double)_outlines;
    }

    /// <summary>Best position whose top left corner lies in the given range, and the best one that is clearly elsewhere.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal NbaNameMatch? Search(NbaNeutralArea area, int left, int top, int right, int bottom, int rows = 1)
    {
        left = Math.Max(left, area.Left); top = Math.Max(top, area.Top);
        right = Math.Min(right, area.Right - Width); bottom = Math.Min(bottom, area.Bottom - Height);
        NbaNameMatch? best = null;
        for (int y = top; y <= bottom; y += rows) for (int x = left; x <= right; x += 64)
        {
            ulong places = Promising(area, x, y);
            if (right - x < 63) places &= (1UL << (right - x + 1)) - 1;
            while (places != 0)
            {
                int at = x + BitOperations.TrailingZeroCount(places);
                places &= places - 1;
                double score = Score(area, at, y);
                if (best is null || score > best.Value.Score) best = new(at, y, score, this);
            }
        }
        if (best is not { } found) return null;
        // Settle on the exact pixel.
        for (int step = 0; step < 6; step++)
        {
            var from = found;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                if (Score(area, from.X + dx, from.Y + dy) is var score && score > found.Score) found = new(from.X + dx, from.Y + dy, score, this);
            if (found == from) break;
        }
        return found;
    }

    // Checks sample points for 64 neighboring positions at once and drops a position after 11 misses of 30.
    // Each bit lane holds a four-bit counter. Letters come first, so a dark or colored floor drops out
    // quickly. A plain white floor misses every outline point.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private ulong Promising(NbaNeutralArea area, int x, int y)
    {
        ulong a = 0, b = 0, c = 0, d = 0, dropped = 0;
        for (int i = 0; i < Samples * 2; i++)
        {
            var (px, py) = i < Samples ? _letterPoints[i] : _outlinePoints[i - Samples];
            ulong miss = area.Bits(x + px, y + py);
            if (i < Samples) miss = ~miss;
            ulong carry = a & miss; a ^= miss;
            miss = b & carry; b ^= carry;
            carry = c & miss; c ^= miss;
            d ^= carry;
            dropped |= d & (c | b & a);
            if (dropped == ulong.MaxValue) return 0;
        }
        return ~dropped;
    }
}

internal readonly record struct NbaNameMatch(int X, int Y, double Score, NbaNameLevel Level)
{
    internal double CenterX => X + Level.Width * .5;
    internal double CenterY => Y + Level.Height * .5;
}

/// <summary>Part of the picture reduced to one bit per pixel: white or gray and bright, or not.</summary>
internal sealed class NbaNeutralArea
{
    private ulong[] _bits = [];
    private int _words;
    internal int Left { get; private set; }
    internal int Top { get; private set; }
    internal int Right { get; private set; }
    internal int Bottom { get; private set; }

    internal void Read(MeterPixels pixels, int width, int height, int stride, int left, int top, int right, int bottom)
    {
        Left = Math.Clamp(left, 0, width) & ~63; Top = Math.Clamp(top, 0, height);
        Right = Math.Clamp(right, Left, width); Bottom = Math.Clamp(bottom, Top, height);
        _words = (Right - Left + 63) / 64;
        int size = _words * (Bottom - Top);
        if (_bits.Length < size) _bits = new ulong[size];
        for (int y = Top; y < Bottom; y++)
            pixels.ReadNeutral(_bits.AsSpan((y - Top) * _words, _words), Left, y, Right, stride);
    }

    /// <summary>64 pixels to the right of a position. Pixels outside the area are not bright.</summary>
    internal ulong Bits(int x, int y)
    {
        if (y < Top || y >= Bottom) return 0;
        int offset = x - Left, word = offset >> 6, shift = offset & 63, row = (y - Top) * _words;
        ulong low = (uint)word < (uint)_words ? _bits[row + word] : 0;
        if (shift == 0) return low;
        ulong high = (uint)(word + 1) < (uint)_words ? _bits[row + word + 1] : 0;
        return low >> shift | high << (64 - shift);
    }
}
