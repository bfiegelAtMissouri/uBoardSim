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

    /// <summary>At most this many level changes of a pin, and bytes sent, are kept.</summary>
    private const int MostEdges = 100_000, MostSent = 20_000;

    private const int RxPin = 0; // of port D

    private List<Edge>[] edges = [];
    private readonly List<byte> sent = [];
    private double receiveLineFreeAt;
    private SerialPort? serial;

    public double ClockHz => FrequencyHz;

    public string ClockText => "a CPU clock of 16 MHz";

    public IReadOnlyList<string> ScopePins { get; } = PinList.Select(pin => $"P{pin.Port}{pin.Bit}").ToArray();

    public IReadOnlyList<Edge> PinEdges(int pin, long sinceCycle)
    {
        const int Fewest = 5; // enough to measure a period
        var changes = edges[pin];
        int from = changes.Count;
        while (0 < from && (changes.Count - from < Fewest || changes[from].Cycle > sinceCycle)) --from;
        return changes.GetRange(from, changes.Count - from);
    }

    public ISerialPort Serial => serial ??= new SerialPort(this);

    public bool PeripheralsRunOn { get; set; } = true;

    /// <summary>Whether the chip still does something on its pins with the CPU in a loop: a timer that drives an output, a
    /// byte on its way out, or a watchdog that will reset the chip.</summary>
    private bool PeripheralsActive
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
        sent.Clear();
        receiveLineFreeAt = 0;
        edges = PinList.Select(pin => new List<Edge> { new(0, chip.Port(pin.Port).PinLevel(pin.Bit)) }).ToArray();
        foreach (char letter in "BCD")
        {
            var indices = Enumerable.Range(0, 8).Select(bit => Array.IndexOf(PinList, (letter, bit))).ToArray();
            chip.Port(letter).PinChanged += (bit, high) =>
            {
                if (0 <= indices[bit]) Append(edges[indices[bit]], new Edge(Cycles, high), MostEdges);
            };
        }
        var usart = chip.Usarts[0];
        usart.OnByteTransmit += value =>
        {
            if (usart.TxEnable) Append(sent, value, MostSent);
        };
    }

    private static void Append<T>(List<T> list, T item, int most)
    {
        if (most <= list.Count) list.RemoveRange(0, most / 2);
        list.Add(item);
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
        void Level(bool high)
        {
            chip.Schedule(at - now, () => port.SetPin(RxPin, high));
            at += bit;
        }
        foreach (byte value in bytes)
        {
            Level(false);
            int ones = 0;
            for (int k = 0; usart.BitsPerChar > k; ++k)
            {
                bool one = 0 != (value >> k & 1); // a ninth bit is 0
                if (one) ++ones;
                Level(one);
            }
            if (usart.ParityEnabled) Level((1 == (ones & 1)) != usart.ParityOdd);
            for (int k = 0; usart.StopBits > k; ++k) Level(true);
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

        public IReadOnlyList<byte> Sent => processor.sent;

        public string? Send(IReadOnlyList<byte> bytes)
        {
            if (null == processor.program) return "Assemble the program first.";
            if (processor.ended || null != processor.LastError) return "The program has ended. Reset it to send to it.";
            if (!Usart.RxEnable) return "The program has not turned the receiver on (RXEN0 in UCSR0B).";
            byte[] copy = [.. bytes];
            processor.Change(changed => changed.SendFrames(copy));
            return null;
        }
    }
}
