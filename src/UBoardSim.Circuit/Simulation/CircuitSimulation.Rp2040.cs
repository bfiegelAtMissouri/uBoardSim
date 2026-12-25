// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 1.4 (pinout), 2.9 (power supplies), 2.10 (core supply regulator), 2.12 (power-on reset and
// brown-out), and 5.5 (electrical characteristics); Raspberry Pi, Hardware design with RP2040 (the minimal design).

using System.Buffers.Binary;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// A bare RP2040 (<see cref="PicoParts.Rp2040"/>) in a design. It runs only from the circuit that its board gives it elsewhere:
/// IOVDD, the core supply on DVDD (from its own regulator), a flash chip on the QSPI pins, a crystal, and USB through a connector. The
/// flash, the crystal, and USB are found by the nets they are on; their signals do not go through the circuit.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The part types that stand beside a bare chip: a quartz crystal, a Winbond W25Q flash, and a USB connector to the
    /// computer.</summary>
    public const string Crystal = "crystal", QspiFlashChip = "w25q-flash", UsbConnector = "usb-connector";

    /// <summary>The crystal's frequency in hertz, and the flash's size in megabytes.</summary>
    public const string CrystalHertzParam = "hertz", FlashMegabytesParam = "megabytes";

    private const double DefaultCrystalHertz = 12e6, DefaultFlashMegabytes = 4;

    /// <summary>IOVDD, USB_VDD, ADC_AVDD, and VREG_VIN from their lowest to their highest recommended voltages.</summary>
    private const double LowestIoVolts = 1.62, HighestIoVolts = 3.63, LowestUsbVolts = 3.135, HighestRegulatorVolts = 5.5;

    /// <summary>The core starts above the power-on reset's typical threshold, and a running one resets below the brown-out
    /// detector's; the regulator's highest setting is 1.30 V.</summary>
    private const double CoreStartVolts = 0.957, CoreBrownOutVolts = 0.860, HighestCoreVolts = 1.35;

    /// <summary>The most a supply's ground may be from 0 V, and the most a series resistor in the crystal's or USB's lines may be.
    /// </summary>
    private const double GroundToleranceVolts = 0.2, CrystalSeriesOhms = 10_000, UsbSeriesOhms = 100, RegulatorOhms = 0.5;

    /// <summary>The W25Q's pins and the RP2040's they go to.</summary>
    private static readonly (string Flash, string Chip)[] QspiWires =
        [("/CS", "QSPI_SS"), ("CLK", "QSPI_SCLK"), ("DI", "QSPI_SD0"), ("DO", "QSPI_SD1"), ("/WP", "QSPI_SD2"), ("/HOLD", "QSPI_SD3")];

    private static readonly string[] IoSupplies = ["IOVDD", "IOVDD2", "IOVDD3", "IOVDD4", "IOVDD5", "IOVDD6"], CoreSupplies = ["DVDD", "DVDD2"];

    private int FlashBytes(PartInstance flash) => (int)Param(flash, FlashMegabytesParam, DefaultFlashMegabytes) << 20;

    /// <summary>The flash chip that shares a net with the chip's QSPI chip select, clock, or a data line; null for none.</summary>
    private PartInstance? FlashOf(PartInstance chip) => Project.Parts.FirstOrDefault(part => QspiFlashChip == part.Type
        && QspiWires.Any(wire => Joined(part, wire.Flash, chip, wire.Chip)));

    private bool Joined(PartInstance a, string pinA, PartInstance b, string pinB) =>
        NodeOf(new PinRef(a.Id, pinA)) == NodeOf(new PinRef(b.Id, pinB));

    /// <summary>Whether two nets are one, or joined by a resistor of at most <paramref name="ohms"/>.</summary>
    private bool Reaches(Node a, Node b, double ohms) => a == b || ValueBetween(a, b, false) is { } value && ohms >= value;

    /// <summary>Whether every block of a UF2 file lies within a flash of <paramref name="bytes"/>.</summary>
    private static bool Fits(byte[] uf2, int bytes)
    {
        const int BlockSize = 512, AddressAt = 12, SizeAt = 16;
        const uint FlashStart = 0x1000_0000, FlashEnd = 0x1100_0000;
        for (int block = 0; uf2.Length >= block + BlockSize; block += BlockSize)
        {
            uint address = BinaryPrimitives.ReadUInt32LittleEndian(uf2.AsSpan(block + AddressAt));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(uf2.AsSpan(block + SizeAt));
            if (address is >= FlashStart and < FlashEnd && bytes < address - FlashStart + (long)size) return false;
        }
        return true;
    }

    /// <summary>The frequency of the crystal between XIN and XOUT, with or without a series resistor at XOUT; 0 for none.</summary>
    private double CrystalOf(PartInstance chip)
    {
        Node input = NodeOf(new PinRef(chip.Id, "XIN")), output = NodeOf(new PinRef(chip.Id, "XOUT"));
        foreach (var part in Project.Parts.Where(part => Crystal == part.Type))
        {
            Node one = NodeOf(new PinRef(part.Id, "1")), two = NodeOf(new PinRef(part.Id, "2"));
            if ((one == input && Reaches(two, output, CrystalSeriesOhms)) || (two == input && Reaches(one, output, CrystalSeriesOhms)))
            {
                return Param(part, CrystalHertzParam, DefaultCrystalHertz);
            }
        }
        return 0;
    }

    /// <summary>Whether USB_DP and USB_DM reach the D+ and D- of a USB connector with its cable in.</summary>
    private bool UsbPluggedIn(PartInstance chip) => Project.Parts.Any(part => UsbConnector == part.Type
        && UsbCableIn(part)
        && Reaches(NodeOf(new PinRef(part.Id, "D+")), NodeOf(new PinRef(chip.Id, "USB_DP")), UsbSeriesOhms)
        && Reaches(NodeOf(new PinRef(part.Id, "D-")), NodeOf(new PinRef(chip.Id, "USB_DM")), UsbSeriesOhms));

    private void WireBareRp2040(PartInstance part, PicoInCircuit pico, PartInstance? flash, Driver runPullUp, DigitalSignal runLevel)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        var chip = pico.Board.Rp2040!;
        Node ground = N("GND"), test = N("TESTEN"), regulatorIn = N("VREG_VIN"), usbSupply = N("USB_VDD"), analogSupply = N("ADC_AVDD");
        double Volts(string pin) => N(pin).Volts - ground.Volts;

        double crystal = CrystalOf(part);
        chip.CrystalHertz = (ulong)crystal;
        var flashSupply = null == flash ? null : NodeOf(new PinRef(flash.Id, "VCC"));
        var flashGround = null == flash ? null : NodeOf(new PinRef(flash.Id, "GND"));
        var openWires = null == flash ? [] : QspiWires.Where(wire => !Joined(flash, wire.Flash, part, wire.Chip)).ToList();

        // The regulator's output, and the pull-ups of RUN and the flash's chip select.
        var regulator = Network.Add(new Driver(N("VREG_VOUT")));
        var select = N("QSPI_SS");
        var selectPullUp = Network.Add(new Driver(select));
        var selectLevel = RpGpio.Input(select);
        selectLevel.Changed += _ => UpdateBootsel();
        void UpdateBootsel() => pico.Board.Bootsel = pico.Powered && !selectLevel.Level;

        bool GroundWired() => IsWired(new PinRef(part.Id, "GND")) && GroundToleranceVolts > Math.Abs(ground.Volts);
        bool IoPowered(string pin) => Volts(pin) is >= LowestIoVolts and <= HighestIoVolts;
        bool CorePowered(string pin) => Volts(pin) is var volts && (pico.Powered ? CoreBrownOutVolts : CoreStartVolts) <= volts && HighestCoreVolts >= volts;
        bool TestMode() => LowestIoVolts < test.Volts - ground.Volts;

        void UpdateRegulator()
        {
            double input = regulatorIn.Volts - ground.Volts, output = chip.Regulator.OutputVolts;
            if (LowestIoVolts <= input && HighestRegulatorVolts >= input && 0 < output) regulator.Drive(ground.Volts + output, RegulatorOhms);
            else regulator.Release();
        }

        void Update()
        {
            UpdateRegulator();
            bool powered = GroundWired() && IoSupplies.All(IoPowered) && CoreSupplies.All(CorePowered) && !TestMode();
            double io = N("IOVDD").Volts;
            pico.Supply(powered, io);
            if (powered)
            {
                runPullUp.Drive(io, RpPullOhms);
                selectPullUp.Drive(io, RpPullOhms);
            }
            else
            {
                runPullUp.Release();
                selectPullUp.Release();
            }
            chip.Flash.Connected = null != flash && 0 == openWires.Count && 2.7 <= flashSupply!.Volts - flashGround!.Volts;
            pico.Board.Connections.UsbHost.Cable = UsbPluggedIn(part) && LowestUsbVolts <= usbSupply.Volts - ground.Volts;
            pico.Held = !powered || !runLevel.Level;
            UpdateBootsel();
        }

        foreach (int channel in Enumerable.Range(0, PicoBoard.GpioPins - 26))
        {
            var pin = new PinRef(part.Id, $"GPIO{26 + channel}");
            if (!IsWired(pin)) continue;
            var node = NodeOf(pin);
            // The ADC measures against ADC_AVDD; the chip's model against 3.3 V.
            void Measure()
            {
                double reference = analogSupply.Volts - ground.Volts;
                pico.Board.SetAdcVoltage(channel, LowestIoVolts > reference ? 0 : (node.Volts - ground.Volts) * Pico3V3Volts / reference);
            }
            node.Changed += _ => Measure();
            if (analogSupply != node) analogSupply.Changed += _ => Measure();
            analogUpdates.Add(Measure);
        }

        runLevel.Changed += _ => pico.Held = !pico.Powered || !runLevel.Level;
        var supplies = IoSupplies.Concat(CoreSupplies).Select(N).Concat([ground, test, regulatorIn, usbSupply]);
        if (null != flash) supplies = supplies.Concat([flashSupply!, flashGround!]);
        foreach (var node in supplies.Distinct()) node.Changed += _ => Update();
        double regulated = chip.Regulator.OutputVolts;
        pico.RoundEnded = () =>
        {
            if (regulated == chip.Regulator.OutputVolts) return;
            regulated = chip.Regulator.OutputVolts;
            UpdateRegulator();
        };
        UpdateRegulator();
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
            string id = part.Id;
            void Warn(string text) => Warnings.Add($"{id}: {text}");
            if (!GroundWired()) Warn("GND (the pad under the chip, pin 57) is not connected to GND, so the chip does nothing.");
            var damaged = IoSupplies.Concat(["USB_VDD", "ADC_AVDD"]).Where(pin => HighestIoVolts < Volts(pin)).ToList();
            if (0 < damaged.Count) Warn($"{List(damaged)} above {HighestIoVolts} V: this would damage a real RP2040. Give it 3.3 V.");
            var low = IoSupplies.Where(pin => LowestIoVolts > Volts(pin)).ToList();
            if (0 < low.Count) Warn($"{List(low)} without 3.3 V, so the chip does nothing. Every IOVDD pin needs it.");
            if (CoreSupplies.Any(pin => HighestCoreVolts < Volts(pin))) Warn("DVDD is the 1.1 V core supply; this voltage would damage a real RP2040. Wire it to VREG_VOUT.");
            else if (!CoreSupplies.All(CorePowered))
            {
                Warn(LowestIoVolts > Volts("VREG_VIN")
                    ? "VREG_VIN has no 3.3 V, so the chip's regulator makes no 1.1 V for DVDD, and the chip does nothing."
                    : $"{List(CoreSupplies.Where(pin => !CorePowered(pin)))} without the 1.1 V core supply, so the chip does nothing. Wire VREG_VOUT to both DVDD pins.");
            }
            if (TestMode()) Warn("TESTEN is high, which puts the chip in the factory's test mode. Wire it to GND.");
            if (null == flash) Warn("no flash chip is on the QSPI pins, so there is no place for a program (the RP2040 has no flash inside). Add a W25Q flash.");
            else if (0 < openWires.Count)
            {
                Warn($"the flash {flash.Id} does not answer: " + string.Join(", ", openWires.Select(wire => $"wire its {wire.Flash} to {wire.Chip}")) + ".");
            }
            else if (!chip.Flash.Connected) Warn($"the flash {flash.Id} has no 3.3 V between VCC and GND, so it does not answer.");
            if (0 == crystal) Warn("no crystal is between XIN and XOUT. The chip starts on its own ring oscillator, and most programs then wait forever for the crystal.");
            else if (DefaultCrystalHertz != crystal) Warn($"the crystal is {crystal / 1e6:0.###} MHz. USB and programs built for the usual 12 MHz run at wrong speeds.");
        }

        static string List(IEnumerable<string> pins)
        {
            var names = pins.ToList();
            return string.Join(", ", names) + (1 == names.Count ? " is" : " are");
        }
    }
}
