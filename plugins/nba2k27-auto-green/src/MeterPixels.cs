using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// The global seed scan uses every original sample location. Only geometry and color
// refinement touch raw pixels, including candidates outside last frame's search area.
internal readonly ref struct MeterPixels
{
    private readonly IVisionClassifiedFrame? _frame;
    private readonly ReadOnlySpan<uint> _mask;
    private readonly int _width, _pitch;
    internal ReadOnlySpan<byte> Cpu { get; }
    internal bool Classified => _frame != null;
    internal IVisionBandFrame? Bands => _frame as IVisionBandFrame;
    internal int Length { get; }

    private MeterPixels(ReadOnlySpan<byte> cpu) { Cpu = cpu; Length = cpu.Length; }
    public static implicit operator MeterPixels(ReadOnlySpan<byte> cpu) => new(cpu);
    public static implicit operator MeterPixels(Span<byte> cpu) => new(cpu);
    public static implicit operator MeterPixels(byte[] cpu) => new(cpu);

    internal MeterPixels(IVisionClassifiedFrame frame, int width, int height)
    {
        _frame = frame;
        _width = width; _pitch = (width + 7) / 8;
        _mask = frame.Mask;
        Length = checked(width * height * 4);
        if (_mask.Length != checked(_pitch * height)) throw new InvalidDataException("Unexpected color mask dimensions.");
    }

    internal byte this[int offset] => _frame == null ? Cpu[offset] : (byte)(_frame.ReadPixel(offset >> 2) >> ((offset & 3) * 8));

    internal uint Pixel(int offset) => _frame == null
        ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(Cpu.Slice(offset, 4))
        : _frame.ReadPixel(offset >> 2);

    internal void Queue(double x, double y, double radius, double above, double below) =>
        _frame?.QueueRegion((int)Math.Floor(x - radius), (int)Math.Floor(y - above),
            (int)Math.Ceiling(x + radius) + 1, (int)Math.Ceiling(y + below) + 1);

    internal int FlagsAt(int x, int y) => (int)(_mask[y * _pitch + (x >> 3)] >> ((x & 7) * 4)) & 15;

    internal static bool IsNeutralBright(byte b, byte g, byte r)
    {
        int low = Math.Min(b, Math.Min(g, r)), high = Math.Max(b, Math.Max(g, r));
        return low >= 148 && high - low < 22;
    }

    /// <summary>One bit per pixel of a row, from a left edge that is a multiple of 64.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal void ReadNeutral(Span<ulong> bits, int left, int y, int right, int stride)
    {
        bits.Clear();
        if (_frame == null)
        {
            var row = Cpu.Slice(y * stride + left * 4, (right - left) * 4);
            for (int x = 0; x < right - left; x++)
                if (IsNeutralBright(row[x * 4], row[x * 4 + 1], row[x * 4 + 2])) bits[x >> 6] |= 1UL << (x & 63);
            return;
        }
        int offset = y * _pitch;
        for (int word = left >> 3; word <= (right - 1) >> 3; word++)
        {
            // Gather the second flag of eight pixels into one byte.
            uint v = _mask[offset + word] >> 1 & 0x11111111u;
            v = (v | v >> 3) & 0x03030303u;
            v = (v | v >> 6) & 0x000F000Fu;
            int at = word * 8 - left;
            bits[at >> 6] |= (ulong)((v | v >> 12) & 0xFF) << (at & 63);
        }
    }

    // The destination is cleared by the component search. Skip entire empty words
    // without changing the detector's sampling grid, even for an odd crop origin.
    internal void SeedCaps(Span<bool> row, int left, int y, int step, double hue, double tolerance)
    {
        int right = left + (row.Length - 1) * step;
        int offset = y * _pitch;
        for (int word = left >> 3; word <= right >> 3; word++)
        {
            uint seeds = _mask[offset + word] & 0x99999999u;
            while (seeds != 0)
            {
                int bit = System.Numerics.BitOperations.TrailingZeroCount(seeds);
                seeds &= seeds - 1;
                int x = word * 8 + (bit >> 2);
                if (x < left || x > right || (x - left) % step != 0) continue;
                row[(x - left) / step] = (bit & 3) == 0 ||
                    NbaMeterDetector.MatchesCap(this, (y * _width + x) * 4, hue, tolerance);
            }
        }
    }
    internal int Flags(int byteOffset)
    {
        int y = Math.DivRem(byteOffset >> 2, _width, out int x);
        return FlagsAt(x, y);
    }
}
