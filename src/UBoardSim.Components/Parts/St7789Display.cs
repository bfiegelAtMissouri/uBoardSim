// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Sitronix ST7789V datasheet, system function commands (SWRESET, SLPIN, SLPOUT, NORON, INVOFF, INVON,
// DISPOFF, DISPON, CASET, RASET, RAMWR, MADCTL, COLMOD) and their reset values. For the reads: ILI9341 data sheet V1.11
// (Ilitek), sections 7.1.7, 7.1.10, and 8.2; for vertical scrolling: its sections 8.2.26, 8.2.30, and 9.2.2; for partial
// and idle mode: its sections 8.2.12, 8.2.13, 8.2.25, 8.2.31, 8.2.32, and 8.3.7.
// 0xD9, which the data sheet lacks, is as Adafruit_ILI9341 uses it.

namespace UBoardSim.Components;

/// <summary>
/// A TFT display module with an ST7789V controller on an SPI connection (240 x 320 by default), write-only but on ILI9341 modules: chip
/// select and data/command pins, the commands that set up the display and write pixels, and the frame memory.
/// Vertical scrolling (0x33 and 0x37) shows the scroll area's lines from another row of the frame memory on, until NORON;
/// with fixed and scroll areas that do not add up to the height, where the ILI9341's data sheet leaves it undefined, the
/// picture stays as it is. The ST7789V is taken to scroll as the ILI9341 does.
/// Commands not listed in the reference are accepted and ignored, with their parameters. Timing (such as the waits
/// after SWRESET and SLPOUT) is not checked.
/// </summary>
/// <remarks>
/// Frame memory is <see cref="Width"/> columns by <see cref="Height"/> rows. <see cref="GetPixel"/> gives the image
/// as the viewer sees the module upright, which this model takes to be memory turned 180 degrees: the orientation in
/// which Adafruit_ST7789 rotation 0 (MADCTL MX and MY set) draws its (0, 0) pixel at the top left. The ILI9341
/// accepts the same commands (its PASET is RASET); an ILI9341 module, with <see cref="MirrorRows"/> false and
/// <see cref="PanelNeedsInversion"/> false, shows memory mirrored left to right, the orientation in which
/// Adafruit_ILI9341 rotation 0 (MADCTL MX set) draws its (0, 0) pixel at the top left.
/// <para>
/// An ILI9341 module (<see cref="Readable"/>) answers on MISO after a read command: its settings and ID4 (0x9341), from the
/// byte that 0xD9 names, and RAMRD, a byte that means nothing and then red, green, and blue for each pixel in the window. The
/// identification (0x04) and the status (0x09) come after one dummy clock, so a program that reads whole bytes gets them one
/// bit late, unless 0xD9 names a byte. The level at the dummy clock, which the data sheet does not give, is taken as low.
/// </para>
/// <para>
/// It also has partial mode, whose rows outside the partial area are white (the data sheet's default, no voltage on a
/// normally white panel, is taken for every setting of 0xB6), idle mode's 8 colors, and a SWRESET that keeps MADCTL, COLMOD,
/// and the least brightness of the backlight control.
/// </para>
/// </remarks>
public sealed class St7789Display : ISpiDevice
{
    // Commands
    private const byte SWRESET = 0x01, SLPIN = 0x10, SLPOUT = 0x11, NORON = 0x13, INVOFF = 0x20, INVON = 0x21,
        DISPOFF = 0x28, DISPON = 0x29, CASET = 0x2A, RASET = 0x2B, RAMWR = 0x2C, MADCTL = 0x36, COLMOD = 0x3A,
        VSCRDEF = 0x33, VSCRSADD = 0x37, RAMRD = 0x2E, ReadPowerMode = 0x0A, ReadMadctl = 0x0B, ReadPixelFormat = 0x0C, ReadImageFormat = 0x0D,
        ReadSelfDiagnosis = 0x0F, ReadId4 = 0xD3, ReadIndex = 0xD9;

    // Commands of the ST7789 modules only
    private const byte LCMCTRL = 0xC0;

    // Commands of the ILI9341 modules only
    private const byte ReadIdentification = 0x04, ReadStatus = 0x09, ReadSignalMode = 0x0E, PTLON = 0x12, PLTAR = 0x30, TEOFF = 0x34, TEON = 0x35,
        IDMOFF = 0x38, IDMON = 0x39, WriteBrightness = 0x51, ReadBrightness = 0x52, WriteControl = 0x53, ReadControl = 0x54,
        WriteAdaptiveBrightness = 0x55, ReadAdaptiveBrightness = 0x56, WriteLeastBrightness = 0x5E, ReadLeastBrightness = 0x5F,
        ReadId1 = 0xDA, ReadId2 = 0xDB, ReadId3 = 0xDC;

    /// <summary>The identification bytes of a chip whose one-time memory holds none.</summary>
    private const byte Id1 = 0x00, Id2 = 0x80, Id3 = 0x00;

    // MADCTL bits
    private const byte MY = 0x80, MX = 0x40, MV = 0x20, ML = 0x10, BGR = 0x08;

    // LCMCTRL bits, which reverse MADCTL's and INVON's, and their value after a reset, with which the modules show what MADCTL says
    private const byte XMY = 0x40, XBGR = 0x20, XINV = 0x10, XMX = 0x08, XMV = 0x02, LcmControlAtReset = 0x2C;

    private readonly IDigitalPin chipSelect;
    private readonly IDigitalPin dataCommand;
    private readonly int[] frame;

    private bool inversionOn;
    private byte lcmControl = LcmControlAtReset;
    private byte command;
    private readonly List<byte> parameters = [];
    private int columnStart, columnEnd, rowStart, rowEnd;
    private int column, row;
    private int topFixedRows, scrollRows, bottomFixedRows, scrollStart;
    private bool scrolling;
    private int partialStart, partialEnd;
    private bool partial, idle, tearingLine, tearingBothBlankings;
    private byte brightness, brightnessControl, adaptiveBrightness, leastBrightness;
    private readonly List<byte> pixelBytes = [];

    /// <summary>What the module sends for the read command under way, one byte at a time.</summary>
    private readonly Queue<byte> reply = new();

    /// <summary>The byte that a read command starts from (0xD9's parameter, 0x10 and the byte's place).</summary>
    private int readIndex;

    /// <summary>True when pixels were written since <see cref="Changed"/> was last raised.</summary>
    private bool pixelsPending;

    /// <summary>Raised when the display state changes, and once at the end of each run of pixel writes.</summary>
    public event Action<St7789Display>? Changed;

    public int Width { get; }
    public int Height { get; }

    /// <summary>True after reset until SLPOUT.</summary>
    public bool Sleeping { get; private set; }

    /// <summary>True after DISPON, false after DISPOFF and reset.</summary>
    public bool DisplayOn { get; private set; }

    /// <summary>True after INVON, false after INVOFF and reset; the other way around with LCMCTRL's XINV bit changed.</summary>
    public bool Inverted => inversionOn != (0 != ((lcmControl ^ LcmControlAtReset) & XINV));

    /// <summary>
    /// True for a panel that shows the frame memory's colors only with INVON, as the IPS panels on ST7789 modules
    /// do: Adafruit_ST7789 sends INVON in its setup so colors show as written. False for a panel that shows them
    /// with INVOFF.
    /// </summary>
    public bool PanelNeedsInversion { get; init; } = true;

    /// <summary>True for a module that shows the frame memory's last column at the left (the ST7789 modules, and the
    /// ILI9341 modules whose Adafruit_ILI9341 rotation 0 sets MADCTL MX).</summary>
    public bool MirrorColumns { get; init; } = true;

    /// <summary>True for a module that shows the frame memory's last row at the top (the ST7789 modules); false for
    /// the ILI9341 modules.</summary>
    public bool MirrorRows { get; init; } = true;

    /// <summary>True for a panel whose subpixels are in BGR order, as the ILI9341 modules' are: MADCTL's BGR bit set
    /// shows colors as written. False (the ST7789 modules) when the bit clear does.</summary>
    public bool PanelIsBgr { get; init; }

    /// <summary>True for a module that answers read commands, as the ILI9341 modules do.</summary>
    public bool Readable { get; init; }

    /// <summary>The MADCTL value: memory access order and the RGB or BGR order.</summary>
    public byte MemoryAccessControl { get; private set; }

    /// <summary>What MADCTL's bits do with LCMCTRL's applied to them.</summary>
    private int Access
    {
        get
        {
            int changed = lcmControl ^ LcmControlAtReset;
            return MemoryAccessControl ^ (0 != (changed & XMY) ? MY : 0) ^ (0 != (changed & XMX) ? MX : 0) ^ (0 != (changed & XMV) ? MV : 0)
                ^ (0 != (changed & XBGR) ? BGR : 0);
        }
    }

    /// <summary>The COLMOD value: 0x55 for 16 bits per pixel, 0x66 for 18 bits per pixel.</summary>
    public byte PixelFormat { get; private set; }

    /// <summary>The number of pixels written since the start.</summary>
    public long PixelsWritten { get; private set; }

    /// <param name="spi">The SPI bus the module's SCL and SDA pins are wired to.</param>
    /// <param name="chipSelect">The pin wired to CS (active low).</param>
    /// <param name="dataCommand">The pin wired to DC: low for a command byte, high for data.</param>
    /// <param name="reset">The signal wired to RST (active low), or null when RST is tied high.</param>
    public St7789Display(ISpiBus? spi, IDigitalPin chipSelect, IDigitalPin dataCommand, DigitalSignal? reset = null,
        int width = 240, int height = 320)
    {
        this.chipSelect = chipSelect;
        this.dataCommand = dataCommand;
        Width = width;
        Height = height;
        frame = new int[width * height];
        chipSelect.DriveChanged += _ =>
        {
            if (!Selected)
            {
                // Raising CS resets the serial interface but not the command: a memory write continues with the
                // data of the next selection, which drivers that send the command and the pixels in separate
                // transactions (ESP-IDF's LCD driver, CircuitPython's displayio) rely on.
                pixelBytes.Clear();
                reply.Clear();
                RaisePixelsChanged();
            }
        };
        if (null != reset)
        {
            reset.Changed += signal =>
            {
                if (!signal.Level)
                {
                    Reset();
                }
            };
        }
        Reset();
        spi?.AddDevice(this);
    }

    public bool Selected => Powered && PinDrive.Low == chipSelect.Drive;

    private bool powered = true;

    /// <summary>The module's supply. Off, it is dark and takes nothing; back on, it starts over. The frame memory, which holds
    /// anything on a real one then, is kept.</summary>
    public bool Powered
    {
        get => powered;
        set
        {
            if (value == powered) return;
            powered = value;
            Reset();
        }
    }

    /// <summary>The color of the pixel at (<paramref name="x"/>, <paramref name="y"/>) as the viewer sees it, as
    /// 0xRRGGBB: black while the display is off or asleep, and inverted when <see cref="Inverted"/> does not match
    /// <see cref="PanelNeedsInversion"/>.</summary>
    public int GetPixel(int x, int y)
    {
        if (!DisplayOn || Sleeping)
        {
            return 0;
        }
        int line = MirrorRows ? Height - 1 - y : y;
        if (partial && !InPartialArea(line))
        {
            return 0xFFFFFF;
        }
        int color = frame[ShownRow(line) * Width + (MirrorColumns ? Width - 1 - x : x)];
        if (idle)
        {
            // Each color's most significant bit alone.
            color = (color >> 7 & 0x010101) * 0xFF;
        }
        return Inverted == PanelNeedsInversion ? color : color ^ 0xFFFFFF;
    }

    /// <summary>True for a line from PLTAR's start row to its end row; with the end before the start, the area is the lines up to
    /// the end and from the start on. With MADCTL's ML bit, the rows count from the last one.</summary>
    private bool InPartialArea(int line)
    {
        int counted = 0 != (MemoryAccessControl & ML) ? Height - 1 - line : line;
        return partialStart <= partialEnd
            ? partialStart <= counted && partialEnd >= counted
            : partialStart <= counted || partialEnd >= counted;
    }

    /// <summary>The frame memory row that the panel's line <paramref name="line"/> shows.</summary>
    private int ShownRow(int line)
    {
        if (!scrolling || 0 == scrollRows || Height != topFixedRows + scrollRows + bottomFixedRows)
        {
            return line;
        }
        // With MADCTL's ML bit, the rows count from the last one.
        bool fromLast = 0 != (MemoryAccessControl & ML);
        int counted = (fromLast ? Height - 1 - line : line) - topFixedRows;
        if (0 > counted || scrollRows <= counted)
        {
            return line;
        }
        int offset = (scrollStart - topFixedRows) % scrollRows + scrollRows;
        int shown = topFixedRows + (counted + offset) % scrollRows;
        return fromLast ? Height - 1 - shown : shown;
    }

    /// <summary>The color in frame memory at <paramref name="memoryColumn"/>, <paramref name="memoryRow"/>, as 0xRRGGBB.</summary>
    public int GetMemoryPixel(int memoryColumn, int memoryRow) => frame[memoryRow * Width + memoryColumn];

    /// <summary>A hardware reset (RST low) or SWRESET: the reset values of the datasheet. Frame memory is not
    /// cleared on the chip (its contents are undefined); this model keeps it.</summary>
    public void Reset() => Reset(false);

    /// <param name="software">True for SWRESET, after which an ILI9341 keeps some settings.</param>
    private void Reset(bool software)
    {
        bool keepsSettings = software && Readable;
        command = 0;
        parameters.Clear();
        pixelBytes.Clear();
        reply.Clear();
        readIndex = 0;
        Sleeping = true;
        DisplayOn = false;
        inversionOn = false;
        lcmControl = LcmControlAtReset;
        if (!keepsSettings)
        {
            MemoryAccessControl = 0;
            PixelFormat = 0x66;
            leastBrightness = 0;
        }
        bool exchanged = 0 != (MemoryAccessControl & MV);
        columnStart = 0;
        columnEnd = (exchanged ? Height : Width) - 1;
        rowStart = 0;
        rowEnd = (exchanged ? Width : Height) - 1;
        (partial, partialStart, partialEnd) = (false, 0, Height - 1);
        idle = tearingLine = tearingBothBlankings = false;
        brightness = brightnessControl = adaptiveBrightness = 0;
        (topFixedRows, scrollRows, bottomFixedRows, scrollStart, scrolling) = (0, Height, 0, 0, false);
        Changed?.Invoke(this);
    }

    /// <summary>The next byte of the answer to a read command; otherwise MISO is not driven.</summary>
    public byte? Outgoing => Selected && reply.TryPeek(out byte next) ? next : null;

    public void Receive(byte mosi)
    {
        if (PinDrive.High != dataCommand.Drive)
        {
            StartCommand(mosi);
        }
        else
        {
            Data(mosi);
        }
    }

    private void StartCommand(byte value)
    {
        RaisePixelsChanged();
        command = value;
        parameters.Clear();
        pixelBytes.Clear();
        reply.Clear();
        if (Readable)
        {
            StartRead();
            StartModeCommand();
        }
        switch (value)
        {
            case SWRESET:
                Reset(true);
                break;
            case SLPIN:
                Sleeping = true;
                Changed?.Invoke(this);
                break;
            case SLPOUT:
                Sleeping = false;
                Changed?.Invoke(this);
                break;
            case NORON:
                scrolling = false;
                Changed?.Invoke(this);
                break;
            case INVOFF:
                inversionOn = false;
                Changed?.Invoke(this);
                break;
            case INVON:
                inversionOn = true;
                Changed?.Invoke(this);
                break;
            case DISPOFF:
                DisplayOn = false;
                Changed?.Invoke(this);
                break;
            case DISPON:
                DisplayOn = true;
                Changed?.Invoke(this);
                break;
            case RAMWR:
                column = columnStart;
                row = rowStart;
                break;
        }
    }

    /// <summary>The ILI9341's partial and idle modes, and the state of its tearing effect line, which the modules leave
    /// unconnected.</summary>
    private void StartModeCommand()
    {
        switch (command)
        {
            case PTLON:
                partial = true;
                scrolling = false;
                break;
            case NORON:
                partial = false;
                break;
            case IDMOFF:
                idle = false;
                break;
            case IDMON:
                idle = true;
                break;
            case TEOFF:
                tearingLine = false;
                return;
            case TEON:
                (tearingLine, tearingBothBlankings) = (true, false);
                return;
            default:
                return;
        }
        Changed?.Invoke(this);
    }

    private void StartRead()
    {
        if (command is ReadIdentification or ReadStatus)
        {
            StartLongRead(ReadStatus == command ? Status() : [Id1, Id2, Id3]);
            return;
        }
        byte[]? answer = command switch
        {
            // The booster and sleep-out bits, idle, partial, and normal mode, and display on.
            ReadPowerMode => [(byte)((Sleeping ? 0 : 0x90) | (idle ? 0x40 : 0) | (partial ? 0x20 : 0x08) | (DisplayOn ? 0x04 : 0))],
            ReadMadctl => [MemoryAccessControl],
            ReadPixelFormat => [(byte)(PixelFormat & 0x07)],
            ReadImageFormat => [0x00],
            ReadSelfDiagnosis => [(byte)(Sleeping ? 0x00 : 0xC0)],
            ReadId4 => [0x00, 0x00, 0x93, 0x41],
            ReadSignalMode => [(byte)((tearingLine ? 0x80 : 0) | (tearingBothBlankings ? 0x40 : 0))],
            ReadBrightness => [brightness],
            ReadControl => [brightnessControl],
            ReadAdaptiveBrightness => [adaptiveBrightness],
            ReadLeastBrightness => [leastBrightness],
            ReadId1 => [Id1],
            ReadId2 => [Id2],
            ReadId3 => [Id3],
            _ => null,
        };
        foreach (byte value in answer?.Skip(readIndex) ?? [])
        {
            reply.Enqueue(value);
        }
        if (RAMRD == command)
        {
            (column, row) = (columnStart, rowStart);
            reply.Enqueue(0);
        }
    }

    /// <summary>An answer of several bytes after one dummy clock, or, when 0xD9 names a byte, from that byte on, the first being
    /// a dummy.</summary>
    private void StartLongRead(byte[] answer)
    {
        if (0 != readIndex)
        {
            foreach (byte value in answer.Skip(readIndex - 1))
            {
                reply.Enqueue(value);
            }
            return;
        }
        int left = 0;
        foreach (byte value in answer)
        {
            reply.Enqueue((byte)(left | value >> 1));
            left = value << 7;
        }
        reply.Enqueue((byte)left);
    }

    /// <summary>The status that 0x09 reads: the booster, MADCTL's bits from MY to MH, the pixel format, idle, partial, sleep-out,
    /// and normal mode, display on, and the tearing effect line and its mode.</summary>
    private byte[] Status() =>
    [
        (byte)((Sleeping ? 0 : 0x80) | (MemoryAccessControl & 0xFC) >> 1),
        (byte)((PixelFormat & 0x07) << 4 | (idle ? 0x08 : 0) | (partial ? 0x04 : 0x01) | (Sleeping ? 0 : 0x02)),
        (byte)((DisplayOn ? 0x04 : 0) | (tearingLine ? 0x02 : 0)),
        (byte)(tearingBothBlankings ? 0x20 : 0),
    ];

    private void Data(byte value)
    {
        if (reply.TryDequeue(out _))
        {
            if (RAMRD == command && 0 == reply.Count)
            {
                int color = MemoryPlace() is int place ? frame[place] : 0;
                int red = color >> 16, blue = color & 0xFF;
                if ((0 != (Access & BGR)) != PanelIsBgr)
                {
                    (red, blue) = (blue, red);
                }
                foreach (int part in new[] { red, color >> 8, blue })
                {
                    reply.Enqueue((byte)(part & 0xFC));
                }
                NextPlace();
            }
            return;
        }
        switch (command)
        {
            case CASET:
            case RASET:
                parameters.Add(value);
                if (4 == parameters.Count)
                {
                    int start = (parameters[0] << 8) | parameters[1];
                    int end = (parameters[2] << 8) | parameters[3];
                    if (CASET == command)
                    {
                        (columnStart, columnEnd) = (start, end);
                    }
                    else
                    {
                        (rowStart, rowEnd) = (start, end);
                    }
                }
                break;
            case VSCRDEF:
                parameters.Add(value);
                if (6 == parameters.Count)
                {
                    topFixedRows = (parameters[0] << 8) | parameters[1];
                    scrollRows = (parameters[2] << 8) | parameters[3];
                    bottomFixedRows = (parameters[4] << 8) | parameters[5];
                    Changed?.Invoke(this);
                }
                break;
            case VSCRSADD:
                parameters.Add(value);
                if (2 == parameters.Count)
                {
                    // Partial mode ignores it.
                    if (!partial)
                    {
                        scrollStart = (parameters[0] << 8) | parameters[1];
                        scrolling = true;
                        Changed?.Invoke(this);
                    }
                }
                break;
            case PLTAR when Readable:
                parameters.Add(value);
                if (4 == parameters.Count)
                {
                    partialStart = (parameters[0] << 8) | parameters[1];
                    partialEnd = (parameters[2] << 8) | parameters[3];
                    Changed?.Invoke(this);
                }
                break;
            case TEON when Readable:
                tearingBothBlankings = 0 != (value & 0x01);
                break;
            case WriteBrightness:
                brightness = value;
                break;
            case WriteControl:
                // The brightness control, dimming, and backlight bits.
                brightnessControl = (byte)(value & 0x2C);
                break;
            case WriteAdaptiveBrightness:
                adaptiveBrightness = (byte)(value & 0x03);
                break;
            case WriteLeastBrightness:
                leastBrightness = value;
                break;
            case MADCTL:
                MemoryAccessControl = value;
                break;
            case LCMCTRL when !Readable:
                lcmControl = value;
                Changed?.Invoke(this);
                break;
            case COLMOD:
                PixelFormat = value;
                break;
            case ReadIndex:
                readIndex = 0 != (value & 0x10) ? value & 0x0F : 0;
                break;
            case RAMWR:
                pixelBytes.Add(value);
                // COLMOD bits 2:0 give the bits per pixel on the SPI interface: 101 for 16, 110 for 18.
                int bytesPerPixel = 0x05 == (PixelFormat & 0x07) ? 2 : 3;
                if (bytesPerPixel == pixelBytes.Count)
                {
                    WritePixel(bytesPerPixel);
                    pixelBytes.Clear();
                }
                break;
        }
    }

    private void WritePixel(int bytesPerPixel)
    {
        int red, green, blue;
        if (2 == bytesPerPixel)
        {
            int rgb565 = (pixelBytes[0] << 8) | pixelBytes[1];
            red = (rgb565 >> 11) & 0x1F;
            green = (rgb565 >> 5) & 0x3F;
            blue = rgb565 & 0x1F;
            red = (red << 3) | (red >> 2);
            green = (green << 2) | (green >> 4);
            blue = (blue << 3) | (blue >> 2);
        }
        else
        {
            red = pixelBytes[0] & 0xFC;
            green = pixelBytes[1] & 0xFC;
            blue = pixelBytes[2] & 0xFC;
            red |= red >> 6;
            green |= green >> 6;
            blue |= blue >> 6;
        }
        if ((0 != (Access & BGR)) != PanelIsBgr)
        {
            (red, blue) = (blue, red);
        }

        if (MemoryPlace() is int place)
        {
            frame[place] = (red << 16) | (green << 8) | blue;
        }
        ++PixelsWritten;
        NextPlace();
        pixelsPending = true;
    }

    /// <summary>Where the address counters point in the frame memory, as MADCTL maps them, or null outside it.</summary>
    private int? MemoryPlace()
    {
        int memoryColumn = column, memoryRow = row;
        if (0 != (Access & MV))
        {
            (memoryColumn, memoryRow) = (memoryRow, memoryColumn);
        }
        if (0 != (Access & MX))
        {
            memoryColumn = Width - 1 - memoryColumn;
        }
        if (0 != (Access & MY))
        {
            memoryRow = Height - 1 - memoryRow;
        }
        return 0 <= memoryColumn && Width > memoryColumn && 0 <= memoryRow && Height > memoryRow
            ? memoryRow * Width + memoryColumn : null;
    }

    /// <summary>The address counters run in the window that CASET and RASET set.</summary>
    private void NextPlace()
    {
        if (columnEnd > column)
        {
            ++column;
        }
        else
        {
            column = columnStart;
            row = rowEnd > row ? row + 1 : rowStart;
        }
    }

    /// <summary>Raises <see cref="Changed"/> once for the pixels written since the last time, at the end of a
    /// RAMWR (the next command, or CS going high).</summary>
    private void RaisePixelsChanged()
    {
        if (pixelsPending)
        {
            pixelsPending = false;
            Changed?.Invoke(this);
        }
    }
}
