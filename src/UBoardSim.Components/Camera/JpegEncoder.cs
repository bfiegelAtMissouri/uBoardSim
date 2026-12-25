// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ITU-T T.81, Digital compression and coding of continuous-tone still images (annex F, the baseline process, and annex K's
// typical tables).

namespace UBoardSim.Components.Camera;

/// <summary>A baseline JPEG encoder for a camera's YUV 4:2:2 pictures.</summary>
public static class JpegEncoder
{
    private const int Block = 64;

    private static readonly byte[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    private static readonly byte[] LumaSteps =
    [
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static readonly byte[] ChromaSteps =
    [
        17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    ];

    // Annex K.3: how many codes there are of each length, then their values.
    private static readonly byte[] LumaDcCounts = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] ChromaDcCounts = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] DcValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] LumaAcCounts = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
    private static readonly byte[] ChromaAcCounts = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];

    private static readonly byte[] LumaAcValues = Convert.FromHexString(
        "01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A" +
        "3435363738393A434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A929394" +
        "95969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8" +
        "E9EAF1F2F3F4F5F6F7F8F9FA");

    private static readonly byte[] ChromaAcValues = Convert.FromHexString(
        "000102031104052131061241510761711322328108144291A1B1C109233352F0156272D10A162434E125F11718191A262728" +
        "292A35363738393A434445464748494A535455565758595A636465666768696A737475767778797A82838485868788898A92" +
        "939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE2E3E4E5E6E7" +
        "E8E9EAF2F3F4F5F6F7F8F9FA");

    private static readonly (int Code, int Length)[] LumaDc = Codes(LumaDcCounts, DcValues), ChromaDc = Codes(ChromaDcCounts, DcValues);
    private static readonly (int Code, int Length)[] LumaAc = Codes(LumaAcCounts, LumaAcValues), ChromaAc = Codes(ChromaAcCounts, ChromaAcValues);

    private static readonly float[] Cosines = MakeCosines();

    private static (int, int)[] Codes(byte[] counts, byte[] values)
    {
        var codes = new (int, int)[256];
        int code = 0, next = 0;
        for (int length = 1; 16 >= length; ++length)
        {
            for (int n = 0; counts[length - 1] > n; ++n) codes[values[next++]] = (code++, length);
            code <<= 1;
        }
        return codes;
    }

    private static float[] MakeCosines()
    {
        float[] table = new float[Block];
        for (int u = 0; 8 > u; ++u)
            for (int x = 0; 8 > x; ++x)
                table[8 * u + x] = (float)((0 == u ? Math.Sqrt(0.125) : 0.5) * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        return table;
    }

    /// <summary>A picture as a JPEG file.</summary>
    /// <param name="luma">Y, a byte for each pixel.</param>
    /// <param name="blue">U, a byte for each pixel; each pair of pixels side by side shares its average.</param>
    /// <param name="red">V, as U.</param>
    /// <param name="scale">What the typical tables' steps are multiplied by: the larger, the smaller and the coarser the file.</param>
    public static byte[] Encode(int width, int height, byte[] luma, byte[] blue, byte[] red, double scale)
    {
        byte[] lumaSteps = Scaled(LumaSteps, scale), chromaSteps = Scaled(ChromaSteps, scale);
        var file = new Writer();
        file.Bytes(0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0);
        Steps(file, 0, lumaSteps);
        Steps(file, 1, chromaSteps);
        file.Bytes(0xFF, 0xC0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3,
            1, 0x21, 0, 2, 0x11, 1, 3, 0x11, 1);
        Table(file, 0x00, LumaDcCounts, DcValues);
        Table(file, 0x10, LumaAcCounts, LumaAcValues);
        Table(file, 0x01, ChromaDcCounts, DcValues);
        Table(file, 0x11, ChromaAcCounts, ChromaAcValues);
        file.Bytes(0xFF, 0xDA, 0, 12, 3, 1, 0x00, 2, 0x11, 3, 0x11, 0, 63, 0);
        Span<float> block = stackalloc float[Block];
        int lumaBefore = 0, blueBefore = 0, redBefore = 0;
        for (int top = 0; height > top; top += 8)
        {
            for (int left = 0; width > left; left += 16)
            {
                for (int half = 0; 2 > half; ++half)
                {
                    for (int i = 0; Block > i; ++i) block[i] = luma[At(left + 8 * half + (i & 7), top + (i >> 3))] - 128;
                    Write(file, block, lumaSteps, LumaDc, LumaAc, ref lumaBefore);
                }
                Chroma(block, blue, left, top);
                Write(file, block, chromaSteps, ChromaDc, ChromaAc, ref blueBefore);
                Chroma(block, red, left, top);
                Write(file, block, chromaSteps, ChromaDc, ChromaAc, ref redBefore);
            }
        }
        file.Fill();
        file.Bytes(0xFF, 0xD9);
        return file.ToArray();

        int At(int x, int y) => Math.Min(y, height - 1) * width + Math.Min(x, width - 1);

        void Chroma(Span<float> into, byte[] from, int left, int top)
        {
            for (int i = 0; Block > i; ++i)
            {
                int x = left + 2 * (i & 7), y = top + (i >> 3);
                into[i] = (from[At(x, y)] + from[At(x + 1, y)]) / 2f - 128;
            }
        }
    }

    private static byte[] Scaled(byte[] steps, double scale) => Array.ConvertAll(steps, step => (byte)Math.Clamp(Math.Round(step * scale), 1, 255));

    private static void Steps(Writer file, byte index, byte[] steps)
    {
        file.Bytes(0xFF, 0xDB, 0, 67, index);
        foreach (byte place in ZigZag) file.Bytes(steps[place]);
    }

    private static void Table(Writer file, byte index, byte[] counts, byte[] values)
    {
        int length = 19 + values.Length;
        file.Bytes(0xFF, 0xC4, (byte)(length >> 8), (byte)length, index);
        file.Bytes(counts);
        file.Bytes(values);
    }

    private static void Write(Writer file, Span<float> block, byte[] steps, (int Code, int Length)[] dc, (int Code, int Length)[] ac, ref int before)
    {
        Transform(block);
        Span<int> values = stackalloc int[Block];
        for (int i = 0; Block > i; ++i) values[i] = (int)MathF.Round(block[ZigZag[i]] / steps[ZigZag[i]]);
        int change = values[0] - before;
        before = values[0];
        int size = Size(change);
        file.Bits(dc[size].Code, dc[size].Length);
        file.Bits(0 > change ? change - 1 : change, size);
        int zeros = 0;
        for (int i = 1; Block > i; ++i)
        {
            if (0 == values[i])
            {
                ++zeros;
                continue;
            }
            for (; 16 <= zeros; zeros -= 16) file.Bits(ac[0xF0].Code, ac[0xF0].Length);
            size = Size(values[i]);
            var (code, length) = ac[zeros << 4 | size];
            file.Bits(code, length);
            file.Bits(0 > values[i] ? values[i] - 1 : values[i], size);
            zeros = 0;
        }
        if (0 < zeros) file.Bits(ac[0].Code, ac[0].Length);
    }

    private static int Size(int value) => 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(value));

    /// <summary>The discrete cosine transform of 8 by 8 values, rows first and then columns.</summary>
    private static void Transform(Span<float> block)
    {
        Span<float> rows = stackalloc float[Block];
        for (int y = 0; 8 > y; ++y)
            for (int u = 0; 8 > u; ++u)
            {
                float sum = 0;
                for (int x = 0; 8 > x; ++x) sum += block[8 * y + x] * Cosines[8 * u + x];
                rows[8 * y + u] = sum;
            }
        for (int u = 0; 8 > u; ++u)
            for (int v = 0; 8 > v; ++v)
            {
                float sum = 0;
                for (int y = 0; 8 > y; ++y) sum += rows[8 * y + u] * Cosines[8 * v + y];
                block[8 * v + u] = sum;
            }
    }

    private sealed class Writer
    {
        private readonly List<byte> file = [];
        private uint held;
        private int heldBits;

        public void Bytes(params ReadOnlySpan<byte> bytes) => file.AddRange(bytes);

        public void Bits(int value, int count)
        {
            if (0 == count) return;
            held = held << count | (uint)value & ((1u << count) - 1);
            for (heldBits += count; 8 <= heldBits; heldBits -= 8)
            {
                byte whole = (byte)(held >> (heldBits - 8));
                file.Add(whole);
                if (0xFF == whole) file.Add(0);
            }
        }

        /// <summary>Fills the last byte with ones.</summary>
        public void Fill()
        {
            if (0 < heldBits) Bits(0x7F, 8 - heldBits);
        }

        public byte[] ToArray() => [.. file];
    }
}
