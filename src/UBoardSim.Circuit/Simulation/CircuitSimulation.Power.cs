// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// References: Diodes Incorporated's AP2112 data sheet, DS39724 revision 2 - 2; Microchip's MCP73831/2 data sheet, DS20001984G. Values are the
// typical ones.

using UBoardSim.Circuit.Analog;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>The parts that power a board from USB or a battery.</summary>
public sealed partial class CircuitSimulation
{
    public const string LithiumBattery = "lipo-battery", JstConnector = "jst-ph-connector", Ap2112 = "ap2112k-3.3", Mcp73831 = "mcp73831", Lsm6dsr = "lsm6dsr";

    public const string PluggedInParam = "pluggedIn", BatteryChargeParam = "charge";

    private const double UsbVolts = 5;

    /// <summary>The fixed regulators between supply nets, each after the one that feeds it.</summary>
    private readonly List<(AnalogSpec Spec, Node Input, Node Ground, Node Output)> regulatedSupplies = [];

    /// <summary>Raised when a USB cable is plugged in or pulled out.</summary>
    private event Action? UsbCableMoved;

    /// <summary>Whether a USB connector's cable is in: as it is now, or as the design has it before the parts are built.</summary>
    private bool UsbCableIn(PartInstance connector) => behaviors.TryGetValue(connector.Id, out var behavior) && behavior is UsbCable cable
        ? cable.PluggedIn
        : 0.5 <= Param(connector, PluggedInParam, 1);

    private void AddUsbConnector(PartInstance part)
    {
        var bus = NodeOf(new PinRef(part.Id, "VBUS"));
        behaviors[part.Id] = new UsbCable(UsbCableIn(part), () =>
        {
            if (null != bus.FixedVolts)
            {
                Network.MoveSupply(bus, UsbCableIn(part) ? UsbVolts : 0);
                foreach (var (spec, input, ground, output) in regulatedSupplies)
                {
                    double low = ground.FixedVolts!.Value;
                    Network.MoveSupply(output, low + RegulatedVolts(spec, input.FixedVolts!.Value - low));
                }
            }
            UsbCableMoved?.Invoke();
        });
    }

    /// <summary>A fixed regulator whose IN is on a net that is not a supply, such as one behind a diode or on a battery: it takes from IN what OUT
    /// gives. Returns whether <paramref name="part"/> is one.</summary>
    private bool AddRegulatorBetweenNets(PartInstance part)
    {
        const double PassOhms = 0.05, UnlimitedAmps = 1e3;
        PinRef input = new(part.Id, "IN"), ground = new(part.Id, "GND");
        if ("dc-supply" == part.Type || !IsWired(input) || !IsWired(ground)) return false;
        var spec = AnalogCatalog.Spec(part.Type);
        Network.Add(new LinearRegulator(NodeOf(input), NodeOf(ground), NodeOf(new PinRef(part.Id, "OUT")),
            new RegulatorLimits(spec.RegulatorVolts, spec.DropoutVolts, PassOhms, UnlimitedAmps, UnlimitedAmps)));
        return true;
    }

    /// <summary>In a design with no other ground, the first battery's - terminal is ground.</summary>
    private void FixBatteries()
    {
        foreach (var part in Project.Parts.Where(part => LithiumBattery == part.Type && Isolated(part)))
        {
            Network.Fix(NodeOf(new PinRef(part.Id, "-")), 0);
        }
    }

    private void AddBattery(PartInstance part, double charge)
    {
        const double CellOhms = 0.15;
        var battery = Network.Add(new Battery(NodeOf(new PinRef(part.Id, "+")), NodeOf(new PinRef(part.Id, "-")), LithiumCell.Volts(charge), CellOhms));
        behaviors[part.Id] = new LithiumCell(battery, charge);
        currentElements[part.Id] = (() => battery.Amps, (new PinRef(part.Id, "+"), new PinRef(part.Id, "-")));
    }

    /// <summary>
    /// An AP2112K-3.3: 3.3 V to 600 mA, 0.25 V below VIN at that current when VIN is too low, and 50 mA into a short. Off, by EN or with VIN
    /// below its least 2.5 V, it discharges VOUT through 60 Ω.
    /// </summary>
    private void AddAp2112(PartInstance part)
    {
        const double EnableHighVolts = 1.5, EnableLowVolts = 0.4, LeastInputVolts = 2.5;
        const double EnablePullDownOhms = 3e6, DischargeOhms = 60, QuiescentOhms = 5 / 55e-6;
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        Node input = N("VIN"), ground = N("GND"), enable = N("EN"), output = N("VOUT");
        var regulator = Network.Add(new LinearRegulator(input, ground, output, new RegulatorLimits(3.3, 0, 0.25 / 0.6, 0.6, 0.05)) { Enabled = false });
        Network.Add(new Conductance(enable, ground, EnablePullDownOhms));
        Network.Add(new Conductance(input, ground, QuiescentOhms));
        var discharge = Network.Add(new Conductance(output, ground, OpenOhms));
        bool enabled = false;
        void Update()
        {
            double level = enable.Volts - ground.Volts;
            if (EnableHighVolts <= level) enabled = true;
            else if (EnableLowVolts >= level) enabled = false;
            bool on = enabled && LeastInputVolts <= input.Volts - ground.Volts;
            regulator.Enabled = on;
            discharge.SetOhms(on ? OpenOhms : DischargeOhms);
        }
        foreach (var node in new[] { input, ground, enable }.Distinct()) node.Changed += _ => Update();
        analogUpdates.Add(Update);
        behaviors[part.Id] = regulator;
        currentElements[part.Id] = (() => regulator.Amps, (new PinRef(part.Id, "VIN"), new PinRef(part.Id, "VOUT")));
    }

    private void AddMcp73831(PartInstance part)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        var charger = new LithiumCharger(Network, N("VDD"), N("VSS"), N("VBAT"), N("PROG"), N("STAT"));
        foreach (string pin in new[] { "VDD", "VSS", "VBAT", "PROG" }) N(pin).Changed += _ => charger.Update();
        analogUpdates.Add(charger.Update);
        behaviors[part.Id] = charger;
        currentElements[part.Id] = (() => charger.Amps, (new PinRef(part.Id, "VDD"), new PinRef(part.Id, "VBAT")));
    }

    /// <summary>A bare LSM6DSR's supplies and I2C pins, which it listens to while CS is high. Returns whether it is powered.</summary>
    private Func<bool> AddBareLsm6dsr(PartInstance part, II2cDevice sensor)
    {
        const double LeastVolts = 1.71, SelectPullUpOhms = 40_000;
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        Node supply = N("VDD"), pinSupply = N("VDDIO"), ground = N("GND"), select = N("CS");
        Network.Add(new Conductance(select, pinSupply, SelectPullUpOhms));
        bool Powered() => LeastVolts <= supply.Volts - ground.Volts && LeastVolts <= pinSupply.Volts - ground.Volts;
        wireDevices.Add(new WireI2cSlave(Network, N("SDA"), N("SCL"), sensor,
            () => Powered() && 0.7 * (pinSupply.Volts - ground.Volts) <= select.Volts - ground.Volts));
        bool wasPowered = false;
        void FollowSupply(Node node)
        {
            if (wasPowered == Powered()) return;
            wasPowered = !wasPowered;
            if (wasPowered) sensor.PowerOn();
            else sensor.PowerOff();
        }
        foreach (var node in new[] { supply, pinSupply, ground }.Distinct()) node.Changed += FollowSupply;
        return Powered;
    }
}

/// <summary>A USB connector's cable, in or out.</summary>
public sealed class UsbCable(bool pluggedIn, Action moved) : IPartControls
{
    public bool PluggedIn { get; private set; } = pluggedIn;

    public double Get(int control) => PluggedIn ? 1 : 0;

    public void Set(int control, double value)
    {
        if (0.5 <= value == PluggedIn) return;
        PluggedIn = !PluggedIn;
        moved();
    }
}

/// <summary>A lithium polymer cell, whose voltage follows its charge.</summary>
public sealed class LithiumCell(Battery battery, double charge) : IPartControls
{
    /// <summary>A common cell's voltage at rest from empty to full, in steps of a tenth of its charge.</summary>
    private static readonly double[] RestVolts = [3.27, 3.69, 3.73, 3.77, 3.79, 3.82, 3.87, 3.95, 4.02, 4.11, 4.20];

    private double charge = charge;

    /// <summary>The current out of the cell, in amperes; negative while it charges.</summary>
    public double Amps => battery.Amps;

    public double Get(int control) => charge;

    public void Set(int control, double value)
    {
        charge = value;
        battery.SetVolts(Volts(value));
    }

    /// <summary>The voltage at rest with <paramref name="percent"/> of the charge.</summary>
    public static double Volts(double percent)
    {
        double step = Math.Clamp(percent, 0, 100) / 10;
        int low = Math.Min(RestVolts.Length - 2, (int)step);
        return RestVolts[low] + (step - low) * (RestVolts[low + 1] - RestVolts[low]);
    }
}

/// <summary>
/// An MCP73831-2ACI: a constant current into one lithium cell, 1000 times the current that 1 V sends through the resistor at PROG, until the
/// cell is at 4.2 V, then that voltage until the current is 7.5 % of it. A cell below 66.5 % of 4.2 V gets a tenth of the current first. It
/// charges again below 96.5 %. Its filters (about 1 ms) and its limit on its own temperature are not modeled.
/// </summary>
public sealed class LithiumCharger
{
    public enum Stage { Off, NoBattery, Precondition, Charging, Complete }

    public const double FullVolts = 4.2;

    private const double StartVolts = 3.45, StopVolts = 3.38, EnterPowerDownVolts = 0.05, LeavePowerDownVolts = 0.15;
    private const double PreconditionShare = 0.1, PreconditionVolts = 0.665 * FullVolts, PreconditionHysteresisVolts = 0.01;
    private const double TerminationShare = 0.075, RechargeVolts = 0.965 * FullVolts, NoBatteryVolts = FullVolts + 0.1;
    private const double PassOhms = 0.35, StatusOhms = 100, CurrentRatio = 1000, ProgramVolts = 1, HighestProgramOhms = 100_000;

    /// <summary>What looks for a battery, and what a finished charge leaks: about 6 µA from VDD.</summary>
    private const double DetectionOhms = 130_000;

    private readonly ElectricalNetwork network;
    private readonly Node supply, ground, battery, program;
    private readonly LinearRegulator pass;
    private readonly Driver programVoltage, status, detection;
    private bool updating, supplied;

    public LithiumCharger(ElectricalNetwork network, Node supply, Node ground, Node battery, Node program, Node status)
    {
        (this.network, this.supply, this.ground, this.battery, this.program) = (network, supply, ground, battery, program);
        pass = network.Add(new LinearRegulator(supply, ground, battery, new RegulatorLimits(FullVolts, 0, PassOhms, 0, 0)) { Enabled = false });
        programVoltage = network.Add(new Driver(program));
        this.status = network.Add(new Driver(status));
        detection = network.Add(new Driver(battery));
    }

    public Stage State { get; private set; }

    /// <summary>The current into the battery, in amperes.</summary>
    public double Amps => pass.Amps;

    /// <summary>Looks at the pins, and again once the circuit has settled after a change: the current can change with no net's voltage.</summary>
    public void Update()
    {
        // Each change below can move the nets, which comes back here.
        if (updating) return;
        updating = true;
        var before = State;
        State = Next();
        Drive();
        updating = false;
        if (before != State) network.After(1, Update);
    }

    private double BatteryVolts => battery.Volts - ground.Volts;

    /// <summary>Whether the cell is at its full voltage, held there or there by itself.</summary>
    private bool HoldsFullVolts => LinearRegulator.Region.Regulating == pass.State || FullVolts - 0.001 <= BatteryVolts;

    private double ProgrammedAmps => CurrentRatio * programVoltage.Amps;

    private Stage Next()
    {
        double volts = supply.Volts - ground.Volts, above = volts - BatteryVolts;
        supplied = (supplied ? StopVolts : StartVolts) <= volts
            && (NoBatteryVolts <= BatteryVolts || (Stage.Off == State ? LeavePowerDownVolts : EnterPowerDownVolts) <= above);
        if (!supplied) return Stage.Off;
        programVoltage.Drive(ground.Volts + ProgramVolts, 1);
        if (ProgramVolts / HighestProgramOhms > programVoltage.Amps) return Stage.Off;
        if (NoBatteryVolts <= BatteryVolts) return Stage.NoBattery;
        return State switch
        {
            Stage.Complete when RechargeVolts <= BatteryVolts => Stage.Complete,
            Stage.Charging when HoldsFullVolts && TerminationShare * ProgrammedAmps > pass.Amps => Stage.Complete,
            Stage.Precondition => PreconditionVolts > BatteryVolts ? Stage.Precondition : Stage.Charging,
            Stage.Charging => PreconditionVolts - PreconditionHysteresisVolts > BatteryVolts ? Stage.Precondition : Stage.Charging,
            _ => PreconditionVolts > BatteryVolts ? Stage.Precondition : Stage.Charging,
        };
    }

    private void Drive()
    {
        if (!supplied) programVoltage.Release();
        bool charging = State is Stage.Precondition or Stage.Charging;
        if (charging)
        {
            double amps = (Stage.Precondition == State ? PreconditionShare : 1) * ProgrammedAmps;
            pass.Set(new RegulatorLimits(FullVolts, 0, PassOhms, amps, amps));
        }
        pass.Enabled = charging;
        if (State is Stage.NoBattery or Stage.Complete) detection.Drive(supply.Volts, DetectionOhms);
        else detection.Release();
        if (charging) status.Drive(ground.Volts, StatusOhms);
        else if (Stage.Complete == State) status.Drive(supply.Volts, StatusOhms);
        else status.Release();
    }
}
