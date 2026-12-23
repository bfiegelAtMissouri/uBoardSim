// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.C3;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The ESP32-C3's pins over time, for the Pin Scope, and its serial port.</summary>
public sealed partial class RiscVProcessor
{
    /// <summary>At most this many level changes of a pin, and bytes sent, are kept.</summary>
    private const int MostEdges = 100_000, MostSent = 20_000;

    private const int ReceivePin = Esp32C3Peripherals.Uart0RxPin;

    private static readonly int[] PinList = RiscVPeripherals.Pins;

    private List<Edge>[] edges = [];
    private readonly List<byte> sent = [];

    /// <summary>The levels to drive the receive pin to, each at its reference cycle.</summary>
    private readonly Queue<(ulong At, bool High)> frames = new();
    private ulong receiveLineFreeAt;
    private SerialPort? serial;

    public double ClockHz => FrequencyHz;

    public string ClockText => "a CPU clock of 160 MHz";

    public IReadOnlyList<string> ScopePins { get; } = PinList.Select(pin => $"GPIO{pin}").ToArray();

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

    public IReadOnlyList<string> InterruptLines { get; } = ["GPIO9"];

    /// <summary>Holds GPIO9 low, as a button to ground does, or lets it go, which leaves it to its pull-up.</summary>
    public void SetInterruptLine(string name, bool active)
    {
        const int ButtonPin = 9;
        if (InterruptLines[0] != name) return;
        Change(processor =>
        {
            processor.Flush();
            if (active) processor.Devices.Gpio.SetInput(ButtonPin, false);
            else processor.Devices.Gpio.ReleaseInput(ButtonPin);
            processor.chip.Bus.InterruptsDirty = true;
            processor.NotePins(0);
        });
    }

    /// <summary>Whether the chip still does something with the CPU at rest: the LED PWM controller drives a pin, a byte is on its
    /// way out, or a watchdog will reset the chip.</summary>
    private bool PeripheralsActive
    {
        get
        {
            const uint SerialState = 0x6000_006C, WatchdogEnabled = 1u << 31;
            uint[] watchdogs = [0x6001_F048, 0x6002_0048, 0x6000_8090];
            var devices = Devices;
            return 0 != (devices.Read32(SerialState) & 0xF0) || watchdogs.Any(register => 0 != (devices.Read32(register) & WatchdogEnabled))
                || PinList.Any(pin => null != devices.Gpio.DrivenLevel(pin) && HasWave(devices, devices.Gpio.CarriedSignal(pin)));
        }
    }

    /// <summary>Whether an output signal is that of a channel of the LED PWM controller which is on, with its timer
    /// counting.</summary>
    private static bool HasWave(Esp32C3Peripherals devices, uint signal)
    {
        const uint ChannelSize = 0x14, Timers = 0xA0, TimerSize = 8, OutputEnabled = 1u << 2, PausedOrReset = 3u << 22;
        uint channel = signal - devices.Ledc.Layout.Signal0;
        if (devices.Ledc.Layout.Channels <= channel) return false;
        uint control = devices.Ledc.Read(channel * ChannelSize);
        return 0 != (control & OutputEnabled) && 0 == (devices.Ledc.Read(Timers + (control & 3) * TimerSize) & PausedOrReset);
    }

    /// <summary>Records the new chip's pins and what it sends, from the program's start.</summary>
    private void Record()
    {
        sent.Clear();
        receiveLineFreeAt = 0;
        Connect();
        edges = PinList.Select(pin => new List<Edge> { new(0, Level(pin)) }).ToArray();
    }

    /// <summary>Follows the pins and the serial port of the peripherals, which are new after a reset.</summary>
    private void Connect()
    {
        var gpio = Devices.Gpio;
        gpio.FollowedPins = PinList.Aggregate(0ul, (pins, pin) => pins | 1ul << pin);
        gpio.SignalEdge = (_, age) => NotePins(age);
        Devices.Uart[0].Transmit = value => Append(sent, value, MostSent);
        Flush();
    }

    private bool Level(int pin) => Devices.Gpio.DrivenLevel(pin) ?? Devices.Gpio.Level(pin);

    /// <summary>Records the pins whose level has changed, <paramref name="age"/> seconds ago.</summary>
    private void NotePins(double age)
    {
        if (0 == edges.Length) return;
        long at = Math.Max(0, (long)now - (long)Math.Round(age * FrequencyHz));
        for (int k = 0; PinList.Length > k; ++k)
        {
            bool level = Level(PinList[k]);
            var last = edges[k][^1];
            if (level != last.Level) Append(edges[k], new Edge(Math.Max(at, last.Cycle), level), MostEdges);
        }
    }

    private static void Append<T>(List<T> list, T item, int most)
    {
        if (most <= list.Count) list.RemoveRange(0, most / 2);
        list.Add(item);
    }

    /// <summary>Drives GPIO20 (U0RXD) with the frames of these bytes, as a terminal at the program's own settings does. The line
    /// rests high from then on.</summary>
    private void SendFrames(IReadOnlyList<byte> bytes)
    {
        var frame = SerialFrame.Of(Devices);
        double at = Math.Max(now + frame.BitCycles, receiveLineFreeAt);
        Drive(true);
        void Next(bool high, double bits = 1)
        {
            frames.Enqueue(((ulong)Math.Round(at), high));
            at += bits * frame.BitCycles;
        }
        foreach (byte value in bytes)
        {
            Next(false);
            int ones = 0;
            for (int k = 0; frame.DataBits > k; ++k)
            {
                bool one = 0 != (value >> k & 1);
                if (one) ++ones;
                Next(one);
            }
            if (frame.Parity) Next((1 == (ones & 1)) != frame.Odd);
            Next(true, frame.StopBits);
        }
        receiveLineFreeAt = (ulong)Math.Ceiling(at);
    }

    private void Drive(bool high)
    {
        Flush();
        Devices.Gpio.SetInput(ReceivePin, high);
        chip.Bus.InterruptsDirty = true;
        NotePins(0);
    }

    private void DriveFrames()
    {
        while (frames.TryPeek(out var frame) && now >= frame.At)
        {
            frames.Dequeue();
            Drive(frame.High);
        }
    }

    /// <summary>UART0's settings: a bit's length in reference cycles, and the frame.</summary>
    private sealed record SerialFrame(double BitCycles, int DataBits, bool Parity, bool Odd, double StopBits)
    {
        public double Baud => FrequencyHz / BitCycles;

        public static SerialFrame Of(Esp32C3Peripherals devices)
        {
            uint control = devices.Read32(0x6000_0020);
            return new SerialFrame(devices.Uart[0].BitTicks * Esp32C3Peripherals.ReferenceHz / devices.ApbHz, (int)(control >> 2 & 3) + 5,
                0 != (control & 2), 0 != (control & 1), (control >> 4 & 3) switch { 2 => 1.5, 3 => 2, _ => 1 });
        }
    }

    private sealed class SerialPort(RiscVProcessor processor) : ISerialPort
    {
        public string Name => "UART0: TXD is GPIO21, and RXD is GPIO20";

        public string Settings
        {
            get
            {
                var frame = SerialFrame.Of(processor.Devices);
                char parity = !frame.Parity ? 'N' : frame.Odd ? 'O' : 'E';
                return FormattableString.Invariant($"{frame.Baud:N0} baud, {frame.DataBits}{parity}{frame.StopBits}");
            }
        }

        public IReadOnlyList<byte> Sent => processor.sent;

        public string? Send(IReadOnlyList<byte> bytes)
        {
            if (null == processor.program) return "Assemble the program first.";
            if (processor.ended || null != processor.LastError) return "The program has ended. Reset it to send to it.";
            byte[] copy = [.. bytes];
            processor.Change(changed => changed.SendFrames(copy));
            return null;
        }
    }
}
