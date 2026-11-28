// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using ATMegaSim.Core.Boards;
using ATMegaSim.Core.Peripherals;

namespace ATMegaSim.Tests;

/// <summary>
/// Runs tests/Programs/board_test.hex (built with avr-gcc from board_test.c) on the Arduino Uno board, with test
/// models of a 4 x 4 keypad, a CD4015 shift register feeding a CD4511 latch, two LEDs, and an SPI screen.
/// </summary>
public class ArduinoUnoTests
{
    private static readonly int[] RowPins = [2, 3, 4, 5];
    private static readonly int[] ColumnPins = [6, 7, 8, 9];

    private static readonly char[,] KeyChars =
    {
        { '1', '2', '3', 'A' },
        { '4', '5', '6', 'B' },
        { '7', '8', '9', 'C' },
        { 'S', '0', 'X', 'D' },
    };

    /// <summary>The board with its parts, recording what the program does with them.</summary>
    private sealed class TestBoard
    {
        public readonly ArduinoUno Uno = new();
        public readonly List<string> SerialLines = [];
        public readonly List<(bool ChipSelected, bool DataMode, byte Value)> ScreenBytes = [];
        public readonly List<int> LatchedDigits = [];

        /// <summary>The pressed key as (row, column), or null.</summary>
        public (int Row, int Column)? PressedKey;

        /// <summary>The CD4015 section A outputs: Q1 in bit 0 to Q4 in bit 3.</summary>
        private int shiftRegister;
        private bool lastClock;
        private bool lastLatch = true;

        public TestBoard()
        {
            Uno.LoadHex(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Programs", "board_test.hex")));
            Uno.Usart.OnLineTransmit = SerialLines.Add;
            Uno.Spi.OnTransfer = value =>
            {
                ScreenBytes.Add((PinState.Low == Uno.GetPinState(10), PinState.High == Uno.GetPinState(ArduinoUno.A0), value));
                return 0;
            };
            Uno.PortD.AddListener((_, _) => UpdateKeypad());
            Uno.PortB.AddListener((_, _) => UpdateKeypad());
            Uno.PortC.AddListener((_, _) => UpdateCounter());
            UpdateKeypad();
        }

        public void UpdateKeypad()
        {
            for (int row = 0; 4 > row; ++row)
            {
                bool low = PressedKey is var (pressedRow, pressedColumn) && row == pressedRow
                    && PinState.Low == Uno.GetPinState(ColumnPins[pressedColumn]);
                Uno.SetPin(RowPins[row], !low);
            }
        }

        private void UpdateCounter()
        {
            bool clock = PinState.High == Uno.GetPinState(ArduinoUno.A4);
            bool latch = PinState.Low != Uno.GetPinState(ArduinoUno.A5); // 10 kΩ pull-up to +5 V
            if (clock && !lastClock)
            {
                int data = PinState.High == Uno.GetPinState(ArduinoUno.A3) ? 1 : 0;
                shiftRegister = ((shiftRegister << 1) | data) & 0x0F;
            }
            if (latch && !lastLatch)
            {
                LatchedDigits.Add(shiftRegister);
            }
            lastClock = clock;
            lastLatch = latch;
        }

        public void Press(char key)
        {
            for (int row = 0; 4 > row; ++row)
            {
                for (int column = 0; 4 > column; ++column)
                {
                    if (key == KeyChars[row, column])
                    {
                        PressedKey = (row, column);
                    }
                }
            }
            UpdateKeypad();
        }

        public void Release()
        {
            PressedKey = null;
            UpdateKeypad();
        }
    }

    [Fact(DisplayName = "Arduino Uno: a program using the USART, Timer0, sleep, GPIO, SPI, ADC, and EEPROM runs on the board")]
    public void BoardProgram()
    {
        var board = new TestBoard();
        var uno = board.Uno;

        uno.RunMilliseconds(100);
        Assert.Equal(["ready", "eeprom 0", "bandgap 225"], board.SerialLines); // 1.1 V / 5 V * 1024 = 225
        Assert.Equal([0], board.LatchedDigits);

        board.Press('5');
        uno.RunMilliseconds(50);
        board.Release();
        uno.RunMilliseconds(50);
        board.Press('S');
        uno.RunMilliseconds(50);
        board.Release();
        uno.RunMilliseconds(50);

        Assert.Equal(["ready", "eeprom 0", "bandgap 225", "key 5", "key S"], board.SerialLines);
        Assert.Equal([0, 1, 2], board.LatchedDigits);
        Assert.Equal(PinState.Low, uno.GetPinState(ArduinoUno.A1)); // player 1 LED
        Assert.Equal(PinState.High, uno.GetPinState(ArduinoUno.A2)); // player 2 LED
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
        Assert.Equal(1, board.LatchedDigits[^1]);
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
}
