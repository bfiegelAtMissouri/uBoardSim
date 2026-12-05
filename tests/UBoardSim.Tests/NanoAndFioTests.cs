// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The Arduino Nano (classic) and the Arduino Fio: ATmega328P boards with the Uno's pins and A6 and A7 as analog-only
/// inputs; the Fio at 3.3 V and 8 MHz. The sketch tests run tests/Sketches/AnalogAndTimeCheck, built with
/// <c>BOARD=nano</c> or <c>BOARD=fio tools/build_arduino_sketch.sh ArduinoCore-avr
/// tests/Sketches/AnalogAndTimeCheck/AnalogAndTimeCheck.ino build</c>, from the HEX files that UBOARDSIM_NANO_SKETCH_HEX
/// and UBOARDSIM_FIO_SKETCH_HEX name; without them, those tests are skipped. Reference: ArduinoCore-avr boards.txt and
/// variants/eightanaloginputs.
/// </summary>
public class NanoAndFioTests
{
    private const int ADMUX = 0x7C, ADCSRA = 0x7A, ADCL = 0x78, ADCH = 0x79;

    private static int Convert(AvrBoard board, byte admux)
    {
        board.Cpu.WriteData(ADMUX, admux);
        board.Cpu.WriteData(ADCSRA, 0xC7); // ADEN, ADSC, prescaler 128
        board.RunCycles(25 * 128 + 10);
        return board.Cpu.Data[ADCL] | (board.Cpu.Data[ADCH] << 8);
    }

    [Fact(DisplayName = "Nano: the Uno's 20 digital pins, and A6 and A7 as analog inputs only (ADC6 and ADC7)")]
    public void NanoPins()
    {
        var nano = new ArduinoNano();
        IBoard board = nano;
        Assert.Equal("Arduino Nano", board.Name);
        Assert.Equal(20, board.PinNames.Count);
        Assert.Equal("A5", board.PinNames[^1]);
        Assert.Equal(8, nano.AnalogPinCount);
        Assert.Equal(5.0, board.LogicVolts);
        var error = Assert.Throws<ArgumentException>(() => board.Pin("A6"));
        Assert.Contains("A6 to A7 are analog inputs only", error.Message);
        board.SetAnalogVoltage("A6", 1.25);
        nano.SetAnalogVoltage(ArduinoNano.A7 - ArduinoNano.A0, 2.5);
        Assert.Equal(256, Convert(nano, 0x46)); // AVCC (5 V), ADC6
        Assert.Equal(512, Convert(nano, 0x47)); // ADC7
        Assert.Throws<ArgumentException>(() => board.SetAnalogVoltage("A8", 1));
    }

    [Fact(DisplayName = "Nano: the Nano's fuses with BOOTRST unprogrammed: a 1024-word boot loader section at 0x3C00")]
    public void NanoFuses()
    {
        var nano = new ArduinoNano();
        Assert.Equal(0xFF, nano.Fuses.Low);
        Assert.Equal(0xDB, nano.Fuses.High);
        Assert.Equal(0xFD, nano.Fuses.Extended);
        Assert.Equal(1024, nano.Fuses.BootSizeWords);
        Assert.Equal(0x3C00, nano.Fuses.BootStartWord);
        Assert.False(nano.I2cBus!.PullUpResistors);
        Assert.Equal(16_000_000, nano.CpuFrequencyHz);
    }

    [Fact(DisplayName = "Nano: blink.hex runs from reset as on the Uno")]
    public void NanoBlink()
    {
        var nano = new ArduinoNano();
        nano.LoadHex(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Programs", "blink.hex")));
        var levels = new List<bool>();
        nano.PortB.PinChanged += (pin, high) =>
        {
            if (5 == pin)
            {
                levels.Add(high);
            }
        };
        nano.RunMilliseconds(1100);
        Assert.Contains(true, levels);
    }

    [Fact(DisplayName = "Fio: 3.3 V and 8 MHz: the supply, the ADC's AVCC, a second of simulated time, and the 2.7 V BOD")]
    public void FioVoltageAndClock()
    {
        var fio = new ArduinoFio();
        IBoard board = fio;
        Assert.Equal("Arduino Fio", board.Name);
        Assert.Equal(3.3, board.LogicVolts);
        Assert.Equal(3.3, fio.SupplyVolts);
        Assert.Equal(8_000_000, fio.CpuFrequencyHz);
        Assert.False(fio.I2cBus!.PullUpResistors);
        board.SetAnalogVoltage("A7", 1.65);
        Assert.Equal(512, Convert(fio, 0x47)); // AVCC (3.3 V), ADC7
        fio.RunCycles(8_000_000);
        Assert.InRange(fio.TimeSeconds, 1.0, 1.01);
        Assert.Equal(2.7, fio.Fuses.BrownOutVolts);
        fio.SupplyVolts = 2.6;
        fio.RunCycles(100);
        Assert.True(fio.HeldInReset);
        Assert.Equal(14 + 65 * 8_000_000 / 1000, ArduinoFio.ResetTimeoutCycles);
    }

    /// <summary>Runs the sketch on <paramref name="board"/> with a serial terminal at 9600 baud and returns the line
    /// it prints for 'r' after <paramref name="milliseconds"/>.</summary>
    private static string SketchReading(AvrBoard board, string variable, double milliseconds)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{variable} does not name a built HEX file.");
        board.LoadHex(File.ReadAllText(path!));
        board.PowerOn();
        board.RunCycles(board.ResetTimeout); // the sketch starts at the end of the reset time-out
        IBoard iboard = board;
        var terminal = new SerialTerminal(iboard, iboard.Pin("D1"), iboard.Pin("D0"), 9600);
        var lines = new List<string>();
        terminal.LineReceived += lines.Add;
        for (int channel = 0; 8 > channel; ++channel)
        {
            board.SetAnalogVoltage(channel, 0.25 * (channel + 1));
        }
        board.RunMilliseconds(milliseconds);
        Assert.Equal(["READY"], lines);
        lines.Clear();
        terminal.Send("r");
        board.RunMilliseconds(60);
        Assert.Equal(0, terminal.ErrorCount);
        return Assert.Single(lines);
    }

    [Fact(DisplayName = "Nano sketch: analogRead reads A0 to A7, and millis counts")]
    public void NanoSketch()
    {
        var nano = new ArduinoNano();
        string[] values = SketchReading(nano, "UBOARDSIM_NANO_SKETCH_HEX", 1000).Split(',');
        var expected = Enumerable.Range(0, 8).Select(channel => (int)Math.Floor(0.25 * (channel + 1) / 5 * 1024));
        Assert.Equal(expected, values.Take(8).Select(int.Parse));
        Assert.InRange(long.Parse(values[8]), 1000, 1070);
    }

    [Fact(DisplayName = "Fio sketch: at 8 MHz, Serial at 9600 baud, analogRead against 3.3 V, and millis keep their rates")]
    public void FioSketch()
    {
        var fio = new ArduinoFio();
        string[] values = SketchReading(fio, "UBOARDSIM_FIO_SKETCH_HEX", 1000).Split(',');
        var expected = Enumerable.Range(0, 8)
            .Select(channel => Math.Min(1023, (int)Math.Floor(0.25 * (channel + 1) / 3.3 * 1024)));
        Assert.Equal(expected, values.Take(8).Select(int.Parse));
        Assert.InRange(long.Parse(values[8]), 1000, 1070);
    }
}
