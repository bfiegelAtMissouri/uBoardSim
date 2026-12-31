// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.C3;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The ESP32-C3's pins over time, for the Pin Scope, and its serial port.</summary>
public sealed partial class RiscVProcessor
{
    private const int UsbNumber = 2;

    private static readonly int[] PinList = RiscVPeripherals.Pins;

    private ISerialPort[]? serialPorts;

    public double ClockHz => FrequencyHz;

    public string ClockText => "a CPU clock of 160 MHz";

    public IReadOnlyList<string> ScopePins { get; } = PinList.Select(pin => $"GPIO{pin}").ToArray();

    public ISerialPort Serial => SerialPorts[0];

    public IReadOnlyList<ISerialPort> SerialPorts => serialPorts ??= [new UartPort(this, 0), new UartPort(this, 1), new UsbPort(this)];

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
            const uint SerialState = 0x6000_006C, SecondSerialState = 0x6001_006C, WatchdogEnabled = 1u << 31;
            uint[] watchdogs = [0x6001_F048, 0x6002_0048, 0x6000_8090];
            var devices = Devices;
            return 0 != ((devices.Read32(SerialState) | devices.Read32(SecondSerialState)) & 0xF0) || devices.UsbSerialJtag.Sending || watchdogs.Any(register => 0 != (devices.Read32(register) & WatchdogEnabled))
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
        ClearReceiveLines();
        Connect();
        StartRecording(PinList.Select(Level));
    }

    /// <summary>Follows the pins and the serial port of the peripherals, which are new after a reset.</summary>
    private void Connect()
    {
        var gpio = Devices.Gpio;
        gpio.FollowedPins = PinList.Aggregate(0ul, (pins, pin) => pins | 1ul << pin);
        gpio.SignalEdge = (_, age) => NotePins(age);
        for (int k = 0; 2 > k; ++k)
        {
            int number = k;
            uint signal = 0 == k ? Esp32C3Peripherals.Uart0Signal : Esp32C3Peripherals.Uart1Signal;
            Devices.Uart[k].Transmit = value =>
            {
                if (PinsOf(signal).Any()) NoteSent(value, number);
            };
        }
        Devices.UsbSerialJtag.Transmit = packet =>
        {
            foreach (byte value in packet) NoteSent(value, UsbNumber);
        };
        Flush();
    }

    private bool Level(int pin) => Devices.Gpio.DrivenLevel(pin) ?? Devices.Gpio.Level(pin);

    /// <summary>Records the pins whose level has changed, <paramref name="age"/> seconds ago.</summary>
    private void NotePins(double age)
    {
        long at = Math.Max(0, (long)now - (long)Math.Round(age * FrequencyHz));
        for (int k = 0; PinList.Length > k; ++k) NotePin(k, Level(PinList[k]), at);
    }

    protected override void DriveReceivePin(int pin, bool high)
    {
        Flush();
        Devices.Gpio.SetInput(pin, high);
        chip.Bus.InterruptsDirty = true;
        NotePins(0);
    }

    // ------------------------------------------------------------------ the serial ports

    /// <summary>A UART with a terminal on its two pins, which the program can choose in the GPIO matrix.</summary>
    private sealed class UartPort(RiscVProcessor processor, int number) : ISerialPort
    {
        private uint Base => 0 == number ? 0x6000_0000u : 0x6001_0000u;

        private uint Signal => 0 == number ? Esp32C3Peripherals.Uart0Signal : Esp32C3Peripherals.Uart1Signal;

        private int ReceivePin => processor.Devices.Gpio.InputPin((int)Signal);

        private bool HasClock => 0 != (processor.Devices.Read32(ClockEnableRegister) >> (0 == number ? 2 : 5) & 1);

        public string Name
        {
            get
            {
                string transmit = string.Join(" and ", processor.PinsOf(Signal).Select(pin => $"GPIO{pin}"));
                return $"UART{number}: TXD is {(0 < transmit.Length ? transmit : "no pin yet")}, and RXD is {(0 <= ReceivePin ? $"GPIO{ReceivePin}" : "no pin yet")}";
            }
        }

        public string Settings => HasClock ? Frame(processor).Text(FrequencyHz) : $"The program has not turned the port on (SYSTEM_UART{number}_CLK_EN in SYSTEM_PERIP_CLK_EN0_REG).";

        public IReadOnlyList<byte> Sent => processor.SentFrom(number);

        public string? Send(IReadOnlyList<byte> bytes)
        {
            const uint InputEnabled = 1 << 9;
            if (null != processor.Program && !processor.HasStopped)
            {
                int pin = ReceivePin;
                if (!HasClock) return Settings;
                if (0 > pin)
                {
                    return $"The program has given UART{number} no receive pin: write the pin's number, with GPIO_SIG{Signal}_IN_SEL, to GPIO_FUNC{Signal}_IN_SEL_CFG_REG.";
                }
                if (0 == (processor.Devices.Read32(0x6000_9004 + 4 * (uint)pin) & InputEnabled))
                {
                    return $"GPIO{pin}'s input is off: set FUN_IE in its IO MUX register, or UART{number} receives nothing.";
                }
            }
            return processor.SendWhileRunning(bytes, (changed, copy) => changed.SendFrames(copy, Frame(changed), changed.Devices.Gpio.InputPin((int)Signal)));
        }

        /// <summary>The port's settings.</summary>
        private SerialFrame Frame(RiscVProcessor of)
        {
            uint control = of.Devices.Read32(Base + 0x20);
            return new SerialFrame(of.Devices.Uart[number].BitTicks * Esp32C3Peripherals.ReferenceHz / of.Devices.ApbHz, (int)(control >> 2 & 3) + 5,
                0 != (control & 2), 0 != (control & 1), (control >> 4 & 3) switch { 2 => 1.5, 3 => 2, _ => 1 });
        }
    }

    /// <summary>The chip's own USB port, with a terminal on the computer.</summary>
    private sealed class UsbPort(RiscVProcessor processor) : ISerialPort
    {
        public string Name => "USB Serial/JTAG: the chip's own USB port, on GPIO18 (D-) and GPIO19 (D+)";

        public bool HasBaudRate => false;

        public string Settings => "Packets of up to 64 bytes, with no baud rate. The computer has the port open.";

        public IReadOnlyList<byte> Sent => processor.SentFrom(UsbNumber);

        public string? Send(IReadOnlyList<byte> bytes) => processor.SendWhileRunning(bytes, (changed, copy) =>
        {
            changed.Flush();
            changed.Devices.UsbSerialJtag.HostInput(copy);
            changed.chip.Bus.InterruptsDirty = true;
            changed.Flush();
        });
    }

    /// <summary>The pins that carry an output signal.</summary>
    private IEnumerable<int> PinsOf(uint signal) => PinList.Where(pin => signal == Devices.Gpio.CarriedSignal(pin) && null != Devices.Gpio.DrivenLevel(pin));
}
