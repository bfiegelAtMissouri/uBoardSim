// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// Tests of the parts on their own, wired to test pins and an SPI bus that belong to no simulated microcontroller:
/// the parts depend only on the board connections in UBoardSim.Components.
/// </summary>
public class PartsTests
{
    /// <summary>A header pin whose drive the test sets, as a board's microcontroller would.</summary>
    private sealed class TestPin(string name, PinDrive drive = PinDrive.Input) : IDigitalPin
    {
        private PinDrive drive = drive;

        public string Name { get; } = name;

        public PinDrive Drive
        {
            get => drive;
            set
            {
                drive = value;
                DriveChanged?.Invoke(this);
            }
        }

        /// <summary>The level last applied from outside.</summary>
        public bool? Applied { get; private set; }

        public event Action<IDigitalPin>? DriveChanged;

        public void Apply(bool high) => Applied = high;
    }

    private sealed class TestSpiBus : ISpiBus
    {
        private readonly List<ISpiDevice> devices = [];

        public void AddDevice(ISpiDevice device) => devices.Add(device);

        public void RemoveDevice(ISpiDevice device) => devices.Remove(device);

        public void Send(params byte[] bytes)
        {
            foreach (byte value in bytes)
            {
                foreach (var device in devices)
                {
                    device.Transfer(value);
                }
            }
        }
    }

    [Fact(DisplayName = "CD4015: each rising CLOCK edge shifts DATA into Q1 and each stage into the next")]
    public void Cd4015Shifts()
    {
        var clock = new DigitalSignal();
        var data = new DigitalSignal();
        var section = new Cd4015Section(clock, data, DigitalSignal.Low());
        foreach (bool bit in new[] { true, false, true, true })
        {
            data.Drive(bit);
            clock.Drive(true);
            clock.Drive(false);
        }
        // Q1 (bit 0 of Value) holds the last bit in, and Q4 (bit 3) the first.
        Assert.Equal(0b1011, section.Value);

        // A falling edge does not shift.
        data.Drive(false);
        clock.Drive(true);
        data.Drive(true);
        clock.Drive(false);
        Assert.Equal(0b0110, section.Value);
    }

    [Fact(DisplayName = "CD4015: RESET high clears the outputs and holds them clear")]
    public void Cd4015Reset()
    {
        var clock = new DigitalSignal();
        var data = DigitalSignal.High();
        var reset = new DigitalSignal();
        var section = new Cd4015Section(clock, data, reset);
        clock.Drive(true);
        clock.Drive(false);
        Assert.Equal(1, section.Value);
        reset.Drive(true);
        Assert.Equal(0, section.Value);
        clock.Drive(true);
        Assert.Equal(0, section.Value);
    }

    private static (DigitalSignal[] Bcd, DigitalSignal Latch, DigitalSignal Blank, DigitalSignal LampTest, Cd4511 Chip)
        Decoder()
    {
        DigitalSignal[] bcd = [new(), new(), new(), new()];
        var latch = new DigitalSignal();
        var blank = DigitalSignal.High();
        var lampTest = DigitalSignal.High();
        return (bcd, latch, blank, lampTest, new Cd4511(bcd[0], bcd[1], bcd[2], bcd[3], latch, blank, lampTest));
    }

    private static void SetCode(DigitalSignal[] bcd, int code)
    {
        for (int bit = 0; 4 > bit; ++bit)
        {
            bcd[bit].Drive(0 != (code & (1 << bit)));
        }
    }

    [Theory(DisplayName = "CD4511: decodes BCD 0 to 9, with 6 and 9 without tails, and blanks 10 to 15")]
    [InlineData(0, '0')]
    [InlineData(1, '1')]
    [InlineData(2, '2')]
    [InlineData(3, '3')]
    [InlineData(4, '4')]
    [InlineData(5, '5')]
    [InlineData(6, '6')]
    [InlineData(7, '7')]
    [InlineData(8, '8')]
    [InlineData(9, '9')]
    [InlineData(10, ' ')]
    [InlineData(15, ' ')]
    public void Cd4511Decodes(int code, char digit)
    {
        var (bcd, _, _, _, chip) = Decoder();
        var display = new SevenSegmentDisplay(chip.Segments);
        SetCode(bcd, code);
        Assert.Equal(digit, display.Digit);
    }

    [Fact(DisplayName = "CD4511: 6 lights c, d, e, f, and g, and 9 lights a, b, c, f, and g")]
    public void Cd4511NoTails()
    {
        var (bcd, _, _, _, chip) = Decoder();
        var display = new SevenSegmentDisplay(chip.Segments);
        SetCode(bcd, 6);
        Assert.Equal(0b1111100, display.LitSegments);
        SetCode(bcd, 9);
        Assert.Equal(0b1100111, display.LitSegments);
    }

    [Fact(DisplayName = "CD4511: LE low passes the code, the rising edge of LE stores it, and LE high holds it")]
    public void Cd4511Latch()
    {
        var (bcd, latch, _, _, chip) = Decoder();
        var display = new SevenSegmentDisplay(chip.Segments);
        SetCode(bcd, 3);
        Assert.Equal('3', display.Digit);
        latch.Drive(true);
        SetCode(bcd, 7);
        Assert.Equal('3', display.Digit);
        Assert.Equal(3, chip.LatchedCode);
        latch.Drive(false);
        Assert.Equal('7', display.Digit);
    }

    [Fact(DisplayName = "CD4511: LT low lights every segment, and BL low blanks the display")]
    public void Cd4511LampTestAndBlanking()
    {
        var (bcd, _, blank, lampTest, chip) = Decoder();
        var display = new SevenSegmentDisplay(chip.Segments);
        SetCode(bcd, 1);
        blank.Drive(false);
        Assert.Equal(' ', display.Digit);
        lampTest.Drive(false);
        Assert.Equal('8', display.Digit); // lamp test wins over blanking
    }

    [Fact(DisplayName = "LED: on while its anode is high")]
    public void LedFollowsAnode()
    {
        var pin = new TestPin("D2", PinDrive.Low);
        var led = new Led(pin.Signal());
        int changes = 0;
        led.Changed += _ => ++changes;
        Assert.False(led.IsOn);
        pin.Drive = PinDrive.High;
        Assert.True(led.IsOn);
        Assert.Equal(1, changes);
    }

    [Fact(DisplayName = "Pin signal: an input reads its pull, or the external level given for an undriven line")]
    public void PinSignalLevels()
    {
        var pin = new TestPin("D2");
        var floatingLow = pin.Signal();
        var pulledUpExternally = pin.Signal(undrivenLevel: true);
        Assert.False(floatingLow.Level);
        Assert.True(pulledUpExternally.Level);
        pin.Drive = PinDrive.InputPullUp;
        Assert.True(floatingLow.Level);
        pin.Drive = PinDrive.InputPullDown;
        Assert.False(pulledUpExternally.Level);
    }

    private static (TestPin[] Rows, TestPin[] Columns, MatrixKeypad Keypad) Keypad(PinDrive rowDrive)
    {
        TestPin[] rows = [new("R1", rowDrive), new("R2", rowDrive), new("R3", rowDrive), new("R4", rowDrive)];
        TestPin[] columns = [new("C1"), new("C2"), new("C3"), new("C4")];
        return (rows, columns, new MatrixKeypad(rows, columns, MatrixKeypad.TicTacToeLayout));
    }

    [Fact(DisplayName = "Keypad: a pressed key pulls its row low while its column is driven low (rows pulled up)")]
    public void KeypadColumnScan()
    {
        var (rows, columns, keypad) = Keypad(PinDrive.InputPullUp);
        keypad.Press('5'); // row 2, column 2
        Assert.All(rows, row => Assert.True(row.Applied));
        columns[1].Drive = PinDrive.Low;
        Assert.False(rows[1].Applied);
        Assert.True(rows[0].Applied);
        columns[1].Drive = PinDrive.Input;
        Assert.True(rows[1].Applied);
        keypad.Release('5');
        columns[1].Drive = PinDrive.Low;
        Assert.True(rows[1].Applied);
    }

    [Fact(DisplayName = "Keypad: with pull-downs on the rows and a column driven high, a pressed key pulls its row high")]
    public void KeypadActiveHighScan()
    {
        var (rows, columns, keypad) = Keypad(PinDrive.InputPullDown);
        keypad.Press('S'); // row 4, column 1
        Assert.False(rows[3].Applied);
        columns[0].Drive = PinDrive.High;
        Assert.True(rows[3].Applied);
        Assert.False(rows[0].Applied);
    }

    [Fact(DisplayName = "Keypad: two pressed keys in one column join their rows (ghosting)")]
    public void KeypadGhosting()
    {
        var (rows, columns, keypad) = Keypad(PinDrive.InputPullUp);
        keypad.Press('1'); // row 1, column 1
        keypad.Press('4'); // row 2, column 1
        keypad.Press('5'); // row 2, column 2
        columns[1].Drive = PinDrive.Low;
        Assert.False(rows[1].Applied);
        Assert.False(rows[0].Applied); // through 5, then 4, then 1
        Assert.Equal(3, keypad.PressedKeys.Count());
    }

    private static (TestSpiBus Bus, TestPin ChipSelect, TestPin DataCommand, St7789Display Screen) Screen()
    {
        var bus = new TestSpiBus();
        var chipSelect = new TestPin("D10", PinDrive.High);
        var dataCommand = new TestPin("A0", PinDrive.Low);
        return (bus, chipSelect, dataCommand, new St7789Display(bus, chipSelect, dataCommand));
    }

    private static void Command(TestSpiBus bus, TestPin dataCommand, byte command, params byte[] parameters)
    {
        dataCommand.Drive = PinDrive.Low;
        bus.Send(command);
        dataCommand.Drive = PinDrive.High;
        bus.Send(parameters);
    }

    private static void Window(TestSpiBus bus, TestPin dataCommand, int x, int y, int width, int height)
    {
        int xEnd = x + width - 1, yEnd = y + height - 1;
        Command(bus, dataCommand, 0x2A, (byte)(x >> 8), (byte)x, (byte)(xEnd >> 8), (byte)xEnd);
        Command(bus, dataCommand, 0x2B, (byte)(y >> 8), (byte)y, (byte)(yEnd >> 8), (byte)yEnd);
        Command(bus, dataCommand, 0x2C);
    }

    /// <summary>Selects the screen and turns it on as Adafruit_ST7789 does, with MADCTL <paramref name="madctl"/>.</summary>
    private static void TurnOn(TestSpiBus bus, TestPin chipSelect, TestPin dataCommand, byte madctl)
    {
        chipSelect.Drive = PinDrive.Low;
        Command(bus, dataCommand, 0x11); // SLPOUT
        Command(bus, dataCommand, 0x3A, 0x55); // COLMOD: 16 bits per pixel
        Command(bus, dataCommand, 0x21); // INVON
        Command(bus, dataCommand, 0x29); // DISPON
        Command(bus, dataCommand, 0x36, madctl);
    }

    [Fact(DisplayName = "ST7789: after reset the display is asleep and off, and shows black")]
    public void St7789ResetState()
    {
        var (_, _, _, screen) = Screen();
        Assert.True(screen.Sleeping);
        Assert.False(screen.DisplayOn);
        Assert.Equal(0x66, screen.PixelFormat);
        Assert.Equal(0, screen.GetPixel(0, 0));
    }

    [Theory(DisplayName = "ST7789: Adafruit_ST7789 rotations put the logical origin where the viewer expects")]
    [InlineData(0xC0, 0, 0)] // rotation 0 (MX, MY): top left, portrait
    [InlineData(0xA0, 239, 0)] // rotation 1 (MY, MV): top right of the portrait view
    [InlineData(0x00, 239, 319)] // rotation 2: bottom right (upside down)
    [InlineData(0x60, 0, 319)] // rotation 3 (MX, MV): bottom left of the portrait view
    public void St7789Rotations(byte madctl, int viewX, int viewY)
    {
        var (bus, chipSelect, dataCommand, screen) = Screen();
        TurnOn(bus, chipSelect, dataCommand, madctl);
        Window(bus, dataCommand, 0, 0, 1, 1);
        bus.Send(0xF8, 0x00); // red
        Assert.Equal(0xFF0000, screen.GetPixel(viewX, viewY));
        Assert.Equal(1, screen.PixelsWritten);
    }

    [Fact(DisplayName = "ST7789: pixels fill the window left to right, then top to bottom, and wrap")]
    public void St7789WindowOrder()
    {
        var (bus, chipSelect, dataCommand, screen) = Screen();
        TurnOn(bus, chipSelect, dataCommand, 0xC0);
        Window(bus, dataCommand, 10, 20, 2, 2);
        bus.Send(0xF8, 0x00, 0x07, 0xE0, 0x00, 0x1F, 0xFF, 0xFF, 0x00, 0x00); // red, green, blue, white, black
        Assert.Equal(0x000000, screen.GetPixel(10, 20)); // the fifth pixel wraps to the window start
        Assert.Equal(0x00FF00, screen.GetPixel(11, 20));
        Assert.Equal(0x0000FF, screen.GetPixel(10, 21));
        Assert.Equal(0xFFFFFF, screen.GetPixel(11, 21));
    }

    [Fact(DisplayName = "ST7789: 18-bit color, BGR order, and inversion")]
    public void St7789ColorModes()
    {
        var (bus, chipSelect, dataCommand, screen) = Screen();
        TurnOn(bus, chipSelect, dataCommand, 0xC0 | 0x08); // BGR
        Command(bus, dataCommand, 0x3A, 0x66); // 18 bits per pixel
        Window(bus, dataCommand, 0, 0, 1, 1);
        bus.Send(0xFC, 0x00, 0x00); // red in the first byte, which BGR order makes blue
        Assert.Equal(0x0000FF, screen.GetPixel(0, 0));
        Command(bus, dataCommand, 0x20); // INVOFF: this panel then shows inverted colors
        Assert.Equal(0xFFFF00, screen.GetPixel(0, 0));
    }

    [Fact(DisplayName = "ST7789: LCMCTRL's bits reverse MADCTL's and INVON's, so CircuitPython's 0x0C with MADCTL's BGR bit shows red as red, until a reset")]
    public void St7789LcmControl()
    {
        var (bus, chipSelect, dataCommand, screen) = Screen();
        int Red(byte control, byte madctl)
        {
            Command(bus, dataCommand, 0xC0, control);
            Command(bus, dataCommand, 0x36, madctl);
            Window(bus, dataCommand, 0, 0, 1, 1);
            bus.Send(0xF8, 0x00);
            return screen.GetPixel(0, 0);
        }
        TurnOn(bus, chipSelect, dataCommand, 0xC0);
        Assert.Equal(0xFF0000, Red(0x2C, 0xC0)); // the value after a reset
        Assert.Equal(0x0000FF, Red(0x2C, 0xC8));
        Assert.Equal(0xFF0000, Red(0x0C, 0xC8));
        Assert.Equal(0x0000FF, Red(0x0C, 0xC0));
        Assert.Equal(0x00FFFF, Red(0x3C, 0xC0)); // XINV
        Assert.Equal(0xFF0000, Red(0x64, 0x00)); // XMY and XMX for MADCTL's MY and MX
        Command(bus, dataCommand, 0x01); // SWRESET
        TurnOn(bus, chipSelect, dataCommand, 0xC0);
        Window(bus, dataCommand, 0, 0, 1, 1);
        bus.Send(0xF8, 0x00);
        Assert.Equal(0xFF0000, screen.GetPixel(0, 0));
    }

    [Fact(DisplayName = "ST7789: bytes are ignored while CS is high, and SWRESET and the reset line restore the reset state")]
    public void St7789SelectAndReset()
    {
        var bus = new TestSpiBus();
        var chipSelect = new TestPin("D10", PinDrive.High);
        var dataCommand = new TestPin("A0", PinDrive.Low);
        var resetLine = new DigitalSignal(true);
        var screen = new St7789Display(bus, chipSelect, dataCommand, resetLine);
        bus.Send(0x11); // SLPOUT, not selected
        Assert.True(screen.Sleeping);

        TurnOn(bus, chipSelect, dataCommand, 0xC0);
        Assert.False(screen.Sleeping);
        Command(bus, dataCommand, 0x01); // SWRESET
        Assert.True(screen.Sleeping);

        TurnOn(bus, chipSelect, dataCommand, 0xC0);
        resetLine.Drive(false);
        resetLine.Drive(true);
        Assert.True(screen.Sleeping);
        Assert.False(screen.DisplayOn);
    }
}
