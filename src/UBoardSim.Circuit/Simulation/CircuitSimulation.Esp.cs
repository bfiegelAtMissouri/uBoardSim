// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The Seeed Studio XIAO ESP32C3 in a design. It runs with the other microcontrollers in turns (see the class summary),
/// a round of its chip at a time. After each round the pads of the header pins that something is wired to drive their
/// nets: an output (GPIO_OUT, or an output signal the GPIO matrix routes there that is modeled as a level, such as an
/// LEDC channel) through the resistance of its drive strength, a pull-up or pull-down through its resistor. Each net's
/// voltage reaches its pin through the input thresholds while the pin is not an output, and reaches the ADC. The
/// board's 3V3 and 5V supply the design while the USB cable powers it.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The ESP32-C3's input thresholds at VDD = 3.3 V: VIL at most 0.25 VDD and VIH at least 0.75 VDD
    /// (ESP32-C3 datasheet, DC characteristics).</summary>
    public static readonly LogicFamily Esp32C3Gpio = new("ESP32-C3", 0.825, 2.475);

    /// <summary>A pad's pull-up or pull-down resistor: 45 kΩ typical in the ESP32-C3 datasheet.</summary>
    public const double Esp32C3PullOhms = 45_000;

    /// <summary>The output resistance of a pad at its drive strength: the datasheet gives VOH at least 0.8 VDD at
    /// 40 mA (FUN_DRV 3), so 0.66 V over the rated current.</summary>
    public static double Esp32C3OutputOhms(int milliamps) => 660.0 / milliamps;

    /// <summary>The XIAO's 3V3 pin: its regulator's output.</summary>
    public const double Xiao3V3Volts = 3.3;

    /// <summary>Every ESP32 board that runs, by part id.</summary>
    public IReadOnlyDictionary<string, XiaoEsp32C3> EspBoards => esps.ToDictionary(entry => entry.Key, entry => entry.Value.Board);

    private readonly Dictionary<string, EspInCircuit> esps = [];

    private readonly Func<FirmwareFile, byte[]?>? espFirmware;

    /// <summary>An ESP32 board in the design, and its time.</summary>
    private sealed class EspInCircuit(string id, XiaoEsp32C3 board) : RoundBoard(id)
    {
        public XiaoEsp32C3 Board { get; } = board;

        /// <summary>The header GPIOs wired to something, each with its driver on its net and the input level the net
        /// gives it.</summary>
        public readonly List<(int Gpio, Driver Driver, DigitalSignal Level)> WiredPins = [];

        private readonly (bool? Output, bool PullUp, bool PullDown, int Milliamps)?[] applied =
            new (bool?, bool, bool, int)?[Esp32C3Peripherals.IoMuxAtStart.Length];

        private ulong origin;

        private Esp32C3 Chip => Board.Chip;

        public override double TimeSeconds => (Chip.Cycles - origin) / (double)Esp32C3Peripherals.ReferenceHz;

        public override bool Halted => Chip.Execution.Halted;

        public override void PowerOn()
        {
            Board.PressReset();
            origin = Chip.Cycles;
            Reconnect();
        }

        /// <summary>Gives the chip's new GPIO the nets' levels again after a chip reset.</summary>
        public void Reconnect()
        {
            Array.Clear(applied);
            UpdatePins();
        }

        public override void RunTo(double limit)
        {
            Limit = limit;
            do
            {
                Chip.RunRound();
                UpdatePins();
                if (Halted)
                {
                    return;
                }
            }
            while (TimeSeconds < Limit - 1e-12);
        }

        /// <summary>Applies a net's level to its pin, unless the pin drives the net itself: an output reads its own
        /// level back.</summary>
        public void Apply(int gpio, bool level)
        {
            var peripherals = Chip.Bus.Peripherals;
            if (null != peripherals.Gpio.DrivenLevel(gpio))
            {
                return;
            }
            peripherals.Gpio.SetInput(gpio, level);
            Chip.Bus.InterruptsDirty = true;
        }

        /// <summary>Drives each wired pin's net as its pad drives the pin, where that changed.</summary>
        public void UpdatePins()
        {
            var peripherals = Chip.Bus.Peripherals;
            foreach (var (gpio, driver, level) in WiredPins)
            {
                uint pad = peripherals.IoMux.Read(0x04 + 4 * (uint)gpio);
                var state = (peripherals.Gpio.DrivenLevel(gpio), 0 != (pad & (1u << 8)), 0 != (pad & (1u << 7)),
                    peripherals.DriveMilliamps(gpio));
                if (applied[gpio] == state)
                {
                    continue;
                }
                bool wasOutput = applied[gpio]?.Output is not null;
                applied[gpio] = state;
                var (output, pullUp, pullDown, milliamps) = state;
                if (output is bool high)
                {
                    if (!wasOutput)
                    {
                        peripherals.Gpio.ReleaseInput(gpio);
                    }
                    driver.Drive(high ? Xiao3V3Volts : 0, Esp32C3OutputOhms(milliamps));
                    continue;
                }
                if (pullUp && pullDown)
                {
                    // Both pulls on: a divider at half the supply.
                    driver.Drive(Xiao3V3Volts / 2, Esp32C3PullOhms / 2);
                }
                else if (pullUp)
                {
                    driver.Drive(Xiao3V3Volts, Esp32C3PullOhms);
                }
                else if (pullDown)
                {
                    driver.Drive(0, Esp32C3PullOhms);
                }
                else
                {
                    driver.Release();
                }
                peripherals.Gpio.SetInput(gpio, level.Level);
                Chip.Bus.InterruptsDirty = true;
            }
        }
    }

    /// <summary>The supplies of the ESP32 boards, powered from USB: 3V3 from the regulator, 5V from USB, and ground.
    /// </summary>
    private void FixEspSupplies()
    {
        foreach (var part in Project.Parts.Where(part => EspParts.IsEsp(part.Type)))
        {
            foreach (var (pin, volts) in new[] { ("3V3", Xiao3V3Volts), ("5V", 5.0), ("GND", 0.0) })
            {
                var node = NodeOf(new PinRef(part.Id, pin));
                if (null != node.FixedVolts && volts != node.FixedVolts)
                {
                    Warnings.Add($"{part.Id}: {pin} is connected to the {node.FixedVolts} V supply: a short circuit.");
                    continue;
                }
                Network.Fix(node, volts);
            }
        }
    }

    private void AddEsp(PartInstance part)
    {
        if (espFirmware?.Invoke(FirmwareStore.Esp32C3Rom) is not { } rom)
        {
            Warnings.Add($"{part.Id}: the ESP32-C3's mask ROM is not available, so the board does nothing. The XIAO " +
                "window (Boards > Seeed XIAO ESP32C3) downloads it.");
            return;
        }
        var board = new XiaoEsp32C3(rom);
        if (null == part.Program)
        {
            Warnings.Add($"{part.Id} has no program. Program > Load program gives it one compiled for the XIAO " +
                "ESP32C3 (Arduino's .ino.merged.bin, or ESP-IDF's application .bin or flasher_args.json).");
        }
        else if (!File.Exists(ProgramPath(part.Program)))
        {
            Warnings.Add($"{part.Id}'s program {part.Program} was not found.");
        }
        else
        {
            try
            {
                var plan = FlashLoader.FromFile(ProgramPath(part.Program), EspChip.Esp32C3, XiaoEsp32C3.FlashSize);
                foreach (var flash in plan.Parts)
                {
                    board.LoadFlash(flash.Offset, flash.Data);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
            {
                Warnings.Add($"{part.Id}'s program {part.Program} cannot be loaded: {e.Message}");
            }
        }
        var esp = new EspInCircuit(part.Id, board);
        esps[part.Id] = esp;
        roundBoards.Add(esp);
        behaviors[part.Id] = board;
        for (int index = 0; XiaoEsp32C3.HeaderPins.Length > index; ++index)
        {
            var partPin = new PinRef(part.Id, $"D{index}");
            if (!IsWired(partPin))
            {
                continue; // nothing on the net to drive or to read
            }
            int gpio = XiaoEsp32C3.HeaderPins[index];
            var node = NodeOf(partPin);
            var level = Esp32C3Gpio.Input(node);
            esp.WiredPins.Add((gpio, Network.Add(new Driver(node)), level));
            level.Changed += signal => esp.Apply(gpio, signal.Level);
            // The ADC reads the net's voltage (A0 to A2 are D0 to D2; GPIO5, D3, is ADC2's channel 0).
            node.Changed += changed => board.SetVoltage(gpio, changed.Volts);
            analogUpdates.Add(() => board.SetVoltage(gpio, node.Volts));
        }
        board.Chip.Rebooted += esp.Reconnect;
        // The Serial Monitor: the board's USB serial port, the computer's only link to the chip (UART0 goes to D6 and
        // D7, not to the USB connector).
        var serial = new ByteSerialConnection(text => board.SendUsbSerial(System.Text.Encoding.Latin1.GetBytes(text)));
        board.Chip.UsbConsoleWritten += data =>
        {
            foreach (byte value in data)
            {
                serial.Receive(value);
            }
        };
        terminals[part.Id] = serial;
        Terminal ??= serial;
    }
}
