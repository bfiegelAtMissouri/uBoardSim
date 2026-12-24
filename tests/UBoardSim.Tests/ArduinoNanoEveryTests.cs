// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Arduino's schematic of the Nano Every (NANOEveryV3.0).

using UBoardSim.Components;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Tests;

/// <summary>
/// The Arduino Nano Every: its header pins, fuses, reset button, and USB serial port with short assembly programs, and Arduino's
/// core with the sketch tests/Sketches/NanoEveryCheck. The sketch's HEX file contains Arduino core code and is not part of this
/// repository: build it with <c>BOARD=nano-every tools/build_arduino_sketch.sh ArduinoCore-megaavr
/// tests/Sketches/NanoEveryCheck/NanoEveryCheck.ino build ArduinoCore-megaavr/libraries/EEPROM/src</c> and set the environment
/// variable UBOARDSIM_NANO_EVERY_SKETCH_HEX to its path. Without it, the sketch's tests are skipped.
/// </summary>
public class ArduinoNanoEveryTests
{
    public const string HexVariable = "UBOARDSIM_NANO_EVERY_SKETCH_HEX";

    /// <summary>An ADC reading of the supply voltage, and that voltage.</summary>
    private const double FullScale = 1023, SupplyVolts = 5;

    private static ArduinoNanoEvery Assembled(string source)
    {
        var board = new ArduinoNanoEvery();
        XtTestChip.Assemble(board.Chip, source);
        board.Chip.PowerOn();
        return board;
    }

    [Fact(DisplayName = "Nano Every: the header has the Nano's pins, on the ATmega4809's pins of Arduino's schematic")]
    public void HeaderPins()
    {
        var board = new ArduinoNanoEvery();
        string PinsOf(string name) => string.Join(" ", board.Pins[name].ChipPins.Select(pin => pin.Name));
        string[] digital = ["PC5", "PC4", "PA0", "PF5", "PC6", "PB2", "PF4", "PA1", "PE3", "PB0", "PB1", "PE0", "PE1", "PE2"];
        for (int pin = 0; digital.Length > pin; ++pin) Assert.Equal(digital[pin], PinsOf($"D{pin}"));
        string[] analog = ["PD3", "PD2", "PD1", "PD0", "PF2 PA2", "PF3 PA3", "PD4", "PD5"];
        for (int pin = 0; analog.Length > pin; ++pin) Assert.Equal(analog[pin], PinsOf($"A{pin}"));
        Assert.Equal("PD7", PinsOf("AREF"));
        Assert.Equal(23, ArduinoNanoEvery.PinNames.Count);
    }

    [Fact(DisplayName = "Nano Every: Arduino's fuses give the 16 MHz oscillator, divided by 6 until the program changes it")]
    public void Oscillator()
    {
        var board = Assembled("ldi r16, 0xD8\n out 0x34, r16\n sts 0x0061, r1\n here: rjmp here");
        Assert.Equal(16e6 / 6, board.Chip.Clock.Frequency, 1.0);
        board.Chip.RunMilliseconds(100);
        Assert.Equal(16e6, board.Chip.Clock.Frequency, 1.0);
    }

    [Fact(DisplayName = "Nano Every: the two chip pins of A4 read each other's level, and one pulling low has it over the other")]
    public void JoinedPins()
    {
        // PA2 (A4) low; PF2 with its pull-up.
        var board = Assembled("ldi r16, 0x04\n sts 0x0401, r16\n ldi r16, 0x08\n sts 0x04B2, r16\n here: rjmp here");
        board.Chip.RunMilliseconds(100);
        Assert.Equal(PinDrive.Low, board.Pins["A4"].Drive);
        Assert.False(board.Pins["A4"].Level);
        Assert.False(board.Chip.Pin("PF2").Input);
        // PA2 is an input again: PF2's pull-up holds both.
        board.Chip.Ports[0].Pins[2].MakeInput();
        Assert.Equal(PinDrive.InputPullUp, board.Pins["A4"].Drive);
        Assert.True(board.Chip.Pin("PA2").Input);
        board.Pins["A4"].Apply(false);
        Assert.False(board.Chip.Pin("PA2").Input);
        Assert.False(board.Chip.Pin("PF2").Input);
    }

    [Fact(DisplayName = "Nano Every: the reset button starts the program again, and a wire can hold RESET low")]
    public void Reset()
    {
        var board = Assembled("ldi r16, 0x04\n sts 0x0481, r16\n here: rjmp here"); // D13 low
        var led = board.Pins["D13"];
        board.Chip.RunMilliseconds(100);
        Assert.Equal(PinDrive.Low, led.Drive);
        board.PressReset();
        Assert.Equal(PinDrive.Input, led.Drive);
        board.Chip.RunMilliseconds(1);
        Assert.Equal(PinDrive.Low, led.Drive);
        board.HoldReset(true);
        board.PressReset();
        board.Chip.RunMilliseconds(1);
        Assert.Equal(PinDrive.Input, led.Drive);
        board.HoldReset(false);
        board.Chip.RunMilliseconds(1);
        Assert.Equal(PinDrive.Low, led.Drive);
    }

    [Fact(DisplayName = "XtChip: what is outside keeps its times through a reset and a change of the clock")]
    public void OutsideTimes()
    {
        var chip = new Atmega4809();
        XtTestChip.Assemble(chip, "ldi r16, 0xD8\n out 0x34, r16\n sts 0x0061, r1\n here: rjmp here");
        chip.PowerOn();
        var times = new List<double>();
        foreach (double milliseconds in new[] { 90.0, 10.0, 200.0 })
        {
            chip.Schedule(milliseconds / 1000, () => times.Add(Math.Round(chip.TimeSeconds * 1000, 3)));
        }
        chip.RunMilliseconds(70);
        chip.Reset(XtResetCause.External);
        chip.RunMilliseconds(200);
        Assert.Equal([10, 90, 200], times);
    }

    private sealed class Sketch
    {
        public required ArduinoNanoEvery Board { get; init; }

        public required SerialTerminal Usb { get; init; }

        public List<string> Lines { get; } = [];

        /// <summary>Sends a command on Serial and returns the line the sketch answers with.</summary>
        public string Command(char command)
        {
            Lines.Clear();
            Usb.Send((byte)command);
            for (int wait = 0; 0 == Lines.Count && 100 > wait; ++wait)
            {
                Board.Chip.RunMilliseconds(1);
            }
            return Assert.Single(Lines);
        }
    }

    private static Sketch Start()
    {
        string? path = Environment.GetEnvironmentVariable(HexVariable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{HexVariable} does not name a built HEX file.");
        var board = new ArduinoNanoEvery();
        board.Chip.LoadHex(File.ReadAllText(path!));
        board.Chip.PowerOn();
        var sketch = new Sketch { Board = board, Usb = new SerialTerminal(board.Chip, board.UsbTx, board.UsbRx, 115200) };
        sketch.Usb.LineReceived += sketch.Lines.Add;
        board.Chip.RunMilliseconds(100);
        return sketch;
    }

    [Fact(DisplayName = "Nano Every sketch: Serial on the USB port, millis, micros, and delay")]
    public void SketchTimes()
    {
        var sketch = Start();
        Assert.Equal(["NANO EVERY READY"], sketch.Lines);
        Assert.Equal(0, sketch.Usb.ErrorCount);
        int first = int.Parse(sketch.Command('m'));
        double start = sketch.Board.Chip.TimeSeconds;
        sketch.Board.Chip.RunMilliseconds(500);
        int second = int.Parse(sketch.Command('m'));
        Assert.InRange(second - first, 500, 503);
        double raised = 0, lowered = 0;
        sketch.Board.Pins["D7"].DriveChanged += pin =>
        {
            if (PinDrive.High == pin.Drive) raised = sketch.Board.Chip.TimeSeconds;
            else lowered = sketch.Board.Chip.TimeSeconds;
        };
        Assert.InRange(int.Parse(sketch.Command('d')), 19_990, 20_040);
        Assert.InRange(lowered - raised, 0.01999, 0.02005);
    }

    [Fact(DisplayName = "Nano Every sketch: Serial1 on D0 and D1")]
    public void SketchSerial1()
    {
        var sketch = Start();
        var serial = new SerialTerminal(sketch.Board.Chip, sketch.Board.Pins["D1"], sketch.Board.Pins["D0"], 9600);
        serial.Send("HAL");
        sketch.Board.Chip.RunMilliseconds(20);
        Assert.Equal("IBM", serial.ReceivedText);
        Assert.Equal(0, serial.ErrorCount);
    }

    [Fact(DisplayName = "Nano Every sketch: analogRead reads each of A0 to A7")]
    public void SketchAnalog()
    {
        var sketch = Start();
        double[] volts = [0, 0.5, 1.25, 2, 2.5, 3.3, 4, 4.9];
        for (int pin = 0; volts.Length > pin; ++pin) sketch.Board.Pins[$"A{pin}"].SetVolts(volts[pin]);
        var readings = sketch.Command('a').Split(',').Select(int.Parse).ToArray();
        for (int pin = 0; volts.Length > pin; ++pin)
        {
            Assert.InRange(readings[pin] - volts[pin] / SupplyVolts * FullScale, -1, 1);
        }
    }

    [Fact(DisplayName = "Nano Every sketch: attachInterrupt, the EEPROM, and the ATmega328P's PORTB")]
    public void SketchPinsAndMemory()
    {
        var sketch = Start();
        for (int press = 0; 3 > press; ++press)
        {
            sketch.Board.Pins["D2"].Apply(false);
            sketch.Board.Pins["D3"].Apply(false);
            sketch.Board.Chip.RunMilliseconds(1);
            sketch.Board.Pins["D2"].Apply(true);
            sketch.Board.Chip.RunMilliseconds(1);
        }
        Assert.Equal("3,1", sketch.Command('i'));
        Assert.Equal("5A", sketch.Command('e'));
        Assert.Equal(PinDrive.Low, sketch.Board.Pins["D13"].Drive);
        Assert.Equal("LIT", sketch.Command('l'));
        Assert.Equal(PinDrive.High, sketch.Board.Pins["D13"].Drive);
    }

    [Theory(DisplayName = "Nano Every sketch: analogWrite's duty cycle and frequency")]
    [InlineData("D9", 64)]
    [InlineData("D6", 192)]
    public void SketchPwm(string pin, int value)
    {
        var sketch = Start();
        var edges = new List<(double Time, bool High)>();
        var chip = sketch.Board.Chip;
        sketch.Board.Pins[pin].DriveChanged += changed => edges.Add((chip.TimeSeconds, PinDrive.High == changed.Drive));
        chip.RunMilliseconds(10);
        int first = edges.FindIndex(edge => edge.High);
        double period = edges[first + 2].Time - edges[first].Time, high = edges[first + 1].Time - edges[first].Time;
        Assert.Equal(16e6 / 64 / 255, 1 / period, 5.0); // TCA0 divides by 64, and its period register holds 254 or 255
        Assert.Equal(value / 255.0, high / period, 0.01);
    }

    [Fact(DisplayName = "Nano Every sketch: tone, and SPI with D11 wired to D12")]
    public void SketchToneAndSpi()
    {
        var sketch = Start();
        int rises = 0;
        sketch.Board.Pins["D4"].DriveChanged += pin => rises += PinDrive.High == pin.Drive ? 1 : 0;
        Assert.Equal("TONE", sketch.Command('t'));
        sketch.Board.Chip.RunMilliseconds(100);
        Assert.InRange(rises, 49, 51);
        var (mosi, miso) = (sketch.Board.Pins["D11"], sketch.Board.Pins["D12"]);
        miso.Apply(mosi.Level);
        mosi.DriveChanged += _ => miso.Apply(mosi.Level);
        Assert.Equal("A7", sketch.Command('s'));
    }
}
