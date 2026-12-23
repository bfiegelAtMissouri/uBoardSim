// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Peripherals;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The ATmega328P's pins over time, for the Pin Scope, and its serial port.</summary>
public sealed partial class AvrProcessor
{
    /// <summary>The pins with a port: PB6 and PB7 hold the crystal, and PC6 is RESET.</summary>
    private static readonly (char Port, int Bit)[] PinList =
        [.. Enumerable.Range(0, 6).Select(bit => ('B', bit)), .. Enumerable.Range(0, 6).Select(bit => ('C', bit)), .. Enumerable.Range(0, 8).Select(bit => ('D', bit))];

    private const int RxPin = 0; // of port D

    private double receiveLineFreeAt;
    private SerialPort? serial;

    public double ClockHz => FrequencyHz;

    public string ClockText => "a CPU clock of 16 MHz";

    public IReadOnlyList<string> ScopePins { get; } = PinList.Select(pin => $"P{pin.Port}{pin.Bit}").ToArray();

    public ISerialPort Serial => serial ??= new SerialPort(this);

    /// <summary>Whether the chip still does something on its pins with the CPU in a loop: a timer that drives an output, a
    /// byte on its way out, or a watchdog that will reset the chip.</summary>
    protected override bool PeripheralsActive
    {
        get
        {
            const int Outputs = 0xF0, ClockSelect = 0x07, WatchdogControl = 0x60, ResetEnable = 0x08;
            var data = Cpu.Data;
            foreach (int controlA in new[] { 0x44, 0x80, 0xB0 }) // TCCR0A, TCCR1A, and TCCR2A, each with its TCCRnB after it
            {
                if (0 != (data[controlA] & Outputs) && 0 != (data[controlA + 1] & ClockSelect)) return true;
            }
            return chip.Usarts[0].Transmitting || 0 != (data[WatchdogControl] & ResetEnable);
        }
    }

    /// <summary>Records the new chip's pins and what it sends, from the program's start.</summary>
    private void Record()
    {
        receiveLineFreeAt = 0;
        StartRecording(PinList.Select(pin => chip.Port(pin.Port).PinLevel(pin.Bit)));
        foreach (char letter in "BCD")
        {
            var indices = Enumerable.Range(0, 8).Select(bit => Array.IndexOf(PinList, (letter, bit))).ToArray();
            chip.Port(letter).PinChanged += (bit, high) =>
            {
                if (0 <= indices[bit]) NotePin(indices[bit], high, Cycles);
            };
        }
        var usart = chip.Usarts[0];
        usart.OnByteTransmit += value =>
        {
            if (usart.TxEnable) NoteSent(value);
        };
    }

    /// <summary>Drives PD0 (RXD) with the frames of these bytes, as a terminal at the program's own settings does. The line
    /// rests high from then on.</summary>
    private void SendFrames(IReadOnlyList<byte> bytes)
    {
        var usart = chip.Usarts[0];
        var port = chip.Port('D');
        double bit = usart.CyclesPerBit / chip.Clock.Frequency;
        double now = chip.TimeSeconds;
        double at = Math.Max(now + bit, receiveLineFreeAt);
        port.SetPin(RxPin, true);
        foreach (var (high, bits) in bytes.SelectMany(value => Frame(value, usart.BitsPerChar, usart.ParityEnabled, usart.ParityOdd, usart.StopBits)))
        {
            chip.Schedule(at - now, () => port.SetPin(RxPin, high));
            at += bits * bit;
        }
        receiveLineFreeAt = at;
    }

    private sealed class SerialPort(AvrProcessor processor) : ISerialPort
    {
        private AvrUsart Usart => processor.chip.Usarts[0];

        public string Name => "USART0: TXD is PD1, and RXD is PD0";

        public string Settings
        {
            get
            {
                var usart = Usart;
                string directions = (usart.TxEnable, usart.RxEnable) switch
                {
                    (true, true) => "Transmitter and receiver on",
                    (true, false) => "Transmitter on, receiver off",
                    (false, true) => "Transmitter off, receiver on",
                    _ => "",
                };
                if ("" == directions) return "The program has not turned the port on (TXEN0 and RXEN0 in UCSR0B).";
                char parity = !usart.ParityEnabled ? 'N' : usart.ParityOdd ? 'O' : 'E';
                return FormattableString.Invariant($"{directions}, {usart.BaudRate:N0} baud, {usart.BitsPerChar}{parity}{usart.StopBits}");
            }
        }

        public IReadOnlyList<byte> Sent => processor.Sent;

        public string? Send(IReadOnlyList<byte> bytes)
        {
            if (null != processor.Program && !processor.HasStopped && !Usart.RxEnable) return "The program has not turned the receiver on (RXEN0 in UCSR0B).";
            return processor.SendWhileRunning(bytes, (changed, copy) => changed.SendFrames(copy));
        }
    }
}
