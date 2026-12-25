// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: OmniVision's OV5640 data sheet, product specification 2.03. Where the chip is known to differ from it (the polarity of
// VSYNC and HREF, the mirror bits), it follows Linux's and Espressif's drivers, which work with real ones.

namespace UBoardSim.Components.Camera;

/// <summary>When the parts of a frame come, in seconds.</summary>
/// <param name="Line">The time of one line of the sensor (HTS), of which a frame has <paramref name="Lines"/> (VTS).</param>
public readonly record struct FrameTiming(double Line, int Lines, double PixelClockHertz);

/// <summary>A frame as it leaves the camera's parallel port: its bytes, line by line.</summary>
/// <param name="FirstLine">The sensor's line at which the first one starts, counted from VSYNC.</param>
/// <param name="LinesEach">How many of the sensor's lines there are from one to the next.</param>
public sealed record CameraFrame(byte[][] Rows, int FirstLine, double LinesEach);

/// <summary>
/// OmniVision's OV5640 camera sensor, 2592 by 1944 pixels: its registers over I2C (SCCB) at address 0x3C, its clocks, and the frames that
/// its parallel port gives from what it sees. It follows the window, subsampling, scaler, mirror and flip, output formats (YUV422, RGB565,
/// RGB888, grayscale, raw, and JPEG), test bars, and special digital effects that the registers select. Its exposure, gain, white balance, and color matrix are left
/// out: what it sees is taken as well exposed.
/// </summary>
public sealed partial class Ov5640 : II2cDevice
{
    public const int ArrayWidth = 2624, ArrayHeight = 1952;

    // The lines from VSYNC's start to its end, and from there to the first line with data (table 6-7).
    public const int SyncLines = 2;
    private const int BackLines = 17, FrontLines = 5;

    // The jpeg steps are the typical ones when QS is this: an assumption, the data sheet does not give the tables.
    private const double TypicalQuantization = 32;

    private const int SystemControl = 0x3008, FirmwareCommand = 0x3022, FirmwareAcknowledge = 0x3023, FirmwareStatus = 0x3029, Firmware = 0x8000;

    private readonly byte[] registers = new byte[0x10000];
    private int address, addressBytes;
    private bool firmwareLoaded;

    public Ov5640() => Reset();

    public byte Address => 0x3C;

    /// <summary>XVCLK's frequency; without it the chip does not answer.</summary>
    public Func<double> ClockHertz { get; set; } = () => 24_000_000;

    /// <summary>Whether its PWDN and RESETB pins let it work.</summary>
    public bool Enabled { get; set; } = true;

    public byte this[int register]
    {
        get => registers[register];
        set => WriteRegister(register, value);
    }

    /// <summary>Whether it takes pictures: not in software power-down, nor with its frames masked (FRAME CTRL).</summary>
    public bool Streaming => Enabled && 0 == (registers[SystemControl] & 0xC0) && 0 < Timing.PixelClockHertz &&
        (0 == (registers[0x4202] & 15) || 0 != (registers[0x4201] & 15));

    /// <summary>Whether a pad gives its signal (PAD OUTPUT ENABLE): bits 0 to 7 for D2 to D9.</summary>
    public int DataEnabled => (registers[0x3017] & 15) << 4 | registers[0x3018] >> 4;

    public bool ClockEnabled => 0 != (registers[0x3017] & 0x10);

    public bool LineSyncEnabled => 0 != (registers[0x3017] & 0x20);

    public bool FrameSyncEnabled => 0 != (registers[0x3017] & 0x40);

    /// <summary>HREF's level while a line is sent, and VSYNC's during its pulse. The data sheet has both the other way round.</summary>
    public bool LineLevel => 0 == (registers[0x4740] & 2);

    public bool FrameLevel => 0 == (registers[0x4740] & 1);

    public void Reset()
    {
        Array.Clear(registers);
        foreach (var (from, bytes) in Defaults) Convert.FromHexString(bytes).CopyTo(registers, from);
        firmwareLoaded = false;
        addressBytes = 0;
    }

    void II2cDevice.PowerOn() => Reset();

    public bool Connect(bool read)
    {
        if (!Enabled || 0 >= ClockHertz()) return false;
        if (!read) addressBytes = 0;
        return true;
    }

    public bool Write(byte value)
    {
        if (2 > addressBytes)
        {
            address = (0 == addressBytes++ ? 0 : address << 8) | value;
            return true;
        }
        WriteRegister(address, value);
        address = address + 1 & 0xFFFF;
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = registers[address];
        address = address + 1 & 0xFFFF;
        return value;
    }

    public void Stop()
    {
    }

    private void WriteRegister(int register, byte value)
    {
        if (register is 0x300A or 0x300B or FirmwareStatus) return; // read only
        byte before = registers[register];
        registers[register] = value;
        switch (register)
        {
            case SystemControl when 0 != (value & 0x80):
                Reset();
                break;
            case >= Firmware and < Firmware + 0x1000:
                firmwareLoaded = true;
                break;
            case 0x3000 when 0 != (before & 0x20) && 0 == (value & 0x20) && firmwareLoaded:
                registers[FirmwareStatus] = 0x70; // the autofocus firmware runs, and waits for a command
                break;
            case FirmwareCommand when 0x70 == registers[FirmwareStatus]:
                // The module has a fixed lens: the firmware ends each command, and finds no zone in focus.
                registers[FirmwareAcknowledge] = 0;
                registers.AsSpan(0x3024, 5).Clear();
                break;
        }
    }

    private int Word(int register) => registers[register] << 8 | registers[register + 1];

    /// <summary>The clocks that the PLL's registers give (SC PLL CONTRL0 to 3 and 5, SYSTEM ROOT DIVIDER).</summary>
    public FrameTiming Timing
    {
        get
        {
            double input = ClockHertz(), pll = input;
            if (0 != (registers[0x3103] & 2) && 0 == (registers[0x3039] & 0x80))
            {
                double before = (registers[0x3037] & 15) switch { 2 => 2, 3 => 3, 4 => 4, 5 => 1.5, 6 => 6, 7 => 2.5, 8 => 8, _ => 1 };
                double root = 0 != (registers[0x3037] & 0x10) ? 2 : 1;
                double system = Math.Max(1, registers[0x3035] >> 4), bits = 8 == (registers[0x3034] & 15) ? 2 : 2.5;
                pll = input / before * registers[0x3036] / root / system / bits;
            }
            double sensorClock = pll / (1 << (registers[0x3108] & 3));
            int divider = 0 != (registers[0x460C] & 2) ? Math.Max(1, registers[0x3824] & 31) : 2;
            double pixelClock = pll / (1 << (registers[0x3108] >> 4 & 3)) / divider;
            return new FrameTiming(0 < sensorClock ? Math.Max(1, Word(0x380C) & 0x1FFF) / sensorClock : 0, Math.Max(SyncLines + BackLines + 1, Word(0x380E)),
                pixelClock);
        }
    }

    private int OutputWidth => Math.Max(1, Word(0x3808) & 0xFFF);

    private int OutputHeight => Math.Max(1, Word(0x380A) & 0x7FF);

    /// <summary>The frame it takes of what it sees with its registers as they are.</summary>
    public CameraFrame Capture(CameraPicture seen)
    {
        int width = OutputWidth, height = OutputHeight, spare = Math.Max(1, Timing.Lines - SyncLines - BackLines - FrontLines);
        byte[][] rows;
        if (0 != (registers[0x3821] & 0x20)) rows = JpegRows(Pixels(seen, width, height), width, height);
        else
        {
            var pixels = Pixels(seen, width, height);
            rows = new byte[height][];
            for (int y = 0; height > y; ++y) rows[y] = Format(pixels, width, y);
        }
        return new CameraFrame(rows, SyncLines + BackLines, Math.Min(spare, SensorLines) / (double)rows.Length);
    }

    private static int Step(byte increments) => Math.Max(1, ((increments >> 4) + (increments & 15)) / 2);

    /// <summary>The lines the sensor reads for a frame, without those its offset leaves out.</summary>
    private int SensorLines => Math.Max(1, (Word(0x3806) - Word(0x3802) + 1) / Step(registers[0x3815]) - 2 * Word(0x3812));

    /// <summary>JPEG mode 2: the file in rows of VFIFO's width, the last one filled up.</summary>
    private byte[][] JpegRows((byte[] First, byte[] Second, byte[] Third) pixels, int width, int height)
    {
        byte[] file = JpegEncoder.Encode(width, height, pixels.First, pixels.Second, pixels.Third, Math.Max(1, registers[0x4407] & 63) / TypicalQuantization);
        int row = Math.Max(16, Word(0x4602));
        var rows = file.Chunk(row).ToArray();
        int used = rows[^1].Length;
        Array.Resize(ref rows[^1], row);
        rows[^1].AsSpan(used).Fill(registers[0x460D]);
        return rows;
    }

    /// <summary>What the sensor's pixels give after its image processor: Y, U, and V, or red, green, and blue with FORMAT MUX CONTROL at 1.
    /// </summary>
    private (byte[] First, byte[] Second, byte[] Third) Pixels(CameraPicture seen, int width, int height)
    {
        float[] rgb = 0 != (registers[0x503D] & 0x80) ? TestBars(width, height) : Sampled(seen, width, height);
        bool effects = 0 != (registers[0x5001] & 0x80);
        byte setting = effects ? registers[0x5580] : (byte)0, signs = registers[0x5588];
        float gain = registers[0x5586] / 32f, bright = 0 != (signs & 8) ? -registers[0x5587] : registers[0x5587];
        float saturationU = registers[0x5583] / 64f, saturationV = 0 != (signs & 0x40) ? registers[0x5584] / 64f : saturationU;
        int count = width * height;
        float mean = 0;
        if (0 != (setting & 4))
        {
            for (int i = 0; rgb.Length > i; i += 3) mean += 0.299f * rgb[i] + 0.587f * rgb[i + 1] + 0.114f * rgb[i + 2];
            mean /= count;
        }
        bool toRgb = 1 == (registers[0x501F] & 7);
        byte[] first = new byte[count], second = new byte[count], third = new byte[count];
        for (int i = 0; count > i; ++i)
        {
            float red = rgb[3 * i], green = rgb[3 * i + 1], blue = rgb[3 * i + 2];
            float y = 0.299f * red + 0.587f * green + 0.114f * blue, u = 0.564f * (blue - y), v = 0.713f * (red - y);
            if (0 != (setting & 2)) (u, v) = (u * saturationU, v * saturationV);
            if (0 != (setting & 4)) y = (y - mean) * gain + mean + bright;
            if (0 != (setting & 0x20)) (u, v) = (0, 0);
            if (0 != (setting & 8)) u = registers[0x5583] - 128;
            if (0 != (setting & 0x10)) v = registers[0x5584] - 128;
            if (0 != (setting & 0x80)) y = registers[0x5585];
            if (0 != (setting & 0x40)) (y, u, v) = (255 - y, -u, -v);
            (first[i], second[i], third[i]) = toRgb
                ? (Whole(y + 1.402f * v), Whole(y - 0.344f * u - 0.714f * v), Whole(y + 1.772f * u))
                : (Whole(y), Whole(u + 128), Whole(v + 128));
        }
        return (first, second, third);
    }

    private static byte Whole(float value) => (byte)Math.Clamp(value + 0.5f, 0, 255);

    /// <summary>The eight bars of the test pattern, at full strength: white, yellow, cyan, green, magenta, red, blue, and black.</summary>
    private float[] TestBars(int width, int height)
    {
        float[] rgb = new float[3 * width * height];
        int style = registers[0x503D] >> 2 & 3, select = registers[0x503D] & 3;
        for (int y = 0; height > y; ++y)
        {
            for (int x = 0; width > x; ++x)
            {
                int bar = 7 - 8 * x / width;
                float level = style switch { 1 => 255f * y / height, 2 => 255f * (8 * x % width) / width, 3 => 255f - 255f * y / height, _ => 255 };
                if (3 == select) level = 0;
                int at = 3 * (y * width + x);
                // The bars' colors count down in the order green, red, blue.
                rgb[at] = 0 != (bar & 2) ? level : 0;
                rgb[at + 1] = 0 != (bar & 4) ? level : 0;
                rgb[at + 2] = 0 != (bar & 1) ? level : 0;
            }
        }
        return rgb;
    }

    /// <summary>What the lens throws on the window of the sensor that the registers select, at the output's size. The lens covers the sensor,
    /// 4 to 3, with the middle of what is seen.</summary>
    private float[] Sampled(CameraPicture seen, int width, int height)
    {
        // The sensor is lit from its back, so its picture is mirrored unless the mirror bits are set.
        bool mirrored = 0 == (registers[0x3821] & 6), flipped = 0 != (registers[0x3820] & 6);
        double perPixel = Math.Min((double)seen.Width / ArrayWidth, (double)seen.Height / ArrayHeight);
        double left = (seen.Width - ArrayWidth * perPixel) / 2, top = (seen.Height - ArrayHeight * perPixel) / 2;
        var columns = Axis(Word(0x3800), Word(0x3804), Step(registers[0x3814]), Word(0x3810), width, ArrayWidth, mirrored, left, perPixel, seen.Width);
        var lines = Axis(Word(0x3802), Word(0x3806), Step(registers[0x3815]), Word(0x3812), height, ArrayHeight, flipped, top, perPixel, seen.Height);
        float[] rgb = new float[3 * width * height], line = new float[3 * width];
        for (int y = 0; height > y; ++y)
        {
            var (fromLine, lineWeights) = lines[y];
            var into = rgb.AsSpan(3 * y * width, 3 * width);
            for (int n = 0; lineWeights.Length > n; ++n)
            {
                int row = 3 * (fromLine + n) * seen.Width;
                float weight = lineWeights[n];
                for (int x = 0; width > x; ++x)
                {
                    var (from, weights) = columns[x];
                    float red = 0, green = 0, blue = 0;
                    int at = row + 3 * from;
                    foreach (float part in weights)
                    {
                        red += part * seen.Rgb[at];
                        green += part * seen.Rgb[at + 1];
                        blue += part * seen.Rgb[at + 2];
                        at += 3;
                    }
                    into[3 * x] += weight * red;
                    into[3 * x + 1] += weight * green;
                    into[3 * x + 2] += weight * blue;
                }
            }
        }
        return rgb;
    }

    /// <summary>Where each output pixel's light comes from along one axis: the first pixel seen, and the weights of those from it on.</summary>
    private (int From, float[] Weights)[] Axis(int start, int end, int step, int offset, int size, int arraySize, bool reversed,
        double origin, double perPixel, int seenSize)
    {
        // With the scaler off, the output is the start of the window.
        double kept = Math.Max(1, (end - start + 1) / step - 2 * offset), scale = 0 != (registers[0x5001] & 0x20) ? kept / size : 1;
        var axis = new (int, float[])[size];
        for (int i = 0; size > i; ++i)
        {
            double from = start + (offset + i * scale) * step, to = from + scale * step;
            if (reversed) (from, to) = (arraySize - to, arraySize - from);
            (from, to) = (origin + from * perPixel, origin + to * perPixel);
            if (1 > to - from) (from, to) = ((from + to) / 2 - 0.5, (from + to) / 2 + 0.5);
            int first = (int)Math.Clamp(Math.Floor(from), 0, seenSize - 1), last = (int)Math.Clamp(Math.Ceiling(to) - 1, first, seenSize - 1);
            float[] weights = new float[last - first + 1];
            float sum = 0;
            for (int n = 0; weights.Length > n; ++n)
                sum += weights[n] = (float)Math.Max(1e-6, Math.Min(to, first + n + 1) - Math.Max(from, first + n));
            for (int n = 0; weights.Length > n; ++n) weights[n] /= sum;
            axis[i] = (first, weights);
        }
        return axis;
    }

    /// <summary>A line in the format that FORMAT CONTROL 00 selects.</summary>
    private byte[] Format((byte[] First, byte[] Second, byte[] Third) pixels, int width, int y)
    {
        int format = registers[0x4300] >> 4, sequence = registers[0x4300] & 15, at = y * width;
        bool rgb = 1 == (registers[0x501F] & 7);
        // The two kinds of format name the same three channels: Y or green, U or blue, and V or red.
        var luma = (rgb ? pixels.Second : pixels.First).AsSpan(at, width);
        var blue = (rgb ? pixels.Third : pixels.Second).AsSpan(at, width);
        var red = (rgb ? pixels.First : pixels.Third).AsSpan(at, width);
        switch (format)
        {
            case 0:
            {
                // Raw: blue and green in one line, green and red in the next, or as the sequence says.
                byte[] line = new byte[width];
                for (int x = 0; width > x; ++x)
                {
                    int cell = (y & 1) << 1 | x & 1;
                    int color = "BGGRGBRGGRBGRGGB"[4 * (sequence & 3) + cell];
                    line[x] = 'B' == color ? blue[x] : 'R' == color ? red[x] : luma[x];
                }
                return line;
            }
            case 1:
                return luma.ToArray();
            case 2:
            {
                byte[] line = new byte[3 * width];
                for (int x = 0; width > x; ++x)
                {
                    (byte a, byte b, byte c) = sequence switch
                    {
                        0 => (luma[x], blue[x], red[x]), 1 => (luma[x], red[x], blue[x]), 3 => (red[x], luma[x], blue[x]),
                        4 => (blue[x], red[x], luma[x]), 5 => (red[x], blue[x], luma[x]), _ => (blue[x], luma[x], red[x]),
                    };
                    (line[3 * x], line[3 * x + 1], line[3 * x + 2]) = (a, b, c);
                }
                return line;
            }
            case 6:
            {
                byte[] line = new byte[2 * width];
                for (int x = 0; width > x; ++x)
                {
                    int r = red[x], g = luma[x], b = blue[x];
                    int pair = sequence switch
                    {
                        0 => Packed(b, g, r), 2 => Packed(g, r, b), 3 => Packed(b, r, g), 4 => Packed(g, b, r), 5 => Packed(r, b, g), _ => Packed(r, g, b),
                    };
                    if (15 == sequence) pair = pair << 8 & 0xFF00 | pair >> 8;
                    (line[2 * x], line[2 * x + 1]) = ((byte)(pair >> 8), (byte)pair);
                }
                return line;
            }
            default:
            {
                // YUV422, and the formats that are not simulated.
                byte[] line = new byte[2 * width];
                int lumaPlace = sequence is 2 or 3 or 15 ? 1 : 0;
                bool redFirst = sequence is 1 or 3;
                for (int x = 0; width > x; ++x)
                {
                    int pair = x & ~1, other = Math.Min(pair + 1, width - 1);
                    var chroma = (0 == (x & 1)) != redFirst ? blue : red;
                    line[2 * x + lumaPlace] = luma[x];
                    line[2 * x + 1 - lumaPlace] = (byte)((chroma[pair] + chroma[other]) / 2);
                }
                return line;
            }
        }
    }

    private static int Packed(int high, int middle, int low) => high >> 3 << 11 | middle >> 2 << 5 | low >> 3;
}
