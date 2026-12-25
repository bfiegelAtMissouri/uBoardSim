// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: the ESP32-S3, ESP32-C3, and ESP32-C6 Series Datasheets, sections 2.5 (power supply, power-up and reset), 2.6 (flash pins), 3 (boot
// configurations), and 5.2 to 5.4 (recommended conditions, VDD_SPI, DC characteristics); their Hardware Design Guidelines (power supply, chip
// power-up and reset timing, flash, clock source).

using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// A bare ESP32-S3, C3, or C6 (<see cref="BareEspChip"/>) in a design. It runs only from the circuit that its board gives it elsewhere: 3.3 V on
/// every supply pin, its enable pin pulled up, a 40 MHz crystal, and a flash chip, which VDD_SPI can feed. The flash, the crystal, and USB are
/// found by the nets they are on; their signals do not go through the circuit. The strapping pins are read from their nets, so a button on
/// GPIO0 (GPIO9 on the C3 and C6) selects the download mode.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The supplies' recommended range.</summary>
    private const double LowestEspVolts = 3.0, HighestEspVolts = 3.6;

    /// <summary>The enable pin's thresholds, as fractions of the supply (VIH_nRST and VIL_nRST).</summary>
    private const double EnableHigh = 0.75, EnableLow = 0.25;

    /// <summary>The only crystal these chips work with.</summary>
    private const double EspCrystalHertz = 40e6;

    /// <summary>VDD_SPI when the ESP32-S3's GPIO45 is high at reset, for flash made for 1.8 V, and what its regulator gives, 40 mA, as a resistance.
    /// </summary>
    private const double LowFlashVolts = 1.8, LowFlashOhms = 5;

    /// <summary>The least a W25Q takes as a high level, as a fraction of its supply.</summary>
    private const double FlashInputHigh = 0.7;

    /// <summary>The strapping pin that gives VDD_SPI 1.8 V, on the ESP32-S3.</summary>
    private const string FlashVoltageStrap = "GPIO45";

    /// <summary>The W25Q's pins and an ESP32's they go to; the chip starts with the first four.</summary>
    private static readonly (string Flash, string Chip)[] EspFlashWires =
        [("/CS", "SPICS0"), ("CLK", "SPICLK"), ("DI", "SPID"), ("DO", "SPIQ"), ("/WP", "SPIWP"), ("/HOLD", "SPIHD")];

    private const int EspFlashRequiredWires = 4;

    private sealed class BareS3InCircuit(string id, Esp32S3 chip) : S3InCircuit(id, chip)
    {
        public override BoardRadio Radio { get; } = new(RadioChip.Of(chip));

        public override void PressReset() => Chip.Reset();
    }

    private sealed class BareC3InCircuit(string id, Esp32C3 chip) : C3InCircuit(id, chip)
    {
        public override BoardRadio Radio { get; } = new(RadioChip.Of(chip));
    }

    /// <summary>An ESP32-C6, whose radios are not modeled.</summary>
    private sealed class BareC6InCircuit(string id, Esp32C6 chip) : C6InCircuit(id, chip)
    {
        public override BoardRadio? Radio => null;
    }

    private void AddBareEsp(PartInstance part, BareEspChip kind)
    {
        if (espFirmware?.Invoke(EspParts.Rom(part.Type)) is not { } rom)
        {
            Warnings.Add($"{part.Id}: the {kind.Name}'s mask ROM is not available, so the chip does nothing. Run downloads it.");
            return;
        }
        var flash = FlashOf(part);
        int flashBytes = null == flash ? (int)DefaultFlashMegabytes << 20 : FlashBytes(flash);
        EspInCircuit esp;
        UsbComputer? computer = null;
        Action<bool> plug = _ => { };
        switch (kind.Type)
        {
            case BareEspChip.C3Type:
                var c3 = new Esp32C3(flashBytes, NextMac());
                c3.LoadRom(rom);
                esp = new BareC3InCircuit(part.Id, c3);
                behaviors[part.Id] = c3;
                break;
            case BareEspChip.C6Type:
                var c6 = new Esp32C6(flashBytes, NextMac());
                c6.LoadRom(rom);
                esp = new BareC6InCircuit(part.Id, c6);
                behaviors[part.Id] = c6;
                break;
            default:
                var s3 = new Esp32S3(flashBytes, 0, NextMac());
                s3.LoadRom(rom);
                esp = new BareS3InCircuit(part.Id, s3);
                behaviors[part.Id] = s3;
                // Its other USB controller, which TinyUSB uses.
                computer = new UsbComputer();
                plug = pluggedIn =>
                {
                    if (pluggedIn) s3.Bus.Peripherals.UsbOtg.Attach(computer);
                    else s3.Bus.Peripherals.UsbOtg.Detach();
                };
                foreach (string pin in kind.Pins)
                {
                    if (kind.Gpio(pin) is int pad) AddTouchPad(new PinRef(part.Id, pin), s3, pad);
                }
                break;
        }
        LoadBareEsp(part, kind, esp, flash);
        esps[part.Id] = esp;
        roundBoards.Add(esp);

        var ground = NodeOf(new PinRef(part.Id, "GND"));
        var adcNodes = new Dictionary<int, Node>();
        foreach (string pin in kind.Pins)
        {
            var partPin = new PinRef(part.Id, pin);
            if (kind.Gpio(pin) is not int gpio || !IsWired(partPin)) continue;
            var node = NodeOf(partPin);
            var level = Esp32C3Gpio.Input(node);
            esp.WiredPins.Add((gpio, Network.Add(new Driver(node)), level));
            level.Changed += signal => esp.Apply(gpio, signal.Level, Time);
            adcNodes[gpio] = node;
        }
        void Restarted()
        {
            esp.SetAdcSource(gpio => adcNodes.TryGetValue(gpio, out var node) ? node.Volts - ground.Volts : 0);
            esp.Reconnect();
        }
        esp.Rebooted += Restarted;
        Restarted();

        // The Serial Monitor: the computer at the USB connector or, with none on the chip's USB pins, a USB serial adapter on UART0.
        bool overUsb = UsbWired(part, kind.UsbPlus, kind.UsbMinus), usbIn = false;
        var serial = new ByteSerialConnection(text =>
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            if (!overUsb)
            {
                esp.SendUart(bytes);
            }
            else if (usbIn)
            {
                computer?.Type(text);
                esp.SendUsb(bytes);
            }
        });
        void Receive(byte[] data)
        {
            if (!usbIn) return;
            foreach (byte value in data) serial.Receive(value);
        }
        esp.UsbWritten += Receive;
        if (null != computer) computer.Received = Receive;
        esp.UartWritten += value =>
        {
            if (!overUsb) serial.Receive(value);
        };
        terminals[part.Id] = serial;
        Terminal ??= serial;
        WireBareEsp(part, kind, esp, flash, pluggedIn =>
        {
            if (pluggedIn == usbIn) return;
            usbIn = pluggedIn;
            plug(pluggedIn);
        });
    }

    private void LoadBareEsp(PartInstance part, BareEspChip kind, EspInCircuit esp, PartInstance? flash)
    {
        if (null == part.Program)
        {
            Warnings.Add($"{part.Id} has no program. Program > Load program gives it one compiled for the {kind.Name} " +
                "(Arduino's .ino.merged.bin, or ESP-IDF's application .bin or flasher_args.json).");
            return;
        }
        string path = ProgramPath(part.Program);
        if (!File.Exists(path))
        {
            Warnings.Add($"{part.Id}'s program {part.Program} was not found.");
            return;
        }
        // Without a flash chip there is nowhere to put the program. WireBareEsp says what is missing.
        if (null == flash) return;
        try
        {
            foreach (var piece in FlashLoader.FromFile(path, kind.Kind, esp.Flash.Length).Parts) piece.Data.CopyTo(esp.Flash, piece.Offset);
            if (esp.Radio is { } radio && FirmwareSymbols.Beside(path) is { } symbols) GiveRadio(part.Id, radio, symbols);
            RememberEspFlash(part, esp.Flash);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            Warnings.Add($"{part.Id}'s program {part.Program} cannot be loaded: {e.Message}");
        }
    }

    /// <summary>Follows a bare ESP32's supplies, enable pin, crystal, flash, and USB cable, and says what is missing.</summary>
    /// <param name="plug">Called with whether the computer reaches the chip's USB pins.</param>
    private void WireBareEsp(PartInstance part, BareEspChip kind, EspInCircuit esp, PartInstance? flash, Action<bool> plug)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        Node ground = N("GND"), enable = N(kind.Enable), flashOutput = N(BareEspChip.FlashSupply), flashSource = N(kind.FlashSource.Pin);
        double Volts(string pin) => N(pin).Volts - ground.Volts;
        double crystal = CrystalOf(part, BareEspChip.CrystalOut, BareEspChip.CrystalIn);
        var flashSupply = null == flash ? null : NodeOf(new PinRef(flash.Id, "VCC"));
        var flashGround = null == flash ? null : NodeOf(new PinRef(flash.Id, "GND"));
        var openWires = null == flash ? [] : EspFlashWires.Where(wire => !Joined(flash, wire.Flash, part, wire.Chip)).ToList();
        bool started = null != flash && !openWires.Intersect(EspFlashWires.Take(EspFlashRequiredWires)).Any();
        var flashDriver = Network.Add(new Driver(flashOutput));
        var strap = kind.Pins.Contains(FlashVoltageStrap) && IsWired(new PinRef(part.Id, FlashVoltageStrap)) ? N(FlashVoltageStrap) : null;
        bool enabled = false, lowFlash = false;

        bool GroundWired() => IsWiredToOthers(new PinRef(part.Id, "GND")) && GroundToleranceVolts > Math.Abs(ground.Volts);
        bool Supplied(string pin) => Volts(pin) is >= LowestEspVolts and <= HighestEspVolts;
        double FlashVolts() => flashSupply!.Volts - flashGround!.Volts;
        bool FlashAnswers() => started && FlashLowestVolts <= FlashVolts() && Volts(BareEspChip.FlashSupply) >= FlashInputHigh * FlashVolts();

        void Update()
        {
            bool powered = GroundWired() && kind.Supplies.All(Supplied);
            double supply = Volts(kind.Supplies[0]);
            enabled = powered && enable.Volts - ground.Volts >= (enabled ? EnableLow : EnableHigh) * supply;
            esp.Supply(powered, N(kind.Supplies[0]).Volts);
            // The chip takes its strapping pins as it comes out of reset.
            if (!enabled) lowFlash = null != strap && strap.Volts - ground.Volts >= EnableHigh * supply;
            if (!powered) flashDriver.Release();
            else if (lowFlash) flashDriver.Drive(ground.Volts + LowFlashVolts, LowFlashOhms);
            else flashDriver.Drive(flashSource.Volts, kind.FlashSource.Ohms);
            esp.ConnectFlash(FlashAnswers());
            esp.HoldInReset(!enabled || EspCrystalHertz != crystal);
            plug(powered && UsbPluggedIn(part, kind.UsbPlus, kind.UsbMinus));
        }

        var supplies = kind.Supplies.Append(BareEspChip.FlashSupply).Select(N).Append(ground).Append(enable);
        if (null != flash) supplies = supplies.Concat([flashSupply!, flashGround!]);
        if (null != strap) supplies = supplies.Append(strap);
        foreach (var node in supplies.Distinct()) node.Changed += _ => Update();
        UsbCableMoved += Update;
        analogUpdates.Add(() =>
        {
            Update();
            Network.SolveAll();
            Update();
            ReportWiring();
        });

        // What a real one would not start for, or not start its program for, in the order to look at it.
        void ReportWiring()
        {
            void Warn(string text) => Warnings.Add($"{part.Id}: {text}");
            if (!GroundWired()) Warn($"GND (the pad under the chip, pin {kind.Pins.Count + 1}) is not connected to GND, so the chip does nothing.");
            var damaged = kind.Supplies.Where(pin => HighestEspVolts < Volts(pin)).ToList();
            if (0 < damaged.Count) Warn($"{Names(damaged)} above {HighestEspVolts} V: this would damage a real {kind.Name}. Give it 3.3 V.");
            var low = kind.Supplies.Where(pin => LowestEspVolts > Volts(pin)).ToList();
            if (0 < low.Count) Warn($"{Names(low)} without 3.3 V, so the chip does nothing. Every VDD pin but VDD_SPI, which is an output, needs it.");
            if (!IsWired(new PinRef(part.Id, kind.Enable)))
            {
                Warn($"nothing is on {kind.Enable}, which has no pull-up inside, so the chip does not start. Wire it to 3.3 V through 10 kΩ, with 1 µF to GND.");
            }
            if (0 == crystal) Warn($"no crystal is between {BareEspChip.CrystalOut} and {BareEspChip.CrystalIn}, so the chip does not start. Add one of 40 MHz.");
            else if (EspCrystalHertz != crystal) Warn($"the crystal is {crystal / 1e6:0.###} MHz. The {kind.Name} works only with 40 MHz, and is not started here.");
            if (null == flash)
            {
                Warn($"no flash chip is on SPICS0, SPICLK, SPID, and SPIQ, so there is no place for a program (this {kind.Name} has no flash inside). Add a W25Q flash.");
                return;
            }
            string wires = string.Join(", ", openWires.Select(wire => $"wire its {wire.Flash} to {wire.Chip}"));
            if (!started) Warn($"the flash {flash.Id} does not answer: {wires}.");
            else if (0 < openWires.Count) Warn($"the flash {flash.Id}: {wires}. The program runs here without, but a real one built for QIO mode needs it.");
            if (!started || !GroundWired() || 0 < low.Count + damaged.Count) return;
            if (lowFlash)
            {
                Warn($"{FlashVoltageStrap} is high at reset, which sets VDD_SPI to 1.8 V, too low for a W25Q flash, so the program does not start.");
            }
            else if (FlashLowestVolts > FlashVolts()) Warn($"the flash {flash.Id} has no 3.3 V between VCC and GND, so it does not answer. VDD_SPI can supply it.");
        }

        static string Names(List<string> pins) => string.Join(", ", pins) + (1 == pins.Count ? " is" : " are");
    }
}
