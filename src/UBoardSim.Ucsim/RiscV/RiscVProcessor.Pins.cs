// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.C3;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The ESP32-C3's pins over time, for the Pin Scope, and its serial port.</summary>
public sealed partial class RiscVProcessor
{
    private const int ReceivePin = Esp32C3Peripherals.Uart0RxPin;

    private static readonly int[] PinList = RiscVPeripherals.Pins;

    private SerialPort? serial;

    public double ClockHz => FrequencyHz;

    public string ClockText => "a CPU clock of 160 MHz";

    public IReadOnlyList<string> ScopePins { get; } = PinList.Select(pin => $"GPIO{pin}").ToArray();

    public ISerialPort Serial => serial ??= new SerialPort(this);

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
    protected override bool PeripheralsActive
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
        ClearReceiveLine();
        Connect();
        StartRecording(PinList.Select(Level));
    }

    /// <summary>Follows the pins and the serial port of the peripherals, which are new after a reset.</summary>
    private void Connect()
    {
        var gpio = Devices.Gpio;
        gpio.FollowedPins = PinList.Aggregate(0ul, (pins, pin) => pins | 1ul << pin);
        gpio.SignalEdge = (_, age) => NotePins(age);
        Devices.Uart[0].Transmit = NoteSent;
        Flush();
    }

    private bool Level(int pin) => Devices.Gpio.DrivenLevel(pin) ?? Devices.Gpio.Level(pin);

    /// <summary>Records the pins whose level has changed, <paramref name="age"/> seconds ago.</summary>
    private void NotePins(double age)
    {
        long at = Math.Max(0, (long)now - (long)Math.Round(age * FrequencyHz));
        for (int k = 0; PinList.Length > k; ++k) NotePin(k, Level(PinList[k]), at);
    }

    protected override void DriveReceivePin(bool high)
    {
        Flush();
        Devices.Gpio.SetInput(ReceivePin, high);
        chip.Bus.InterruptsDirty = true;
        NotePins(0);
    }

    /// <summary>UART0's settings.</summary>
    private SerialFrame SerialSettings
    {
        get
        {
            uint control = Devices.Read32(0x6000_0020);
            return new SerialFrame(Devices.Uart[0].BitTicks * Esp32C3Peripherals.ReferenceHz / Devices.ApbHz, (int)(control >> 2 & 3) + 5,
                0 != (control & 2), 0 != (control & 1), (control >> 4 & 3) switch { 2 => 1.5, 3 => 2, _ => 1 });
        }
    }

    private sealed class SerialPort(RiscVProcessor processor) : ISerialPort
    {
        public string Name => "UART0: TXD is GPIO21, and RXD is GPIO20";

        public string Settings => processor.SerialSettings.Text(FrequencyHz);

        public IReadOnlyList<byte> Sent => processor.Sent;

        public string? Send(IReadOnlyList<byte> bytes) => processor.SendWhileRunning(bytes, (changed, copy) => changed.SendFrames(copy, changed.SerialSettings));
    }
}
