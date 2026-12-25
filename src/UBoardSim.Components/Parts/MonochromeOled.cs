// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A monochrome OLED controller on I2C (<see cref="Ssd1306"/>, <see cref="Sh1107"/>). After its address, each transfer
/// starts with a control byte: bit 6 (D/C) chooses commands or display data, and bit 7 (Co) set means only the next
/// byte follows before another control byte. The display RAM is pages of 8 rows; a byte of data sets one column of a
/// page, bit 0 the top row.
/// </summary>
public abstract class MonochromeOled : II2cDevice
{
    private readonly List<byte> pending = [];
    private bool expectControl, data, single;

    protected MonochromeOled(int width, int height, byte address)
    {
        Width = width;
        Height = height;
        Address = address;
        Ram = new byte[height / 8, width];
        MultiplexRows = height;
    }

    public byte Address { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The display RAM, by page and column.</summary>
    protected byte[,] Ram { get; }

    public bool DisplayOn { get; protected set; }

    public bool Inverted { get; protected set; }

    /// <summary>All pixels on, whatever the RAM holds (command 0xA5).</summary>
    public bool EntireOn { get; protected set; }

    public int Contrast { get; protected set; } = ResetContrast;

    /// <summary>The contrast after a reset, of both controllers.</summary>
    private const int ResetContrast = 0x7F;

    /// <summary>Segment remap (command 0xA1): column addresses run the other way across the glass.</summary>
    public bool SegmentRemap { get; protected set; }

    /// <summary>COM scan reversed (command 0xC8): rows run the other way down the glass.</summary>
    public bool ComReversed { get; protected set; }

    /// <summary>True when the module's glass shows upright with segment remap and COM scan reversed (as the common
    /// SSD1306 modules); false when it shows upright with neither.</summary>
    protected abstract bool UprightWhenRemapped { get; }

    /// <summary>The RAM row shown on the first row (display start line).</summary>
    public int StartLine { get; protected set; }

    /// <summary>How many rows the controller scans (the multiplex ratio).</summary>
    public int MultiplexRows { get; protected set; }

    /// <summary>Which of the scanned rows the first row line (COM0) shows (display offset).</summary>
    public int DisplayOffset { get; protected set; }

    /// <summary>The RAM row that scanned row <paramref name="row"/> shows.</summary>
    protected virtual int RamRow(int row) => (row + StartLine) % Height;

    /// <summary>Raised after display data or a command that changes what shows.</summary>
    public event Action? Changed;

    protected void OnChanged() => Changed?.Invoke();

    public bool Connect(bool read)
    {
        expectControl = true;
        return !read;
    }

    public bool Write(byte value)
    {
        if (expectControl)
        {
            single = 0 != (value & 0x80);
            data = 0 != (value & 0x40);
            expectControl = false;
            return true;
        }
        if (data)
        {
            WriteData(value);
            Changed?.Invoke();
        }
        else
        {
            pending.Add(value);
            if (ArgumentCount(pending[0]) < pending.Count)
            {
                Command(pending);
                pending.Clear();
                Changed?.Invoke();
            }
        }
        if (single)
        {
            expectControl = true;
        }
        return true;
    }

    public byte Read(bool ack) => 0;

    public void Stop() => expectControl = true;

    /// <summary>The controller's reset at power-on: the display off and the settings at their reset values. The display RAM,
    /// which holds anything on a real one then, is kept.</summary>
    public void PowerOn()
    {
        pending.Clear();
        expectControl = data = single = false;
        DisplayOn = Inverted = EntireOn = SegmentRemap = ComReversed = false;
        Contrast = ResetContrast;
        StartLine = DisplayOffset = 0;
        MultiplexRows = Height;
        ResetAddressing();
        Changed?.Invoke();
    }

    /// <summary>The glass goes dark.</summary>
    public void PowerOff() => PowerOn();

    /// <summary>Puts the addressing, and what only this controller has, at the reset values.</summary>
    protected abstract void ResetAddressing();

    /// <summary>How many argument bytes follow a command's first byte.</summary>
    protected abstract int ArgumentCount(byte command);

    /// <summary>Carries out a command: its first byte and its arguments.</summary>
    protected abstract void Command(IReadOnlyList<byte> bytes);

    protected abstract void WriteData(byte value);

    /// <summary>True when the pixel at x (from the left) and y (from the top) of the glass is lit.</summary>
    public bool Pixel(int x, int y)
    {
        if (!DisplayOn)
        {
            return false;
        }
        int column = SegmentRemap == UprightWhenRemapped ? x : Width - 1 - x;
        // The row line at y, and the scanned row it shows; a line past the multiplex ratio stays dark.
        int line = UprightWhenRemapped ? Height - 1 - y : y;
        int scanned = ((ComReversed ? MultiplexRows - 1 - line : line) + DisplayOffset + Height) % Height;
        if (MultiplexRows <= scanned)
        {
            return false;
        }
        if (EntireOn)
        {
            return true;
        }
        int row = RamRow(scanned);
        bool on = 0 != (Ram[row / 8, column] >> (row % 8) & 1);
        return on != Inverted;
    }

    /// <summary>The page and column a byte of display data at <paramref name="page"/> and <paramref name="column"/>
    /// sets.</summary>
    protected void Store(int page, int column, byte value)
    {
        if (0 <= page && Height / 8 > page && 0 <= column && Width > column)
        {
            Ram[page, column] = value;
        }
    }
}

/// <summary>
/// An SSD1306 128x64 OLED controller (Solomon Systech) on I2C, address 0x3C (0x3D with SA0 high). Modeled: display on
/// and off, contrast, normal and inverse display, entire display on, the three addressing modes (page, horizontal,
/// vertical) with the column and page address ranges, the page-mode page and column commands, display start line,
/// display offset, multiplex ratio, segment remap, COM scan direction, continuous scrolling, and the other setup
/// commands as accepted. As on the common modules, the glass shows upright with segment remap and reversed COM scan
/// (commands 0xA1 and 0xC8), as Adafruit's and U8g2's libraries set them.
/// <para>
/// A scroll step moves the pages set by a column in the display RAM, and with the vertical commands also moves the rows
/// of the scroll area up by the offset set. The steps are 2 to 256 frames apart, a frame being the multiplex ratio times
/// the display clocks a row (the two pre-charge phases and 50), times the clock divider, at the data sheet's typical
/// 370 kHz. The data sheet gives no frequency for the other oscillator settings, so 0xD5's upper half changes nothing.
/// It says only that the RAM needs to be written again after 0x2E stops the scrolling: here the columns stay where they
/// are and the rows go back.
/// </para>
/// </summary>
/// <param name="now">The time in seconds; without it, the display does not scroll.</param>
public sealed class Ssd1306(byte address = 0x3C, Func<double>? now = null) : MonochromeOled(128, 64, address), ISelfTimedPart
{
    private const double OscillatorHertz = 370_000;

    /// <summary>The frames between scroll steps, by the interval's code.</summary>
    private static readonly int[] ScrollFrames = [5, 64, 128, 256, 3, 4, 25, 2];

    private int clockDivider = 1, prechargeClocks = 4;
    private int scrollColumns, scrollRows, scrollStartPage, scrollEndPage, scrollInterval;
    private int fixedRows, scrollAreaRows = 64, scrolledRows;

    protected override bool UprightWhenRemapped => true;

    public double NextChange { get; private set; } = double.PositiveInfinity;

    private double ScrollSeconds => ScrollFrames[scrollInterval] * (prechargeClocks + 50.0) * clockDivider * MultiplexRows
        / OscillatorHertz;

    /// <summary>Takes the scroll steps due by now.</summary>
    public void Update()
    {
        bool moved = false;
        // A nanosecond covers the rounding of a timer's time.
        while (null != now && NextChange <= now() + 1e-9)
        {
            NextChange += ScrollSeconds;
            Scroll();
            moved = true;
        }
        if (moved)
        {
            OnChanged();
        }
    }

    private void Scroll()
    {
        var before = new byte[Width];
        for (int scrolled = scrollStartPage; scrollEndPage >= scrolled; ++scrolled)
        {
            for (int i = 0; Width > i; ++i)
            {
                before[i] = Ram[scrolled, i];
            }
            for (int i = 0; Width > i; ++i)
            {
                Ram[scrolled, (i + scrollColumns + Width) % Width] = before[i];
            }
        }
        scrolledRows = 0 < scrollAreaRows ? (scrolledRows + scrollRows) % scrollAreaRows : 0;
    }

    protected override int RamRow(int row)
    {
        int shown = base.RamRow(row), inArea = shown - fixedRows;
        return 0 <= inArea && scrollAreaRows > inArea
            ? (fixedRows + (inArea + scrolledRows) % scrollAreaRows) % Height
            : shown;
    }

    private int mode = 2;
    private int column, page;
    private int columnStart, columnEnd = 127, pageStart, pageEnd = 7;

    protected override int ArgumentCount(byte command) => command switch
    {
        0x20 or 0x81 or 0x8D or 0xA8 or 0xD3 or 0xD5 or 0xD9 or 0xDA or 0xDB => 1,
        0x21 or 0x22 or 0xA3 => 2,
        0x29 or 0x2A => 5,
        0x26 or 0x27 => 6,
        _ => 0,
    };

    protected override void ResetAddressing()
    {
        (mode, column, page) = (2, 0, 0);
        (columnStart, columnEnd, pageStart, pageEnd) = (0, 127, 0, 7);
        (clockDivider, prechargeClocks) = (1, 4);
        (scrollColumns, scrollRows, scrollStartPage, scrollEndPage, scrollInterval) = (0, 0, 0, 0, 0);
        (fixedRows, scrollAreaRows, scrolledRows) = (0, 64, 0);
        NextChange = double.PositiveInfinity;
    }

    protected override void Command(IReadOnlyList<byte> bytes)
    {
        byte command = bytes[0];
        switch (command)
        {
            case 0x20:
                mode = bytes[1] & 3;
                break;
            case 0x21:
                columnStart = bytes[1] & 0x7F;
                columnEnd = bytes[2] & 0x7F;
                column = columnStart;
                break;
            case 0x22:
                pageStart = bytes[1] & 7;
                pageEnd = bytes[2] & 7;
                page = pageStart;
                break;
            case 0x26 or 0x27 or 0x29 or 0x2A:
                scrollColumns = command is 0x26 or 0x29 ? 1 : -1;
                scrollStartPage = bytes[2] & 7;
                scrollInterval = bytes[3] & 7;
                scrollEndPage = bytes[4] & 7;
                scrollRows = command is 0x29 or 0x2A ? bytes[5] & 0x3F : 0;
                break;
            case 0x2E:
                NextChange = double.PositiveInfinity;
                scrolledRows = 0;
                break;
            case 0x2F:
                NextChange = null == now ? double.PositiveInfinity : now() + ScrollSeconds;
                break;
            case 0xA3:
                fixedRows = bytes[1] & 0x3F;
                scrollAreaRows = Math.Min(bytes[2] & 0x7F, Height);
                break;
            case 0xA8:
                // 16 to 64 rows; the smaller settings are invalid.
                if (15 <= (bytes[1] & 0x3F)) MultiplexRows = (bytes[1] & 0x3F) + 1;
                break;
            case 0xD3:
                DisplayOffset = bytes[1] & 0x3F;
                break;
            case 0xD5:
                clockDivider = (bytes[1] & 0x0F) + 1;
                break;
            case 0xD9:
                prechargeClocks = (bytes[1] & 0x0F) + (bytes[1] >> 4);
                break;
            case 0x81:
                Contrast = bytes[1];
                break;
            case 0xA0 or 0xA1:
                SegmentRemap = 0xA1 == command;
                break;
            case 0xA4 or 0xA5:
                EntireOn = 0xA5 == command;
                break;
            case 0xA6 or 0xA7:
                Inverted = 0xA7 == command;
                break;
            case 0xAE or 0xAF:
                DisplayOn = 0xAF == command;
                break;
            case 0xC0 or 0xC8:
                ComReversed = 0xC8 == command;
                break;
            case >= 0xB0 and <= 0xB7:
                page = command & 7;
                break;
            case >= 0x40 and <= 0x7F:
                StartLine = command & 0x3F;
                break;
            case <= 0x0F:
                column = (column & 0x70) | command;
                break;
            case >= 0x10 and <= 0x17:
                column = (column & 0x0F) | (command & 7) << 4;
                break;
        }
    }

    protected override void WriteData(byte value)
    {
        Store(page, column, value);
        switch (mode)
        {
            case 0:
                if (columnEnd <= column)
                {
                    column = columnStart;
                    page = pageEnd <= page ? pageStart : page + 1;
                }
                else
                {
                    ++column;
                }
                break;
            case 1:
                if (pageEnd <= page)
                {
                    page = pageStart;
                    column = columnEnd <= column ? columnStart : column + 1;
                }
                else
                {
                    ++page;
                }
                break;
            default:
                // Page addressing: the column advances and wraps to 0 within the page.
                column = (column + 1) & 0x7F;
                break;
        }
    }
}

/// <summary>
/// An SH1107 128x128 OLED controller (Sino Wealth) on I2C, address 0x3C (0x3D with SA0 high), as on the Grove 1.12"
/// OLED. Its display RAM is 16 pages of 128 columns. Modeled: display on and off, contrast, normal and inverse display,
/// entire display on, page and vertical addressing modes, the page (0xB0 to 0xBF) and column (0x00 to 0x0F, 0x10 to
/// 0x17) commands, display start line (0xDC), segment remap, COM scan direction, and the other setup commands as
/// accepted. The glass shows upright without segment remap and COM reversal (commands 0xA0 and 0xC0). Display offset
/// (0xD3) and multiplex ratio (0xA8) are taken to work as the SSD1306's do.
/// </summary>
public sealed class Sh1107(byte address = 0x3C) : MonochromeOled(128, 128, address)
{
    protected override bool UprightWhenRemapped => false;

    private bool vertical;
    private int column, page;

    protected override int ArgumentCount(byte command) => command switch
    {
        0x81 or 0xA8 or 0xAD or 0xD3 or 0xD5 or 0xD9 or 0xDB or 0xDC => 1,
        _ => 0,
    };

    protected override void ResetAddressing() => (vertical, column, page) = (false, 0, 0);

    protected override void Command(IReadOnlyList<byte> bytes)
    {
        byte command = bytes[0];
        switch (command)
        {
            case 0x20 or 0x21:
                vertical = 0x21 == command;
                break;
            case 0x81:
                Contrast = bytes[1];
                break;
            case 0xA0 or 0xA1:
                SegmentRemap = 0xA1 == command;
                break;
            case 0xA4 or 0xA5:
                EntireOn = 0xA5 == command;
                break;
            case 0xA6 or 0xA7:
                Inverted = 0xA7 == command;
                break;
            case 0xAE or 0xAF:
                DisplayOn = 0xAF == command;
                break;
            case 0xC0 or 0xC8:
                ComReversed = 0xC8 == command;
                break;
            case 0xA8:
                MultiplexRows = (bytes[1] & 0x7F) + 1;
                break;
            case 0xD3:
                DisplayOffset = bytes[1] & 0x7F;
                break;
            case 0xDC:
                StartLine = bytes[1] & 0x7F;
                break;
            case >= 0xB0 and <= 0xBF:
                page = command & 0x0F;
                break;
            case <= 0x0F:
                column = (column & 0x70) | command;
                break;
            case >= 0x10 and <= 0x17:
                column = (column & 0x0F) | (command & 7) << 4;
                break;
        }
    }

    protected override void WriteData(byte value)
    {
        Store(page, column, value);
        if (vertical)
        {
            page = (page + 1) & 0x0F;
        }
        else
        {
            column = (column + 1) & 0x7F;
        }
    }
}
