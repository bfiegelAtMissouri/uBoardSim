// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// One of the ESP32-S3's converters between RGB565 and YUV (LCD_CAM_LCD_RGB_YUV_REG and LCD_CAM_CAM_RGB_YUV_REG), as a
/// Feather's worked on bytes (tools/measurements/s3_lcd_cam). Pixels go in pairs: U comes from a pair's first pixel and V from
/// its second. YUV422 is Y U Y V; YUV411 and YUV420 have 3 bytes a pair, Y, a chroma byte, Y, where the chroma is U and V in
/// turn (411), or U for two pairs and V for the next two (420).
/// </summary>
/// <remarks>All arithmetic is in integers and in stages: the matrices work from full-range RGB to limited-range YUV and from
/// limited-range YUV to full-range RGB, and another range is reached by a step before or after.</remarks>
public sealed class ColorConverter
{
    enum Format { Yuv422, Yuv420, Yuv411, Rgb }

    readonly Format from, to;
    readonly bool bt709, fullIn, fullOut, swapped, wordOut;
    int held = -1;
    readonly List<byte> pixels = [];
    readonly List<(byte First, byte Chroma, byte Second)> pairs = [];
    int filled, group;

    /// <param name="setting">The register's value.</param>
    /// <param name="swapBytes">CONV_8BITS_DATA_INV, which the two registers have in different bits.</param>
    public ColorConverter(uint setting, bool swapBytes)
    {
        var yuv = ((setting >> 24) & 3) switch { 1 => Format.Yuv420, 2 => Format.Yuv411, _ => Format.Yuv422 };
        uint betweenYuv = (setting >> 22) & 3;
        if (0 == (setting & (1u << 30))) (from, to) = (yuv, Format.Rgb);
        else if (3 == betweenYuv) (from, to) = (Format.Rgb, yuv);
        else (from, to) = (yuv, betweenYuv switch { 1 => Format.Yuv420, 2 => Format.Yuv411, _ => Format.Yuv422 });
        (bt709, fullOut, fullIn) = (0 != (setting & (1u << 26)), 0 != (setting & (1u << 27)), 0 != (setting & (1u << 28)));
        // With 8 data lines the first byte of a pixel is its high one; with 16, the low byte is on the low lines.
        bool wide = 0 == (setting & (1u << 29));
        swapped = swapBytes ^ (wide && Format.Rgb == from);
        wordOut = wide && Format.Rgb == to;
    }

    /// <summary>Whether a register's value turns the converter on.</summary>
    public static bool Enabled(uint setting) => 0 != (setting & (1u << 31));

    /// <summary>Converts the next bytes; what belongs to an unfinished group of pixels waits for the rest.</summary>
    public byte[] Convert(ReadOnlySpan<byte> bytes)
    {
        var converted = new List<byte>(bytes.Length * 2);
        foreach (byte value in bytes)
        {
            if (!swapped) Take(value, converted);
            else if (0 > held) held = value;
            else
            {
                Take(value, converted);
                Take((byte)held, converted);
                held = -1;
            }
        }
        return converted.ToArray();
    }

    void Take(byte value, List<byte> converted)
    {
        pixels.Add(value);
        if (Format.Rgb == from)
        {
            if (4 > pixels.Count) return;
            var (first, second) = (ToYuv(pixels[0], pixels[1]), ToYuv(pixels[2], pixels[3]));
            pixels.Clear();
            Give(first.Y, second.Y, first.U, second.V, converted);
            return;
        }
        if (Format.Yuv422 == from)
        {
            if (4 > pixels.Count) return;
            Give(pixels[0], pixels[2], pixels[1], pixels[3], converted);
            pixels.Clear();
            return;
        }
        // A group has U in its first pair or two, and V in the others. A pair goes on once its Ys and both chroma bytes are there.
        int half = Format.Yuv420 == from ? 2 : 1;
        if (2 == pixels.Count) pairs.Add((pixels[0], value, 0));
        else if (3 == pixels.Count)
        {
            pairs[^1] = pairs[^1] with { Second = value };
            pixels.Clear();
        }
        int complete = pairs.Count - (2 == pixels.Count ? 1 : 0);
        for (; 2 * half > filled && complete > filled && pairs.Count > (filled | half); ++filled)
            Give(pairs[filled].First, pairs[filled].Second, pairs[filled & ~half].Chroma, pairs[filled | half].Chroma, converted);
        if (2 * half > filled) return;
        pairs.Clear();
        filled = 0;
    }

    void Give(byte first, byte second, byte u, byte v, List<byte> converted)
    {
        switch (to)
        {
            case Format.Rgb:
                foreach (byte y in (ReadOnlySpan<byte>)[first, second])
                {
                    int pixel = ToRgb(y, u, v);
                    converted.Add((byte)(wordOut ? pixel : pixel >> 8));
                    converted.Add((byte)(wordOut ? pixel >> 8 : pixel));
                }
                break;
            case Format.Yuv422:
                converted.AddRange([first, u, second, v]);
                break;
            default:
                bool sendsV = 0 != (group++ & (Format.Yuv420 == to ? 2 : 1));
                converted.AddRange([first, sendsV ? v : u, second]);
                break;
        }
    }

    static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    (byte Y, byte U, byte V) ToYuv(byte high, byte low)
    {
        // A color's lowest 3 (or 2) bits fill the bits that RGB565 lacks.
        int red = high >> 3, green = (high & 7) << 3 | low >> 5, blue = low & 0x1F;
        red = red << 3 | red & 7;
        green = green << 2 | green & 3;
        blue = blue << 3 | blue & 7;
        if (!fullIn) (red, green, blue) = (Stretch(red), Stretch(green), Stretch(blue));
        var (y, u, v) = bt709
            ? (47 * red + 157 * green + 16 * blue, -26 * red - 86 * green + 112 * blue, 112 * red - 102 * green - 10 * blue)
            : (66 * red + 129 * green + 25 * blue, -38 * red - 74 * green + 112 * blue, 112 * red - 94 * green - 18 * blue);
        (y, u, v) = ((y + 4096) >> 8, (u + 32768) >> 8, (v + 32768) >> 8);
        return fullOut ? (Clamp((298 * y - 4768) >> 8), Clamp((291 * u - 4550) >> 8), Clamp((291 * v - 4550) >> 8)) : ((byte)y, (byte)u, (byte)v);

        // A color below the limited range's 16 becomes the brightest, as on the chip.
        static int Stretch(int color)
        {
            int stretched = (298 * color - 4764) >> 8;
            return 0 > stretched ? 255 : Math.Min(255, stretched);
        }
    }

    int ToRgb(int y, int u, int v)
    {
        if (fullIn) (y, u, v) = ((220 * y + 4096) >> 8, (225 * u + 4096) >> 8, (225 * v + 4096) >> 8);
        var (red, green, blue) = bt709
            ? (298 * y + 459 * v - 63365, 298 * y - 55 * u - 136 * v + 19678, 298 * y + 541 * u - 73915)
            : (298 * y + 409 * v - 56900, 298 * y - 100 * u - 208 * v + 34706, 298 * y + 516 * u - 70835);
        (red, green, blue) = (Bound(red >> 8), Bound(green >> 8), Bound(blue >> 8));
        if (!fullOut) (red, green, blue) = ((220 * red + 4096) >> 8, (220 * green + 4096) >> 8, (220 * blue + 4096) >> 8);
        return red >> 3 << 11 | green >> 2 << 5 | blue >> 3;

        // A sum below -256 becomes the brightest, as on the chip.
        static byte Bound(int color) => -256 > color ? (byte)255 : Clamp(color);
    }
}
