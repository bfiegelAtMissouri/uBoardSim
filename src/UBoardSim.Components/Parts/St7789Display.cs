// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Sitronix ST7789V datasheet, system function commands (SWRESET, SLPIN, SLPOUT, NORON, INVOFF, INVON,
// DISPOFF, DISPON, CASET, RASET, RAMWR, MADCTL, COLMOD) and their reset values. For the reads: ILI9341 data sheet V1.11
// (Ilitek), sections 7.1.7 and 8.2; for vertical scrolling: its sections 8.2.26, 8.2.30, and 9.2.2.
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
/// An ILI9341 module (<see cref="Readable"/>) answers on MISO after a read command: the power mode, MADCTL, pixel format,
/// image format, self-diagnosis, and ID4 (0x9341) commands, from the byte that 0xD9 names, and RAMRD, a byte that means
/// nothing and then red, green, and blue for each pixel in the window.
/// </para>
/// </remarks>
public sealed class St7789Display : ISpiDevice
{
    // Commands
    private const byte SWRESET = 0x01, SLPIN = 0x10, SLPOUT = 0x11, NORON = 0x13, INVOFF = 0x20, INVON = 0x21,
        DISPOFF = 0x28, DISPON = 0x29, CASET = 0x2A, RASET = 0x2B, RAMWR = 0x2C, MADCTL = 0x36, COLMOD = 0x3A,
        VSCRDEF = 0x33, VSCRSADD = 0x37, RAMRD = 0x2E, ReadPowerMode = 0x0A, ReadMadctl = 0x0B, ReadPixelFormat = 0x0C, ReadImageFormat = 0x0D,
        ReadSelfDiagnosis = 0x0F, ReadId4 = 0xD3, ReadIndex = 0xD9;

    // MADCTL bits
    private const byte MY = 0x80, MX = 0x40, MV = 0x20, ML = 0x10, BGR = 0x08;

    private readonly IDigitalPin chipSelect;
    private readonly IDigitalPin dataCommand;
    private readonly int[] frame;

    private byte command;
    private readonly List<byte> parameters = [];
    private int columnStart, columnEnd, rowStart, rowEnd;
    private int column, row;
    private int topFixedRows, scrollRows, bottomFixedRows, scrollStart;
    private bool scrolling;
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

    /// <summary>True after INVON, false after INVOFF and reset.</summary>
    public bool Inverted { get; private set; }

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

    public bool Selected => PinDrive.Low == chipSelect.Drive;

    /// <summary>The color of the pixel at (<paramref name="x"/>, <paramref name="y"/>) as the viewer sees it, as
    /// 0xRRGGBB: black while the display is off or asleep, and inverted when <see cref="Inverted"/> does not match
    /// <see cref="PanelNeedsInversion"/>.</summary>
    public int GetPixel(int x, int y)
    {
        if (!DisplayOn || Sleeping)
        {
            return 0;
        }
        int color = frame[ShownRow(MirrorRows ? Height - 1 - y : y) * Width + (MirrorColumns ? Width - 1 - x : x)];
        return Inverted == PanelNeedsInversion ? color : color ^ 0xFFFFFF;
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
    public void Reset()
    {
        command = 0;
        parameters.Clear();
        pixelBytes.Clear();
        reply.Clear();
        readIndex = 0;
        Sleeping = true;
        DisplayOn = false;
        Inverted = false;
        MemoryAccessControl = 0;
        PixelFormat = 0x66;
        columnStart = 0;
        columnEnd = Width - 1;
        rowStart = 0;
        rowEnd = Height - 1;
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
        }
        switch (value)
        {
            case SWRESET:
                Reset();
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
                Inverted = false;
                Changed?.Invoke(this);
                break;
            case INVON:
                Inverted = true;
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

    private void StartRead()
    {
        byte[]? answer = command switch
        {
            // The booster and sleep-out bits, normal mode, and display on.
            ReadPowerMode => [(byte)((Sleeping ? 0x08 : 0x98) | (DisplayOn ? 0x04 : 0))],
            ReadMadctl => [MemoryAccessControl],
            ReadPixelFormat => [(byte)(PixelFormat & 0x07)],
            ReadImageFormat => [0x00],
            ReadSelfDiagnosis => [(byte)(Sleeping ? 0x00 : 0xC0)],
            ReadId4 => [0x00, 0x00, 0x93, 0x41],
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

    private void Data(byte value)
    {
        if (reply.TryDequeue(out _))
        {
            if (RAMRD == command && 0 == reply.Count)
            {
                int color = MemoryPlace() is int place ? frame[place] : 0;
                int red = color >> 16, blue = color & 0xFF;
                if ((0 != (MemoryAccessControl & BGR)) != PanelIsBgr)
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
                    scrollStart = (parameters[0] << 8) | parameters[1];
                    scrolling = true;
                    Changed?.Invoke(this);
                }
                break;
            case MADCTL:
                MemoryAccessControl = value;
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
        if ((0 != (MemoryAccessControl & BGR)) != PanelIsBgr)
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
        if (0 != (MemoryAccessControl & MV))
        {
            (memoryColumn, memoryRow) = (memoryRow, memoryColumn);
        }
        if (0 != (MemoryAccessControl & MX))
        {
            memoryColumn = Width - 1 - memoryColumn;
        }
        if (0 != (MemoryAccessControl & MY))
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
