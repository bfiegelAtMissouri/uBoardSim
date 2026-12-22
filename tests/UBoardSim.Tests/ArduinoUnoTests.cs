// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// Runs test programs built with avr-gcc on the Arduino Uno board with the tic-tac-toe parts wired to it: a 4 x 4
/// keypad, a CD4015 shift register feeding a CD4511 latch and a 7-segment display, two LEDs, and an ST7789 screen.
/// </summary>
public class ArduinoUnoTests
{
    /// <summary>The board with its parts wired as on the tic-tac-toe board, recording what the program does.</summary>
    private sealed class TestBoard
    {
        public readonly ArduinoUno Uno = new();
        public readonly List<string> SerialLines = [];
        public readonly List<(bool ChipSelected, bool DataMode, byte Value)> ScreenBytes = [];
        public readonly List<char?> LatchedDigits = [];
        public readonly MatrixKeypad Keypad;
        public readonly SevenSegmentDisplay MoveCounter;
        public readonly Led Player1Led;
        public readonly Led Player2Led;
        public readonly St7789Display Screen;

        /// <summary>Records every SPI byte with the levels of CS and DC, as a logic analyzer on the bus would.</summary>
        private sealed class SpiRecorder(IBoard board, List<(bool, bool, byte)> bytes) : ISpiDevice
        {
            public bool Selected => true;

            public byte? Outgoing => null;

            public void Receive(byte mosi) =>
                bytes.Add((PinDrive.Low == board.Pin("D10").Drive, PinDrive.High == board.Pin("A0").Drive, mosi));
        }

        public TestBoard(string program = "board_test.hex")
        {
            Uno.LoadHex(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Programs", program)));
            Uno.Usart.OnLineTransmit = SerialLines.Add;
            IBoard board = Uno;

            Keypad = new MatrixKeypad(
                [board.Pin("D2"), board.Pin("D3"), board.Pin("D4"), board.Pin("D5")],
                [board.Pin("D6"), board.Pin("D7"), board.Pin("D8"), board.Pin("D9")],
                MatrixKeypad.TicTacToeLayout);

            // CD4015 section A: DATA A3, CLOCK A4; RESET and section B tied to GND.
            var shiftRegister = new Cd4015Section(board.Pin("A4").Signal(), board.Pin("A3").Signal(), DigitalSignal.Low());
            _ = new Cd4015Section(DigitalSignal.Low(), DigitalSignal.Low(), DigitalSignal.Low());

            // CD4511: A to D from Q1 A to Q4 A, LE on A5 with a 10 kOhm pull-up, LT and BL tied to +5 V.
            var q = shiftRegister.Q;
            var decoder = new Cd4511(q[0], q[1], q[2], q[3], board.Pin("A5").Signal(undrivenLevel: true),
                DigitalSignal.High(), DigitalSignal.High());
            MoveCounter = new SevenSegmentDisplay(decoder.Segments);
            var latch = board.Pin("A5").Signal(undrivenLevel: true);
            latch.Changed += signal =>
            {
                if (signal.Level)
                {
                    LatchedDigits.Add(MoveCounter.Digit);
                }
            };

            Player1Led = new Led(board.Pin("A1").Signal());
            Player2Led = new Led(board.Pin("A2").Signal());

            // The screen: CS on D10, DC on A0, RST tied to the board's RESET.
            board.Spi.AddDevice(new SpiRecorder(board, ScreenBytes));
            Screen = new St7789Display(board.Spi, board.Pin("D10"), board.Pin("A0"), board.ResetLine);
        }

        public void Press(char key) => Keypad.Press(key);

        public void Release() => Keypad.ReleaseAll();
    }

    [Fact(DisplayName = "Arduino Uno: a program using the USART, Timer0, sleep, GPIO, SPI, ADC, and EEPROM runs on the board")]
    public void BoardProgram()
    {
        var board = new TestBoard();
        var uno = board.Uno;

        uno.RunMilliseconds(100);
        Assert.Equal(["ready", "eeprom 0", "bandgap 225"], board.SerialLines); // 1.1 V / 5 V * 1024 = 225
        Assert.Equal(['0'], board.LatchedDigits);
        Assert.Equal('0', board.MoveCounter.Digit);

        board.Press('5');
        uno.RunMilliseconds(50);
        board.Release();
        uno.RunMilliseconds(50);
        board.Press('S');
        uno.RunMilliseconds(50);
        board.Release();
        uno.RunMilliseconds(50);

        Assert.Equal(["ready", "eeprom 0", "bandgap 225", "key 5", "key S"], board.SerialLines);
        Assert.Equal(['0', '1', '2'], board.LatchedDigits);
        Assert.Equal('2', board.MoveCounter.Digit);
        Assert.False(board.Player1Led.IsOn);
        Assert.True(board.Player2Led.IsOn);
        Assert.Equal([(true, false, (byte)0x2A), (true, true, (byte)'5'), (true, false, (byte)0x2A), (true, true, (byte)'S')],
            board.ScreenBytes);
        Assert.Equal(PinState.High, uno.GetPinState(10)); // CS released
        Assert.Equal(2, ((EepromMemoryBackend)uno.EepromBackend).Memory[0x10]);
    }

    [Fact(DisplayName = "Arduino Uno: after the reset button, the program starts again and reads the EEPROM it wrote")]
    public void ResetButtonKeepsEeprom()
    {
        var board = new TestBoard();
        var uno = board.Uno;
        uno.RunMilliseconds(100);
        board.Press('7');
        uno.RunMilliseconds(50);
        board.Release();
        uno.RunMilliseconds(50);

        board.SerialLines.Clear();
        uno.PressReset();
        Assert.Equal(0, uno.Cpu.PC);
        Assert.Equal(0x02, uno.Cpu.Data[0x54] & 0x02); // MCUSR.EXTRF
        Assert.Equal(PinState.Input, uno.GetPinState(ArduinoUno.A1)); // the pins are inputs again

        uno.RunMilliseconds(100);
        Assert.Equal(["ready", "eeprom 1", "bandgap 225"], board.SerialLines);
        Assert.Equal('1', board.LatchedDigits[^1]);
        Assert.Equal('1', board.MoveCounter.Digit);
    }

    [Fact(DisplayName = "Arduino Uno: the main loop sleeps between Timer0 overflows")]
    public void SleepsBetweenOverflows()
    {
        var uno = new TestBoard().Uno;
        uno.RunMilliseconds(100);
        long sleepingSteps = 0;
        for (int i = 0; 10_000 > i; ++i)
        {
            uno.Step();
            if (uno.Cpu.Sleeping)
            {
                ++sleepingSteps;
            }
        }
        Assert.NotEqual(0, sleepingSteps);
    }

    [Theory(DisplayName = "Arduino Uno: pin numbers map to the ATmega328P ports")]
    [InlineData(0, 0x2B, 0)]
    [InlineData(7, 0x2B, 7)]
    [InlineData(8, 0x25, 0)]
    [InlineData(13, 0x25, 5)]
    [InlineData(ArduinoUno.A0, 0x28, 0)]
    [InlineData(ArduinoUno.A5, 0x28, 5)]
    public void PinMap(int pin, int portAddress, int bit)
    {
        var uno = new ArduinoUno();
        var (port, portBit) = uno.PortPin(pin);
        Assert.Equal(portAddress, port.PortConfig.PORT);
        Assert.Equal(bit, portBit);
    }

    [Fact(DisplayName = "Arduino Uno: tft_test.hex sets up the ST7789 screen and draws in rotation 3")]
    public void ScreenProgram()
    {
        var board = new TestBoard("tft_test.hex");
        int timeoutMilliseconds = 2000;
        while (!board.SerialLines.Contains("done") && 0 < timeoutMilliseconds)
        {
            board.Uno.RunMilliseconds(50);
            timeoutMilliseconds -= 50;
        }
        Assert.Equal(["done"], board.SerialLines);

        var screen = board.Screen;
        Assert.False(screen.Sleeping);
        Assert.True(screen.DisplayOn);
        Assert.Equal(0x60, screen.MemoryAccessControl);
        Assert.Equal(320L * 240 + 10 * 5 + 1, screen.PixelsWritten);

        // Rotation 3: logical (x, y) is at (y, 319 - x) in the portrait view.
        Assert.Equal(0xFF0000, screen.GetPixel(0, 319)); // logical (0, 0)
        Assert.Equal(0xFF0000, screen.GetPixel(4, 310)); // logical (9, 4)
        Assert.Equal(0x000000, screen.GetPixel(5, 319)); // logical (0, 5)
        Assert.Equal(0x00FF00, screen.GetPixel(239, 0)); // logical (319, 239)
        Assert.Equal(0x000000, screen.GetPixel(120, 160));
    }

    [Fact(DisplayName = "Arduino Uno: the reset button resets a screen whose RST is tied to the board's RESET")]
    public void ResetLineResetsScreen()
    {
        var board = new TestBoard("tft_test.hex");
        board.Uno.RunMilliseconds(400);
        Assert.True(board.Screen.DisplayOn);
        board.Uno.PressReset();
        Assert.False(board.Screen.DisplayOn);
        Assert.True(board.Screen.Sleeping);
    }

    /// <summary>An I2C device that records the bytes written to it and answers reads from a list.</summary>
    private sealed class TestI2cDevice(byte address, params byte[] readBytes) : II2cDevice
    {
        public readonly List<string> Events = [];
        private int readIndex;

        public byte Address { get; } = address;

        public bool Connect(bool read)
        {
            Events.Add(read ? "read" : "write");
            return true;
        }

        public bool Write(byte value)
        {
            Events.Add($"0x{value:X2}");
            return true;
        }

        public byte Read(bool ack) => readBytes[readIndex++];

        public void Stop() => Events.Add("stop");
    }

    /// <summary>
    /// Master transmitter, then master receiver, at 100 kHz (TWBR = 72), with the internal pull-ups on SDA and SCL (the
    /// Uno has no pull-up resistors on them): START, SLA+W 0x22, 0x10, repeated START,
    /// SLA+R, a read with ACK into r20, a read with NACK into r21, and STOP. Each step waits for TWINT.
    /// </summary>
    internal const string I2cProgram = """
          sbi 0x08, 4         ; PORTC: the pull-ups on SDA (PC4) and SCL (PC5), as the Wire library enables them
          sbi 0x08, 5
          ldi r16, 72
          sts 0xB8, r16       ; TWBR: 100 kHz at 16 MHz
          ldi r16, 0xA4       ; TWINT | TWSTA | TWEN
          rcall command
          ldi r16, 0x44       ; SLA+W, address 0x22
          rcall send
          ldi r16, 0x10       ; register 0x10
          rcall send
          ldi r16, 0xA4       ; repeated START
          rcall command
          ldi r16, 0x45       ; SLA+R
          rcall send
          ldi r16, 0xC4       ; TWINT | TWEA | TWEN: read with ACK
          rcall command
          lds r20, 0xBB
          ldi r16, 0x84       ; TWINT | TWEN: read with NACK
          rcall command
          lds r21, 0xBB
          ldi r16, 0x94       ; TWINT | TWSTO | TWEN
          sts 0xBC, r16
        wait_stop:
          lds r16, 0xBC
          sbrc r16, 4         ; TWSTO
          rjmp wait_stop
          break
        send:
          sts 0xBB, r16
          ldi r16, 0x84
        command:
          sts 0xBC, r16
        wait:
          lds r16, 0xBC
          sbrs r16, 7         ; TWINT
          rjmp wait
          ret
        """;

    [Fact(DisplayName = "Arduino Uno: a program writes and reads an I2C device through the board's I2C bus")]
    public void I2cDevice()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram(I2cProgram);
        var uno = new ArduinoUno();
        uno.LoadProgram(MemoryMarshalBytes(program));
        var device = new TestI2cDevice(0x22, 0x5A, 0xA5);
        ((IBoard)uno).I2c.AddDevice(device);
        long start = uno.Cpu.Cycles;
        while (TestUtilities.BreakOpcode != uno.Cpu.ProgramWord(uno.Cpu.PC) && 2_000_000 > uno.Cpu.Cycles - start)
        {
            uno.Step();
        }
        Assert.Equal(["write", "0x10", "read", "stop"], device.Events);
        Assert.Equal(0x5A, uno.Cpu.Data[20]);
        Assert.Equal(0xA5, uno.Cpu.Data[21]);

        // START, SLA+W, data, START, SLA+R, two reads, and STOP at 160 cycles per bit: at least 5 * 9 + 3 bits.
        Assert.True(uno.Cpu.Cycles - start >= (5 * 9 + 3) * 160);
    }

    private static byte[] MemoryMarshalBytes(ushort[] words)
    {
        var bytes = new byte[words.Length * 2];
        for (int i = 0; words.Length > i; ++i)
        {
            bytes[2 * i] = (byte)words[i];
            bytes[2 * i + 1] = (byte)(words[i] >> 8);
        }
        return bytes;
    }

    [Fact(DisplayName = "Arduino Uno: the header pins are named D0 to D13 and A0 to A5")]
    public void PinNames()
    {
        IBoard board = new ArduinoUno();
        Assert.Equal(20, board.PinNames.Count);
        Assert.Equal("D0", board.PinNames[0]);
        Assert.Equal("A5", board.PinNames[^1]);
        Assert.Equal(PinDrive.Input, board.Pin("D13").Drive);
        Assert.Throws<ArgumentException>(() => board.Pin("D20"));
        Assert.Equal(5.0, board.LogicVolts);
    }

    [Fact(DisplayName = "Arduino Uno: power on sets PORF and the stack pointer to the end of the 2 KB SRAM")]
    public void PowerOnState()
    {
        var uno = new ArduinoUno();
        Assert.Equal(0x01, uno.Cpu.Data[0x54]);
        Assert.Equal(0x8FF, uno.Cpu.SP);
        Assert.Equal(0x20, uno.Cpu.Data[0xC0]); // UCSR0A: UDRE
        Assert.Equal(0x06, uno.Cpu.Data[0xC2]); // UCSR0C: 8 data bits
        Assert.Equal(0xF8, uno.Cpu.Data[0xB9]); // TWSR: no state
    }

    [Fact(DisplayName = "Uno: after a reset, Timer/Counter1 in phase correct PWM counts up from BOTTOM and drives OC1A (D9)")]
    public void PhaseCorrectPwmAfterReset()
    {
        // analogWrite(9, 64) as the Arduino core does it: 8-bit phase correct PWM (WGM10), COM1A1, OCR1A = 64.
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(0x24, 0x02); // DDRB: PB1 (D9) an output
        uno.Cpu.WriteData(0x81, 0x01); // TCCR1B: CS10, no prescaling
        uno.Cpu.WriteData(0x80, 0x81); // TCCR1A: COM1A1, WGM10
        uno.Cpu.WriteData(0x89, 0);
        uno.Cpu.WriteData(0x88, 64); // OCR1A
        uno.RunCycles(100);
        Assert.InRange(uno.Cpu.ReadData(0x84), 90, 110); // TCNT1 counts up from 0
        int high = 0;
        for (int sample = 0; 5100 > sample; ++sample)
        {
            uno.RunCycles(1);
            if (PinState.High == uno.GetPinState(9))
            {
                ++high;
            }
        }
        Assert.InRange(high / 5100.0, 64 / 255.0 - 0.01, 64 / 255.0 + 0.01);
    }

    [Fact(DisplayName = "Uno: an unconnected input reads its pull-up: 1 with PORTx set, 0 with PUD or without the pull-up")]
    public void UnconnectedInputReadsPullUp()
    {
        var uno = new ArduinoUno();
        Assert.False(uno.PortD.PinLevel(5));
        uno.Cpu.WriteData(0x2B, 0x20); // PORTD: the pull-up on PD5 (D5)
        Assert.True(uno.PortD.PinLevel(5));
        uno.Cpu.WriteData(0x55, 0x10); // MCUCR: PUD
        Assert.False(uno.PortD.PinLevel(5));
        uno.Cpu.WriteData(0x55, 0);
        Assert.True(uno.PortD.PinLevel(5));
        uno.SetPin(5, false); // a button to ground
        Assert.False(uno.PortD.PinLevel(5));
        uno.PortD.ReleasePin(5); // the button released and disconnected
        Assert.True(uno.PortD.PinLevel(5));
    }

    [Fact(DisplayName = "Uno: SDA and SCL have no pull-up resistors; with TWEN they read 0 until the internal pull-ups are on")]
    public void I2cLinesWithoutPullUps()
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(0xBC, 0x04); // TWCR: TWEN
        Assert.False(uno.PortC.PinLevel(4));
        Assert.False(uno.PortC.PinLevel(5));
        uno.Cpu.WriteData(0x28, 0x30); // PORTC: the pull-ups on PC4 and PC5, as the Wire library sets them
        Assert.True(uno.PortC.PinLevel(4));
        Assert.True(uno.PortC.PinLevel(5));
        uno.Cpu.WriteData(0x28, 0);
        uno.I2cBus!.PullUpResistors = true; // a module with pull-up resistors
        Assert.True(uno.PortC.PinLevel(4));
        Assert.True(uno.PortC.PinLevel(5));
    }
}

