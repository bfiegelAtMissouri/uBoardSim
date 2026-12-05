// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Sitronix ST7789V datasheet, system function commands (SWRESET, SLPIN, SLPOUT, NORON, INVOFF, INVON,
// DISPOFF, DISPON, CASET, RASET, RAMWR, MADCTL, COLMOD) and their reset values.

namespace UBoardSim.Components;

/// <summary>
/// A TFT display module with an ST7789V controller on a write-only SPI connection (240 x 320 by default): chip
/// select and data/command pins, the commands that set up the display and write pixels, and the frame memory.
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
/// </remarks>
public sealed class St7789Display : ISpiDevice
{
    // Commands
    private const byte SWRESET = 0x01, SLPIN = 0x10, SLPOUT = 0x11, NORON = 0x13, INVOFF = 0x20, INVON = 0x21,
        DISPOFF = 0x28, DISPON = 0x29, CASET = 0x2A, RASET = 0x2B, RAMWR = 0x2C, MADCTL = 0x36, COLMOD = 0x3A;

    // MADCTL bits
    private const byte MY = 0x80, MX = 0x40, MV = 0x20, BGR = 0x08;

    private readonly IDigitalPin chipSelect;
    private readonly IDigitalPin dataCommand;
    private readonly int[] frame;

    private byte command;
    private readonly List<byte> parameters = [];
    private int columnStart, columnEnd, rowStart, rowEnd;
    private int column, row;
    private readonly List<byte> pixelBytes = [];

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
    public St7789Display(ISpiBus spi, IDigitalPin chipSelect, IDigitalPin dataCommand, DigitalSignal? reset = null,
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
        spi.AddDevice(this);
    }

    private bool Selected => PinDrive.Low == chipSelect.Drive;

    /// <summary>The color of the pixel at (<paramref name="x"/>, <paramref name="y"/>) as the viewer sees it, as
    /// 0xRRGGBB: black while the display is off or asleep, and inverted when <see cref="Inverted"/> does not match
    /// <see cref="PanelNeedsInversion"/>.</summary>
    public int GetPixel(int x, int y)
    {
        if (!DisplayOn || Sleeping)
        {
            return 0;
        }
        int color = frame[(MirrorRows ? Height - 1 - y : y) * Width + (MirrorColumns ? Width - 1 - x : x)];
        return Inverted == PanelNeedsInversion ? color : color ^ 0xFFFFFF;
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
        Sleeping = true;
        DisplayOn = false;
        Inverted = false;
        MemoryAccessControl = 0;
        PixelFormat = 0x66;
        columnStart = 0;
        columnEnd = Width - 1;
        rowStart = 0;
        rowEnd = Height - 1;
        Changed?.Invoke(this);
    }

    public byte? Transfer(byte mosi)
    {
        if (!Selected)
        {
            return null;
        }
        if (PinDrive.High != dataCommand.Drive)
        {
            StartCommand(mosi);
        }
        else
        {
            Data(mosi);
        }
        return 0xFF; // write only: MISO is not driven
    }

    private void StartCommand(byte value)
    {
        RaisePixelsChanged();
        command = value;
        parameters.Clear();
        pixelBytes.Clear();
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

    private void Data(byte value)
    {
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
            case MADCTL:
                MemoryAccessControl = value;
                break;
            case COLMOD:
                PixelFormat = value;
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

        // The address counters run in the window that CASET and RASET set; MADCTL maps them to memory.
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
        if (0 <= memoryColumn && Width > memoryColumn && 0 <= memoryRow && Height > memoryRow)
        {
            frame[memoryRow * Width + memoryColumn] = (red << 16) | (green << 8) | blue;
        }
        ++PixelsWritten;

        if (columnEnd > column)
        {
            ++column;
        }
        else
        {
            column = columnStart;
            row = rowEnd > row ? row + 1 : rowStart;
        }
        pixelsPending = true;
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
