// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The sketch tests/Sketches/MegaCheck, built with the Arduino core for the Mega 2560, on the Mega. The HEX file
/// contains Arduino core code and is not part of this repository: build it with
/// <c>BOARD=mega tools/build_arduino_sketch.sh ArduinoCore-avr tests/Sketches/MegaCheck/MegaCheck.ino build
/// ArduinoCore-avr/libraries/EEPROM/src</c> and set the environment variable UBOARDSIM_MEGA_SKETCH_HEX to its path.
/// Without it, the tests are skipped.
/// </summary>
public class MegaSketchTests
{
    private const string HexVariable = "UBOARDSIM_MEGA_SKETCH_HEX";

    private sealed class Board
    {
        public required ArduinoMega2560 Mega { get; init; }
        public required SerialTerminal Serial { get; init; }
        public required SerialTerminal Serial1 { get; init; }
        public required SerialTerminal Serial2 { get; init; }
        public required SerialTerminal Serial3 { get; init; }
        public List<string> Lines { get; } = [];

        /// <summary>Sends a command on Serial and returns the line the sketch answers with.</summary>
        public string Command(char command)
        {
            Lines.Clear();
            Serial.Send((byte)command);
            for (int wait = 0; 0 == Lines.Count && 100 > wait; ++wait)
            {
                Mega.RunMilliseconds(1);
            }
            return Assert.Single(Lines);
        }
    }

    private static Board Start()
    {
        string? path = Environment.GetEnvironmentVariable(HexVariable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{HexVariable} does not name a built HEX file.");
        var mega = new ArduinoMega2560();
        mega.LoadHex(File.ReadAllText(path!));
        mega.PowerOn();
        mega.RunCycles(mega.ResetTimeout); // the sketch starts at the end of the reset time-out
        IBoard board = mega;
        var result = new Board
        {
            Mega = mega,
            Serial = new SerialTerminal(board, board.Pin("D1"), board.Pin("D0"), 115200),
            Serial1 = new SerialTerminal(board, board.Pin("D18"), board.Pin("D19"), 9600),
            Serial2 = new SerialTerminal(board, board.Pin("D16"), board.Pin("D17"), 19200),
            Serial3 = new SerialTerminal(board, board.Pin("D14"), board.Pin("D15"), 57600),
        };
        result.Serial.LineReceived += result.Lines.Add;
        mega.RunMilliseconds(50);
        return result;
    }

    [Fact(DisplayName = "Mega sketch: starts, and Serial prints its ready line")]
    public void StartUp()
    {
        var board = Start();
        Assert.Equal(["MEGA READY"], board.Lines);
        Assert.Equal(0, board.Serial.ErrorCount);
    }

    [Fact(DisplayName = "Mega sketch: Serial1, Serial2, and Serial3 echo on their own pins and baud rates")]
    public void SerialPorts()
    {
        var board = Start();
        board.Serial1.Send("abc");
        board.Serial2.Send("abc");
        board.Serial3.Send("abc");
        board.Mega.RunMilliseconds(10);
        Assert.Equal("bcd", board.Serial1.ReceivedText);
        Assert.Equal("cde", board.Serial2.ReceivedText);
        Assert.Equal("def", board.Serial3.ReceivedText);
        Assert.Equal(0, board.Serial1.ErrorCount + board.Serial2.ErrorCount + board.Serial3.ErrorCount);
    }

    [Fact(DisplayName = "Mega sketch: analogRead reads A0 to A15 (A8 to A15 through MUX5)")]
    public void AnalogInputs()
    {
        var board = Start();
        for (int channel = 0; 16 > channel; ++channel)
        {
            board.Mega.SetAnalogVoltage($"A{channel}", 0.25 * channel);
        }
        var expected = Enumerable.Range(0, 16).Select(channel => (int)Math.Floor(0.25 * channel / 5 * 1024));
        Assert.Equal(string.Join(",", expected), board.Command('a'));
    }

    [Fact(DisplayName = "Mega sketch: attachInterrupt on D2 (INT4, rising) and D3 (INT5, falling), and PCINT16 on A8")]
    public void Interrupts()
    {
        var board = Start();
        var mega = board.Mega;
        mega.SetPin(3, true);
        mega.RunMilliseconds(1);
        for (int pulse = 0; 3 > pulse; ++pulse)
        {
            mega.SetPin(2, true);
            mega.SetPin(3, false);
            mega.SetPin(ArduinoMega2560.A0 + 8, true);
            mega.RunMilliseconds(1);
            mega.SetPin(2, false);
            mega.SetPin(3, true);
            mega.SetPin(ArduinoMega2560.A0 + 8, false);
            mega.RunMilliseconds(1);
        }
        Assert.Equal("3,3,6", board.Command('i'));
    }

    [Fact(DisplayName = "Mega sketch: the EEPROM keeps a byte at address 4000, above the Uno's 1 KB")]
    public void Eeprom()
    {
        var board = Start();
        Assert.Equal("5A", board.Command('e'));
        Assert.Equal(0x5A, board.Mega.EepromBackend.ReadMemory(4000));
    }

    [Fact(DisplayName = "Mega sketch: millis counts with Timer/Counter0's overflow interrupt")]
    public void Millis()
    {
        var board = Start();
        long before = long.Parse(board.Command('m'));
        board.Mega.RunMilliseconds(500);
        long after = long.Parse(board.Command('m'));
        Assert.InRange(after - before, 500, 503);
    }

    [Fact(DisplayName = "Mega sketch: digitalWrite drives D22 to D37 on ports A and C")]
    public void DigitalOutputs()
    {
        var board = Start();
        Assert.Equal("WROTE", board.Command('w'));
        for (int pin = 22; 37 >= pin; ++pin)
        {
            Assert.Equal(0 == (pin & 1) ? PinState.High : PinState.Low, board.Mega.GetPinState(pin));
        }
        Assert.Equal(0x55, board.Mega.Cpu.Data[Atmega2560Configs.PortA.PORT]);
        Assert.Equal(0xAA, board.Mega.Cpu.Data[Atmega2560Configs.PortC.PORT]);
    }

    /// <summary>The fraction of <paramref name="milliseconds"/> that pin <paramref name="pin"/> is high, sampled each
    /// 8 cycles.</summary>
    private static double Duty(ArduinoMega2560 mega, int pin, double milliseconds)
    {
        long samples = (long)(milliseconds * ArduinoMega2560.FrequencyHz / 1000 / 8);
        long high = 0;
        for (long sample = 0; samples > sample; ++sample)
        {
            mega.RunCycles(8);
            if (PinState.High == mega.GetPinState(pin))
            {
                ++high;
            }
        }
        return (double)high / samples;
    }

    [Fact(DisplayName = "Mega sketch: analogWrite drives OC3A (D5), OC4A (D6), OC5A (D46), and OC0A (D13)")]
    public void Pwm()
    {
        var board = Start();
        var mega = board.Mega;
        // Timer/Counter3, 4, and 5 run in 8-bit phase correct PWM (duty OCR / 255); Timer/Counter0 in fast PWM (duty
        // (OCR + 1) / 256). 20.4 ms is ten periods of the 490 Hz phase correct PWM.
        Assert.InRange(Duty(mega, 5, 20.4), 64 / 255.0 - 0.01, 64 / 255.0 + 0.01);
        Assert.InRange(Duty(mega, 6, 20.4), 128 / 255.0 - 0.01, 128 / 255.0 + 0.01);
        Assert.InRange(Duty(mega, 46, 20.4), 192 / 255.0 - 0.01, 192 / 255.0 + 0.01);
        Assert.InRange(Duty(mega, 13, 20.4), 33 / 256.0 - 0.01, 33 / 256.0 + 0.01);
    }
}
