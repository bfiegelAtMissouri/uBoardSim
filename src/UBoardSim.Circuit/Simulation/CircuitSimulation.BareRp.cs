// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 1.4 (pinout), 2.9 (power supplies), 2.10 (core supply regulator), 2.12 (power-on reset and
// brown-out), and 5.5 (electrical characteristics); Raspberry Pi, Hardware design with RP2040 (the minimal design). RP2350 Datasheet, sections
// 1.2 (pinout), 6.1 (power supplies), 6.3 (core voltage regulator), 7.6 (power-on reset and brown-out), and 14.9.5 (supply ranges).

using System.Buffers.Binary;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// A bare RP2040 or RP2350 (<see cref="PicoParts.IsBareChip"/>) in a design. It runs only from the circuit that its board gives it elsewhere:
/// IOVDD, the core supply on DVDD (from its own regulator), a flash chip on the QSPI pins, a crystal, and USB through a connector. The
/// flash, the crystal, and USB are found by the nets they are on; their signals do not go through the circuit. The RP2350's regulator
/// switches at 3 MHz, far faster than the circuit is stepped: VREG_LX is driven at the average of its square wave.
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

    /// <summary>The core starts above the power-on reset's typical threshold, and a running RP2040 resets below the brown-out
    /// detector's; the RP2040's regulator goes to 1.30 V, and the RP2350's higher for a program that asks for it.</summary>
    private const double CoreStartVolts = 0.957, CoreBrownOutVolts = 0.860, HighestCoreVolts = 1.35;

    /// <summary>The least an RP2350's core runs at with its brown-out detector off: the regulator's lowest setting.</summary>
    private const double LowestCoreVolts = 0.55;

    /// <summary>What an RP2350's core draws, as a resistance: 14 mA, from the 6.5 mA that the data sheet's table 1693 gives VREG_VIN in USB boot mode
    /// and the regulator's efficiency.</summary>
    private const double CoreLoadOhms = 80;

    /// <summary>The RP2350's VREG_VIN at its lowest, and the most VREG_AVDD may be below 3.3 V.</summary>
    private const double LowestSwitchingVolts = 2.7, LowestAnalogVolts = 3.135;

    /// <summary>The most a supply's ground may be from 0 V, and the most a series resistor in the crystal's or USB's lines may be.
    /// </summary>
    private const double GroundToleranceVolts = 0.2, CrystalSeriesOhms = 10_000, UsbSeriesOhms = 100, RegulatorOhms = 0.5;

    /// <summary>The resistance that VREG_LX's average has behind it: its feedback leaves little.</summary>
    private const double SwitchingRegulatorOhms = 0.1;

    /// <summary>The W25Q's pins and the chip's they go to.</summary>
    private static readonly (string Flash, string Chip)[] QspiWires =
        [("/CS", "QSPI_SS"), ("CLK", "QSPI_SCLK"), ("DI", "QSPI_SD0"), ("DO", "QSPI_SD1"), ("/WP", "QSPI_SD2"), ("/HOLD", "QSPI_SD3")];

    /// <summary>What differs between the bare chips: the names of the supply pins that must have their voltage for the chip to run, and of
    /// those with a voltage of their own.</summary>
    /// <param name="Core">The core supply's pins.</param>
    /// <param name="Required">Other pins that need 3.3 V for the chip to run.</param>
    /// <param name="Usb">The supply of the USB pins.</param>
    /// <param name="Flash">The supply of the QSPI pins.</param>
    private sealed record BareRpChip(string Name, int GroundPad, string[] Core, string[] Required, string Usb, string Flash)
    {
        public string[] Io { get; } = ["IOVDD", "IOVDD2", "IOVDD3", "IOVDD4", "IOVDD5", "IOVDD6"];

        /// <summary>The pins that more than 3.63 V would damage.</summary>
        public IEnumerable<string> LowVoltage => Io.Concat(Required).Concat([Usb, Flash, "ADC_AVDD"]).Distinct();
    }

    private static readonly BareRpChip BareRp2040 = new("RP2040", 57, ["DVDD", "DVDD2"], [], "USB_VDD", "IOVDD"),
        BareRp2350 = new("RP2350", 61, ["DVDD", "DVDD2", "DVDD3"], ["VREG_AVDD", "USB_OTP_VDD"], "USB_OTP_VDD", "QSPI_IOVDD");

    private int FlashBytes(PartInstance flash) => (int)Param(flash, FlashMegabytesParam, DefaultFlashMegabytes) << 20;

    /// <summary>The flash chip that shares a net with a bare chip's flash chip select, clock, or a data line; null for none.</summary>
    private PartInstance? FlashOf(PartInstance chip) => Project.Parts.FirstOrDefault(part => QspiFlashChip == part.Type
        && (PicoParts.IsBareChip(chip.Type) ? QspiWires : EspFlashWires).Any(wire => Joined(part, wire.Flash, chip, wire.Chip)));

    private bool Joined(PartInstance a, string pinA, PartInstance b, string pinB) =>
        NodeOf(new PinRef(a.Id, pinA)) == NodeOf(new PinRef(b.Id, pinB));

    /// <summary>Whether two nets are one, or joined by a resistor of at most <paramref name="ohms"/>.</summary>
    private bool Reaches(Node a, Node b, double ohms) => a == b || ValueBetween(a, b, false) is { } value && ohms >= value;

    /// <summary>The net at the other end of a coil on <paramref name="node"/>; null for none.</summary>
    private Node? AcrossInductor(Node node)
    {
        foreach (var part in Project.Parts.Where(part => Inductor == part.Type))
        {
            Node one = NodeOf(new PinRef(part.Id, "1")), two = NodeOf(new PinRef(part.Id, "2"));
            if (one == two) continue;
            if (one == node) return two;
            if (two == node) return one;
        }
        return null;
    }

    /// <summary>Whether every block of a UF2 file lies within a flash of <paramref name="bytes"/>. The block of the absolute family that programs
    /// for the RP2350 start with, for an erratum of its boot ROM, is not a part of the program.</summary>
    private static bool Fits(byte[] uf2, int bytes)
    {
        const int BlockSize = 512, AddressAt = 12, SizeAt = 16, FamilyAt = 28;
        const uint FlashStart = 0x1000_0000, FlashEnd = 0x1100_0000, AbsoluteFamily = 0xE48B_FF57;
        for (int block = 0; uf2.Length >= block + BlockSize; block += BlockSize)
        {
            if (AbsoluteFamily == BinaryPrimitives.ReadUInt32LittleEndian(uf2.AsSpan(block + FamilyAt))) continue;
            uint address = BinaryPrimitives.ReadUInt32LittleEndian(uf2.AsSpan(block + AddressAt));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(uf2.AsSpan(block + SizeAt));
            if (address is >= FlashStart and < FlashEnd && bytes < address - FlashStart + (long)size) return false;
        }
        return true;
    }

    /// <summary>The frequency of the crystal between a chip's oscillator pins, with or without a series resistor at the output; 0 for none.</summary>
    private double CrystalOf(PartInstance chip) => CrystalOf(chip, "XIN", "XOUT");

    private double CrystalOf(PartInstance chip, string inputPin, string outputPin)
    {
        Node input = NodeOf(new PinRef(chip.Id, inputPin)), output = NodeOf(new PinRef(chip.Id, outputPin));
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
    private bool UsbPluggedIn(PartInstance chip) => UsbPluggedIn(chip, "USB_DP", "USB_DM");

    private bool UsbPluggedIn(PartInstance chip, string plusPin, string minusPin) => ConnectorOf(chip, plusPin, minusPin) is { } part && UsbCableIn(part);

    /// <summary>Whether a USB connector is on the chip's USB pins, with its cable in or out.</summary>
    private bool UsbWired(PartInstance chip, string plusPin, string minusPin) => null != ConnectorOf(chip, plusPin, minusPin);

    private PartInstance? ConnectorOf(PartInstance chip, string plusPin, string minusPin) => Project.Parts.FirstOrDefault(part => UsbConnector == part.Type
        && Reaches(NodeOf(new PinRef(part.Id, "D+")), NodeOf(new PinRef(chip.Id, plusPin)), UsbSeriesOhms)
        && Reaches(NodeOf(new PinRef(part.Id, "D-")), NodeOf(new PinRef(chip.Id, minusPin)), UsbSeriesOhms));

    private void WireBareRp(PartInstance part, PicoInCircuit pico, PartInstance? flash, Driver runPullUp, DigitalSignal runLevel)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        var board = pico.Board;
        var chip = null != board.Rp2040 ? BareRp2040 : BareRp2350;
        Node ground = N("GND"), usbSupply = N(chip.Usb), analogSupply = N("ADC_AVDD"), flashPins = N(chip.Flash);
        double Volts(string pin) => N(pin).Volts - ground.Volts;

        double crystal = CrystalOf(part);
        if (null != board.Rp2040) board.Rp2040.CrystalHertz = (ulong)crystal;
        else board.Rp2350!.CrystalHertz = (ulong)crystal;
        var flashSupply = null == flash ? null : NodeOf(new PinRef(flash.Id, "VCC"));
        var flashGround = null == flash ? null : NodeOf(new PinRef(flash.Id, "GND"));
        var openWires = null == flash ? [] : QspiWires.Where(wire => !Joined(flash, wire.Flash, part, wire.Chip)).ToList();
        CoreRegulator regulator = null != board.Rp2040 ? new LinearCoreRegulator(this, part, board.Rp2040) : new SwitchingCoreRegulator(this, part, board.Rp2350!);

        // The pull-ups of RUN and the flash's chip select.
        var select = N("QSPI_SS");
        var selectPullUp = Network.Add(new Driver(select));
        var selectLevel = RpGpio.Input(select);
        selectLevel.Changed += _ => UpdateBootsel();
        void UpdateBootsel() => board.Bootsel = pico.Powered && !selectLevel.Level;

        bool GroundWired() => IsWiredToOthers(new PinRef(part.Id, "GND")) && GroundToleranceVolts > Math.Abs(ground.Volts);
        bool IoPowered(string pin) => Volts(pin) is >= LowestIoVolts and <= HighestIoVolts;
        bool RequiredPowered(string pin) => Volts(pin) is >= LowestAnalogVolts and <= HighestIoVolts;
        // A program can ask an RP2350's regulator for more than 1.30 V, and gets it.
        bool CoreTooHigh(string pin) => Math.Max(HighestCoreVolts, 1.25 * regulator.OutputVolts) < Volts(pin);
        bool CorePowered(string pin) => (pico.Powered ? regulator.BrownOutVolts : CoreStartVolts) <= Volts(pin) && !CoreTooHigh(pin);
        bool TestMode() => null != board.Rp2040 && LowestIoVolts < Volts("TESTEN");

        void Update()
        {
            regulator.Update();
            bool powered = GroundWired() && chip.Io.All(IoPowered) && chip.Required.All(RequiredPowered) && chip.Core.All(CorePowered) && !TestMode();
            double io = N("IOVDD").Volts;
            pico.Supply(powered, io);
            if (powered)
            {
                runPullUp.Drive(io, RpPullOhms);
                selectPullUp.Drive(flashPins.Volts, RpPullOhms);
            }
            else
            {
                runPullUp.Release();
                selectPullUp.Release();
            }
            board.FlashChip.Connected = null != flash && 0 == openWires.Count && LowestIoVolts <= flashPins.Volts - ground.Volts
                && 2.7 <= flashSupply!.Volts - flashGround!.Volts;
            board.Connections.UsbHost.Cable = UsbPluggedIn(part) && LowestUsbVolts <= usbSupply.Volts - ground.Volts;
            pico.Held = !powered || !runLevel.Level;
            // A reset puts the regulator's settings back.
            regulator.Update();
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
                board.SetAdcVoltage(channel, LowestIoVolts > reference ? 0 : (node.Volts - ground.Volts) * Pico3V3Volts / reference);
            }
            node.Changed += _ => Measure();
            if (analogSupply != node) analogSupply.Changed += _ => Measure();
            analogUpdates.Add(Measure);
        }

        runLevel.Changed += _ => pico.Held = !pico.Powered || !runLevel.Level;
        var supplies = chip.LowVoltage.Except(["ADC_AVDD"]).Concat(chip.Core).Select(N).Concat(regulator.Supplies).Append(ground);
        if (null != board.Rp2040) supplies = supplies.Append(N("TESTEN"));
        if (null != flash) supplies = supplies.Concat([flashSupply!, flashGround!]);
        foreach (var node in supplies.Distinct()) node.Changed += _ => Update();
        double regulated = regulator.OutputVolts;
        pico.RoundEnded = () =>
        {
            double volts = regulator.OutputVolts;
            if (regulated == volts) return;
            regulated = volts;
            regulator.Update();
        };
        regulator.Update();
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
            if (!GroundWired()) Warn($"GND (the pad under the chip, pin {chip.GroundPad}) is not connected to GND, so the chip does nothing.");
            var damaged = chip.LowVoltage.Where(pin => HighestIoVolts < Volts(pin)).ToList();
            if (0 < damaged.Count) Warn($"{List(damaged)} above {HighestIoVolts} V: this would damage a real {chip.Name}. Give it 3.3 V.");
            var low = chip.Io.Where(pin => LowestIoVolts > Volts(pin)).ToList();
            if (0 < low.Count) Warn($"{List(low)} without 3.3 V, so the chip does nothing. Every IOVDD pin needs it.");
            var missing = chip.Required.Where(pin => LowestAnalogVolts > Volts(pin)).ToList();
            if (0 < missing.Count) Warn($"{List(missing)} without 3.3 V, so the chip does nothing.");
            if (regulator.Fault is { } fault) Warn(fault);
            else if (chip.Core.Any(CoreTooHigh)) Warn($"DVDD is the 1.1 V core supply; this voltage would damage a real {chip.Name}. {regulator.HowToWire}");
            else if (chip.Core.Where(pin => !CorePowered(pin) && !regulator.Feeds(N(pin))).ToList() is { Count: > 0 } unfed)
            {
                Warn(regulator.MissingSupply is { } supply ? $"{supply}, so the chip's regulator makes no 1.1 V for DVDD, and the chip does nothing."
                    : $"{List(unfed)} without the 1.1 V core supply, so the chip does nothing. {regulator.HowToWire}");
            }
            if (TestMode()) Warn("TESTEN is high, which puts the chip in the factory's test mode. Wire it to GND.");
            if (null == flash) Warn($"no flash chip is on the QSPI pins, so there is no place for a program (the {chip.Name} has no flash inside). Add a W25Q flash.");
            else if (0 < openWires.Count)
            {
                Warn($"the flash {flash.Id} does not answer: " + string.Join(", ", openWires.Select(wire => $"wire its {wire.Flash} to {wire.Chip}")) + ".");
            }
            else if (chip.Flash is var supplyPin && !chip.Io.Contains(supplyPin) && LowestIoVolts > Volts(supplyPin))
            {
                Warn($"{supplyPin} has no 3.3 V, so the chip cannot reach the flash {flash.Id}.");
            }
            else if (!board.FlashChip.Connected) Warn($"the flash {flash.Id} has no 3.3 V between VCC and GND, so it does not answer.");
            if (0 == crystal) Warn("no crystal is between XIN and XOUT. The chip starts on its own ring oscillator, and most programs then wait forever for the crystal.");
            else if (DefaultCrystalHertz != crystal) Warn($"the crystal is {crystal / 1e6:0.###} MHz. USB and programs built for the usual 12 MHz run at wrong speeds.");
        }

        static string List(IEnumerable<string> pins)
        {
            var names = pins.ToList();
            return string.Join(", ", names) + (1 == names.Count ? " is" : " are");
        }
    }

    /// <summary>A bare chip's own supply for its core, as its pins are wired.</summary>
    private abstract class CoreRegulator(CircuitSimulation simulation, PartInstance part)
    {
        protected Node Ground { get; } = simulation.NodeOf(new PinRef(part.Id, "GND"));

        protected Node Input { get; } = simulation.NodeOf(new PinRef(part.Id, "VREG_VIN"));

        /// <summary>The nets whose voltages decide what the regulator does.</summary>
        public abstract IEnumerable<Node> Supplies { get; }

        /// <summary>The voltage that the chip's registers ask for, 0 for none.</summary>
        public abstract double OutputVolts { get; }

        /// <summary>The core voltage below which the running chip resets.</summary>
        public abstract double BrownOutVolts { get; }

        /// <summary>What keeps the regulator from working, or makes it harm the chip; null for nothing.</summary>
        public virtual string? Fault => null;

        /// <summary>The start of a sentence that names the supply the regulator lacks; null when it has what it needs.</summary>
        public abstract string? MissingSupply { get; }

        public abstract string HowToWire { get; }

        /// <summary>Whether the regulator brings <paramref name="node"/> to the core's voltage, now or once a capacitor there has charged.</summary>
        public abstract bool Feeds(Node node);

        /// <summary>Drives the output as the supplies and the registers have it now.</summary>
        public abstract void Update();
    }

    /// <summary>The RP2040's: VREG_VOUT, the output of a linear regulator.</summary>
    private sealed class LinearCoreRegulator(CircuitSimulation simulation, PartInstance part, Rp2040.Rp2040Chip chip) : CoreRegulator(simulation, part)
    {
        private readonly Node outputNode = simulation.NodeOf(new PinRef(part.Id, "VREG_VOUT"));
        private readonly Driver output = simulation.Network.Add(new Driver(simulation.NodeOf(new PinRef(part.Id, "VREG_VOUT"))));

        public override IEnumerable<Node> Supplies => [Input];

        public override double OutputVolts => chip.Regulator.OutputVolts;

        public override double BrownOutVolts => CoreBrownOutVolts;

        public override string? MissingSupply => LowestIoVolts > Input.Volts - Ground.Volts ? "VREG_VIN has no 3.3 V" : null;

        public override string HowToWire => "Wire VREG_VOUT to both DVDD pins.";

        public override bool Feeds(Node node) => outputNode == node && null == MissingSupply;

        public override void Update()
        {
            if (null == MissingSupply && HighestRegulatorVolts >= Input.Volts - Ground.Volts && 0 < OutputVolts) output.Drive(Ground.Volts + OutputVolts, RegulatorOhms);
            else output.Release();
        }
    }

    /// <summary>The RP2350's: VREG_LX, a switched output that a coil and a capacitor smooth, with VREG_FB on the smooth side.</summary>
    private sealed class SwitchingCoreRegulator : CoreRegulator
    {
        private readonly Rp2350.Rp2350Chip chip;
        private readonly Node analog, powerGround, feedback;
        private readonly Node? smooth;
        private readonly Driver output;
        private readonly bool outputWired;

        public SwitchingCoreRegulator(CircuitSimulation simulation, PartInstance part, Rp2350.Rp2350Chip chip) : base(simulation, part)
        {
            Node N(string pin) => simulation.NodeOf(new PinRef(part.Id, pin));
            this.chip = chip;
            (analog, powerGround, feedback) = (N("VREG_AVDD"), N("VREG_PGND"), N("VREG_FB"));
            var switched = N("VREG_LX");
            outputWired = simulation.IsWired(new PinRef(part.Id, "VREG_LX"));
            smooth = simulation.AcrossInductor(switched);
            output = simulation.Network.Add(new Driver(switched));
            simulation.Network.Add(new Conductance(N("DVDD"), Ground, CoreLoadOhms));
        }

        /// <summary>Whether VREG_FB sees the regulator's output.</summary>
        private bool Regulates => null != smooth && smooth == feedback;

        public override IEnumerable<Node> Supplies => [Input, analog, powerGround];

        public override double OutputVolts => chip.Powman.RegulatorOutputVolts;

        public override double BrownOutVolts => chip.Powman.BrownOutVolts ?? LowestCoreVolts;

        public override string? Fault => !outputWired || null != MissingSupply || Regulates ? null
            : null == smooth ? "VREG_LX is a switched output, not a steady 1.1 V. Put a 3.3 µH inductor between it and DVDD."
            : "VREG_FB is not on DVDD's side of the inductor, so the regulator does not see its own output and raises it without limit. This would damage a real RP2350.";

        public override string? MissingSupply => LowestSwitchingVolts > Input.Volts - Ground.Volts ? "VREG_VIN has no 3.3 V"
            : LowestAnalogVolts > analog.Volts - Ground.Volts ? "VREG_AVDD has no 3.3 V"
            : GroundToleranceVolts < Math.Abs(powerGround.Volts - Ground.Volts) || (powerGround != Ground && null == powerGround.FixedVolts) ? "VREG_PGND is not connected to GND"
            : null;

        public override string HowToWire => "Wire VREG_LX through a 3.3 µH inductor to VREG_FB and all three DVDD pins.";

        public override bool Feeds(Node node) => Regulates && smooth == node && null == MissingSupply;

        public override void Update()
        {
            double input = Input.Volts - Ground.Volts;
            if (null != MissingSupply || HighestRegulatorVolts < input || 0 == OutputVolts || null == smooth) output.Release();
            else output.Drive(Ground.Volts + (Regulates ? Math.Min(input, OutputVolts) : input), SwitchingRegulatorOhms);
        }
    }
}
